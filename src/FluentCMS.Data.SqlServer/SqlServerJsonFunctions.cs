using System.ComponentModel.DataAnnotations.Schema;

namespace FluentCMS.Data.SqlServer;

// A row of OPENJSON without a WITH clause.
public sealed class SqlServerJsonEntry
{
    [Column("key")]
    public string? Key { get; set; }

    [Column("value")]
    public string? Value { get; set; }

    [Column("type")]
    public int Type { get; set; }
}

// A row of OPENJSON with a path. EF cannot map one row type to both forms of the function.
public sealed class SqlServerJsonPathEntry
{
    [Column("key")]
    public string? Key { get; set; }

    [Column("value")]
    public string? Value { get; set; }

    [Column("type")]
    public int Type { get; set; }
}

// EF function mappings; SqlServerJsonDialect declares them on the model. They run only as SQL.
public static class SqlServerJsonFunctions
{
    public static IQueryable<SqlServerJsonEntry> OpenJson(string? json) => throw new NotSupportedException();

    public static IQueryable<SqlServerJsonPathEntry> OpenJsonAt(string? json, string path) => throw new NotSupportedException();

    public static string? JsonValue(string? json, string path) => throw new NotSupportedException();

    public static string? JsonQuery(string? json, string path) => throw new NotSupportedException();

    public static int CharIndex(string fragment, string? text) => throw new NotSupportedException();

    public static long? TryBigint(string? value) => throw new NotSupportedException();

    public static bool? TryBit(string? value) => throw new NotSupportedException();

    public static decimal? TryDecimal(string? value) => throw new NotSupportedException();
}
