using System.Linq.Expressions;
using System.Reflection;
using FluentCMS.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Data.Sqlite;

public sealed class SqliteJsonDialect : IJsonSqlDialect
{
    private const string BlockTypeField = "type";

    private static readonly MethodInfo Each = Function(nameof(SqliteJsonFunctions.Each));
    private static readonly MethodInfo EachAt = Function(nameof(SqliteJsonFunctions.EachAt));
    private static readonly MethodInfo ExtractText = Function(nameof(SqliteJsonFunctions.ExtractText));
    private static readonly MethodInfo ExtractInteger = Function(nameof(SqliteJsonFunctions.ExtractInteger));
    private static readonly MethodInfo ExtractBoolean = Function(nameof(SqliteJsonFunctions.ExtractBoolean));
    private static readonly MethodInfo ExtractReal = Function(nameof(SqliteJsonFunctions.ExtractReal));
    private static readonly MethodInfo TypeOf = Function(nameof(SqliteJsonFunctions.TypeOf));
    private static readonly MethodInfo TypeAt = Function(nameof(SqliteJsonFunctions.TypeAt));
    private static readonly MethodInfo StringContains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
    private static readonly MethodInfo AnyEntry = typeof(Queryable).GetMethods()
        .Single(method => method.Name == nameof(Queryable.Any) && method.GetParameters().Length == 2);

    public bool HoldsNul => true;

