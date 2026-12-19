using System.Runtime.CompilerServices;
using System.Text.Json;

namespace FluentCMS.Rendering;

// What rich text values refer to by id: the entries of their entry links, by type, and the assets of their media nodes.
// RichTextLoader reads them before the page renders.
public sealed class RichTextReferences
{
    private RichTextReferences(IReadOnlyDictionary<string, IReadOnlySet<Guid>> entries, IReadOnlySet<Guid> media)
    {
        Entries = entries;
        Media = media;
    }

    public IReadOnlyDictionary<string, IReadOnlySet<Guid>> Entries { get; }

    public IReadOnlySet<Guid> Media { get; }

    // Several values at once, such as every rich text field of a page, are read with one load. Preferred, so that Find() of
    // no value is not ambiguous with the overload below.
    [OverloadResolutionPriority(1)]
    public static RichTextReferences Find(params IEnumerable<JsonElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        Dictionary<string, HashSet<Guid>> entries = new(StringComparer.Ordinal);
        HashSet<Guid> media = [];
        foreach (var value in values)
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                Visit(value, 0, entries, media);
            }
        }

        return new(entries.ToDictionary(pair => pair.Key, IReadOnlySet<Guid> (pair) => pair.Value, StringComparer.Ordinal), media);
    }

    // The fields of a generated class, whose rich text is null when empty.
    public static RichTextReferences Find(params IEnumerable<JsonElement?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        return Find(values.OfType<JsonElement>());
    }

    // As CmsRichText walks the value: what it would not render past the depth limit is not a reference either.
    private static void Visit(JsonElement node, int depth, Dictionary<string, HashSet<Guid>> entries, HashSet<Guid> media)
    {
        if (depth > RichTextWriter.MaxDepth)
        {
            return;
        }

        var attributes = RichTextWriter.Attributes(node);
        if (RichTextWriter.TypeOf(node) == RichTextWriter.Media && RichTextWriter.IdOf(attributes, "mediaId") is { } mediaId)
        {
            media.Add(mediaId);
        }

        foreach (var mark in RichTextWriter.Marks(node))
        {
            var link = RichTextWriter.Attributes(mark);
            if (RichTextWriter.TypeOf(mark) == RichTextWriter.EntryLink
                && RichTextWriter.String(link, "entryType") is { Length: > 0 } type
                && RichTextWriter.IdOf(link, "entryId") is { } entryId)
            {
                if (!entries.TryGetValue(type, out var ids))
                {
                    entries[type] = ids = [];
                }

                ids.Add(entryId);
            }
        }

        foreach (var child in RichTextWriter.Content(node))
        {
            Visit(child, depth + 1, entries, media);
        }
    }
}
