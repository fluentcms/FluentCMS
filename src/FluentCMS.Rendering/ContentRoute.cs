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

    // A path that is not local to the site would send a link or a redirect elsewhere, so it is refused.
    internal string PathOf(RouteEntry entry)
    {
        var result = path(entry);
        if (string.IsNullOrEmpty(result) || result[0] != '/' || (result.Length > 1 && result[1] is '/' or '\\'))
        {
            throw new InvalidOperationException($"The route of '{Type}' gave '{result}' for the entry {entry.Id}; a path starts with a single '/'.");
        }

        return result;
    }
}
