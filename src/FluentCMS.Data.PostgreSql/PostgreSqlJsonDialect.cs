using System.Linq.Expressions;
using System.Reflection;
using FluentCMS.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace FluentCMS.Data.PostgreSql;

// Equality is jsonb containment (@>): it keeps the JSON type, so a number never equals the text '12', does not
// throw on an unexpected shape, and is what a GIN index on the column serves.
public sealed class PostgreSqlJsonDialect : IJsonSqlDialect
{
    private const string BlockTypeField = "type";
    private const string Jsonb = "jsonb";

    // The range of a bigint, as a JSON path predicate, where a comparison with JSON of another type is
    // false and not an error.
    private const string InBigintRange = "@ >= -9223372036854775808 && @ <= 9223372036854775807";

    private static readonly MethodInfo Elements = Function(nameof(PostgreSqlJsonFunctions.Elements));
    private static readonly MethodInfo Extract = Function(nameof(PostgreSqlJsonFunctions.Extract));
    private static readonly MethodInfo ExtractText = Function(nameof(PostgreSqlJsonFunctions.ExtractText));
    private static readonly MethodInfo ExtractAt = Function(nameof(PostgreSqlJsonFunctions.ExtractAt));
    private static readonly MethodInfo ExtractTextAt = Function(nameof(PostgreSqlJsonFunctions.ExtractTextAt));
    private static readonly MethodInfo PathExists = Function(nameof(PostgreSqlJsonFunctions.PathExists));
    private static readonly MethodInfo AsBigint = Function(nameof(PostgreSqlJsonFunctions.AsBigint));
    private static readonly MethodInfo AsBoolean = Function(nameof(PostgreSqlJsonFunctions.AsBoolean));
    private static readonly MethodInfo Collate = typeof(RelationalDbFunctionsExtensions).GetMethod(nameof(RelationalDbFunctionsExtensions.Collate))!.MakeGenericMethod(typeof(string));
    private static readonly StringTypeMapping Text = new("text", System.Data.DbType.String);
    private static readonly MethodInfo TypeOf = Function(nameof(PostgreSqlJsonFunctions.TypeOf));
    private static readonly MethodInfo ObjectOfText = Function(nameof(PostgreSqlJsonFunctions.ObjectOfText));
    private static readonly MethodInfo ObjectOfBigint = Function(nameof(PostgreSqlJsonFunctions.ObjectOfBigint));
    private static readonly MethodInfo ObjectOfNumeric = Function(nameof(PostgreSqlJsonFunctions.ObjectOfNumeric));
    private static readonly MethodInfo ObjectOfBoolean = Function(nameof(PostgreSqlJsonFunctions.ObjectOfBoolean));
    private static readonly MethodInfo ObjectOfJson = Function(nameof(PostgreSqlJsonFunctions.ObjectOfJson));
    private static readonly MethodInfo ArrayOfText = Function(nameof(PostgreSqlJsonFunctions.ArrayOfText));
    private static readonly MethodInfo ArrayOfJson = Function(nameof(PostgreSqlJsonFunctions.ArrayOfJson));
    private static readonly MethodInfo JsonContains = typeof(NpgsqlJsonDbFunctionsExtensions).GetMethod(nameof(NpgsqlJsonDbFunctionsExtensions.JsonContains))!;
    private static readonly MethodInfo StringContains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
    private static readonly MethodInfo AnyElement = typeof(Queryable).GetMethods()
        .Single(method => method.Name == nameof(Queryable.Any) && method.GetParameters().Length == 2)
        .MakeGenericMethod(typeof(PostgreSqlJsonElement));

    public void ConfigureFunctions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PostgreSqlJsonElement>().HasNoKey().ToTable((string?)null);

        modelBuilder.HasDbFunction(Elements).HasName("jsonb_array_elements").IsBuiltIn().HasParameter("json").HasStoreType(Jsonb);

        Declare(modelBuilder, Extract, "jsonb_extract_path", Jsonb).HasParameter("json").HasStoreType(Jsonb);
        Declare(modelBuilder, ExtractText, "jsonb_extract_path_text", "text").HasParameter("json").HasStoreType(Jsonb);
        Declare(modelBuilder, TypeOf, "jsonb_typeof", "text").HasParameter("json").HasStoreType(Jsonb);

