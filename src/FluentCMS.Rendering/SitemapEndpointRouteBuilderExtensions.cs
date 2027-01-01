using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

public static class SitemapEndpointRouteBuilderExtensions
{
    // /sitemap.xml lists the entries of the types whose route has Sitemap set, read with the app's FluentCmsClient; past
    // 50,000 URLs it is an index of /sitemap-1.xml and on. The answers are in the output cache for six hours, or for what
    // the app sets on the endpoints, and for five minutes at first while an entry is left out for what its route made of it.
    // They are tagged "sitemap" and with the name of each listed type.
    public static IEndpointConventionBuilder MapFluentCmsSitemap(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var source = new SitemapSource(endpoints.ServiceProvider);
        if (endpoints.ServiceProvider.GetService<SitemapMapped>() is { } mapped)
        {
            mapped.IsMapped = true;
        }

        var group = endpoints.MapGroup("");
        group.MapMethods(EndpointResponse.SitemapPath, EndpointResponse.Reads, context => WriteSitemapAsync(context, source, file: null));

        // Routing compares the method before the whole of a segment that mixes text and a parameter, so a route with methods
        // here would make a 405 of another method at any missing address of one segment. The handler refuses it instead.
        group.Map("/sitemap-{file:int}.xml", context =>
        {
            // The constraint also takes 01, +1 and spaces, each of which would be another copy of the file in the output cache.
            var file = (string)context.Request.RouteValues["file"]!;
            if (file.StartsWith('0') || !int.TryParse(file, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }

            if (!EndpointResponse.Reads.Contains(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                context.Response.Headers.Allow = string.Join(", ", EndpointResponse.Reads);
                return Task.CompletedTask;
            }

            return WriteSitemapAsync(context, source, number);
        });

        // Neither the query nor the Host header changes the answer, so neither makes another copy.
        group.CacheOutput(policy => policy.Expire(SitemapSource.DefaultLifetime).SetVaryByQuery(Array.Empty<string>()).SetVaryByHost(false));
        return group;
    }

    private static async Task WriteSitemapAsync(HttpContext context, SitemapSource source, int? file)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<RenderingOptions>>().Value;
        var cache = context.Features.Get<IOutputCacheFeature>()?.Context;

        // The names a webhook of the CMS carries, so that the app's eviction of a type refreshes the sitemap.
        foreach (var tag in SitemapSource.Tags(options))
        {
            cache?.Tags.Add(tag);
        }

        var lifetime = cache?.ResponseExpirationTimeSpan ?? SitemapSource.DefaultLifetime;
        var snapshot = await source.GetAsync(lifetime, context.RequestAborted);
        var urls = snapshot.Urls;
        var limit = options.SitemapUrlLimit;
        var files = urls.Count > limit ? (urls.Count + limit - 1) / limit : 0;

        // A file the cached index names is there, with what this list has for it, which may be nothing.
        var isEmptyFile = false;
        byte[] body;
        if (file is not { } number)
        {
            body = files == 0
                ? Sitemap.WriteUrls(urls)
                : Sitemap.WriteIndex(Enumerable.Range(1, files).Select(index => string.Create(CultureInfo.InvariantCulture, $"{options.Origin}/sitemap-{index}.xml")));
        }
        else if (number <= files || await source.IsInCachedIndexAsync(number, context.RequestAborted))
        {
            isEmptyFile = number > (urls.Count + limit - 1) / limit;
            body = Sitemap.WriteUrls(urls.Skip((number - 1) * limit).Take(limit));
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // A copy lasts no longer than the list it is made from, and none is kept of a list evicted while it was read, nor of a
        // file without a URL, which the next index may fill.
        if (cache is not null)
        {
            var remaining = source.Remaining(snapshot);
            if (!isEmptyFile && remaining > TimeSpan.Zero && await source.IsCurrentAsync(snapshot, context.RequestAborted))
            {
                cache.ResponseExpirationTimeSpan = remaining;
                cache.Tags.Add(snapshot.Tag);
                context.Response.OnCompleted(() => source.EvictIfStaleAsync(snapshot));

                // The answer to a preview is not stored either, but the policy that refuses it runs after this.
                if (file is null && cache.AllowCacheStorage && !PreviewCachePolicy.IsPreview(context))
                {
                    await source.KeepIndexAsync(files, options, lifetime, context.RequestAborted);
                }
            }
            else
            {
                cache.AllowCacheStorage = false;
            }
        }

        await EndpointResponse.WriteAsync(context, "application/xml; charset=utf-8", body);
    }
}

// Set when the sitemap is mapped: robots.txt names it only then.
internal sealed class SitemapMapped
{
    public bool IsMapped { get; set; }
}
