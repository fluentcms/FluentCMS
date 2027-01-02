using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Content;

// The last entry a pass did, of the type with the id.
internal sealed record UpkeepPosition(string TypeId, Guid Entry);

// Rewrites what an entry of a document type stores after a change of the types: takes out what is deleted for good, collects
// the references of its values again, and works its status out again. It writes no version and announces nothing, since no
// value that is shown changes. Each entry is one transaction that holds the rows of the entry before it reads them, as a
// save does (spec 4.5), so that neither writes over the other.
internal sealed class DocumentUpkeep(CmsDbContext context, SchemaModel schema, EntryStore store, RuntimeTypeWrites runtimeTypes, IDataProvider provider, ContentWriteOptions options, RuntimeSchemaTimes times, TimeProvider time, ILogger<DocumentUpkeep> logger)
{
    private const int PageSize = 200;

    // Runs over every entry of the types, in the trash too, and counts those that remove found something in. remove is given
    // the data of each row and says whether it took something out; gone says which paths of cms_reference and of the index and
    // unique rows went with it. It goes on behind from, in the order of the ids of the types and then of the entries, and
    // answers where it stopped when its time was up before the end, or when the definitions changed too long ago to go on.
    public Task<(int Found, UpkeepPosition? Stopped)> RunAsync(IEnumerable<SchemaType> types, UpkeepPosition? from, Func<SchemaType, JsonObject, bool>? remove, Func<string, bool>? gone, CancellationToken cancellationToken) =>
        EachAsync(types, from, (type, id) => EntryAsync(type, id, remove, gone, cancellationToken), cancellationToken);

    // Brings the index and unique rows of every entry of the type in line with its data, those of a field that asks for none any
    // more included, and counts the entries where one was not.
    public Task<(int Found, UpkeepPosition? Stopped)> FillAsync(SchemaType type, UpkeepPosition? from, CancellationToken cancellationToken) =>
        EachAsync([type], from, (_, id) => FillEntryAsync(type, id, cancellationToken), cancellationToken);

    private async Task<(int Found, UpkeepPosition? Stopped)> EachAsync(IEnumerable<SchemaType> types, UpkeepPosition? from, Func<SchemaType, Guid, Task<bool>> entry, CancellationToken cancellationToken)
    {
        var began = time.GetTimestamp();
        var found = 0;
        UpkeepPosition? done = null;
        foreach (var type in types.OrderBy(type => type.Id, StringComparer.Ordinal).Where(type => from is null || string.CompareOrdinal(type.Id, from.TypeId) >= 0))
        {
            var name = type.Name;
            var last = type.Id == from?.TypeId ? from!.Entry : Guid.Empty;
            while (true)
            {
                var behind = last;
                var ids = await context.Documents.IgnoreQueryFilters().AsNoTracking()
                    .Where(document => document.Type == name && document.DocumentId.CompareTo(behind) > 0)
                    .Select(document => document.DocumentId)
                    .Distinct()
                    .OrderBy(id => id)
                    .Take(PageSize)
                    .ToListAsync(cancellationToken);
                if (ids.Count == 0)
                {
                    break;
                }

                foreach (var id in ids)
                {
                    try
                    {
                        found += await InTransactionAsync(() => entry(type, id), cancellationToken) ? 1 : 0;
                    }
                    catch (RuntimeTypesNotTakenException) when (done is not null)
                    {
                        return (found, done);
                    }

                    done = new UpkeepPosition(type.Id!, id);
                    if (time.GetElapsedTime(began) >= times.Pass)
                    {
                        return (found, done);
                    }
                }

                last = ids[^1];
            }
        }

        return (found, null);
    }

    private async Task<bool> EntryAsync(SchemaType type, Guid id, Func<SchemaType, JsonObject, bool>? remove, Func<string, bool>? gone, CancellationToken cancellationToken)
    {
        var documents = await HoldAsync(id, cancellationToken);
        var removed = false;
        if (remove is not null)
        {
            foreach (var table in new[] { StorageNames.Entry, StorageNames.EntryLocale })
            {
                var rows = await context.Rows(table).Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id).ToListAsync(cancellationToken);
                foreach (var row in rows)
                {
                    var data = DocumentCodec.Parse((string)row[StorageNames.Data]);
                    if (remove(type, data))
                    {
                        row[StorageNames.Data] = EntryJson.Text(data);
                        context.Entry(row).Property(StorageNames.Data).IsModified = true;
                        removed = true;
                    }
                }
            }
        }

