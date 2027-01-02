using System.Linq.Expressions;
using System.Reflection;
using FluentCMS.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace FluentCMS.Data.SqlServer;

// JSON_VALUE returns every scalar as text, so a number would equal the text '12'. OPENJSON exposes the JSON type of
// each key instead. Text compares under a binary collation, because the other providers are case-sensitive and a
// database's default usually is not.
public sealed class SqlServerJsonDialect : IJsonSqlDialect
{
    private const string BlockTypeField = "type";

    // The values of the type column of OPENJSON.
    private const int JsonString = 1;
    private const int JsonNumber = 2;
    private const int JsonBoolean = 3;
    private const int JsonArray = 4;
    private const int JsonObject = 5;

    // The longest text that JSON_VALUE reads, in characters.
    private const int ShortText = 4000;

    private const string DecimalStoreType = "decimal(38,18)";

    private static readonly MethodInfo OpenJson = Function(nameof(SqlServerJsonFunctions.OpenJson));
    private static readonly MethodInfo OpenJsonAt = Function(nameof(SqlServerJsonFunctions.OpenJsonAt));
    private static readonly MethodInfo JsonValue = Function(nameof(SqlServerJsonFunctions.JsonValue));
    private static readonly MethodInfo JsonQuery = Function(nameof(SqlServerJsonFunctions.JsonQuery));
    private static readonly MethodInfo CharIndex = Function(nameof(SqlServerJsonFunctions.CharIndex));
    private static readonly MethodInfo TryBigint = Function(nameof(SqlServerJsonFunctions.TryBigint));
    private static readonly MethodInfo TryBit = Function(nameof(SqlServerJsonFunctions.TryBit));
    private static readonly MethodInfo TryDecimal = Function(nameof(SqlServerJsonFunctions.TryDecimal));
    private static readonly MethodInfo Collate = typeof(RelationalDbFunctionsExtensions).GetMethod(nameof(RelationalDbFunctionsExtensions.Collate))!.MakeGenericMethod(typeof(string));
    private static readonly MethodInfo Substring = typeof(string).GetMethod(nameof(string.Substring), [typeof(int), typeof(int)])!;
    private static readonly MethodInfo DataLength = typeof(SqlServerDbFunctionsExtensions).GetMethod(nameof(SqlServerDbFunctionsExtensions.DataLength), [typeof(DbFunctions), typeof(string)])!;
    private static readonly MethodInfo AnyEntry = typeof(Queryable).GetMethods()
        .Single(method => method.Name == nameof(Queryable.Any) && method.GetParameters().Length == 2)
        .MakeGenericMethod(typeof(SqlServerJsonEntry));

    public bool IgnoresTrailingSpaces => true;

    public bool HoldsNul => true;

    bool IJsonSqlDialect.SortsWhole => true;

    // string.IndexOf of EF asks whether the fragment = '', which spaces are too, and then gives the place of spaces one too high.
    public Expression IndexOf(Expression text, Expression fragment) => Expression.Subtract(
        Expression.Call(CharIndex, fragment, text),
        Expression.Condition(
            Expression.Equal(Expression.Call(DataLength, Expression.Property(null, typeof(EF), nameof(EF.Functions)), fragment), Expression.Constant(0, typeof(int?))),
            Expression.Constant(0),
            Expression.Constant(1)));

    public void ConfigureFunctions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SqlServerJsonEntry>().HasNoKey().ToTable((string?)null);
        modelBuilder.Entity<SqlServerJsonPathEntry>().HasNoKey().ToTable((string?)null);
        modelBuilder.HasDbFunction(OpenJson).HasName("OPENJSON").IsBuiltIn();
        modelBuilder.HasDbFunction(OpenJsonAt).HasName("OPENJSON").IsBuiltIn();
        modelBuilder.HasDbFunction(JsonValue).HasName("JSON_VALUE").IsBuiltIn().HasStoreType("nvarchar(4000)");
        modelBuilder.HasDbFunction(JsonQuery).HasName("JSON_QUERY").IsBuiltIn();
        modelBuilder.HasDbFunction(CharIndex).HasName("CHARINDEX").IsBuiltIn();

