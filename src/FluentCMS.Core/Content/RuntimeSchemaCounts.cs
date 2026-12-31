using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Content;

// Counts the entries a change of the types touches, those in the trash included, under the model before the change. What
// asks for a value reads every row of the types that can hold it, one after another.
internal sealed class RuntimeSchemaCounts
{
    private readonly CmsDbContext _context;
    private readonly TimeProvider _time;
    private readonly IJsonSqlDialect _dialect;
    private readonly SchemaModel _schema;
    private readonly DocumentWalk _walk;
    private readonly DocumentCodec _codec;

    public RuntimeSchemaCounts(CmsDbContext context, SchemaModel schema, IJsonSqlDialect dialect, TimeProvider time)
    {
        _context = context;
        _time = time;
        _dialect = dialect;
        _schema = SchemaModelFactory.WithRetiredTypes(schema);
        _walk = new DocumentWalk(_schema);
        _codec = new DocumentCodec(_schema);
    }

    // Whether what an entry is stored by may still change. A component or a block has the entries of the types that use it,
    // and what no field names any more has those that still hold one.
    public async Task<long> EntriesOfAsync(SchemaType type, CancellationToken cancellationToken)
    {
        List<string> names = [.. _walk.HoldersOf(_walk.FindById(type.Id!)!).Select(holder => holder.Name)];
        var entries = await _context.Documents.IgnoreQueryFilters().Where(document => names.Contains(document.Type)).Select(document => document.DocumentId).Distinct().LongCountAsync(cancellationToken);
        return entries == 0 && type.Kind is SchemaTypeKind.Block or SchemaTypeKind.Component ? await WithPartAsync(_walk.FindById(type.Id!)!, cancellationToken) : entries;
    }

    // Entries that an instance on an older model stored under a name after its type had left it, or those of a type that is
    // no longer in code.
    public Task<long> UnderNameAsync(string name, CancellationToken cancellationToken) =>
        _context.Documents.IgnoreQueryFilters().Where(document => document.Type == name).Select(document => document.DocumentId).Distinct().LongCountAsync(cancellationToken);

    public async Task<long> CountAsync(CountRequest request, CancellationToken cancellationToken)
    {
        var type = _walk.FindById(request.Owner.Id!)!;
        switch (request.Count)
        {
            case EntryCount.TrashedLonger:
                var name = type.Name;
                var before = _time.GetUtcNow() - TimeSpan.FromDays(request.Limit);
                return await _context.Documents.IgnoreQueryFilters()
                    .Where(document => document.Type == name && document.DeletedAt != null && document.DeletedAt < before)
                    .Select(document => document.DocumentId).Distinct().LongCountAsync(cancellationToken);
            case EntryCount.WithBlock:
                return await WithPartAsync(type, cancellationToken);
            case EntryCount.WithValue:
                return await HoldingAsync(type, DocumentWalk.KeyOf(request.Field!), value => HasValue(request.Field!, value), byReference: true, cancellationToken);
            case EntryCount.WithOneOf:
                var values = request.Values!.ToHashSet(StringComparer.Ordinal);
                return await HoldingAsync(type, DocumentWalk.KeyOf(request.Field!), value => HoldsOneOf(request.Field!, value, values), byReference: false, cancellationToken);
            case EntryCount.WithoutValue:
                return await WithoutValueAsync(type, request.Field!, cancellationToken);
            case EntryCount.Sharing:
                return await SharingAsync(type, request.Field!, cancellationToken);
            default:
                return await EntriesOfAsync(type, cancellationToken);
        }
    }

    private async Task<long> WithPartAsync(SchemaType part, CancellationToken cancellationToken)
    {
        HashSet<Guid> found = [];
        await foreach (var row in RowsAsync(_walk.MayHold(part), cancellationToken))
        {
            _walk.Visit(row.Type, row.Data, (type, _, _) =>
            {
                if (type == part)
                {
                    found.Add(row.Id);
                }
            });
        }

        return found.Count;
    }

    private async Task<long> HoldingAsync(SchemaType owner, string key, Func<JsonNode?, bool> holds, bool byReference, CancellationToken cancellationToken)
    {
        HashSet<Guid> found = [];
        var holders = _walk.MayHold(owner);
        await foreach (var row in RowsAsync(holders, cancellationToken))
        {
            _walk.Visit(row.Type, row.Data, (type, item, _) =>
            {
                if (type == owner && holds(item[key]))
                {
                    found.Add(row.Id);
                }
            });
        }

        if (byReference)
        {
            found.UnionWith((await ReferencesAsync(holders, key, cancellationToken)).Select(reference => reference.Id));
        }

        return found.Count;
    }

    // The entries that a field deleted for good has left something in.
    public async Task<long> LeftAsync(SchemaType owner, string fieldId, CancellationToken cancellationToken)
    {
        var type = _walk.FindById(owner.Id!)!;
        var held = await HoldingAsync(type, fieldId, value => value is not null, byReference: true, cancellationToken);
        if (held > 0)
        {
            return held;
        }

        // A component may have had relations alone.
        List<string> names = [.. _walk.MayHold(type).Select(holder => holder.Name)];
        var inside = fieldId + ".";
        return await _context.References.Where(reference => names.Contains(reference.SourceType) && reference.Field.Contains(inside))
            .Select(reference => reference.SourceDocumentId).Distinct().LongCountAsync(cancellationToken);
    }

