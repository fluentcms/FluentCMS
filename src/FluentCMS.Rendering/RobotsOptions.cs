namespace FluentCMS.Rendering;

// FluentCms:Rendering:Robots, what MapFluentCmsRobots writes besides the sitemap and the preview path.
public sealed class RobotsOptions
{
    internal RobotsOptions()
    {
    }

    // Lines written after those of every user agent, such as "Disallow: /search".
    public IList<string> Lines { get; } = [];

    // Outside Production robots.txt disallows the whole site, unless this is true.
    public bool IndexOutsideProduction { get; set; }
}
