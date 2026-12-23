using FluentCMS.Content;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.Workflows;

// The draft of an entry that a caller may read: its version, the text a list shows for it, and the locale it was read in.
internal sealed record ReadableDraft(int Version, string Label, string Locale);

// Reads the drafts of a type as the caller of the current operation, one query a locale for all of them, and leaves out
// those the caller may not read. The label is made of the fields the caller may read, as the admin labels an entry.
internal sealed class WorkflowLabels(IContentService content, IContentSurface surface, SchemaModel schema)
{
    // A filter may hold a hundred values by default.
    public const int MaxBatch = 50;

    public int BatchSize => Math.Min(MaxBatch, surface.MaxPageSize);

    // Each in the first of the locales in which the caller may read it.
    public async Task<IReadOnlyDictionary<Guid, ReadableDraft>> ReadAsync(string type, IReadOnlyList<string> locales, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        Dictionary<Guid, ReadableDraft> found = [];
        if (schema.FindContentType(type) is not { } known)
        {
            return found;
        }

        foreach (var locale in locales)
        {
            List<Guid> left = [.. ids.Where(id => !found.ContainsKey(id)).Distinct()];
            if (left.Count == 0)
            {
                break;
            }

            await ReadAsync(known, locale, left, found, cancellationToken);
        }

        return found;
    }

    public async Task<ReadableDraft?> ReadAsync(WorkflowSubject subject, string locale, CancellationToken cancellationToken) =>
        (await ReadAsync(subject.Type, [locale], [subject.Id], cancellationToken)).GetValueOrDefault(subject.Id);

    private async Task ReadAsync(SchemaType type, string locale, List<Guid> ids, Dictionary<Guid, ReadableDraft> found, CancellationToken cancellationToken)
    {
        if (await surface.ReadableFieldsAsync(type.Name, locale, cancellationToken) is not { } readable)
        {
            return;
        }

        List<string> labels = [.. Candidates(type).Distinct(StringComparer.Ordinal).Where(readable.Contains)];
        try
        {
            foreach (var batch in ids.Chunk(BatchSize))
            {
                var page = await content.QueryAsync(
                    type.Name,
                    new ContentQuery
                    {
                        Filter = new FieldFilter("id", FilterOperator.In, batch.ToList()),
                        Status = QueryStatus.Draft,
                        Locale = locale,
                        Fallback = LocaleFallback.None,
                        Select = ["id", "version", .. labels],
                        Page = new PageRequest { Size = batch.Length, WithTotal = false },
                    },
                    cancellationToken);
                foreach (var entry in page.Items)
                {
                    var id = entry.Get<Guid>("id");
                    var label = labels.Select(field => entry.TryGetValue(field, out var value) ? value as string : null).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
                    found[id] = new ReadableDraft(entry.Get<int>("version"), label ?? id.ToString("D"), locale);
                }
            }
        }
        catch (ContentAccessDeniedException)
        {
            // Of the type in this locale, so nothing was found in it.
        }
    }

    private static IEnumerable<string> Candidates(SchemaType type)
    {
        if (type.TitleField is { Length: > 0 } title)
        {
            yield return title;
        }

        var texts = type.Fields.Where(field => field.FieldType == "text" && !field.Multiple).ToList();
        foreach (var named in (string[])["title", "name"])
        {
            if (texts.Exists(field => field.Name == named))
            {
                yield return named;
            }
        }

        foreach (var slug in type.Fields.Where(field => field.FieldType == "slug"))
        {
            if (slug.Settings.TryGetValue(FieldSettings.Source, out var source) && source is string field)
            {
                yield return field;
            }
        }

        if (texts.Find(field => field.Required) is { } required)
        {
            yield return required.Name;
        }
    }
}