    private async Task<long> WithoutValueAsync(SchemaType owner, SchemaField field, CancellationToken cancellationToken)
    {
        HashSet<Guid> found = [];
        var holders = _walk.MayHold(owner);
        var key = field.Id is null ? null : DocumentWalk.KeyOf(field);
        HashSet<(Guid, string, string)> references = key is null
            ? []
            : [.. (await ReferencesAsync(holders, key, cancellationToken)).Where(reference => reference.State == ContentState.Draft).Select(reference => (reference.Id, reference.Locale, reference.Field))];
        await foreach (var row in RowsAsync(holders, cancellationToken))
        {
            if (row.State != ContentState.Draft)
            {
                continue;
            }

            // The shared values and those of a locale are in rows of their own, so a value is looked for in the row it belongs to.
            if (owner == row.Type && (field.Localizable && row.Type.Localized) != row.Locale.Length > 0)
            {
                continue;
            }

            _walk.Visit(row.Type, row.Data, (type, item, path) =>
            {
                if (type == owner && (key is null || (!HasValue(field, item[key]) && (path is null || !references.Contains((row.Id, row.Locale, path + key))))))
                {
                    found.Add(row.Id);
                }
            });
        }

        return found.Count;
    }

    // The entries that hold a value another entry of the site has too, in the draft or the published state, as a write is
    // held to a unique field, with texts equal as the database has them. An empty value is none.
    private async Task<long> SharingAsync(SchemaType owner, SchemaField field, CancellationToken cancellationToken)
    {
        var holders = _walk.HoldersOf(owner);
        var sites = await SitesAsync(holders, cancellationToken);
        Dictionary<(string, string, Guid, string, string), HashSet<Guid>> byValue = [];
        await foreach (var row in RowsAsync(holders, cancellationToken))
        {
            foreach (var stored in FieldStorage.Of(_schema, row.Type).Where(stored => stored.Localized == row.Locale.Length > 0 && stored.Field.Id == field.Id))
            {
                if (_codec.Read(row.Data, stored) is { } value and not "")
                {
                    var text = value is IFormattable formattable ? formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : value.ToString()!;
                    text = _dialect.IgnoresTrailingSpaces ? text.TrimEnd(' ') : text;
                    if (text.Length == 0)
                    {
                        continue;
                    }

                    var key = (row.Type.Name, stored.ReferencePath, sites.GetValueOrDefault(row.Id), row.Locale, text);
                    if (!byValue.TryGetValue(key, out var ids))
                    {
                        byValue[key] = ids = [];
                    }

                    ids.Add(row.Id);
                }
            }
        }

        return byValue.Values.Where(ids => ids.Count > 1).SelectMany(ids => ids).Distinct().LongCount();
    }

    private async Task<Dictionary<Guid, Guid>> SitesAsync(List<SchemaType> types, CancellationToken cancellationToken)
    {
        List<string> names = [.. types.Select(type => type.Name)];
        var rows = await _context.Documents.IgnoreQueryFilters().AsNoTracking()
            .Where(document => names.Contains(document.Type))
            .Select(document => new { document.DocumentId, document.SiteId })
            .Distinct()
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.DocumentId, row => row.SiteId ?? Guid.Empty);
    }

    // The references of a relation of an entry, or of a component of one, which are its value. One inside a list is in the data.
    private async Task<List<(Guid Id, short State, string Locale, string Field)>> ReferencesAsync(List<SchemaType> holders, string key, CancellationToken cancellationToken)
    {
        List<string> names = [.. holders.Select(holder => holder.Name)];
        var inside = "." + key;
        var rows = await _context.References.AsNoTracking()
            .Where(reference => names.Contains(reference.SourceType) && (reference.Field == key || reference.Field.EndsWith(inside)))
            .Select(reference => new { reference.SourceDocumentId, reference.State, reference.Locale, reference.Field })
            .Distinct()
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => (row.SourceDocumentId, row.State, row.Locale, row.Field))];
    }

    private async IAsyncEnumerable<DataRow> RowsAsync(List<SchemaType> types, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var type in types)
        {
            var name = type.Name;
            foreach (var table in type.Localized ? new[] { StorageNames.Entry, StorageNames.EntryLocale } : [StorageNames.Entry])
            {
                await foreach (var row in _context.Rows(table).AsNoTracking().Where(row => EF.Property<string>(row, StorageNames.Type) == name).AsAsyncEnumerable().WithCancellation(cancellationToken))
                {
                    yield return new DataRow(
                        type,
                        (Guid)row[StorageNames.DocumentId],
                        (short)row[StorageNames.State],
                        table == StorageNames.EntryLocale ? (string)row[StorageNames.Locale] : "",
                        DocumentCodec.Parse((string)row[StorageNames.Data]));
                }
            }
        }
    }

    private static bool HoldsOneOf(SchemaField field, JsonNode? value, HashSet<string> values) => field.FieldType == FieldTypeNames.Select
        ? (value as IEnumerable<JsonNode?> ?? new[] { value }).Any(item => item is JsonValue one && one.TryGetValue<string>(out var text) && values.Contains(text))
        : DocumentWalk.BlockTypesIn(value).Any(values.Contains);

    private static bool HasValue(SchemaField field, JsonNode? value) => value switch
    {
        null or JsonArray { Count: 0 } or JsonObject { Count: 0 } => false,
        JsonObject document when field.FieldType == FieldTypeNames.RichText => HasContent(document),
        JsonValue text when text.TryGetValue<string>(out var characters) => characters.Length > 0,
        _ => true,
    };

    // A document of empty paragraphs is what an editor leaves behind.
    private static bool HasContent(JsonObject node) => node["type"]?.GetValue<string>() is not ("doc" or "paragraph")
        || (node["content"] as JsonArray ?? []).OfType<JsonObject>().Any(HasContent);

    private sealed record DataRow(SchemaType Type, Guid Id, short State, string Locale, JsonObject Data);
}
