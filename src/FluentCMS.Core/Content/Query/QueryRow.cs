using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Content.Query;

// One entry in one state and locale, as the compiler sees it. A property bag has no CLR type of its own, so this
// holds the tables a query joins. Localized stays unset for a non-localized type.
internal sealed class QueryRow
{
    public Document Document { get; set; } = null!;

    public Dictionary<string, object> Shared { get; set; } = null!;

    public Dictionary<string, object> Localized { get; set; } = null!;

    // The index row of the field the query sorts by first, set only where the sort goes by it.
    public EntryIndexRow Index { get; set; } = null!;
}

internal static class QueryRows
{
    // state is inlined, because a literal matches the WHERE state = 1 of the partial indexes as written. Trashed
    // documents are gone through the query filter on Document. An entry without a row in the locale and state is not
    // here at all: decision 44 filters on the requested locale only.
    public static IQueryable<QueryRow> Of(CmsDbContext context, SchemaType type, short state, string locale)
    {
        var documentLocale = type.Localized ? locale : "";

        var rows = Table(context, type, StorageNames.Table(type))
            .Join(
                context.Documents,
                shared => EF.Property<Guid>(shared, StorageNames.DocumentId),
                document => document.DocumentId,
                (shared, document) => new QueryRow { Document = document, Shared = shared })
            .Where(row => EF.Property<short>(row.Shared, StorageNames.State) == EF.Constant(state) && row.Document.Locale == documentLocale);

        return !type.Localized
            ? rows
            : rows
                .Join(
                    Table(context, type, StorageNames.LocaleTable(type)),
                    row => row.Document.DocumentId,
                    localized => EF.Property<Guid>(localized, StorageNames.DocumentId),
                    (row, localized) => new QueryRow { Document = row.Document, Shared = row.Shared, Localized = localized })
                .Where(row => EF.Property<short>(row.Localized, StorageNames.State) == EF.Constant(state)
                    && EF.Property<string>(row.Localized, StorageNames.Locale) == documentLocale);
    }

    // A localized type's rows in any of these locales, each row with the locale row of its own locale.
    public static IQueryable<QueryRow> Of(CmsDbContext context, SchemaType type, short state, IReadOnlyList<string> locales)
    {
        var codes = locales.ToArray();
        return Table(context, type, StorageNames.Table(type))
            .Join(
                context.Documents,
                shared => EF.Property<Guid>(shared, StorageNames.DocumentId),
                document => document.DocumentId,
                (shared, document) => new QueryRow { Document = document, Shared = shared })
            .Where(row => EF.Property<short>(row.Shared, StorageNames.State) == EF.Constant(state) && codes.Contains(row.Document.Locale))
            .Join(
                Table(context, type, StorageNames.LocaleTable(type)),
                row => row.Document.DocumentId,
                localized => EF.Property<Guid>(localized, StorageNames.DocumentId),
                (row, localized) => new QueryRow { Document = row.Document, Shared = row.Shared, Localized = localized })
            .Where(row => EF.Property<short>(row.Localized, StorageNames.State) == EF.Constant(state)
                && EF.Property<string>(row.Localized, StorageNames.Locale) == row.Document.Locale);
    }

    // Every row has one index row of a field whose rows are whole, so the join loses none.
    public static IQueryable<QueryRow> Indexed(IQueryable<QueryRow> rows, IQueryable<EntryIndexRow> index) => rows.Join(
        index,
        row => row.Document.DocumentId,
        key => key.DocumentId,
        (row, key) => new QueryRow { Document = row.Document, Shared = row.Shared, Localized = row.Localized, Index = key });

    // The document types share their tables, whose index on the type leads with its name.
    private static IQueryable<Dictionary<string, object>> Table(CmsDbContext context, SchemaType type, string table)
    {
        IQueryable<Dictionary<string, object>> rows = context.Rows(table);
        var typeName = type.Name;
        return type.Storage == SchemaStorage.Document ? rows.Where(row => EF.Property<string>(row, StorageNames.Type) == typeName) : rows;
    }
}
