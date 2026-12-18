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
        if (string.IsNullOrEmpty(result) || result[0] != '/' || (result.Length > 1 && result[1] is '/' or '\\')
            || result.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
        {
            throw new InvalidOperationException($"The route of '{Type}' gave '{result}' for the entry {entry.Id}; a path starts with a single '/'.");
        }

        return result;
    }
}
