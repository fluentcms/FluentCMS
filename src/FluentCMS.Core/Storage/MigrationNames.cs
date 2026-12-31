using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace FluentCMS.Core.Storage;

internal enum NamedObject
{
    Table,
    Column,
    Index,
}

// One change of a name: with no From it is made, with no To it is dropped, and with both it is renamed. Table is the table of a
// column, and of an index where the migration says it. Columns are those of a table or an index that is made, null when the
// migration does not say them.
internal sealed record NameChange(NamedObject Object, string? Table, string? From, string? To, IReadOnlyCollection<string>? Columns = null, string? Filter = null)
{
    public static IEnumerable<NameChange> Of(MigrationOperation operation) => operation switch
    {
        CreateTableOperation table =>
        [
            new(NamedObject.Table, null, null, table.Name, [.. table.Columns.Select(column => column.Name)]),
            .. table.UniqueConstraints.Select(constraint => new NameChange(NamedObject.Index, table.Name, null, constraint.Name, constraint.Columns)),
        ],
        RenameTableOperation { NewName: { } name } table => [new(NamedObject.Table, null, table.Name, name)],
        DropTableOperation table => [new(NamedObject.Table, null, table.Name, null)],
        AddColumnOperation column => [new(NamedObject.Column, column.Table, null, column.Name)],
        RenameColumnOperation column => [new(NamedObject.Column, column.Table, column.Name, column.NewName)],
        DropColumnOperation column => [new(NamedObject.Column, column.Table, column.Name, null)],
        CreateIndexOperation index => [new(NamedObject.Index, index.Table, null, index.Name, [.. index.Columns, .. IncludedIn(index)], index.Filter)],
        RenameIndexOperation index => [new(NamedObject.Index, index.Table, index.Name, index.NewName)],
        DropIndexOperation index => [new(NamedObject.Index, index.Table, index.Name, null)],
        AddUniqueConstraintOperation constraint => [new(NamedObject.Index, constraint.Table, null, constraint.Name, constraint.Columns)],
        DropUniqueConstraintOperation constraint => [new(NamedObject.Index, constraint.Table, constraint.Name, null)],
        SqlOperation sql => MigrationSql.ChangesOf(sql.Sql),
        _ => [],
    };

    // PostgreSQL and SQL Server keep the included columns in an annotation of their own.
    private static IEnumerable<string> IncludedIn(CreateIndexOperation index) =>
        index.GetAnnotations().Select(annotation => annotation.Value).OfType<string[]>().SelectMany(columns => columns);
}

// The names that a stream's applied migrations leave, by a replay of their operations in order. It holds only what is sure: a
// name no operation is seen to make is not there, nor are the columns of a table that SQL made.
internal sealed class MigrationNames
{
    private const string IndexPrefix = "index ";

    private readonly Dictionary<string, HashSet<string>> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Index> _indexes = [];

    public MigrationNames(IEnumerable<MigrationOperation> applied)
    {
        foreach (var change in applied.SelectMany(NameChange.Of))
        {
            Apply(change);
        }
    }

    // A name as a refusal writes it: a table, table.column, or index and its name.
    public bool Has(string name)
    {
        var (kind, table, own) = Parse(name);
        return kind switch
        {
            NamedObject.Table => _tables.ContainsKey(own),
            NamedObject.Column => _tables.TryGetValue(table!, out var columns) && columns.Contains(own),
            _ => _indexes.Any(index => Same(index.Name, own)),
        };
    }

    // Whether a pending migration can make the name. An operation that drops or renames it first would fail on it; SQL can ask
    // first whether it is there, so only what SQL makes counts.
    public static bool CanBeMadeBy(IEnumerable<MigrationOperation> pending, string name)
    {
        var (kind, table, own) = Parse(name);
        foreach (var operation in pending)
        {
            foreach (var change in NameChange.Of(operation))
            {
                var ofTheTable = change.Object == kind && (kind != NamedObject.Column || Same(change.Table, table));
                if (ofTheTable && Same(change.From, own) && operation is not SqlOperation)
                {
                    return false;
                }

                if ((ofTheTable && Same(change.To, own))
                    || (kind == NamedObject.Column && change.Object == NamedObject.Table && Same(change.To, table) && change.Columns?.Contains(own, StringComparer.OrdinalIgnoreCase) != false))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static (NamedObject Object, string? Table, string Name) Parse(string name) =>
        name.StartsWith(IndexPrefix, StringComparison.Ordinal) ? (NamedObject.Index, null, name[IndexPrefix.Length..])
        : name.IndexOf('.', StringComparison.Ordinal) is var dot and > 0 ? (NamedObject.Column, name[..dot], name[(dot + 1)..])
        : (NamedObject.Table, null, name);

    private static bool Same(string? one, string? other) => one is not null && string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private void Apply(NameChange change)
    {
        switch (change.Object)
        {
            case NamedObject.Table:
                ApplyToTables(change);
                break;
            case NamedObject.Column:
                ApplyToColumns(change);
                break;
            default:
                ApplyToIndexes(change);
                break;
        }
    }

    private void ApplyToTables(NameChange change)
    {
        if (change.From is null)
        {
            // One that is there already was made only if it was not, or the migration would have failed.
            _tables.TryAdd(change.To!, new HashSet<string>(change.Columns ?? [], StringComparer.OrdinalIgnoreCase));
            return;
        }

        _tables.Remove(change.From, out var columns);
        if (change.To is null)
        {
            _indexes.RemoveAll(index => Same(index.Table, change.From));
            return;
        }

        _tables[change.To] = columns ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var index in _indexes.Where(index => Same(index.Table, change.From)))
        {
            index.Table = change.To;
        }
    }

    private void ApplyToColumns(NameChange change)
    {
        if (!_tables.TryGetValue(change.Table!, out var columns))
        {
            _tables[change.Table!] = columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        if (change.From is not null)
        {
            columns.Remove(change.From);
        }

        if (change.To is not null)
        {
            columns.Add(change.To);
        }

        // PostgreSQL drops the indexes of a column with it. A renamed column keeps them, under a name their columns do not say.
        if (change.From is not null)
        {
            foreach (var index in _indexes.Where(index => Same(index.Table, change.Table) && index.CanUse(change.From)).ToList())
            {
                if (change.To is null)
                {
                    _indexes.Remove(index);
                }
                else
                {
                    index.Columns = null;
                }
            }
        }
    }

    private void ApplyToIndexes(NameChange change)
    {
        var named = _indexes.Where(index => Same(index.Name, change.From ?? change.To) && (index.Table is null || change.Table is null || Same(index.Table, change.Table))).ToList();
        if (change.To is null)
        {
            _indexes.RemoveAll(named.Contains);
        }
        else if (named.Count == 0)
        {
            _indexes.Add(new Index { Name = change.To, Table = change.Table, Columns = change.Columns, Filter = change.Filter });
        }
        else
        {
            named.ForEach(index => index.Name = change.To);
        }
    }

    private sealed class Index
    {
        public required string Name { get; set; }

        public string? Table { get; set; }

        public IReadOnlyCollection<string>? Columns { get; set; }

        public string? Filter { get; init; }

        public bool CanUse(string column) =>
            Columns is null || Columns.Contains(column, StringComparer.OrdinalIgnoreCase) || Filter?.Contains(column, StringComparison.OrdinalIgnoreCase) == true;
    }
}