    public void ConfigureFunctions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SqliteJsonEntry>().HasNoKey().ToTable((string?)null);
        modelBuilder.Entity<SqliteJsonPathEntry>().HasNoKey().ToTable((string?)null);
        modelBuilder.HasDbFunction(Each).HasName("json_each").IsBuiltIn();
        modelBuilder.HasDbFunction(EachAt).HasName("json_each").IsBuiltIn();
        modelBuilder.HasDbFunction(ExtractText).HasName("json_extract").IsBuiltIn();
        modelBuilder.HasDbFunction(ExtractInteger).HasName("json_extract").IsBuiltIn();
        modelBuilder.HasDbFunction(ExtractBoolean).HasName("json_extract").IsBuiltIn();
        modelBuilder.HasDbFunction(ExtractReal).HasName("json_extract").IsBuiltIn();
        modelBuilder.HasDbFunction(TypeOf).HasName("typeof").IsBuiltIn();
        modelBuilder.HasDbFunction(TypeAt).HasName("json_type").IsBuiltIn();
    }

    // json_extract fails on a bare string, which is no JSON, and only a CASE promises that it is not reached.
    public Expression HasBlock(Expression json, Expression blockType, bool otherKinds = false) => otherKinds
        ? Any<SqliteJsonPathEntry>(Expression.Call(EachAt, json, Expression.Constant("$")), entry => BlockTypeIs(
            Expression.Condition(
                Expression.Equal(Expression.Property(entry, nameof(SqliteJsonPathEntry.Type)), Expression.Constant("object")),
                Expression.Property(entry, nameof(SqliteJsonPathEntry.Value)),
                Expression.Constant(null, typeof(string))),
            blockType))
        : Any<SqliteJsonEntry>(Expression.Call(Each, json), entry => BlockTypeIs(EntryValue(entry), blockType));

    public Expression AnyBlock(Expression json, Expression blockType, Func<Expression, Expression> predicate) =>
        Any<SqliteJsonEntry>(Expression.Call(Each, json), entry => Expression.AndAlso(BlockTypeIs(EntryValue(entry), blockType), predicate(EntryValue(entry))));

    public Expression ScalarEquals(Expression json, string field, JsonScalarType type, Expression value)
    {
        JsonScalar.CheckValue(type, value);
        var path = Path(field);

        // json_extract alone is not enough: it gives 1 for true, which would equal the number 1, and an array or
        // object as its JSON text, which would equal that text.
        return type switch
        {
            JsonScalarType.Text => Expression.AndAlso(IsOfType(json, path, "text"), Expression.Equal(Expression.Call(ExtractText, json, path), value)),
            JsonScalarType.WholeNumber => Expression.AndAlso(IsNumber(json, path), Expression.Equal(Expression.Call(ExtractInteger, json, path), Expression.Convert(value, typeof(long?)))),

            // A JSON number is INTEGER or REAL, while EF binds a decimal as text, which never equals a number.
            JsonScalarType.DecimalNumber => Expression.AndAlso(IsNumber(json, path), Expression.Equal(Expression.Call(ExtractReal, json, path), Expression.Convert(value, typeof(double?)))),
            JsonScalarType.Boolean => Expression.Equal(
                Expression.Call(TypeAt, json, path),
                Expression.Condition(value, Expression.Constant("true"), Expression.Constant("false"))),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };
    }

    public Expression ScalarContains(Expression json, string field, Expression value)
    {
        JsonScalar.CheckValue(JsonScalarType.Text, value);
        var path = Path(field);

        return Expression.AndAlso(
            IsOfType(json, path, "text"),
            Expression.Call(Expression.Call(ExtractText, json, path), StringContains, value));
    }

    public Expression ArrayContains(Expression json, string field, Expression value)
    {
        JsonScalar.CheckValue(JsonScalarType.Text, value);
        var path = Path(field);

        return Expression.AndAlso(
            IsOfType(json, path, "array"),
            Any<SqliteJsonPathEntry>(Expression.Call(EachAt, json, path), element => Expression.AndAlso(
                Expression.Equal(Expression.Property(element, nameof(SqliteJsonPathEntry.Type)), Expression.Constant("text")),
                Expression.Equal(EntryValue(element), value))));
    }

    public Expression ListContains(Expression json, Expression value)
    {
        JsonScalar.CheckValue(JsonScalarType.Text, value);

        return Any<SqliteJsonPathEntry>(Expression.Call(EachAt, json, Expression.Constant("$")), element => Expression.AndAlso(
            Expression.Equal(Expression.Property(element, nameof(SqliteJsonPathEntry.Type)), Expression.Constant("text")),
            Expression.Equal(EntryValue(element), value)));
    }

    public Expression Value(Expression json, IReadOnlyList<string> path, JsonScalarType type, bool longText = false, bool otherKinds = false)
    {
        var at = Path(path);
        var (extract, isOfKind) = type switch
        {
            JsonScalarType.Text => (ExtractText, IsOfType(json, at, "text")),

            // json_type says integer of a number over 64 bits too, which json_extract gives as a REAL.
            JsonScalarType.WholeNumber => (ExtractInteger, Expression.AndAlso(
                IsOfType(json, at, "integer"),
                Expression.Equal(Expression.Call(TypeOf, Expression.Call(ExtractInteger, json, at)), Expression.Constant("integer")))),
            JsonScalarType.Boolean => (ExtractBoolean, Expression.OrElse(IsOfType(json, at, "true"), IsOfType(json, at, "false"))),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };
        var value = Expression.Call(extract, json, at);
        return otherKinds ? Expression.Condition(isOfKind, value, Expression.Constant(null, value.Type)) : value;
    }

    // json_extract gives a bare string without its quotes, which is no JSON, so only an object or a list is taken.
    public Expression Fragment(Expression json, IReadOnlyList<string> path, JsonFragmentKind kind = JsonFragmentKind.Any)
    {
        var at = Path(path);
        return Expression.Condition(
            kind switch
            {
                JsonFragmentKind.Document => IsOfType(json, at, "object"),
                JsonFragmentKind.List => IsOfType(json, at, "array"),
                _ => Expression.OrElse(IsOfType(json, at, "object"), IsOfType(json, at, "array")),
            },
            Expression.Call(ExtractText, json, at),
            Expression.Constant(null, typeof(string)));
    }

    private BinaryExpression BlockTypeIs(Expression block, Expression blockType) =>
        (BinaryExpression)ScalarEquals(block, BlockTypeField, JsonScalarType.Text, blockType);

    private static BinaryExpression IsOfType(Expression json, ConstantExpression path, string type) =>
        Expression.Equal(Expression.Call(TypeAt, json, path), Expression.Constant(type));

    private static BinaryExpression IsNumber(Expression json, ConstantExpression path) =>
        Expression.OrElse(IsOfType(json, path, "integer"), IsOfType(json, path, "real"));

    private static MemberExpression EntryValue(ParameterExpression entry) => Expression.Property(entry, nameof(SqliteJsonEntry.Value));

    private static MethodCallExpression Any<TEntry>(Expression entries, Func<ParameterExpression, Expression> predicate)
    {
        var entry = Expression.Parameter(typeof(TEntry), "entry");
        return Expression.Call(AnyEntry.MakeGenericMethod(typeof(TEntry)), entries, Expression.Quote(Expression.Lambda<Func<TEntry, bool>>(predicate(entry), entry)));
    }

    private static ConstantExpression Path(string field) => Expression.Constant($"$.{JsonScalar.CheckField(field)}");

    private static ConstantExpression Path(IReadOnlyList<string> path) => Expression.Constant($"$.{JsonScalar.CheckPath(path)}");

    private static MethodInfo Function(string name) => typeof(SqliteJsonFunctions).GetMethod(name)!;
}
