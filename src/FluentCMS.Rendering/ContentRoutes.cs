namespace FluentCMS.Rendering;

// How an entry of each type becomes a path of the site, declared once: entry links, the canonical URL, alternates, the
// preview redirect and the sitemap all use it. It is not routing; the app keeps its own @page routes.
public sealed class ContentRoutes
{
    private readonly Dictionary<string, ContentRoute> routes = new(StringComparer.Ordinal);

    internal ContentRoutes()
    {
    }

    // The fields are those the path reads, which are read with the entry; the path starts with a single '/'.
    public ContentRoute Map(string type, IReadOnlyList<string> fields, Func<RouteEntry, string> path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(path);

        if (fields.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException($"A field of the route of '{type}' is empty.", nameof(fields));
        }

        var route = new ContentRoute(type, [.. fields.Distinct(StringComparer.Ordinal)], path);
        if (!routes.TryAdd(type, route))
        {
            throw new ArgumentException($"The type '{type}' has a route already.", nameof(type));
        }

        return route;
    }

    internal IReadOnlyCollection<ContentRoute> All => routes.Values;

    internal ContentRoute? Find(string type) => routes.GetValueOrDefault(type);
}
