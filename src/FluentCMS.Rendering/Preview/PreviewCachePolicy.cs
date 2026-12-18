using Microsoft.AspNetCore.OutputCaching;

namespace FluentCMS.Rendering;

// A base policy of the output cache. A request with the preview cookie stores nothing, and its key carries a value of its
// own, so it never finds a published page either, even when a page's own policy, which runs after the base policies,
// enables the cache again.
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
            context.CacheVaryByRules.VaryByValues[VaryKey] = "1";
        }

        return ValueTask.CompletedTask;
    }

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
