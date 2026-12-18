namespace FluentCMS.Rendering;

// FluentCms:Rendering, the one site an app renders. Origin and Locales come from configuration; routes are code, since a
// route builds a path with a function.
public sealed class RenderingOptions
{
    internal const string Section = "FluentCms:Rendering";

    // The public origin of the site, such as https://www.example.com. Absolute URLs are built from it, never from a
    // request's Host.
    public string? Origin { get; set; }

    // The locales of the site, the first being its default.
    public IList<string> Locales { get; } = [];

    public ContentRoutes Routes { get; } = new();

    public RobotsOptions Robots { get; } = new();

    // Lowered by the tests of the sitemap index.
    internal int SitemapUrlLimit { get; set; } = Sitemap.UrlLimit;
}
