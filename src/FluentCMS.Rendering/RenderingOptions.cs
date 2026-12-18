namespace FluentCMS.Rendering;

// FluentCms:Rendering, the one site an app renders. Origin, CmsUrl and Locales come from configuration; routes are code,
// since a route builds a path with a function.
public sealed class RenderingOptions
{
    internal const string Section = "FluentCms:Rendering";

    // The public origin of the site, such as https://www.example.com. Absolute URLs are built from it, never from a
    // request's Host.
    public string? Origin { get; set; }

    // The public base URL of the CMS, which the Delivery API's media URLs are relative to and a visitor's browser loads
    // them from, such as https://cms.example.com. It may differ from the address the client calls.
    public string? CmsUrl { get; set; }

    // The locales of the site, the first being its default.
    public IList<string> Locales { get; } = [];

    public ContentRoutes Routes { get; } = new();
}
