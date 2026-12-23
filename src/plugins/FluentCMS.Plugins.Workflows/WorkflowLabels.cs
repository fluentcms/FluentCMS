using FluentCMS.Content;
using FluentCMS.Localization;
using FluentCMS.Schema;
using FluentCMS.Sites;

namespace FluentCMS.Plugins.Workflows;

// The draft of an entry that a caller may read: its version, and the text a list shows for it.
internal sealed record ReadableDraft(int Version, string Label);

// Reads the drafts of a type in a locale as the caller of the current operation, one query for all of them, and leaves out
// those the caller may not read. The label is made of the fields the caller may read, as the admin labels an entry.
internal sealed class WorkflowLabels(IContentService content, IContentSurface surface, ILocaleResolver locales, SchemaModel schema)
{
    // A filter may hold a hundred values by default.
    public const int MaxBatch = 50;

    public int BatchSize => Math.Min(MaxBatch, surface.MaxPageSize);

    // The locale to read the row of an entry in: an entry of a type that is not localized is read in the default one.
    public async ValueTask<string> ContentLocaleAsync(string locale, SiteId site, CancellationToken cancellationToken) =>
        await locales.ResolveAsync(new LocaleRequest(site) { Parameter = locale }, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, ReadableDraft>> ReadAsync(string type, string locale, SiteId site, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        Dictionary<Guid, ReadableDraft> found = [];
        if (schema.FindContentType(type) is not { } known)
        {
            return found;
        }

        string named;
        try
        {
            named = await ContentLocaleAsync(locale, site, cancellationToken);
        }
        catch (ValidationException)
        {
            // The site no longer has the locale.
            return found;
        }

        if (await surface.ReadableFieldsAsync(type, named, cancellationToken) is not { } readable)
        {
            return found;
        }

        List<string> labels = [.. Candidates(known).Distinct(StringComparer.Ordinal).Where(readable.Contains)];
        try
        {
            foreach (var batch in ids.Distinct().Chunk(BatchSize))
            {
                var page = await content.QueryAsync(
                    type,
                    new ContentQuery
                    {
                        Filter = new FieldFilter("id", FilterOperator.In, batch.ToList()),
                        Status = QueryStatus.Draft,
                        Locale = named,
                        Fallback = LocaleFallback.None,
                        Select = ["id", "version", .. labels],
                        Page = new PageRequest { Size = batch.Length, WithTotal = false },
                    },
                    cancellationToken);
                foreach (var entry in page.Items)
                {
                    var id = entry.Get<Guid>("id");
                    var label = labels.Select(field => entry.TryGetValue(field, out var value) ? value as string : null).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
                    found[id] = new ReadableDraft(entry.Get<int>("version"), label ?? id.ToString("D"));
                }
            }
        }
        catch (ContentAccessDeniedException)
        {
            found.Clear();
        }

        return found;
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
