using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.ActivityLog;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.ProseMirror;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Events;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Content;

// The rows behind one entry: cms_document, the content tables, cms_reference and cms_version. It knows nothing of
// permissions; ContentService decides, and calls this inside its transaction.
internal sealed class EntryStore(CmsDbContext context, SchemaModel schema, RichTextOptions richText, IDataProvider provider, IJsonSqlDialect dialect, EntryIndexes indexes, ILogger<EntryStore> logger)
{
    private const string MediaTarget = "media";

    private readonly DocumentCodec _codec = new(schema);

    // The rows of an entry in the site the operation runs in, one per locale, oldest first. Other sites' entries and other types' are not there.
    public async Task<List<Document>> DocumentsAsync(SchemaType type, Guid id, SiteId site, bool trashed, CancellationToken cancellationToken)
    {
        var typeName = type.Name;
        var siteId = (Guid?)site.Value;
        IQueryable<Document> rows = trashed
            ? context.Documents.IgnoreQueryFilters().Where(document => document.DeletedAt != null)
            : context.Documents;

        rows = rows.AsNoTracking().Where(document => document.DocumentId == id && document.Type == typeName);
        if (type.Scope == ContentScope.Site)
        {
            rows = rows.Where(document => document.SiteId == siteId);
        }

        // Not by id alone: a generated id is time-ordered on SQLite and PostgreSQL only, and .NET orders it differently from SQL Server.
        return await rows.OrderBy(document => document.CreatedAt).ThenBy(document => document.Id).ToListAsync(cancellationToken);
    }

    // Every row of a document id, of any type and site and in the trash too, which an import must not write over.
    public Task<List<Document>> AllRowsAsync(Guid id, CancellationToken cancellationToken) =>
        context.Documents.IgnoreQueryFilters().AsNoTracking()
            .Where(document => document.DocumentId == id)
            .ToListAsync(cancellationToken);

    // The ids of the entries of a type in a site, or in every site for a global type, outside the trash.
    public Task<List<Guid>> EntryIdsAsync(SchemaType type, SiteId site, bool publishedOnly, CancellationToken cancellationToken)
    {
        var typeName = type.Name;
        var siteId = (Guid?)site.Value;
        var rows = context.Documents.AsNoTracking().Where(document => document.Type == typeName);
        if (type.Scope == ContentScope.Site)
        {
            rows = rows.Where(document => document.SiteId == siteId);
        }

        if (publishedOnly)
        {
            rows = rows.Where(document => document.PublishedVersion != null);
        }

        return rows.Select(document => document.DocumentId).Distinct().ToListAsync(cancellationToken);
    }

    // The rows of these entries, oldest locale first, outside the trash.
    public async Task<List<Document>> DocumentsOfAsync(SchemaType type, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var typeName = type.Name;
        var rows = await context.Documents.AsNoTracking()
            .Where(document => document.Type == typeName && ids.Contains(document.DocumentId))
            .ToListAsync(cancellationToken);
        return [.. rows.OrderBy(document => document.CreatedAt).ThenBy(document => document.Locale, StringComparer.Ordinal)];
    }

