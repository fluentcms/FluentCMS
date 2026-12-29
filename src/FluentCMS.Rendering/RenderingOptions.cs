namespace FluentCMS.Rendering;

// FluentCms:Rendering, the one site an app renders. Origin, MediaUrl and Locales come from configuration; routes are code,
// since a route builds a path with a function.
public sealed class RenderingOptions
{
    internal const string Section = "FluentCms:Rendering";

    // The public origin of the site, such as https://www.example.com. Absolute URLs are built from it, never from a
    // request's Host.
    public string? Origin { get; set; }

    // The base URL a visitor's browser loads /media/... from: the public host of the CMS, a CDN, or the site itself where it
    // proxies /media. It is not the address the client calls.
    public string? MediaUrl { get; set; }

    // The locales of the site, the first being its default.
    public IList<string> Locales { get; } = [];

    // Written after the title of CmsHead as it is, such as " | Example".
    public string? TitleSuffix { get; set; }

    public ContentRoutes Routes { get; } = new();

    public PreviewOptions Preview { get; } = new();

    public RichTextOptions RichText { get; } = new();

    public RobotsOptions Robots { get; } = new();

    public WebhookOptions Webhook { get; } = new();

    // Lowered by the tests of the sitemap index.
    internal int SitemapUrlLimit { get; set; } = Sitemap.UrlLimit;
}
