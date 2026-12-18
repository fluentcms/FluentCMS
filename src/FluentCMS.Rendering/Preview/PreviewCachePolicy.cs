using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.OutputCaching;

namespace FluentCMS.Rendering;

// A base policy of the output cache. A request with the preview cookie stores nothing, and its key carries a hash of the
// cookie, so it never finds a published page or another preview's page, even when a page's own policy, which runs after
// the base policies, enables the cache again.
internal sealed class PreviewCachePolicy : IOutputCachePolicy
{
    public const string VaryKey = "fluentcms-preview";

    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        if (PreviewCookie.IsPresent(context.HttpContext.Request))
        {
            context.EnableOutputCaching = false;
            context.AllowCacheLookup = false;
            context.AllowCacheStorage = false;
            context.CacheVaryByRules.VaryByValues[VaryKey] = VaryValue(context.HttpContext.Request.Cookies[PreviewSession.CookieName]);
        }

        return ValueTask.CompletedTask;
    }

    // The cookie holds the token, so the key holds only its hash.
    internal static string VaryValue(string? cookie) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cookie ?? "")));

    public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;

    public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        if (PreviewCookie.IsPresent(context.HttpContext.Request))
        {
            context.AllowCacheStorage = false;
        }

        return ValueTask.CompletedTask;
    }
}