        var extractAt = modelBuilder.HasDbFunction(ExtractAt);
        extractAt.HasParameter("json").HasStoreType(Jsonb);
        extractAt.HasTranslation(arguments => AtPath("jsonb_extract_path", arguments, arguments[0].TypeMapping!));
        var extractTextAt = modelBuilder.HasDbFunction(ExtractTextAt);
        extractTextAt.HasParameter("json").HasStoreType(Jsonb);
        extractTextAt.HasTranslation(arguments => AtPath("jsonb_extract_path_text", arguments, Text));
        var pathExists = modelBuilder.HasDbFunction(PathExists).HasName("jsonb_path_exists").IsBuiltIn();
        pathExists.HasParameter("json").HasStoreType(Jsonb);
        pathExists.HasParameter("variables").HasStoreType(Jsonb);
        modelBuilder.HasDbFunction(AsBigint).HasTranslation(arguments =>
            new SqlUnaryExpression(ExpressionType.Convert, arguments[0], typeof(long), new LongTypeMapping("bigint", System.Data.DbType.Int64)));
        modelBuilder.HasDbFunction(AsBoolean).HasTranslation(arguments =>
            new SqlUnaryExpression(ExpressionType.Convert, arguments[0], typeof(bool), new BoolTypeMapping("boolean", System.Data.DbType.Boolean)));

