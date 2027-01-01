using System.Text.Json;

namespace FluentCMS.Rendering;

public sealed class ContentRoute
{
    private readonly Func<RouteEntry, string> path;

    internal ContentRoute(string type, IReadOnlyList<string> fields, Func<RouteEntry, string> path)
    {
        Type = type;
        Fields = fields;
        this.path = path;
    }

    public string Type { get; }

    public IReadOnlyList<string> Fields { get; }

    // Whether the entries of the type are listed in the sitemap.
    public bool Sitemap { get; set; }

    // A path that is not local to the site would send a link or a redirect elsewhere, so it is refused. Browsers drop tabs
    // and line breaks from a URL, so "/\t/host" would become "//host": no whitespace or control character is allowed.
    internal string PathOf(RouteEntry entry)
    {
        var result = path(entry);
        if (!IsLocalPath(result))
        {
            throw new InvalidOperationException($"The route of '{Type}' gave '{result}' for the entry {entry.Id}; a path starts with a single '/'.");
        }

        return result;
    }

    // The path of a row the Delivery API answered, or of an entry serialised as one: null when a field the route reads is
    // empty, or was read from a fallback locale, since the row is then no page of its locale. Null too where the route
    // throws or gives a path that is not local, which one bad value of an entry can cause; refused is told why.
    internal string? LocalPathOf(JsonElement row, Guid id, string locale, Action<RouteRefusal>? refused = null)
    {
        if (EntryOf(row, id, locale) is not { } entry)
        {
            return null;
        }

        string? result;
        try
        {
            result = path(entry);
        }
        catch (UnlistedFieldException exception)
        {
            refused?.Invoke(new RouteRefusal(exception.Refusal));
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            refused?.Invoke(new RouteRefusal($"threw {exception.GetType().Name}", exception));
            return null;
        }

        if (IsLocalPath(result))
        {
            return result;
        }

        refused?.Invoke(new RouteRefusal($"gave '{LogText.Of(result)}'"));
        return null;
    }

    private RouteEntry? EntryOf(JsonElement row, Guid id, string locale)
    {
        var hasFallbacks = row.TryGetProperty("fallbacks", out var fallbacks) && fallbacks.ValueKind == JsonValueKind.Object;
        Dictionary<string, string?> values = new(StringComparer.Ordinal);
        foreach (var field in Fields)
        {
            var value = ValueOf(row, field);
            if (string.IsNullOrEmpty(value) || (hasFallbacks && fallbacks.TryGetProperty(field.Split('.')[0], out _)))
            {
                return null;
            }

            values[field] = value;
        }

        return new RouteEntry(Type, id, locale, values);
    }

    // A field of a row by its path, such as slug or seo.slug; a relation or a media field is read as its id.
    internal static string? ValueOf(JsonElement row, string field)
    {
        var value = row;
        foreach (var part in field.Split('.'))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value))
            {
                return null;
            }
        }

        if (value.ValueKind == JsonValueKind.Object && !value.TryGetProperty("id", out value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null,
        };
    }

    internal static bool IsLocalPath(string? path) =>
        !string.IsNullOrEmpty(path) && path[0] == '/' && !(path.Length > 1 && path[1] is '/' or '\\')
        && !path.Any(character => char.IsControl(character) || char.IsWhiteSpace(character));
}
