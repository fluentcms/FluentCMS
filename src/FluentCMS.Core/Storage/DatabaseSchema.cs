using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace FluentCMS.Core.Storage;

// What a database holds, as far as the migration runner compares it with the model.
public sealed record DatabaseSchema(IReadOnlyDictionary<string, DatabaseTable> Tables);

public sealed record DatabaseTable(string Name, IReadOnlyList<DatabaseColumn> Columns, IReadOnlyList<DatabaseIndex> Indexes)
{
    // Only where the provider keeps a column that a check constraint reads, which SQL Server does.
    public IReadOnlyList<DatabaseCheckConstraint> CheckConstraints { get; init; } = [];
}

public sealed record DatabaseColumn(string Name, string StoreType, bool IsNullable)
{
    // Null for a column of the database's default collation on PostgreSQL, for a type that has none, and on SQLite, whose
    // reader does not read it.
    public string? Collation { get; init; }
}

// The key columns in order; a key that is an expression has an empty name, which no column of a model has.
public sealed record DatabaseIndex(string Name, IReadOnlyList<string> Columns, bool IsUnique, bool IsPartial);

public sealed record DatabaseCheckConstraint(string Name, IReadOnlyList<string> Columns);

public interface IDatabaseSchemaReader
{
    // The connection is open and stays open.
    Task<DatabaseSchema> ReadAsync(DbConnection connection, CancellationToken cancellationToken = default);
}

// What the check of the applied migrations asks of a reader for a table that a plugin maps to another schema than the
// connection's current one, which is all that ReadAsync above reads (#4381). Internal, so a provider written elsewhere has none
// of it, and its tables in another schema are not checked.
internal interface IOtherSchemaReader
{
    // Null when the reader cannot read another schema.
    Task<TableNames?> ReadTableNamesAsync(DbConnection connection, CancellationToken cancellationToken);

    Task<DatabaseSchema> ReadSchemaAsync(DbConnection connection, string schema, CancellationToken cancellationToken);
}

// How the check names a table, which is by its name alone in the connection's current schema and with the schema in another, as a
// message shows it, so that two tables of one name in two schemas are told apart. Current is null where that is not known.
internal sealed record TableNames(bool HasSchemas, string? Current)
{
    // SQLite has no schemas, and EF leaves out there what a model or a migration says of one.
    public static TableNames WithoutSchemas { get; } = new(false, null);

    public bool IsCurrent(string? schema) => !HasSchemas || schema is null || schema == Current;

    [return: NotNullIfNotNull(nameof(table))]
    public string? Of(string? schema, string? table) => table is null || IsCurrent(schema) ? table : $"{schema}.{table}";
}