        // TRY_CONVERT takes a type keyword as its first argument, which a plain mapping cannot express.
        modelBuilder.HasDbFunction(TryDecimal).HasName("TRY_CONVERT").IsBuiltIn()
            .HasTranslation(arguments => TryConvert(DecimalStoreType, arguments[0], typeof(decimal), new DecimalTypeMapping(DecimalStoreType), propagates: true));
        modelBuilder.HasDbFunction(TryBigint).HasName("TRY_CONVERT").IsBuiltIn()
            .HasTranslation(arguments => TryConvert("bigint", arguments[0], typeof(long), new LongTypeMapping("bigint", System.Data.DbType.Int64)));
        modelBuilder.HasDbFunction(TryBit).HasName("TRY_CONVERT").IsBuiltIn()
            .HasTranslation(arguments => TryConvert("bit", arguments[0], typeof(bool), new BoolTypeMapping("bit", System.Data.DbType.Boolean)));
    }

    // OPENJSON fails on a bare string, which is no JSON, and gives no rows for null.
    public Expression HasBlock(Expression json, Expression blockType, bool otherKinds = false) =>
        Any(Expression.Call(OpenJson, json), entry =>
        {
            Expression block = Expression.Property(entry, nameof(SqlServerJsonEntry.Value));
            return BlockTypeIs(
                otherKinds
                    ? Expression.Condition(Expression.Equal(Expression.Property(entry, nameof(SqlServerJsonEntry.Type)), Expression.Constant(JsonObject)), block, Expression.Constant(null, typeof(string)))
                    : block,
                blockType);
        });

    public Expression AnyBlock(Expression json, Expression blockType, Func<Expression, Expression> predicate) =>
        Any(Expression.Call(OpenJson, json), entry =>
        {
            var block = Expression.Property(entry, nameof(SqlServerJsonEntry.Value));
            return Expression.AndAlso(BlockTypeIs(block, blockType), predicate(block));
        });

    public Expression ScalarEquals(Expression json, string field, JsonScalarType type, Expression value)
    {
        JsonScalar.CheckValue(type, value);

        return AtKey(json, field, type switch
        {
            JsonScalarType.Text => JsonString,
            JsonScalarType.Boolean => JsonBoolean,
            _ => JsonNumber,
        }, text => type switch
        {
            JsonScalarType.Text => Expression.Equal(Binary(text), value),
            // TRY_CONVERT(bigint, '12.0') is null, and a stored 12.0 is the whole number 12 on the other providers.
            JsonScalarType.WholeNumber => Expression.Equal(Expression.Call(TryDecimal, text), Expression.Convert(Expression.Convert(value, typeof(decimal)), typeof(decimal?))),
            JsonScalarType.DecimalNumber => Expression.Equal(Expression.Call(TryDecimal, text), Expression.Convert(value, typeof(decimal?))),
            JsonScalarType.Boolean => Expression.Equal(text, Expression.Condition(value, Expression.Constant("true"), Expression.Constant("false"))),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        });
    }

    public Expression ScalarContains(Expression json, string field, Expression value)
    {
        JsonScalar.CheckValue(JsonScalarType.Text, value);

        // The pattern of a LIKE is too short for a long value.
        return AtKey(json, field, JsonString, text => Expression.GreaterThanOrEqual(IndexOf(Binary(text), value), Expression.Constant(0)));
    }

    public Expression ArrayContains(Expression json, string field, Expression value)
    {
        JsonScalar.CheckValue(JsonScalarType.Text, value);

        return AtKey(json, field, JsonArray, array => Any(Expression.Call(OpenJson, array), element => Expression.AndAlso(
            Expression.Equal(Expression.Property(element, nameof(SqlServerJsonEntry.Type)), Expression.Constant(JsonString)),
            Expression.Equal(Binary(Expression.Property(element, nameof(SqlServerJsonEntry.Value))), value))));
    }

    public Expression ListContains(Expression json, Expression value)
    {
        JsonScalar.CheckValue(JsonScalarType.Text, value);

        return Any(Expression.Call(OpenJson, json), element => Expression.AndAlso(
            Expression.Equal(Expression.Property(element, nameof(SqlServerJsonEntry.Type)), Expression.Constant(JsonString)),
            Expression.Equal(Binary(Expression.Property(element, nameof(SqlServerJsonEntry.Value))), value)));
    }

    // JSON_VALUE gives null for text over 4,000 characters and does not say the JSON type. OPENJSON gives the whole text and the
    // type, and takes longer, so a long text is read by it only where the JSON has room for one.
    public Expression Value(Expression json, IReadOnlyList<string> path, JsonScalarType type, bool longText = false, bool otherKinds = false)
    {
        var at = JsonScalar.CheckPath(path);
        var jsonType = type switch
        {
            JsonScalarType.Text => JsonString,
            JsonScalarType.WholeNumber => JsonNumber,
            JsonScalarType.Boolean => JsonBoolean,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };
        Expression text = otherKinds ? EntryAt(json, path, jsonType) : Expression.Call(JsonValue, json, Expression.Constant($"$.{at}"));
        if (longText && !otherKinds && type == JsonScalarType.Text)
        {
            var bytes = Expression.Call(DataLength, Expression.Property(null, typeof(EF), nameof(EF.Functions)), json);
            text = Expression.Condition(Expression.GreaterThan(bytes, Expression.Constant(ShortText * sizeof(char), typeof(int?))), EntryAt(json, path, null), text);
        }

        return type switch
        {
            JsonScalarType.WholeNumber => Expression.Call(TryBigint, text),
            JsonScalarType.Boolean => Expression.Call(TryBit, text),
            _ => Binary(text),
        };
    }

    // JSON_QUERY gives an object or a list as it is stored, from its first bracket.
    public Expression Fragment(Expression json, IReadOnlyList<string> path, JsonFragmentKind kind = JsonFragmentKind.Any)
    {
        var fragment = Expression.Call(JsonQuery, json, Expression.Constant($"$.{JsonScalar.CheckPath(path)}"));
        return kind == JsonFragmentKind.Any ? fragment : Expression.Condition(
            Expression.Equal(Expression.Call(fragment, Substring, Expression.Constant(0), Expression.Constant(1)), Expression.Constant(kind == JsonFragmentKind.List ? "[" : "{")),
            fragment,
            Expression.Constant(null, typeof(string)));
    }

    // Without a type it gives any scalar, as JSON_VALUE does.
    private static MethodCallExpression EntryAt(Expression json, IReadOnlyList<string> path, int? jsonType)
    {
        var entry = Expression.Parameter(typeof(SqlServerJsonPathEntry), "entry");
        var parent = Expression.Constant(string.Join('.', path.SkipLast(1).Prepend("$")));
        Expression matches = Expression.Equal(Expression.Property(entry, nameof(SqlServerJsonPathEntry.Key)), Expression.Constant(path[^1]));
        var kind = Expression.Property(entry, nameof(SqlServerJsonPathEntry.Type));
        matches = Expression.AndAlso(matches, jsonType is { } only ? Expression.Equal(kind, Expression.Constant(only)) : Expression.LessThan(kind, Expression.Constant(JsonArray)));
        var entries = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Where),
            [typeof(SqlServerJsonPathEntry)],
            Expression.Call(OpenJsonAt, json, parent),
            Expression.Quote(Expression.Lambda<Func<SqlServerJsonPathEntry, bool>>(matches, entry)));
        var values = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Select),
            [typeof(SqlServerJsonPathEntry), typeof(string)],
            entries,
            Expression.Quote(Expression.Lambda<Func<SqlServerJsonPathEntry, string?>>(Expression.Property(entry, nameof(SqlServerJsonPathEntry.Value)), entry)));
        return Expression.Call(typeof(Queryable), nameof(Queryable.FirstOrDefault), [typeof(string)], values);
    }

    private Expression BlockTypeIs(Expression block, Expression blockType) =>
        ScalarEquals(block, BlockTypeField, JsonScalarType.Text, blockType);

    // A key of the object holds this JSON type and its value, as OPENJSON gives it, satisfies the predicate.
    private static MethodCallExpression AtKey(Expression json, string field, int jsonType, Func<Expression, Expression> predicate) =>
        Any(Expression.Call(OpenJson, json), entry => Expression.AndAlso(
            Expression.AndAlso(
                Expression.Equal(Expression.Property(entry, nameof(SqlServerJsonEntry.Key)), Expression.Constant(JsonScalar.CheckField(field))),
                Expression.Equal(Expression.Property(entry, nameof(SqlServerJsonEntry.Type)), Expression.Constant(jsonType))),
            predicate(Expression.Property(entry, nameof(SqlServerJsonEntry.Value)))));

    private static MethodCallExpression Any(Expression entries, Func<ParameterExpression, Expression> predicate)
    {
        var entry = Expression.Parameter(typeof(SqlServerJsonEntry), "entry");
        return Expression.Call(AnyEntry, entries, Expression.Quote(Expression.Lambda<Func<SqlServerJsonEntry, bool>>(predicate(entry), entry)));
    }

    private static MethodCallExpression Binary(Expression text) =>
        Expression.Call(Collate, Expression.Property(null, typeof(EF), nameof(EF.Functions)), text, Expression.Constant(SqlServerStorageConventions.BinaryCollation));

    // A value that does not convert is null, so the null of the result does not come from that of the value alone.
    private static SqlFunctionExpression TryConvert(string storeType, SqlExpression value, Type type, RelationalTypeMapping typeMapping, bool propagates = false) => new(
        "TRY_CONVERT",
        [new SqlFragmentExpression(storeType), value],
        nullable: true,
        argumentsPropagateNullability: [false, propagates],
        type,
        typeMapping);

    private static MethodInfo Function(string name) => typeof(SqlServerJsonFunctions).GetMethod(name)!;
}
