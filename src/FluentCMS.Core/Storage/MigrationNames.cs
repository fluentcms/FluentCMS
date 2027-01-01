using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace FluentCMS.Core.Storage;

internal enum NamedObject
{
    Table,
    Column,
    Index,
}

// A table, or a column or an index of one, written as a refusal names it: an index with its table only where another table has
// one of its name, which SQL Server allows, or where the table is in another schema. Tables are named as TableNames has them.
internal sealed record SchemaPart(NamedObject Object, string Table, string Name, bool WithTable = false)
{
    public string ShownName => WithTable ? $"{Name} on {Table}" : Name;

    public override string ToString() => Object switch
    {
        NamedObject.Table => Name,
        NamedObject.Column => $"{Table}.{Name}",
        _ => $"index {ShownName}",
    };
}

// One change of a name: with no From it is made, with no To it is dropped, and with both it is renamed. Table is the table of a
// column, and of an index where the migration says it. Columns are those of a table or an index that is made.
// Tables are named as TableNames has them.
internal sealed record NameChange(NamedObject Object, string? Table, string? From, string? To, IReadOnlyCollection<string>? Columns = null, string? Filter = null)
{
    // Null for an operation that is not listed, such as SQL written by hand: it can have changed any name.
    public static IReadOnlyList<NameChange>? Of(MigrationOperation operation, TableNames tables) => operation switch
    {
        // A type derived from a listed one can do something else.
        _ when operation.GetType().Assembly != typeof(MigrationOperation).Assembly => null,
        CreateTableOperation table =>
        [
            new(NamedObject.Table, null, null, tables.Of(table.Schema, table.Name), [.. table.Columns.Select(column => column.Name)]),
            .. table.UniqueConstraints.Select(constraint => new NameChange(NamedObject.Index, tables.Of(table.Schema, table.Name), null, constraint.Name, constraint.Columns)),
        ],

        // EF gives a move to another schema as a rename to the same name.
        RenameTableOperation { NewName: { } name } table when table.NewSchema == table.Schema => [new(NamedObject.Table, null, tables.Of(table.Schema, table.Name), tables.Of(table.Schema, name))],
        DropTableOperation table => [new(NamedObject.Table, null, tables.Of(table.Schema, table.Name), null)],
        AddColumnOperation column => [new(NamedObject.Column, tables.Of(column.Schema, column.Table), null, column.Name)],
        RenameColumnOperation column => [new(NamedObject.Column, tables.Of(column.Schema, column.Table), column.Name, column.NewName)],
        DropColumnOperation column => [new(NamedObject.Column, tables.Of(column.Schema, column.Table), column.Name, null)],
        CreateIndexOperation index => [new(NamedObject.Index, tables.Of(index.Schema, index.Table), null, index.Name, [.. index.Columns, .. IncludedIn(index)], index.Filter)],
        RenameIndexOperation index => [new(NamedObject.Index, tables.Of(index.Schema, index.Table), index.Name, index.NewName)],
        DropIndexOperation index => [new(NamedObject.Index, tables.Of(index.Schema, index.Table), index.Name, null)],
        AddUniqueConstraintOperation constraint => [new(NamedObject.Index, tables.Of(constraint.Schema, constraint.Table), null, constraint.Name, constraint.Columns)],
        DropUniqueConstraintOperation constraint => [new(NamedObject.Index, tables.Of(constraint.Schema, constraint.Table), constraint.Name, null)],
        AlterDatabaseOperation or AlterTableOperation or AlterColumnOperation => [],
        AddPrimaryKeyOperation or DropPrimaryKeyOperation or AddForeignKeyOperation or DropForeignKeyOperation => [],
        AddCheckConstraintOperation or DropCheckConstraintOperation => [],
        EnsureSchemaOperation or DropSchemaOperation => [],
        CreateSequenceOperation or AlterSequenceOperation or RenameSequenceOperation or RestartSequenceOperation or DropSequenceOperation => [],
        InsertDataOperation or UpdateDataOperation or DeleteDataOperation => [],
        _ => null,
    };

    // PostgreSQL and SQL Server keep the included columns in an annotation of their own.
    private static IEnumerable<string> IncludedIn(CreateIndexOperation index) =>
        index.GetAnnotations().Select(annotation => annotation.Value).OfType<string[]>().SelectMany(columns => columns);
}

// The names that a stream's applied migrations leave, by a replay of their listed operations in order. A name that none of them
// is seen to make is not there.
internal sealed partial class MigrationNames
{
    private readonly Dictionary<string, HashSet<string>> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Index> _indexes = [];
    private readonly TableNames _names;

    public MigrationNames(IEnumerable<MigrationOperation> applied, TableNames names)
    {
        _names = names;
        foreach (var change in applied.SelectMany(operation => NameChange.Of(operation, names) ?? []))
        {
            Apply(change);
        }
    }

    public bool Has(SchemaPart part) => part.Object switch
    {
        NamedObject.Table => _tables.ContainsKey(part.Name),
        NamedObject.Column => _tables.TryGetValue(part.Table, out var columns) && columns.Contains(part.Name),
        _ => _indexes.Any(index => Same(index.Name, part.Name) && Same(index.Table, part.Table)),
    };