        if (gone is not null)
        {
            removed |= await RemovePathsAsync(id, gone, cancellationToken);
        }

        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
        if (remove is null || removed)
        {
            foreach (var document in documents)
            {
                await SettleAsync(type, document, cancellationToken);
            }

            await context.SaveChangesAsync(cancellationToken);
        }

        return removed;
    }

    private async Task<bool> FillEntryAsync(SchemaType type, Guid id, CancellationToken cancellationToken)
    {
        var site = (await HoldAsync(id, cancellationToken)).FirstOrDefault()?.SiteId;
        var fields = IndexedFields.Of(schema, type);
        var codec = new DocumentCodec(schema);
        Dictionary<(short State, string Locale, string Field), EntryIndexRow> indexed = [];
        Dictionary<(string Locale, string Field), EntryUniqueRow> unique = [];
        foreach (var table in type.Localized ? new[] { StorageNames.Entry, StorageNames.EntryLocale } : [StorageNames.Entry])
        {
            foreach (var row in await context.Rows(table).AsNoTracking().Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id).ToListAsync(cancellationToken))
            {
                var state = (short)row[StorageNames.State];
                var locale = table == StorageNames.EntryLocale ? (string)row[StorageNames.Locale] : null;
                var data = DocumentCodec.Parse((string)row[StorageNames.Data]);
                foreach (var one in IndexedValues.IndexRows(type, fields, id, site, state, locale, stored => codec.Read(data, stored)))
                {
                    indexed[(one.State, one.Locale, one.Field)] = one;
                }

                foreach (var one in state == ContentState.Published ? IndexedValues.UniqueRows(type, fields, id, site, locale, stored => codec.Read(data, stored), provider.JsonDialect.IgnoresTrailingSpaces) : [])
                {
                    unique[(one.Locale, one.Field)] = one;
                }
            }
        }

        var changed = false;
        foreach (var row in await context.Set<EntryIndexRow>().Where(row => row.DocumentId == id).ToListAsync(cancellationToken))
        {
            if (!indexed.Remove((row.State, row.Locale, row.Field), out var right))
            {
                context.Remove(row);
                changed = true;
            }
            else if ((row.Type, row.SiteId, row.HasValue, row.TextValue, row.NumberValue) != (right.Type, right.SiteId, right.HasValue, right.TextValue, right.NumberValue))
            {
                context.Entry(row).CurrentValues.SetValues(right);
                changed = true;
            }
        }

        foreach (var row in await context.Set<EntryUniqueRow>().Where(row => row.DocumentId == id && row.Field != "").ToListAsync(cancellationToken))
        {
            if (unique.TryGetValue((row.Locale, row.Field), out var right) && (row.Type, row.SiteId, row.Value) == (right.Type, right.SiteId, right.Value))
            {
                unique.Remove((row.Locale, row.Field));
                continue;
            }

            // Before the new one, which has the same key.
            await context.Set<EntryUniqueRow>().Where(held => held.DocumentId == id && held.Locale == row.Locale && held.Field == row.Field).ExecuteDeleteAsync(cancellationToken);
            context.Entry(row).State = EntityState.Detached;
            changed = true;
        }

        foreach (var row in unique.Values)
        {
            // An instance that did not know the field as unique let a second entry have the value. The first keeps it, and a
            // write of either finds the other.
            if (await context.Set<EntryUniqueRow>().AnyAsync(held => held.Type == row.Type && held.Field == row.Field && held.SiteId == row.SiteId && held.Locale == row.Locale && held.Value == row.Value && held.DocumentId != id, cancellationToken))
            {
                RuntimeSchemaJobLog.ValueShared(logger, type.Name, id, row.Field);
                continue;
            }

            context.Add(row);
            changed = true;
        }

        context.AddRange(indexed.Values);
        changed |= indexed.Count > 0;
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
        return changed;
    }

    private async Task<List<Document>> HoldAsync(Guid id, CancellationToken cancellationToken)
    {
        HashSet<Guid> held = [];
        while (true)
        {
            var rows = await store.AllRowsAsync(id, cancellationToken);
            var fresh = rows.Where(row => !held.Contains(row.Id)).OrderBy(row => row.Locale, StringComparer.Ordinal).ToList();
            if (fresh.Count == 0)
            {
                return rows;
            }

            foreach (var row in fresh)
            {
                await store.HoldAsync(row, cancellationToken);
                held.Add(row.Id);
            }
        }
    }

    private async Task<bool> RemovePathsAsync(Guid id, Func<string, bool> gone, CancellationToken cancellationToken)
    {
        var references = await context.References.Where(reference => reference.SourceDocumentId == id).ToListAsync(cancellationToken);
        var indexed = await context.Set<EntryIndexRow>().Where(row => row.DocumentId == id).ToListAsync(cancellationToken);
        var unique = await context.Set<EntryUniqueRow>().Where(row => row.DocumentId == id).ToListAsync(cancellationToken);
        List<object> rows =
        [
            .. references.Where(reference => gone(reference.Field)),
            .. indexed.Where(row => gone(row.Field)),
            .. unique.Where(row => gone(row.Field)),
        ];
        context.RemoveRange(rows);
        return rows.Count > 0;
    }

    private async Task SettleAsync(SchemaType type, Document document, CancellationToken cancellationToken)
    {
        var draft = await store.ReadDraftAsync(type, document, cancellationToken);
        await CollectAsync(type, document, ContentState.Draft, draft, cancellationToken);
        if (document.PublishedVersion is null)
        {
            return;
        }

        var published = await store.ReadPublishedAsync(type, document, cancellationToken);
        await CollectAsync(type, document, ContentState.Published, published, cancellationToken);
        if (document.Status is not (EntryStatus.Published or EntryStatus.Modified))
        {
            return;
        }

        var status = JsonNode.DeepEquals(EntryJson.Fields(type, draft.Entry), EntryJson.Fields(type, published.Entry)) ? EntryStatus.Published : EntryStatus.Modified;
        if (status != document.Status)
        {
            var key = document.Id;
            await context.Documents.IgnoreQueryFilters().Where(row => row.Id == key).ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, status), cancellationToken);
        }
    }

    // The references inside JSON and rich text, which are written from the value. A relation of its own is not in the data:
    // its references are its value, and stay.
    private async Task CollectAsync(SchemaType type, Document document, short state, StoredDraft stored, CancellationToken cancellationToken)
    {
        foreach (var field in FieldStorage.Of(schema, type).Where(item => item.Kind == FieldStorageKind.Json))
        {
            var locale = field.Localized ? document.Locale : "";
            var targets = store.TargetsIn(field.Field, EntryPaths.ValueAt(stored.Entry, field, type));
            var before = stored.References.Where(reference => reference.Field == field.ReferencePath && reference.Locale == locale).OrderBy(reference => reference.Position).ToList();
            if (before.Select(reference => (reference.TargetType, reference.TargetId)).SequenceEqual(targets))
            {
                continue;
            }

            var id = document.DocumentId;
            var path = field.ReferencePath;
            await context.References
                .Where(reference => reference.SourceDocumentId == id && reference.State == state && reference.Locale == locale && reference.Field == path)
                .ExecuteDeleteAsync(cancellationToken);
            context.References.AddRange(targets.Select((target, position) => new Reference
            {
                SourceType = type.Name,
                SourceDocumentId = id,
                State = state,
                Locale = locale,
                Field = path,
                Position = position,
                TargetType = target.Target,
                TargetId = target.Id,
            }));
            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();
        }
    }

    private async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        var taken = 0;
        for (var deadlocks = 0; ; )
        {
            try
            {
                await using var transaction = await provider.BeginWriteAsync(context, options.LockTimeout, cancellationToken);
                await runtimeTypes.EnsureAsync(schema, cancellationToken);
                var result = await work();
                await runtimeTypes.EnsureAsync(schema, cancellationToken);
                await transaction.CommitAsync(CancellationToken.None);
                return result;
            }
            catch (Exception exception) when (deadlocks < ContentService.DeadlockReruns && provider.IsDeadlock(exception))
            {
                context.ChangeTracker.Clear();
                await ContentService.PauseAfterDeadlockAsync(++deadlocks, cancellationToken);
            }
            catch (Exception exception) when (taken < ContentService.DeadlockReruns && provider.IsUniqueViolation(exception))
            {
                // A write published the same unique value since it was looked for, which the next run sees.
                context.ChangeTracker.Clear();
                taken++;
            }
        }
    }
}