    // What an import keeps of the package once its writes are done: the times, the authors, and an Unpublished status.
    public Task SettleImportedAsync(Document row, ImportedState state, CancellationToken cancellationToken)
    {
        var key = row.Id;
        return context.Documents
            .Where(document => document.Id == key)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(document => document.Status, state.Status)
                    .SetProperty(document => document.DraftVersion, state.DraftVersion)
                    .SetProperty(document => document.PublishedVersion, state.PublishedVersion)
                    .SetProperty(document => document.CreatedAt, state.CreatedAt)
                    .SetProperty(document => document.CreatedBy, state.CreatedBy)
                    .SetProperty(document => document.UpdatedAt, state.UpdatedAt)
                    .SetProperty(document => document.UpdatedBy, state.UpdatedBy)
                    .SetProperty(document => document.PublishedAt, state.PublishedAt)
                    .SetProperty(document => document.FirstPublishedAt, state.FirstPublishedAt),
                cancellationToken);
    }

    // Moves the versions of one locale to new numbers, through negative ones so that no two rows ever share a number.
    public async Task RenumberVersionsAsync(Guid id, string locale, IReadOnlyDictionary<int, int> numbers, CancellationToken cancellationToken)
    {
        var versions = context.Versions.Where(version => version.DocumentId == id && version.Locale == locale);
        await versions.ExecuteUpdateAsync(set => set.SetProperty(version => version.Number, version => -version.Number), cancellationToken);
        foreach (var (from, to) in numbers)
        {
            var moved = -from;
            await versions.Where(version => version.Number == moved).ExecuteUpdateAsync(set => set.SetProperty(version => version.Number, to), cancellationToken);
        }
    }

    public Task<List<int>> VersionNumbersAsync(Guid id, string locale, CancellationToken cancellationToken) =>
        context.Versions.AsNoTracking()
            .Where(version => version.DocumentId == id && version.Locale == locale)
            .OrderBy(version => version.Number)
            .Select(version => version.Number)
            .ToListAsync(cancellationToken);

    public Task<bool> AnyEntryAsync(SchemaType type, SiteId site, CancellationToken cancellationToken)
    {
        var typeName = type.Name;
        var siteId = (Guid?)site.Value;
        var rows = context.Documents.IgnoreQueryFilters().Where(document => document.Type == typeName);
        return type.Scope == ContentScope.Site
            ? rows.AnyAsync(document => document.SiteId == siteId, cancellationToken)
            : rows.AnyAsync(cancellationToken);
    }

    public async Task<int> DraftVersionAsync(Guid id, string locale, CancellationToken cancellationToken) =>
        await context.Documents.IgnoreQueryFilters().AsNoTracking()
            .Where(document => document.DocumentId == id && document.Locale == locale)
            .Select(document => document.DraftVersion)
            .FirstOrDefaultAsync(cancellationToken);

    // The entry as it is stored, hidden fields included, in the form EntryCanonicalizer gives. Not for a response.
    public async Task<ContentDocument> ReadAsync(SchemaType type, Document row, short state, CancellationToken cancellationToken) =>
        (await ReadStoredAsync(type, row, state, cancellationToken)).Entry;

    // The stored states of the rows of many entries of one type, as ReadAsync gives each, in three queries whatever their
    // number: the shared rows, the rows of the locales, and the references, each of every id at once. For an export.
    public async Task<Dictionary<(Guid Id, string Locale, short State), ContentDocument>> ReadManyAsync(SchemaType type, IReadOnlyCollection<Document> rows, IReadOnlyList<short> states, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. rows.Select(row => row.DocumentId).Distinct()];
        List<short> wanted = [.. states];
        var shared = (await RowsOfAsync(StorageNames.Table(type), ids, wanted, cancellationToken))
            .ToDictionary(row => ((Guid)row[StorageNames.DocumentId], (short)row[StorageNames.State]));
        var localized = type.Localized
            ? (await RowsOfAsync(StorageNames.LocaleTable(type), ids, wanted, cancellationToken))
                .ToDictionary(row => ((Guid)row[StorageNames.DocumentId], (string)row[StorageNames.Locale], (short)row[StorageNames.State]))
            : [];

        if (type.Storage == SchemaStorage.Document)
        {
            shared = shared.ToDictionary(pair => pair.Key, pair => _codec.Columns(type, pair.Value, localized: false)!);
            localized = localized.ToDictionary(pair => pair.Key, pair => _codec.Columns(type, pair.Value, localized: true)!);
        }

        var typeName = type.Name;
        var references = (await context.References.AsNoTracking()
            .Where(reference => reference.SourceType == typeName && ids.Contains(reference.SourceDocumentId) && wanted.Contains(reference.State))
            .OrderBy(reference => reference.Position)
            .ToListAsync(cancellationToken))
            .ToLookup(reference => (reference.SourceDocumentId, reference.State));

        Dictionary<(Guid Id, string Locale, short State), ContentDocument> read = [];
        foreach (var row in rows)
        {
            foreach (var state in wanted)
            {
                var byField = references[(row.DocumentId, state)]
                    .Where(reference => reference.Locale == "" || reference.Locale == row.Locale)
                    .ToLookup(reference => (reference.Field, reference.Locale));
                ContentDocument entry = [];
                ApplySystem(entry, row);
                FillFields(
                    type,
                    type,
                    "",
                    entry,
                    shared.GetValueOrDefault((row.DocumentId, state)),
                    localized.GetValueOrDefault((row.DocumentId, row.Locale, state)),
                    byField,
                    row.Locale,
                    []);
                read[(row.DocumentId, row.Locale, state)] = entry;
            }
        }

        return read;
    }

    private Task<List<Dictionary<string, object>>> RowsOfAsync(string table, List<Guid> ids, List<short> states, CancellationToken cancellationToken) =>
        context.Rows(table).AsNoTracking()
            .Where(row => ids.Contains(EF.Property<Guid>(row, StorageNames.DocumentId)) && states.Contains(EF.Property<short>(row, StorageNames.State)))
            .ToListAsync(cancellationToken);

    // The draft and the rows it was read from, so that writing over it in the same transaction need not read them again.
    public Task<StoredDraft> ReadDraftAsync(SchemaType type, Document row, CancellationToken cancellationToken) =>
        ReadStoredAsync(type, row, ContentState.Draft, cancellationToken);

    // The published state and its rows, for a write that brings values of it back into the draft.
    public Task<StoredDraft> ReadPublishedAsync(SchemaType type, Document row, CancellationToken cancellationToken) =>
        ReadStoredAsync(type, row, ContentState.Published, cancellationToken);

    // Whether two states hold the same, the values and the references of retired fields included, when what they show is the
    // same. Both go the way of a write, so that a field added since one of them was written makes no difference.
    public bool HoldTheSame(SchemaType type, StoredDraft one, StoredDraft other)
    {
        if (type.Storage != SchemaStorage.Document)
        {
            return true;
        }

        var all = FieldStorage.Of(schema, type);
        var shown = all.Select(item => item.ReferencePath).ToHashSet(StringComparer.Ordinal);
        var stored = all.Where(item => item.Kind != FieldStorageKind.Reference).ToList();
        return JsonNode.DeepEquals(DataOf(one, localized: false), DataOf(other, localized: false))
            && JsonNode.DeepEquals(DataOf(one, localized: true), DataOf(other, localized: true))
            && RetiredReferencesOf(one).SequenceEqual(RetiredReferencesOf(other));

        IEnumerable<(string, string, string, Guid)> RetiredReferencesOf(StoredDraft state) => state.Rows.References
            .Where(reference => !shown.Contains(reference.Field))
            .OrderBy(reference => reference.Field, StringComparer.Ordinal).ThenBy(reference => reference.Locale, StringComparer.Ordinal).ThenBy(reference => reference.Position)
            .Select(reference => (reference.Field, reference.Locale, reference.TargetType, reference.TargetId));

        JsonNode DataOf(StoredDraft state, bool localized) => DocumentCodec.Parse(_codec.Write(
            type,
            (string?)(localized ? state.Rows.Localized : state.Rows.Shared)?[StorageNames.Data],
            [],
            stored.Where(item => item.Localized == localized),
            item => ToColumn(item, EntryPaths.ValueAt(state.Entry, item, type))));
    }

    // The draft rows for a discard: their data becomes that of the published rows, retired values and references too, and what
    // only the draft has keeps its own.
    public static StoredRows DiscardedTo(SchemaType type, StoredRows draft, StoredRows published) => type.Storage != SchemaStorage.Document
        ? draft
        : draft with
        {
            Over = published,
            Sources = [.. new[] { draft.Shared, draft.Localized }.OfType<Dictionary<string, object>>().Select(row => DocumentCodec.Parse((string)row[StorageNames.Data]))],
        };

    // The draft rows for a write that brings back what the version, and else the published state, holds. A block or an item
    // that the draft no longer has takes the values of its retired fields from there, in that order.
    public StoredRows ComingBackFrom(SchemaType type, StoredRows draft, StoredRows? published, ContentVersion? version = null)
    {
        if (type.Storage != SchemaStorage.Document)
        {
            return draft;
        }

        List<JsonObject> sources = [];
        if (version is not null)
        {
            sources.Add(_codec.FromSnapshot(type, VersionSnapshot.Parse(schema, type, version.Snapshot, richText.Links), VersionSnapshot.RetiredIn(version.Snapshot)));
        }

        foreach (var row in new[] { published?.Shared, published?.Localized }.OfType<Dictionary<string, object>>())
        {
            sources.Add(DocumentCodec.Parse((string)row[StorageNames.Data]));
        }

        return draft with { Sources = sources };
    }

    private async Task<StoredDraft> ReadStoredAsync(SchemaType type, Document row, short state, CancellationToken cancellationToken)
    {
        var id = row.DocumentId;
        var locale = row.Locale;
        var shared = await RowAsync(StorageNames.Table(type), id, state, null, tracked: false, cancellationToken);
        var localized = type.Localized ? await RowAsync(StorageNames.LocaleTable(type), id, state, locale, tracked: false, cancellationToken) : null;

        var typeName = type.Name;
        var references = await context.References.AsNoTracking()
            .Where(reference => reference.SourceType == typeName
                && reference.SourceDocumentId == id
                && reference.State == state
                && (reference.Locale == "" || reference.Locale == locale))
            .OrderBy(reference => reference.Position)
            .ToListAsync(cancellationToken);
        var byField = references.ToLookup(reference => (reference.Field, reference.Locale));

        ContentDocument entry = [];
        ApplySystem(entry, row);
        List<(string Field, string Scheme)> stripped = [];
        var isDocument = type.Storage == SchemaStorage.Document;
        FillFields(
            type,
            type,
            "",
            entry,
            isDocument ? _codec.Columns(type, shared, localized: false) : shared,
            isDocument ? _codec.Columns(type, localized, localized: true) : localized,
            byField,
            locale,
            stripped);
        return new StoredDraft(entry, new StoredRows(shared, localized) { Stripped = stripped, References = references });
    }

    public static void ApplySystem(ContentDocument entry, Document row)
    {
        entry["id"] = row.DocumentId;
        entry["status"] = row.Status;
        entry["locale"] = row.Locale;
        entry["version"] = row.DraftVersion;
        entry["createdAt"] = row.CreatedAt;
        entry["updatedAt"] = row.UpdatedAt;
        entry["publishedAt"] = row.PublishedAt;
        entry["createdBy"] = row.CreatedBy;
        entry["updatedBy"] = row.UpdatedBy;
    }

    private void FillFields(
        SchemaType root,
        SchemaType owner,
        string prefix,
        ContentDocument into,
        Dictionary<string, object>? shared,
        Dictionary<string, object>? localized,
        ILookup<(string Field, string Locale), Reference> references,
        string locale,
        List<(string Field, string Scheme)> stripped)
    {
        var stored = FieldStorage.ByPath(schema, root);
        foreach (var field in owner.Fields)
        {
            var path = prefix + field.Name;
            if (field.FieldType == FieldTypeNames.Component && !field.Multiple)
            {
                ContentDocument group = [];
                var component = schema.FindComponent((string)field.Settings[FieldSettings.Component])!;
                FillFields(root, component, path + ".", group, shared, localized, references, locale, stripped);
                into[field.Name] = group.Values.All(value => value is null or JsonArray { Count: 0 }) ? null : group;
                continue;
            }

            var leaf = stored[path];
            if (leaf.Kind == FieldStorageKind.Reference)
            {
                var ids = references[(leaf.ReferencePath, leaf.Localized ? locale : "")].Select(reference => reference.TargetId).ToArray();
                into[field.Name] = field.Multiple ? ids : ids.Length > 0 ? ids[0] : null;
                continue;
            }

            var row = leaf.Localized ? localized : shared;
            object? value = null;
            row?.TryGetValue(leaf.Column, out value);
            into[field.Name] = FromColumn(leaf, value, stripped, path);
        }
    }

    // A URL in rich text that a write would now refuse is dropped, so that a read never returns it and a write that
    // carries the value on stores it without (RichTextLinks). What was dropped goes to stripped, for that write to log.
    private object? FromColumn(StoredField stored, object? value, List<(string Field, string Scheme)>? stripped, string path)
    {
        if (stored.Kind != FieldStorageKind.Json || value is not string json)
        {
            return value;
        }

        var scheme = RichTextLinks.FirstUnsafeScheme(json, richText.Links);
        if (stored.Field.FieldType == FieldTypeNames.RichText)
        {
            var document = context.ReordersJson ? StoredOrder.Of(schema, new RichText(json)) : new RichText(json);
            if (scheme is null)
            {
                return document;
            }

            var clean = HiddenFields.DropUnsafeLinks(schema, document, richText.Links);
            if (!ReferenceEquals(clean, document))
            {
                stripped?.Add((path, scheme));
            }

            return clean;
        }

        var node = JsonDepth.Parse(json);
        var read = context.ReordersJson ? StoredOrder.Of(schema, stored.Field, node) : node;
        if (scheme is not null)
        {
            var before = read?.DeepClone();
            HiddenFields.DropUnsafeLinks(schema, read, stored.Field, richText.Links);
            if (!JsonNode.DeepEquals(before, read))
            {
                stripped?.Add((path, scheme));
            }
        }

        return read;
    }

    // Every statement that locks one row of cms_document finds it by its primary key, which is the clustered key on SQL
    // Server. Found through uq_cms_document_document_locale it takes the lock of that index's key first, and a writer that
    // waits for the row would hold it, so the holder's next statement on that row, through the same index, waited for the
    // waiter: a deadlock that PostgreSQL, which locks the row alone, does not have (#3524). By its key a waiter holds nothing
    // of the row. The statements of many rows by document id come only once those rows are held.

    // The compare and swap that makes one of two concurrent writers lose. The filter on Document keeps trash out. With
    // stored, it compares the published version and the status the write decided its status from too, which a publish or
    // an unpublish of the locale moves without the draft version.
    public async Task<bool> AdvanceVersionAsync(Document row, int expected, EntryStatus status, DateTimeOffset at, Guid by, CancellationToken cancellationToken, StoredState? stored = null)
    {
        var key = row.Id;
        var next = expected + 1;
        var rows = context.Documents.Where(document => document.Id == key && document.DraftVersion == expected);
        if (stored is { PublishedVersion: { } version, Status: var was })
        {
            rows = rows.Where(document => document.PublishedVersion == version && document.Status == was);
        }
        else if (stored is { Status: var unpublished })
        {
            rows = rows.Where(document => document.PublishedVersion == null && document.Status == unpublished);
        }

        var affected = await rows
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(document => document.DraftVersion, next)
                    .SetProperty(document => document.Status, status)
                    .SetProperty(document => document.UpdatedAt, at)
                    .SetProperty(document => document.UpdatedBy, by),
                cancellationToken);

        return affected == 1;
    }

    // Another locale's swap when the shared fields move under it: its version, not its status, which the recompute decides.
    public async Task<bool> AdvanceDraftVersionAsync(Document row, int expected, DateTimeOffset at, Guid by, CancellationToken cancellationToken)
    {
        var key = row.Id;
        var next = expected + 1;
        var affected = await context.Documents
            .Where(document => document.Id == key && document.DraftVersion == expected)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(document => document.DraftVersion, next)
                    .SetProperty(document => document.UpdatedAt, at)
                    .SetProperty(document => document.UpdatedBy, by),
                cancellationToken);

        return affected == 1;
    }

    // A compare that locks the row and changes nothing, for a write that moves its own row after the ones ordered behind it.
    public Task<bool> HoldVersionAsync(Document row, int expected, CancellationToken cancellationToken) =>
        provider.HoldDocumentAsync(context, row.Id, expected, cancellationToken);

    // A lock on the row that changes nothing, in the trash too, for a path that takes a row in its place in the lock order
    // (ContentService.HoldInOrderAsync) before it writes it.
    public Task HoldAsync(Document row, CancellationToken cancellationToken) =>
        provider.HoldDocumentAsync(context, row.Id, null, cancellationToken);

    // What a write decides its status from, as stored now.
    public async Task<StoredState> StateAsync(Document row, CancellationToken cancellationToken)
    {
        var key = row.Id;
        return await context.Documents.IgnoreQueryFilters().AsNoTracking()
            .Where(document => document.Id == key)
            .Select(document => new StoredState(document.PublishedVersion, document.Status))
            .FirstAsync(cancellationToken);
    }

    // The draft version of a row outside the trash, or null for none.
    public async Task<int?> LiveDraftVersionAsync(Guid id, string locale, CancellationToken cancellationToken) =>
        await context.Documents.AsNoTracking()
            .Where(document => document.DocumentId == id && document.Locale == locale)
            .Select(document => (int?)document.DraftVersion)
            .FirstOrDefaultAsync(cancellationToken);

    public Task SetTrashedAsync(Guid id, DateTimeOffset? at, Guid? by, CancellationToken cancellationToken) =>
        context.Documents.IgnoreQueryFilters()
            .Where(document => document.DocumentId == id)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(document => document.DeletedAt, at)
                    .SetProperty(document => document.DeletedBy, by),
                cancellationToken);

    // When and by whom each of these entries was trashed, in one locale. A trashed row is not read through the query filter.
    public async Task<Dictionary<Guid, (DateTimeOffset? At, Guid? By)>> TrashMarksAsync(IReadOnlyCollection<Guid> ids, string locale, CancellationToken cancellationToken)
    {
        var marks = await context.Documents.IgnoreQueryFilters().AsNoTracking()
            .Where(document => ids.Contains(document.DocumentId) && document.Locale == locale && document.DeletedAt != null)
            .Select(document => new { document.DocumentId, document.DeletedAt, document.DeletedBy })
            .ToListAsync(cancellationToken);

        return marks.ToDictionary(mark => mark.DocumentId, mark => (mark.DeletedAt, mark.DeletedBy));
    }

    // Everything an entry holds, in every state and locale. The documents go first and only while they are in the trash
    // and, when a cutoff is given, were put there before it, so that an entry trashed again since it was read as due is not
    // taken; the caller compares the count with the rows it saw and rolls back on a difference. References to the entry from
    // others are theirs: they are the values of those entries' fields, and a read leaves out a target that is not there.
    // The schedules and their jobs go after them, in the lock order, and then what users kept of it unsaved.
    public async Task<int> PurgeAsync(SchemaType type, Guid id, DateTimeOffset? trashedBefore, CancellationToken cancellationToken)
    {
        var typeName = type.Name;
        var documents = context.Documents.IgnoreQueryFilters().Where(document => document.DocumentId == id && document.Type == typeName && document.DeletedAt != null);
        if (trashedBefore is { } before)
        {
            documents = documents.Where(document => document.DeletedAt < before);
        }

        var removed = await documents.ExecuteDeleteAsync(cancellationToken);
        await context.Versions.Where(version => version.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
        await context.References.Where(reference => reference.SourceType == typeName && reference.SourceDocumentId == id).ExecuteDeleteAsync(cancellationToken);
        if (type.Localized)
        {
            await context.Rows(StorageNames.LocaleTable(type)).Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id).ExecuteDeleteAsync(cancellationToken);
        }

        await context.Rows(StorageNames.Table(type)).Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id).ExecuteDeleteAsync(cancellationToken);
        if (type.Storage == SchemaStorage.Document)
        {
            await context.Set<EntryUniqueRow>().Where(row => row.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
            await context.Set<EntryIndexRow>().Where(row => row.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
        }

        await PurgeSchedulesAsync(id, cancellationToken);
        await context.Set<AutosaveRow>().Where(row => row.EntryId == id && row.Type == typeName).ExecuteDeleteAsync(cancellationToken);
        return removed;
    }

    // A schedule goes with its entry, and its job if it has not started. One that has will find nothing to run.
    private async Task PurgeSchedulesAsync(Guid id, CancellationToken cancellationToken)
    {
        var jobs = context.Set<ScheduleRow>().Where(row => row.DocumentId == id && row.Status == ScheduleRow.Pending && row.JobId != null).Select(row => row.JobId);
        await context.Set<Job>().Where(job => job.Status == JobClaimStatus.Pending && jobs.Contains(job.Id)).ExecuteDeleteAsync(cancellationToken);
        await context.Set<ScheduleRow>().Where(row => row.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
    }

    // Saves the draft of one locale: the document when it is new, the shared row, the locale row, the references and the
    // version, in one save, and prunes the versions over the cap of the type. over holds the draft rows this transaction
    // read, which are the rows written over, and fields is EntryJson.Fields of the entry.
    // Returns the references written, in position order within each field.
    public async Task<IReadOnlyList<Reference>> WriteDraftAsync(SchemaType type, Document row, bool isNewDocument, StoredRows over, ContentDocument entry, JsonObject fields, OperationContext operation, CancellationToken cancellationToken, string? message = null)
    {
        // A new row of a site waits for a deletion of that site that is under way, and a deletion waits for it, so that no
        // entry is left in a site that is gone: one deleted on another instance, whose cache still has it, is refused here.
        if (isNewDocument && row.SiteId is { } site && !await provider.LockSiteAsync(context, site, exclusive: false, cancellationToken))
        {
            throw new ValidationException([new ValidationError("site", SiteErrorCodes.SiteNotFound, $"There is no site {site}.")]);
        }

        List<Reference> written = [];
        var author = EventSource.From(operation);
        await SaveOwnRowsAsync(
            async () =>
            {
                if (isNewDocument)
                {
                    context.Documents.Add(row);
                }

                if (over.Shared is null && type is { Storage: SchemaStorage.Document, Kind: SchemaTypeKind.Singleton })
                {
                    HoldSingleton(type, row);
                }

                var stored = FieldStorage.Of(schema, type);
                WriteRow(StorageNames.Table(type), type, row, null, stored.Where(item => !item.Localized), entry, over.Shared, over.Over?.Shared, over.Sources);
                if (type.Localized)
                {
                    WriteRow(StorageNames.LocaleTable(type), type, row, row.Locale, stored.Where(item => item.Localized), entry, over.Localized, over.Over?.Localized, over.Sources);
                }

                await ReplaceIndexRowsAsync(type, row, ContentState.Draft, isNew: over.Shared is null && over.Localized is null, item => ToColumn(item, EntryPaths.ValueAt(entry, item, type)), cancellationToken);
                written.AddRange(await ReplaceReferencesAsync(type, row, stored, entry, over, cancellationToken));

                context.Versions.Add(NewVersion(type, row, fields, author, message));
            },
            () => PruneVersionsAsync(type, row, cancellationToken),
            cancellationToken);
        foreach (var (field, scheme) in over.Stripped)
        {
            ContentLog.UnsafeUrlStripped(logger, type.Name, row.DocumentId, row.Locale, field, scheme);
        }

        return written;
    }

    // The unique key of cms__entry_unique holds a singleton to one entry per site, trash included, as the singleton index of
    // a table does. The row goes when the entry is purged.
    private void HoldSingleton(SchemaType type, Document row) =>
        context.Set<EntryUniqueRow>().Add(new EntryUniqueRow { DocumentId = row.DocumentId, Type = type.Name, SiteId = row.SiteId ?? Guid.Empty });

    // The version of a locale whose draft moved with the shared row, which a write in another locale changed.
    public Task AddVersionAsync(SchemaType type, Document row, JsonObject fields, OperationContext operation, string message, CancellationToken cancellationToken) =>
        SaveOwnRowsAsync(
            () =>
            {
                context.Versions.Add(NewVersion(type, row, fields, EventSource.From(operation), message));
                return Task.CompletedTask;
            },
            () => PruneVersionsAsync(type, row, cancellationToken),
            cancellationToken);

    private ContentVersion NewVersion(SchemaType type, Document row, JsonObject fields, EventSource author, string? message) => new()
    {
        DocumentId = row.DocumentId,
        Locale = row.Locale,
        Number = row.DraftVersion,
        Snapshot = VersionSnapshot.Of(schema, type, fields),
        StatusAfter = row.Status == EntryStatus.Published ? EntryStatus.Modified : row.Status,
        AuthorId = author.ActorId,
        AuthorKind = author.ActorKind,
        AuthorName = ActivityText.ActorName(author.ActorName),
        Origin = author.Origin,
        ClientId = author.ClientId,
        Message = message,
        CreatedAt = row.UpdatedAt,
    };

    // Copies the draft rows of one locale, and the shared row they sit on, over the published ones.
    public Task CopyDraftToPublishedAsync(SchemaType type, Document row, CancellationToken cancellationToken) =>
        SaveOwnRowsAsync(
            async () =>
            {
                var shared = await CopyRowAsync(StorageNames.Table(type), row.DocumentId, null, cancellationToken);
                var localized = type.Localized ? await CopyRowAsync(StorageNames.LocaleTable(type), row.DocumentId, row.Locale, cancellationToken) : null;
                if (IndexedFields.Of(schema, type).Count > 0)
                {
                    var valueOf = ValuesOf(shared, localized);
                    await ReplaceIndexRowsAsync(type, row, ContentState.Published, isNew: false, valueOf, cancellationToken);
                    await ReplaceUniqueRowsAsync(type, row, valueOf, cancellationToken);
                }

                await DeleteReferencesAsync(type, row, ContentState.Published, includingShared: true, cancellationToken);
                var drafts = await ReferencesOf(type, row, ContentState.Draft, includingShared: true).AsNoTracking().ToListAsync(cancellationToken);
                context.References.AddRange(drafts.Select(reference => CopyOf(reference, ContentState.Published)));
            },
            null,
            cancellationToken);

    private Func<StoredField, object?> ValuesOf(Dictionary<string, object>? shared, Dictionary<string, object>? localized)
    {
        var ofAll = DataOf(shared);
        var ofLocale = DataOf(localized);
        return stored => _codec.Read(stored.Localized ? ofLocale : ofAll, stored);

        static JsonObject DataOf(Dictionary<string, object>? row) => row is null ? [] : DocumentCodec.Parse((string)row[StorageNames.Data]);
    }

    // The index rows of the shared values and of those of one locale, in one state.
    private async Task ReplaceIndexRowsAsync(SchemaType type, Document row, short state, bool isNew, Func<StoredField, object?> valueOf, CancellationToken cancellationToken)
    {
        var fields = IndexedFields.Of(schema, type);
        if (fields.Count == 0)
        {
            return;
        }

        if (!isNew)
        {
            await IndexRowsOf(row, state, includingShared: true).ExecuteDeleteAsync(cancellationToken);
        }

        context.AddRange(IndexedValues.IndexRows(type, fields, row.DocumentId, row.SiteId, state, null, valueOf));
        if (type.Localized)
        {
            context.AddRange(IndexedValues.IndexRows(type, fields, row.DocumentId, row.SiteId, state, row.Locale, valueOf));
        }
    }

    private async Task ReplaceUniqueRowsAsync(SchemaType type, Document row, Func<StoredField, object?> valueOf, CancellationToken cancellationToken)
    {
        var fields = IndexedFields.Of(schema, type);
        if (!fields.Any(field => field.Stored.Field.Unique))
        {
            return;
        }

        await UniqueRowsOf(row, includingShared: true).ExecuteDeleteAsync(cancellationToken);
        context.AddRange(IndexedValues.UniqueRows(type, fields, row.DocumentId, row.SiteId, null, valueOf, dialect.IgnoresTrailingSpaces));
        if (type.Localized)
        {
            context.AddRange(IndexedValues.UniqueRows(type, fields, row.DocumentId, row.SiteId, row.Locale, valueOf, dialect.IgnoresTrailingSpaces));
        }
    }

    private IQueryable<EntryIndexRow> IndexRowsOf(Document row, short state, bool includingShared)
    {
        var id = row.DocumentId;
        var locale = row.Locale;
        return context.Set<EntryIndexRow>().Where(index => index.DocumentId == id && index.State == state && ((includingShared && index.Locale == "") || index.Locale == locale));
    }

    // Without the row that holds a singleton, which has no field.
    private IQueryable<EntryUniqueRow> UniqueRowsOf(Document row, bool includingShared)
    {
        var id = row.DocumentId;
        var locale = row.Locale;
        return context.Set<EntryUniqueRow>().Where(held => held.DocumentId == id && held.Field != "" && ((includingShared && held.Locale == "") || held.Locale == locale));
    }

    private static Reference CopyOf(Reference reference, short state) => new()
    {
        SourceType = reference.SourceType,
        SourceDocumentId = reference.SourceDocumentId,
        State = state,
        Locale = reference.Locale,
        Field = reference.Field,
        Position = reference.Position,
        TargetType = reference.TargetType,
        TargetId = reference.TargetId,
    };

    // Removes the published rows of one locale. The shared row and its references serve the other published locales, so they go only with the last.
    public async Task DeletePublishedAsync(SchemaType type, Document row, bool isLastPublished, CancellationToken cancellationToken)
    {
        if (type.Localized)
        {
            await PublishedRows(StorageNames.LocaleTable(type), row.DocumentId, row.Locale).ExecuteDeleteAsync(cancellationToken);
        }

        if (!type.Localized || isLastPublished)
        {
            await PublishedRows(StorageNames.Table(type), row.DocumentId, null).ExecuteDeleteAsync(cancellationToken);
        }

        var includingShared = !type.Localized || isLastPublished;
        if (IndexedFields.Of(schema, type) is { Count: > 0 } fields)
        {
            await IndexRowsOf(row, ContentState.Published, includingShared).ExecuteDeleteAsync(cancellationToken);
            if (fields.Any(field => field.Stored.Field.Unique))
            {
                await UniqueRowsOf(row, includingShared).ExecuteDeleteAsync(cancellationToken);
            }
        }

        await DeleteReferencesAsync(type, row, ContentState.Published, includingShared, cancellationToken);
    }

    // A draft version the row must still hold: one that lost the swap has changed nothing.
    public async Task<bool> MarkPublishedAsync(Document row, DateTimeOffset at, Guid by, CancellationToken cancellationToken)
    {
        var key = row.Id;
        var id = row.DocumentId;
        var locale = row.Locale;
        var version = row.DraftVersion;
        var first = row.FirstPublishedAt ?? at;
        var affected = await context.Documents
            .Where(document => document.Id == key && document.DraftVersion == version)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(document => document.Status, EntryStatus.Published)
                    .SetProperty(document => document.PublishedVersion, version)
                    .SetProperty(document => document.PublishedAt, at)
                    .SetProperty(document => document.FirstPublishedAt, first)
                    .SetProperty(document => document.UpdatedAt, at)
                    .SetProperty(document => document.UpdatedBy, by),
                cancellationToken);

        if (affected != 1)
        {
            return false;
        }

        // Pruning goes by this: a version that was published stays.
        await context.Versions
            .Where(item => item.DocumentId == id && item.Locale == locale && item.Number == version)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.StatusAfter, EntryStatus.Published), cancellationToken);

        row.Status = EntryStatus.Published;
        row.PublishedVersion = version;
        row.PublishedAt = at;
        row.FirstPublishedAt = first;
        row.UpdatedAt = at;
        row.UpdatedBy = by;
        return true;
    }

    public async Task<bool> MarkUnpublishedAsync(Document row, DateTimeOffset at, Guid by, CancellationToken cancellationToken)
    {
        var key = row.Id;
        var version = row.PublishedVersion;
        var affected = await context.Documents
            .Where(document => document.Id == key && document.PublishedVersion == version)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(document => document.Status, EntryStatus.Unpublished)
                    .SetProperty(document => document.PublishedVersion, (int?)null)
                    .SetProperty(document => document.PublishedAt, (DateTimeOffset?)null)
                    .SetProperty(document => document.UpdatedAt, at)
                    .SetProperty(document => document.UpdatedBy, by),
                cancellationToken);

        if (affected != 1)
        {
            return false;
        }

        row.Status = EntryStatus.Unpublished;
        row.PublishedVersion = null;
        row.PublishedAt = null;
        row.UpdatedAt = at;
        row.UpdatedBy = by;
        return true;
    }

    public Task SetStatusAsync(Document row, EntryStatus status, CancellationToken cancellationToken)
    {
        var key = row.Id;
        return context.Documents
            .Where(document => document.Id == key)
            .ExecuteUpdateAsync(set => set.SetProperty(document => document.Status, status), cancellationToken);
    }

    public Task<Dictionary<int, EntryStatus>> VersionStatusesFromAsync(Guid id, string locale, int number, CancellationToken cancellationToken) =>
        context.Versions.AsNoTracking()
            .Where(version => version.DocumentId == id && version.Locale == locale && version.Number >= number)
            .Select(version => new { version.Number, version.StatusAfter })
            .ToDictionaryAsync(version => version.Number, version => version.StatusAfter, cancellationToken);

    public Task<bool> VersionSavedSinceAsync(Guid id, string locale, int number, DateTimeOffset since, CancellationToken cancellationToken) =>
        context.Versions.AnyAsync(version => version.DocumentId == id && version.Locale == locale && version.Number == number && version.CreatedAt >= since, cancellationToken);

    // Without the snapshot, the large column of cms_version.
    public Task<List<VersionInfo>> VersionsAsync(Guid id, string locale, int? limit, CancellationToken cancellationToken)
    {
        IQueryable<ContentVersion> versions = context.Versions.AsNoTracking()
            .Where(version => version.DocumentId == id && version.Locale == locale)
            .OrderByDescending(version => version.Number);
        if (limit is { } most)
        {
            versions = versions.Take(most);
        }

        return versions
            .Select(version => new VersionInfo(version.Number, version.Locale, version.StatusAfter, version.AuthorId, version.AuthorKind, version.AuthorName, version.Origin, version.ClientId, version.Message, version.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    public Task<ContentVersion?> VersionAsync(Guid id, string locale, int number, CancellationToken cancellationToken) =>
        context.Versions.AsNoTracking()
            .FirstOrDefaultAsync(version => version.DocumentId == id && version.Locale == locale && version.Number == number, cancellationToken);

    // The rows of targets of one type, one per locale, in one query. The query filter on Document leaves out the trash, and
    // a target of another type or another site has none.
    public async Task<Dictionary<Guid, List<ReferenceTargetRow>>> TargetRowsAsync(SchemaType target, IReadOnlyCollection<Guid> ids, SiteId site, CancellationToken cancellationToken)
    {
        var typeName = target.Name;
        var siteId = (Guid?)site.Value;
        List<Guid> wanted = [.. ids.Distinct()];
        var rows = context.Documents.AsNoTracking().Where(document => wanted.Contains(document.DocumentId) && document.Type == typeName);
        if (target.Scope == ContentScope.Site)
        {
            rows = rows.Where(document => document.SiteId == siteId);
        }

        var found = await rows.Select(document => new { document.DocumentId, document.Locale, IsPublished = document.PublishedVersion != null }).ToListAsync(cancellationToken);
        return found.GroupBy(row => row.DocumentId).ToDictionary(group => group.Key, group => group.Select(row => new ReferenceTargetRow(row.Locale, row.IsPublished)).ToList());
    }

    // What an entry refers to, with whether the reference is outside what hidden fields hide. Media has no row here to check.
    public List<EntryTarget> TargetsOf(SchemaType type, ContentDocument entry)
    {
        List<EntryTarget> targets = [];
        foreach (var item in FieldStorage.Of(schema, type))
        {
            var path = QueryPaths.ApiPath(type, item);
            var value = EntryPaths.ValueAt(entry, item, type);
            List<(string Target, Guid Id)> all = [];
            Collect(item.Field, value, all);
            if (all.Count == 0)
            {
                continue;
            }

            var top = path.Split('.')[0];
            List<(string Target, Guid Id)> shown = [];
            if (!item.Field.Hidden && type.FindField(top) is { Hidden: false })
            {
                Collect(item.Field, WithoutHidden(item.Field, value), shown);
            }

            foreach (var (target, id) in all.Where(found => found.Target != MediaTarget))
            {
                targets.Add(new EntryTarget(path, top, target, id, shown.Remove((target, id))));
            }
        }

        return targets;
    }

    // What an entry refers to that is no content type, such as media, by the path of the stored field that holds it.
    public List<(string Path, string Target, Guid Id)> OtherTargetsOf(SchemaType type, ContentDocument entry)
    {
        List<(string Path, string Target, Guid Id)> targets = [];
        foreach (var item in FieldStorage.Of(schema, type))
        {
            List<(string Target, Guid Id)> all = [];
            Collect(item.Field, EntryPaths.ValueAt(entry, item, type), all);
            var path = QueryPaths.ApiPath(type, item);
            targets.AddRange(all.Where(found => schema.FindContentType(found.Target) is null).Select(found => (path, found.Target, found.Id)));
        }

        return targets;
    }

    private object? WithoutHidden(SchemaField field, object? value)
    {
        if (value is RichText document)
        {
            return HiddenFields.Remove(schema, document);
        }

        if (value is not JsonNode node)
        {
            return value;
        }

        var visible = node.DeepClone();
        HiddenFields.Remove(schema, visible, field);
        return visible;
    }

    // The context may hold what a caller has not saved, in a transaction of its own: that is not this write's to save, or
    // to lose if this write is rolled back, so it stays pending and only this write's rows go. The content service's
    // transaction or savepoint takes back a save that fails, so the savepoint EF would put around it is two round trips
    // that undo nothing more.
    private async Task SaveOwnRowsAsync(Func<Task> add, Func<Task>? afterSave, CancellationToken cancellationToken)
    {
        var held = HeldChanges.Take(context);
        var savepoints = context.Database.AutoSavepointsEnabled;
        try
        {
            await add();
            context.Database.AutoSavepointsEnabled = false;
            await context.SaveChangesAsync(cancellationToken);
            context.Database.AutoSavepointsEnabled = savepoints;
            if (afterSave is not null)
            {
                await afterSave();
            }
        }
        finally
        {
            context.Database.AutoSavepointsEnabled = savepoints;
            held.Release();
        }
    }

    // The oldest go first and the cap counts every version, so an entry with more published versions than the cap keeps
    // those and no other. The one just written stays whatever its status. Versions are numbered by the draft version and
    // the numbers are unique, so an entry whose draft version is within the cap has nothing to prune.
    private async Task PruneVersionsAsync(SchemaType type, Document row, CancellationToken cancellationToken)
    {
        var id = row.DocumentId;
        var locale = row.Locale;
        var number = row.DraftVersion;
        if (number <= type.MaxVersions)
        {
            return;
        }

        var versions = context.Versions.Where(version => version.DocumentId == id && version.Locale == locale);
        var excess = await versions.CountAsync(cancellationToken) - type.MaxVersions;
        if (excess <= 0)
        {
            return;
        }

        var prunable = await versions
            .Where(version => version.StatusAfter != EntryStatus.Published && version.Number != number)
            .Select(version => new { version.Id, version.Number })
            .ToListAsync(cancellationToken);
        var oldest = prunable.OrderBy(version => version.Number).Take(excess).Select(version => version.Id).ToList();
        await context.Versions.Where(version => oldest.Contains(version.Id)).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<Dictionary<string, object>?> CopyRowAsync(string table, Guid id, string? locale, CancellationToken cancellationToken)
    {
        var draft = await RowAsync(table, id, ContentState.Draft, locale, tracked: false, cancellationToken);
        await PublishedRows(table, id, locale).ExecuteDeleteAsync(cancellationToken);
        if (draft is null)
        {
            return null;
        }

        Dictionary<string, object> published = new(draft);
        published.Remove(StorageNames.Id);
        published[StorageNames.State] = ContentState.Published;
        context.Rows(table).Add(published);
        return draft;
    }

    private IQueryable<Dictionary<string, object>> PublishedRows(string table, Guid id, string? locale)
    {
        var rows = context.Rows(table).Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id && EF.Property<short>(row, StorageNames.State) == ContentState.Published);
        return locale is null ? rows : rows.Where(row => EF.Property<string>(row, StorageNames.Locale) == locale);
    }

    private IQueryable<Reference> ReferencesOf(SchemaType type, Document row, short state, bool includingShared)
    {
        var typeName = type.Name;
        var id = row.DocumentId;
        var locale = row.Locale;
        return context.References.Where(reference => reference.SourceType == typeName
            && reference.SourceDocumentId == id
            && reference.State == state
            && ((includingShared && reference.Locale == "") || reference.Locale == locale));
    }

    private Task<int> DeleteReferencesAsync(SchemaType type, Document row, short state, bool includingShared, CancellationToken cancellationToken) =>
        ReferencesOf(type, row, state, includingShared).ExecuteDeleteAsync(cancellationToken);

    // Which of these ids are entries of this type in this site, in the trash too.
    public async Task<List<Guid>> ExistingTargetsAsync(SchemaType target, List<Guid> ids, SiteId site, CancellationToken cancellationToken)
    {
        var typeName = target.Name;
        var siteId = (Guid?)site.Value;
        var rows = context.Documents.IgnoreQueryFilters().AsNoTracking().Where(document => ids.Contains(document.DocumentId) && document.Type == typeName);
        if (target.Scope == ContentScope.Site)
        {
            rows = rows.Where(document => document.SiteId == siteId);
        }

        return await rows.Select(document => document.DocumentId).Distinct().ToListAsync(cancellationToken);
    }

    // read is the draft row as this transaction read it, or null when it had none. Every field column is written, so the
    // save sets them all whatever changed since the read, as a save over a row read just now would.
    private void WriteRow(string table, SchemaType type, Document document, string? locale, IEnumerable<StoredField> fields, ContentDocument entry, Dictionary<string, object>? read, Dictionary<string, object>? over, IReadOnlyList<JsonObject> sources)
    {
        var row = Track(table, read);
        var isNew = row is null;
        row ??= new Dictionary<string, object>
        {
            [StorageNames.DocumentId] = document.DocumentId,
            [StorageNames.State] = ContentState.Draft,
        };

        var isDocument = type.Storage == SchemaStorage.Document;
        if (isNew && isDocument)
        {
            row[StorageNames.Type] = type.Name;
        }

        if (isNew && document.SiteId is { } site)
        {
            row[StorageNames.SiteId] = site;
        }

        if (isNew && locale is not null)
        {
            row[StorageNames.Locale] = locale;
        }

        List<string> columns = [];
        var held = fields.Where(item => item.Kind != FieldStorageKind.Reference);
        if (isDocument)
        {
            row[StorageNames.Data] = _codec.Write(type, (string?)(over ?? read)?[StorageNames.Data], sources, held, stored => ToColumn(stored, EntryPaths.ValueAt(entry, stored, type)));
            columns.Add(StorageNames.Data);
        }
        else
        {
            foreach (var stored in held)
            {
                row[stored.Column] = ToColumn(stored, EntryPaths.ValueAt(entry, stored, type))!;
                columns.Add(stored.Column);
            }
        }

        if (isNew)
        {
            context.Rows(table).Add(row);
            return;
        }

        var tracked = context.Entry(row);
        foreach (var column in columns)
        {
            tracked.Property(column).IsModified = true;
        }
    }

    // The instance the context tracks for that row, as a tracked query would give it, or the row as read, attached.
    private Dictionary<string, object>? Track(string table, Dictionary<string, object>? read)
    {
        if (read is null)
        {
            return null;
        }

        var rows = context.Rows(table);
        if (rows.Local.FindEntry((Guid)read[StorageNames.Id]) is { } tracked)
        {
            return tracked.Entity;
        }

        Dictionary<string, object> row = new(read);
        rows.Attach(row);
        return row;
    }

    private Task<Dictionary<string, object>?> RowAsync(string table, Guid id, short state, string? locale, bool tracked, CancellationToken cancellationToken)
    {
        IQueryable<Dictionary<string, object>> rows = tracked ? context.Rows(table) : context.Rows(table).AsNoTracking();
        rows = rows.Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id && EF.Property<short>(row, StorageNames.State) == state);
        if (locale is not null)
        {
            rows = rows.Where(row => EF.Property<string>(row, StorageNames.Locale) == locale);
        }

        return rows.FirstOrDefaultAsync(cancellationToken);
    }

    private static object? ToColumn(StoredField stored, object? value)
    {
        if (value is null)
        {
            return stored.Required ? Placeholder(stored) : null;
        }

        if (stored.Kind == FieldStorageKind.Json)
        {
            return value is RichText document ? document.Json : EntryJson.Text(EntryJson.ToNode(value)!);
        }

        var target = Nullable.GetUnderlyingType(stored.ClrType!) ?? stored.ClrType!;
        if (target.IsInstanceOfType(value))
        {
            return value;
        }

        return target == typeof(string)
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
    }

    public static string Placeholder(StoredField stored)
    {
        if (stored.Kind != FieldStorageKind.Json)
        {
            return "";
        }

        return stored.Field.FieldType == FieldTypeNames.RichText ? RichText.Empty.Json : stored.DefaultValue ?? "[]";
    }

    // A reference inside JSON or rich text has no output of its own: it is stored under the field that holds it, which
    // the query engine does not read for a relation, so that "what references X" and integrity on publish see it too.
    // A removal of references by target writes no version, so a write that read the draft before one committed passes its
    // swap with a copy that still holds the target; what it read and finds removed under its hold stays removed, as had the
    // removal come after it (#3996).
    private async Task<List<Reference>> ReplaceReferencesAsync(SchemaType type, Document row, IReadOnlyList<StoredField> stored, ContentDocument entry, StoredRows over, CancellationToken cancellationToken)
    {
        var typeName = type.Name;
        var id = row.DocumentId;
        var locale = row.Locale;
        var removed = await RemovedSinceReadAsync(type, row, over.References, cancellationToken);
        var replaced = ReferencesOf(type, row, ContentState.Draft, includingShared: true);
        if (type.Storage == SchemaStorage.Document)
        {
            // Those of a retired field stay, as its values do, or become those of the state the write starts from.
            List<string> fields = [.. stored.Select(item => item.ReferencePath)];
            if (over.Over is null)
            {
                replaced = replaced.Where(reference => fields.Contains(reference.Field));
            }
            else
            {
                var published = await ReferencesOf(type, row, ContentState.Published, includingShared: true).AsNoTracking()
                    .Where(reference => !fields.Contains(reference.Field))
                    .ToListAsync(cancellationToken);
                context.References.AddRange(published.Select(reference => CopyOf(reference, ContentState.Draft)));
            }
        }

        await replaced.ExecuteDeleteAsync(cancellationToken);

        List<Reference> written = [];
        foreach (var item in stored)
        {
            var value = EntryPaths.ValueAt(entry, item, type);
            List<(string Target, Guid Id)> targets = [];
            Collect(item.Field, value, targets);

            var position = 0;
            var field = item.ReferencePath;
            var referenceLocale = item.Localized ? locale : "";
            foreach (var (target, targetId) in targets)
            {
                if (removed.Contains((field, referenceLocale, target, targetId)))
                {
                    continue;
                }

                written.Add(new Reference
                {
                    SourceType = typeName,
                    SourceDocumentId = id,
                    State = ContentState.Draft,
                    Locale = referenceLocale,
                    Field = field,
                    Position = position++,
                    TargetType = target,
                    TargetId = targetId,
                });
            }
        }

        context.References.AddRange(written);
        return written;
    }

    // The references to targets outside content that the write read and that are gone under its hold. Only such a removal
    // changes an entry's references without its version, so a draft that read none sends no query.
    private async Task<HashSet<(string Field, string Locale, string TargetType, Guid TargetId)>> RemovedSinceReadAsync(SchemaType type, Document row, IReadOnlyList<Reference> read, CancellationToken cancellationToken)
    {
        var outside = read.Where(reference => schema.FindContentType(reference.TargetType) is null).ToList();
        if (outside.Count == 0)
        {
            return [];
        }

        List<Guid> targets = [.. outside.Select(reference => reference.TargetId).Distinct()];
        var current = await ReferencesOf(type, row, ContentState.Draft, includingShared: true).AsNoTracking()
            .Where(reference => targets.Contains(reference.TargetId))
            .Select(reference => new { reference.Field, reference.Locale, reference.TargetType, reference.TargetId })
            .ToListAsync(cancellationToken);
        HashSet<(string, string, string, Guid)> stays = [.. current.Select(reference => (reference.Field, reference.Locale, reference.TargetType, reference.TargetId))];
        return [.. outside.Select(reference => (reference.Field, reference.Locale, reference.TargetType, reference.TargetId)).Where(key => !stays.Contains(key))];
    }

    // The targets a value holds, as cms_reference keeps them.
    public List<(string Target, Guid Id)> TargetsIn(SchemaField field, object? value)
    {
        List<(string Target, Guid Id)> targets = [];
        Collect(field, value, targets);
        return targets;
    }

    private void Collect(SchemaField field, object? value, List<(string Target, Guid Id)> into)
    {
        if (schema.FieldTypes.Find(field.FieldType)!.StorageKind(field) == FieldStorageKind.Reference)
        {
            CollectReference(field, value, into);
        }
        else if (field.FieldType == FieldTypeNames.RichText)
        {
            CollectRichText(value, into);
        }
        else if (value is JsonNode node)
        {
            CollectInside(field, node, into);
        }
    }

    private static void CollectReference(SchemaField field, object? value, List<(string Target, Guid Id)> into)
    {
        var target = EntryPaths.ReferenceTarget(field);
        switch (value)
        {
            case Guid id:
                into.Add((target, id));
                break;
            case Guid[] ids:
                into.AddRange(ids.Select(id => (target, id)));
                break;
            case JsonArray items:
                foreach (var item in items)
                {
                    CollectReference(field, item, into);
                }

                break;
            case JsonNode node when EntryCanonicalizer.TryReadId(RawValue.Unwrap(node), out var id):
                into.Add((target, id));
                break;
        }
    }

    private void CollectRichText(object? value, List<(string Target, Guid Id)> into)
    {
        var document = value switch
        {
            RichText text => text,
            JsonObject node => new RichText(EntryJson.Text(node)),
            _ => null,
        };

        if (document is null)
        {
            return;
        }

        var found = RichTextReferenceExtractor.Extract(document);
        into.AddRange(found.Entries.Select(entry => (entry.Type, entry.Id)));
        into.AddRange(found.Media.Select(media => (MediaTarget, media.Id)));
        foreach (var block in found.InlineBlocks)
        {
            foreach (var field in schema.FindBlock(block.BlockType)?.Fields ?? [])
            {
                if (block.Data.TryGetValue(field.Name, out var data))
                {
                    Collect(field, EntryJson.ToNode(data), into);
                }
            }
        }
    }

    private void CollectInside(SchemaField field, JsonNode node, List<(string Target, Guid Id)> into)
    {
        foreach (var item in node is JsonArray items ? items.OfType<JsonObject>() : node is JsonObject single ? [single] : [])
        {
            SchemaType? owner = field.FieldType switch
            {
                FieldTypeNames.Component => schema.FindComponent((string)field.Settings[FieldSettings.Component]),
                FieldTypeNames.Blocks when item["type"] is JsonValue name && name.TryGetValue<string>(out var block) => schema.FindBlock(block),
                _ => null,
            };

            foreach (var inner in owner?.Fields ?? [])
            {
                if (item[inner.Name] is { } value)
                {
                    Collect(inner, value, into);
                }
            }
        }
    }

    // Against both states, because a draft that takes a published value would only fail at publish. Against the trash too,
    // because the unique index of the published state knows nothing of it, and a restore would bring the value back.
    // An empty value is what an unfinished draft holds, and is not a value to clash on, until it is published: the unique
    // index of that state has room for one ''.
    public async Task CheckUniqueAsync(SchemaType type, ContentDocument entry, Guid id, SiteId site, string locale, ValidationContext result, CancellationToken cancellationToken, bool publishing = false)
    {
        if (type.Storage == SchemaStorage.Document)
        {
            await CheckUniqueInDataAsync(type, entry, id, site, locale, result, publishing, cancellationToken);
            return;
        }

        foreach (var stored in FieldStorage.Of(schema, type).Where(item => item.Field.Unique && item.Kind == FieldStorageKind.Column))
        {
            var value = ToColumn(stored, EntryPaths.ValueAt(entry, stored, type));
            if (value is null || (IsEmptyText(value) && !publishing))
            {
                continue;
            }

            var table = stored.Localized ? StorageNames.LocaleTable(type) : StorageNames.Table(type);
            var row = Expression.Parameter(typeof(Dictionary<string, object>), "row");
            Expression taken = Expression.AndAlso(
                Expression.Equal(QueryExpressions.Column(row, stored.Column, stored.ClrType!), QueryExpressions.Bind(value, stored.ClrType!)),
                Expression.NotEqual(QueryExpressions.Column(row, StorageNames.DocumentId, typeof(Guid)), QueryExpressions.Bind(id)));

            if (IsEmptyText(value))
            {
                taken = Expression.AndAlso(taken, Expression.Equal(QueryExpressions.Column(row, StorageNames.State, typeof(short)), QueryExpressions.Bind(ContentState.Published)));
            }

            if (type.Scope == ContentScope.Site)
            {
                taken = Expression.AndAlso(taken, Expression.Equal(QueryExpressions.Column(row, StorageNames.SiteId, typeof(Guid)), QueryExpressions.Bind(site.Value)));
            }

            if (stored.Localized)
            {
                taken = Expression.AndAlso(taken, Expression.Equal(QueryExpressions.Column(row, StorageNames.Locale, typeof(string)), QueryExpressions.Bind(locale)));
            }

            var predicate = Expression.Lambda<Func<Dictionary<string, object>, bool>>(taken, row);
            if (await context.Rows(table).AsNoTracking().AnyAsync(predicate, cancellationToken))
            {
                var path = QueryPaths.ApiPath(type, stored);
                result.AddError(path, ValidationErrorCodes.NotUnique, $"Another entry already has this value of {path}.");
            }
        }
    }

    // SQL Server takes spaces alone for an empty text.
    private bool IsEmptyText(object? value) => value is string text && (dialect.IgnoresTrailingSpaces ? text.TrimEnd(' ') : text).Length == 0;

    // The same for a document type, by the index rows where they are whole and can tell, and else by data. cms__entry_unique
    // holds what is published against two writes at once.
    private async Task CheckUniqueInDataAsync(SchemaType type, ContentDocument entry, Guid id, SiteId site, string locale, ValidationContext result, bool publishing, CancellationToken cancellationToken)
    {
        var fields = IndexedFields.Of(schema, type).Where(field => field.Stored.Field.Unique).ToList();
        if (fields.Count == 0)
        {
            return;
        }

        var state = indexes.Current;
        state = await state.IsLatestAsync(context, cancellationToken) ? state : IndexState.None;
        foreach (var field in fields)
        {
            var stored = field.Stored;
            var written = ToColumn(stored, EntryPaths.ValueAt(entry, stored, type));
            var value = IsEmptyText(written) ? "" : written;

            if (written is null || value is null || (value is "" && !publishing))
            {
                continue;
            }

            // Rows that no job has brought in line yet may be of a time when the field was unique before.
            List<Guid> stale = [];
            if (publishing && !state.Holds(type, field.UniqueForm))
            {
                stale = await HeldInUnique(type, field, written, id, site, locale).Select(row => row.DocumentId).ToListAsync(cancellationToken);
            }

            var isIndexed = state.Holds(type, field.IndexForm) && value is not string { Length: >= IndexedValues.CutLength };
            var held = isIndexed ? HeldInIndex(type, field, value, id, site, locale).Select(row => row.DocumentId) : HeldByData();
            async Task<bool> IsHeldAsync()
            {
                if (isIndexed && dialect.IgnoresTrailingSpaces && field.MayBeCut)
                {
                    // The beginning of a long text in a row equals a short text when spaces follow that. Data has the rest. One
                    // statement tells both, or a cut row that changes in between would still count.
                    var marks = await HeldInIndex(type, field, value, id, site, locale).Select(row => row.NumberValue).Distinct().ToListAsync(cancellationToken);
                    if (!marks.Exists(mark => mark is not null))
                    {
                        return marks.Count > 0;
                    }

                    held = HeldByData();
                }

                return await held.AnyAsync(cancellationToken);
            }

            // SQL Server reads no text over 4,000 characters for a field with a shorter maximum length, which may have one from
            // before. The unique rows have it, and would refuse the value all the same.
            IQueryable<Guid> HeldByData()
            {
                var inData = HeldInData(type, stored, value, id, site, locale);
                return dialect.IgnoresTrailingSpaces && state.Holds(type, field.UniqueForm)
                    ? inData.Concat(HeldInUnique(type, field, written, id, site, locale).Select(row => row.DocumentId))
                    : inData;
            }

            var isHeld = await IsHeldAsync();
            if (!isHeld && stale.Count > 0)
            {
                await HeldInUnique(type, field, written, id, site, locale).Where(row => stale.Contains(row.DocumentId)).ExecuteDeleteAsync(cancellationToken);

                // The delete may have waited for a publish of the same entry and taken the row it wrote. The refusal brings it back.
                isHeld = await IsHeldAsync();
            }

            if (!isHeld)
            {
                continue;
            }

            var path = QueryPaths.ApiPath(type, stored);
            var isLive = await context.Documents.IgnoreQueryFilters().AnyAsync(document => held.Contains(document.DocumentId) && document.DeletedAt == null, cancellationToken);
            result.AddError(path, ValidationErrorCodes.NotUnique, isLive
                ? $"Another entry already has this value of {path}."
                : $"An entry in the trash already has this value of {path}. It keeps the value until it is deleted for good.");
        }
    }

    private IQueryable<EntryIndexRow> HeldInIndex(SchemaType type, IndexedField field, object value, Guid id, SiteId site, string locale)
    {
        var typeName = type.Name;
        var key = field.Key;
        var siteId = type.Scope == ContentScope.Site ? site.Value : Guid.Empty;
        var fieldLocale = field.Stored.Localized ? locale : "";
        var rows = context.Set<EntryIndexRow>().Where(row => row.Type == typeName && row.Field == key && row.SiteId == siteId && row.Locale == fieldLocale && row.HasValue == EF.Constant((short)1) && row.DocumentId != id);
        rows = value is "" ? rows.Where(row => row.State == EF.Constant(ContentState.Published)) : rows.Where(row => row.State == EF.Constant(ContentState.Draft) || row.State == EF.Constant(ContentState.Published));
        if (IndexedValues.OfStored(field, DocumentCodec.InData(value)) is string text)
        {
            return rows.Where(row => row.TextValue == text);
        }

        var number = IndexedValues.Number(value);
        return rows.Where(row => row.NumberValue == number);
    }

    private IQueryable<EntryUniqueRow> HeldInUnique(SchemaType type, IndexedField field, object value, Guid id, SiteId site, string locale)
    {
        var typeName = type.Name;
        var key = field.Key;
        var siteId = type.Scope == ContentScope.Site ? site.Value : Guid.Empty;
        var fieldLocale = field.Stored.Localized ? locale : "";
        var text = IndexedValues.Unique(value, dialect.IgnoresTrailingSpaces);
        return context.Set<EntryUniqueRow>()
            .Where(row => row.Type == typeName && row.Field == key && row.SiteId == siteId && row.Locale == fieldLocale && row.Value == text && row.DocumentId != id);
    }

    private IQueryable<Guid> HeldInData(SchemaType type, StoredField stored, object value, Guid id, SiteId site, string locale)
    {
        var typeName = type.Name;
        var rows = context.Rows(stored.Localized ? StorageNames.EntryLocale : StorageNames.Entry).AsNoTracking()
            .Where(row => EF.Property<string>(row, StorageNames.Type) == typeName && EF.Property<Guid>(row, StorageNames.DocumentId) != id);
        if (value is "")
        {
            rows = rows.Where(row => EF.Property<short>(row, StorageNames.State) == ContentState.Published);
        }

        if (type.Scope == ContentScope.Site)
        {
            var siteId = (Guid?)site.Value;
            rows = rows.Where(row => EF.Property<Guid?>(row, StorageNames.SiteId) == siteId);
        }

        if (stored.Localized)
        {
            rows = rows.Where(row => EF.Property<string>(row, StorageNames.Locale) == locale);
        }

        var item = Expression.Parameter(typeof(Dictionary<string, object>), "row");
        var held = FieldExpressions.InData(dialect, stored, QueryExpressions.Column(item, StorageNames.Data, typeof(string)));
        return rows
            .Where(Expression.Lambda<Func<Dictionary<string, object>, bool>>(Expression.Equal(held, QueryExpressions.Bind(DocumentCodec.InData(value), held.Type)), item))
            .Select(row => EF.Property<Guid>(row, StorageNames.DocumentId));
    }
}

internal enum ReferenceTargetState
{
    Unavailable,
    Unpublished,
    Published,
}

internal sealed record ReferenceTargetRow(string Locale, bool IsPublished);

// The published version and the status a write read, for a swap that compares them.
internal sealed record StoredState(int? PublishedVersion, EntryStatus Status);

// The content rows of one draft as a transaction read them: the shared row, and the locale row of a localized type. Null
// is no row. None is a draft that has no rows yet.
internal sealed record StoredRows(Dictionary<string, object>? Shared, Dictionary<string, object>? Localized)
{
    public static readonly StoredRows None = new(null, null);

    // The fields whose stored value lost a URL that rich text no longer allows when read, with its scheme.
    public IReadOnlyList<(string Field, string Scheme)> Stripped { get; init; } = [];

    // Those of the draft in its locale and the shared ones, in position order.
    public IReadOnlyList<Reference> References { get; init; } = [];

    // Data of a document type beside these rows that the write brings values back from (EntryStore.ComingBackFrom).
    public IReadOnlyList<JsonObject> Sources { get; init; } = [];

    // The rows whose data the write starts from in place of that of these rows (EntryStore.DiscardedTo).
    public StoredRows? Over { get; init; }
}

internal sealed record StoredDraft(ContentDocument Entry, StoredRows Rows)
{
    public IReadOnlyList<Reference> References => Rows.References;
}

// One reference of an entry. Path is the stored field, Field the top-level field that holds it.
internal sealed record EntryTarget(string Path, string Field, string TargetType, Guid Id, bool IsShown);