    // Whether the index, as a model gives it, has a column by the name it had before an applied migration renamed it, as the
    // target model of a migration from another branch can.
    public bool RenamedAColumnOf(CreateIndexOperation index)
    {
        var given = NameChange.Of(index, _names)![0];
        var filter = given.Filter is null ? "" : Literal().Replace(given.Filter, "''");
        return _indexes
            .Where(known => Same(known.Name, index.Name) && Same(known.Table, given.Table))
            .SelectMany(known => known.FormerColumns)
            .Any(former => given.Columns!.Contains(former, StringComparer.OrdinalIgnoreCase)
                || Regex.IsMatch(filter, $@"(?<!\w){Regex.Escape(former)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }

    [GeneratedRegex("'(?:[^']|'')*'")]
    private static partial Regex Literal();

    // Whether a pending migration can make the part. One that drops or renames it first does not, since it would fail on it.
    public static bool CanBeMadeBy(IEnumerable<MigrationOperation> pending, SchemaPart part, TableNames names)
    {
        foreach (var change in pending.SelectMany(operation => NameChange.Of(operation, names) ?? []))
        {
            var ofItsKind = change.Object == part.Object && (part.Object == NamedObject.Table || change.Table is null || Same(change.Table, part.Table));
            if (ofItsKind && Same(change.From, part.Name))
            {
                return false;
            }

            if (ofItsKind && Same(change.To, part.Name))
            {
                return true;
            }

            // A table made with the column, or one renamed to the part's, which can bring it along.
            if (part.Object != NamedObject.Table && change.Object == NamedObject.Table && Same(change.To, part.Table)
                && (change.Columns is null || (part.Object == NamedObject.Column && change.Columns.Contains(part.Name, StringComparer.OrdinalIgnoreCase))))
            {
                return true;
            }
        }

        return false;
    }

    // The first pending operation that drops or renames the index, which fails without it. Null when one makes the index or
    // drops its table before.
    public static MigrationOperation? FirstToNeed(IEnumerable<MigrationOperation> pending, SchemaPart index, TableNames names)
    {
        var table = index.Table;
        foreach (var operation in pending)
        {
            foreach (var change in NameChange.Of(operation, names) ?? [])
            {
                if (change.Object == NamedObject.Table && Same(change.From, table))
                {
                    if (change.To is null)
                    {
                        return null;
                    }

                    table = change.To;
                }
                else if (change.Object == NamedObject.Index && (change.Table is null || Same(change.Table, table)))
                {
                    if (Same(change.From, index.Name))
                    {
                        return operation;
                    }

                    if (Same(change.To, index.Name))
                    {
                        return null;
                    }
                }
            }
        }

        return null;
    }

    // The name of a missing index that the operation drops or renames without its table, where more than one table has an index
    // of that name, by the applied migrations, the pending ones or the database: two schemas of PostgreSQL can each have one.
    // Which of them is meant is then not known.
    public string? UnclearIndex(MigrationOperation operation, IEnumerable<SchemaPart> missing, IReadOnlyCollection<MigrationOperation> pending, IEnumerable<DatabaseTable> tables)
    {
        foreach (var change in NameChange.Of(operation, _names) ?? [])
        {
            if (change is { Object: NamedObject.Index, Table: null, From: { } name } && missing.FirstOrDefault(part => part.Object == NamedObject.Index && Same(part.Name, name)) is { } index)
            {
                var others = _indexes.Where(known => Same(known.Name, name)).Select(known => known.Table)
                    .Concat(pending.SelectMany(made => NameChange.Of(made, _names) ?? []).Where(made => made.Object == NamedObject.Index && Same(made.To, name)).Select(made => made.Table))
                    .Concat(tables.Where(table => table.Indexes.Any(known => Same(known.Name, name))).Select(table => table.Name));
                if (others.Any(table => !Same(table, index.Table)))
                {
                    return index.Name;
                }
            }
        }

        return null;
    }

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
            _tables[change.To!] = new HashSet<string>(change.Columns!, StringComparer.OrdinalIgnoreCase);
            return;
        }

        var known = _tables.Remove(change.From, out var columns);
        if (change.To is null)
        {
            _indexes.RemoveAll(index => Same(index.Table, change.From));
            return;
        }

        if (known)
        {
            _tables[change.To] = columns!;
        }

        foreach (var index in _indexes.Where(index => Same(index.Table, change.From)))
        {
            index.Table = change.To;
        }
    }

    private void ApplyToColumns(NameChange change)
    {
        // A table that the SQL of the baseline made is not known, and neither are its columns.
        var columns = _tables.GetValueOrDefault(change.Table!);
        if (change.From is not null)
        {
            columns?.Remove(change.From);
        }

        if (change.To is not null)
        {
            columns?.Add(change.To);
        }

        if (change.From is null)
        {
            return;
        }

        // PostgreSQL drops the indexes of a column with it. A renamed column keeps them, under a name their columns do not say.
        foreach (var index in _indexes.Where(index => Same(index.Table, change.Table) && index.CanUse(change.From)).ToList())
        {
            if (change.To is null)
            {
                _indexes.Remove(index);
            }
            else
            {
                index.Columns = null;
                index.FormerColumns.Add(change.From);
                index.FormerColumns.RemoveWhere(former => Same(former, change.To));
            }
        }
    }

    private void ApplyToIndexes(NameChange change)
    {
        if (change.From is null)
        {
            _indexes.Add(new Index { Name = change.To!, Table = change.Table!, Columns = change.Columns, Filter = change.Filter });
            return;
        }

        var named = _indexes.Where(index => Same(index.Name, change.From) && (change.Table is null || Same(index.Table, change.Table))).ToList();
        if (change.To is null)
        {
            _indexes.RemoveAll(named.Contains);
        }
        else
        {
            named.ForEach(index => index.Name = change.To);
        }
    }

    private sealed class Index
    {
        public required string Name { get; set; }

        public required string Table { get; set; }

        public required IReadOnlyCollection<string>? Columns { get; set; }

        public required string? Filter { get; init; }

        public HashSet<string> FormerColumns { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool CanUse(string column) =>
            Columns is null || Columns.Contains(column, StringComparer.OrdinalIgnoreCase) || Filter?.Contains(column, StringComparison.OrdinalIgnoreCase) == true;
    }
}
