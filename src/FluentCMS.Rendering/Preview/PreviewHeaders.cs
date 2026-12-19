using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace FluentCMS.Rendering;

// The headers of a preview, on every answer to a request with a well-formed preview cookie or to the preview endpoints:
// an error page, a static asset and a page of the output cache included. Set first in the pipeline and as the answer
// starts, after whatever the app wrote, so a draft is never stored, indexed or framed by another origin.
internal sealed class PreviewHeaders(PreviewMapped mapped, IOptions<RenderingOptions> options) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            // Read before the request runs: an exception handler or a status code page changes the path.
            if (mapped.IsMapped && IsPreview(context.Request, options.Value))
            {
                var adminOrigin = options.Value.Preview.AdminOrigin!;
                context.Response.OnStarting(() =>
                {
                    Apply(context.Response.Headers, adminOrigin);
                    return Task.CompletedTask;
                });
            }

            return nextMiddleware(context);
        });
        next(app);
    };

    public static bool IsPreview(HttpRequest request, RenderingOptions options) =>
        PreviewCookie.IsPresent(request, options) || request.Path.StartsWithSegments(options.Preview.Path);

    // The app's own policy, if any, stays: a second Content-Security-Policy is enforced with it.
    public static void Apply(IHeaderDictionary headers, string adminOrigin)
    {
        headers.CacheControl = "no-store";
        headers.Remove(HeaderNames.Expires);
        headers.Remove(HeaderNames.ETag);
        headers.Remove(HeaderNames.LastModified);
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Robots-Tag"] = "noindex";
        var frameAncestors = $"frame-ancestors {adminOrigin}";
        if (!headers.ContentSecurityPolicy.Contains(frameAncestors))
        {
            headers.Append(HeaderNames.ContentSecurityPolicy, frameAncestors);
        }
    }
}