        Declare(modelBuilder, ObjectOfText, "jsonb_build_object", Jsonb).HasParameter("value").HasStoreType("text");
        Declare(modelBuilder, ObjectOfBigint, "jsonb_build_object", Jsonb).HasParameter("value").HasStoreType("bigint");
        Declare(modelBuilder, ObjectOfNumeric, "jsonb_build_object", Jsonb).HasParameter("value").HasStoreType("numeric");
        Declare(modelBuilder, ObjectOfBoolean, "jsonb_build_object", Jsonb).HasParameter("value").HasStoreType("boolean");
        Declare(modelBuilder, ObjectOfJson, "jsonb_build_object", Jsonb).HasParameter("value").HasStoreType(Jsonb);
        Declare(modelBuilder, ArrayOfText, "jsonb_build_array", Jsonb).HasParameter("value").HasStoreType("text");
        Declare(modelBuilder, ArrayOfJson, "jsonb_build_array", Jsonb).HasParameter("value").HasStoreType(Jsonb);
    }

    // A containment is false for an item that is no object, so otherKinds changes nothing.
    public Expression HasBlock(Expression json, Expression blockType, bool otherKinds = false) =>
        Contains(json, Expression.Call(ArrayOfJson, BlockOfType(blockType)));

    // The outer containment lets a GIN index narrow the rows before the elements are expanded.
    public Expression AnyBlock(Expression json, Expression blockType, Func<Expression, Expression> predicate)
    {
        var element = Expression.Parameter(typeof(PostgreSqlJsonElement), "element");
        var block = Expression.Property(element, nameof(PostgreSqlJsonElement.Value));
        var body = Expression.AndAlso(Contains(block, BlockOfType(blockType)), predicate(block));

        return Expression.AndAlso(
            HasBlock(json, blockType),
            Expression.Call(AnyElement, Expression.Call(Elements, json), Expression.Quote(Expression.Lambda<Func<PostgreSqlJsonElement, bool>>(body, element))));
    }

    public Expression ScalarEquals(Expression json, string field, JsonScalarType type, Expression value)
    {
        JsonScalar.CheckValue(type, value);
        var key = Key(field);

        return Contains(json, type switch
        {
            JsonScalarType.Text => Expression.Call(ObjectOfText, key, value),
            JsonScalarType.WholeNumber => Expression.Call(ObjectOfBigint, key, Expression.Convert(value, typeof(long?))),
            JsonScalarType.DecimalNumber => Expression.Call(ObjectOfNumeric, key, Expression.Convert(value, typeof(decimal?))),
            JsonScalarType.Boolean => Expression.Call(ObjectOfBoolean, key, Expression.Convert(value, typeof(bool?))),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        });
    }

    public Expression ScalarContains(Expression json, string field, Expression value)
    {
        JsonScalar.CheckValue(JsonScalarType.Text, value);
        var key = Key(field);

        return Expression.AndAlso(
            Expression.Equal(Expression.Call(TypeOf, Expression.Call(Extract, json, key)), Expression.Constant("string")),
            Expression.Call(Expression.Call(ExtractText, json, key), StringContains, value));
    }

    public Expression ArrayContains(Expression json, string field, Expression value)
    {
        JsonScalar.CheckValue(JsonScalarType.Text, value);

        return Contains(json, Expression.Call(ObjectOfJson, Key(field), Expression.Call(ArrayOfText, value)));
    }

    public Expression ListContains(Expression json, Expression value)
    {
        JsonScalar.CheckValue(JsonScalarType.Text, value);

        return Contains(json, Expression.Call(ArrayOfText, value));
    }

    // A cast fails the query on a value it cannot read, so otherKinds tests the value first, in a CASE, which alone promises
    // the order.
    public Expression Value(Expression json, IReadOnlyList<string> path, JsonScalarType type, bool longText = false, bool otherKinds = false)
    {
        var keys = Expression.Constant(JsonScalar.CheckPath(path));
        var node = Expression.Call(ExtractAt, json, keys);
        var text = Expression.Call(ExtractTextAt, json, keys);
        return type switch
        {
            JsonScalarType.Text => When(IsOfType("string"), Expression.Call(Collate, Expression.Property(null, typeof(EF), nameof(EF.Functions)), text, Expression.Constant("C"))),
            // jsonb keeps the scale of a number, and 12.0 is no whole number to a reader of the entry.
            JsonScalarType.WholeNumber when otherKinds => When(
                Expression.AndAlso(Expression.Not(Expression.Call(text, StringContains, Expression.Constant("."))), Expression.Call(PathExists, json, Expression.Constant($"strict $.{string.Join('.', path.Select(key => $"\"{key}\""))} ? ({InBigintRange})"), Expression.Constant("{}"), Expression.Constant(true))),
                Expression.Call(AsBigint, node)),
            JsonScalarType.WholeNumber => Expression.Call(AsBigint, text),
            JsonScalarType.Boolean => When(IsOfType("boolean"), Expression.Call(AsBoolean, text)),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };

        Expression IsOfType(string name) => Expression.Equal(Expression.Call(TypeOf, node), Expression.Constant(name));

        Expression When(Expression test, Expression value) => otherKinds ? Expression.Condition(test, value, Expression.Constant(null, value.Type)) : value;
    }

    public Expression Fragment(Expression json, IReadOnlyList<string> path, JsonFragmentKind kind = JsonFragmentKind.Any)
    {
        var node = Expression.Call(ExtractAt, json, Expression.Constant(JsonScalar.CheckPath(path)));
        var type = Expression.Call(TypeOf, node);
        var isObject = Expression.Equal(type, Expression.Constant("object"));
        var isList = Expression.Equal(type, Expression.Constant("array"));
        return Expression.Condition(
            kind switch
            {
                JsonFragmentKind.Document => isObject,
                JsonFragmentKind.List => isList,
                _ => Expression.OrElse(isObject, isList),
            },
            node,
            Expression.Constant(null, typeof(string)));
    }

    // The function takes each key as an argument of its own. Its null does not come from an argument that is null alone: a
    // key may be missing.
    private static SqlFunctionExpression AtPath(string function, IReadOnlyList<SqlExpression> arguments, RelationalTypeMapping mapping)
    {
        var keys = ((string)((SqlConstantExpression)arguments[1]).Value!).Split('.');
        return new(
            function,
            [arguments[0], .. keys.Select(key => new SqlConstantExpression(key, Text))],
            nullable: true,
            argumentsPropagateNullability: [.. Enumerable.Repeat(false, keys.Length + 1)],
            typeof(string),
            mapping);
    }

    private static MethodCallExpression BlockOfType(Expression blockType) =>
        Expression.Call(ObjectOfText, Key(BlockTypeField), blockType);

    // A NULL column makes @> NULL, which a negated filter would drop. It is false, so that a NOT keeps a row without the
    // value, as on SQLite.
    private static BinaryExpression Contains(Expression json, Expression contained) => Expression.AndAlso(
        Expression.NotEqual(json, Expression.Constant(null, json.Type)),
        Expression.Call(
            JsonContains,
            Expression.Property(null, typeof(EF), nameof(EF.Functions)),
            Expression.Convert(json, typeof(object)),
            Expression.Convert(contained, typeof(object))));

    private static ConstantExpression Key(string field) => Expression.Constant(JsonScalar.CheckField(field));

    private static DbFunctionBuilder Declare(ModelBuilder modelBuilder, MethodInfo function, string name, string storeType) =>
        modelBuilder.HasDbFunction(function).HasName(name).IsBuiltIn().HasStoreType(storeType);

    private static MethodInfo Function(string name) => typeof(PostgreSqlJsonFunctions).GetMethod(name)!;
}
