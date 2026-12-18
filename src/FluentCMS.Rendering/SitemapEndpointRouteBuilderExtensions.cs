using System.Globalization;
using System.Text;
using FluentCMS.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

public static class SitemapEndpointRouteBuilderExtensions
{
    private const string SitemapPath = "/sitemap.xml";
    private const string SitemapTag = "sitemap";

    // The path of draft preview in decision record 0013, which crawlers are kept out of.
    private const string PreviewPath = "/fluentcms/preview";

    private static readonly string[] Reads = [HttpMethods.Get, HttpMethods.Head];

    // /sitemap.xml lists the entries of the types whose route has Sitemap set, read with the app's FluentCmsClient; past
    // 50,000 URLs it is an index of /sitemap-1.xml and on. The answers are in the output cache, tagged "sitemap" and with
    // the name of each listed type.
    public static IEndpointConventionBuilder MapFluentCmsSitemap(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup("");
        group.MapMethods(SitemapPath, Reads, context => WriteSitemapAsync(context, file: null));
        group.MapMethods("/sitemap-{file:int}.xml", Reads, context =>
            WriteSitemapAsync(context, int.Parse((string)context.Request.RouteValues["file"]!, CultureInfo.InvariantCulture)));

        // Neither the query nor the Host header changes the answer, so neither makes another copy.
        group.CacheOutput(policy => policy.SetVaryByQuery(Array.Empty<string>()).SetVaryByHost(false).Tag(SitemapTag));
        return group;
    }

    // /robots.txt names the sitemap and keeps crawlers out of draft preview, or out of the whole site outside Production.
    public static IEndpointConventionBuilder MapFluentCmsRobots(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return endpoints.MapMethods("/robots.txt", Reads, WriteRobotsAsync);
    }

    private static async Task WriteSitemapAsync(HttpContext context, int? file)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<IOptions<RenderingOptions>>().Value;

        // The names a webhook of the CMS carries, so that the app's eviction of a type refreshes the sitemap.
        if (context.Features.Get<IOutputCacheFeature>()?.Context is { } cache)
        {
            foreach (var route in options.Routes.All.Where(route => route.Sitemap))
            {
                cache.Tags.Add(route.Type);
            }
        }

        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Sitemap));
        var urls = await Sitemap.ReadAsync(services.GetRequiredService<FluentCmsClient>(), options, logger, context.RequestAborted);
        var limit = options.SitemapUrlLimit;
        var files = urls.Count > limit ? (urls.Count + limit - 1) / limit : 0;

        byte[] body;
        if (file is not { } number)
        {
            body = files == 0
                ? Sitemap.WriteUrls(urls)
                : Sitemap.WriteIndex(Enumerable.Range(1, files).Select(index => string.Create(CultureInfo.InvariantCulture, $"{options.Origin}/sitemap-{index}.xml")));
        }
        else if (number >= 1 && number <= files)
        {
            body = Sitemap.WriteUrls(urls.Skip((number - 1) * limit).Take(limit));
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await WriteAsync(context, "application/xml; charset=utf-8", body);
    }

    private static Task WriteRobotsAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<RenderingOptions>>().Value;
        var indexed = options.Robots.IndexOutsideProduction || context.RequestServices.GetRequiredService<IHostEnvironment>().IsProduction();

        // The added lines are left out with the rest, since a group of their own would let a crawler back in.
        string[] lines =
        [
            "User-agent: *",
            .. indexed ? [$"Disallow: {PreviewPath}", .. options.Robots.Lines] : (string[])["Disallow: /"],
            "",
            $"Sitemap: {options.Origin}{SitemapPath}",
        ];

        return WriteAsync(context, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));
    }

    private static async Task WriteAsync(HttpContext context, string contentType, byte[] body)
    {
        context.Response.ContentType = contentType;
        context.Response.ContentLength = body.Length;
        await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }
}
