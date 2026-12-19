using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

public static class RobotsEndpointRouteBuilderExtensions
{
    // /robots.txt keeps crawlers out of draft preview, or out of the whole site outside Production, and names the sitemap
    // when the app maps it.
    public static IEndpointConventionBuilder MapFluentCmsRobots(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return endpoints.MapMethods("/robots.txt", EndpointResponse.Reads, WriteRobotsAsync);
    }

    private static Task WriteRobotsAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<RenderingOptions>>().Value;
        var indexed = options.Robots.IndexOutsideProduction || context.RequestServices.GetRequiredService<IHostEnvironment>().IsProduction();

        // The added lines are left out with the rest, since a group of their own would let a crawler back in.
        var sitemap = context.RequestServices.GetService<SitemapMapped>()?.IsMapped == true;
        string[] lines =
        [
            "User-agent: *",
            .. indexed ? [$"Disallow: {context.Request.PathBase.Add(options.Preview.Path).ToUriComponent()}", .. options.Robots.Lines] : (string[])["Disallow: /"],
            .. sitemap ? ["", $"Sitemap: {options.Origin}{EndpointResponse.SitemapPath}"] : (string[])[],
        ];

        return EndpointResponse.WriteAsync(context, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));
    }
}
