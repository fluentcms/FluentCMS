using Microsoft.AspNetCore.OutputCaching;

namespace FluentCMS.Rendering;

public static class PreviewOutputCachePolicyBuilderExtensions
{
    // A request with the preview cookie is neither answered from the output cache nor stored in it. Add it last to each
    // policy of a page that may show a draft; the package adds it as a base policy too, which alone stops only the storing,
    // since a page's own policy runs after the base policies and enables the lookup again.
    public static OutputCachePolicyBuilder SkipFluentCmsPreview(this OutputCachePolicyBuilder policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy.AddPolicy<PreviewCachePolicy>();
    }
}

internal sealed class PreviewCachePolicy : IOutputCachePolicy
{
    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        if (PreviewCookie.IsPresent(context.HttpContext.Request))
        {
            context.EnableOutputCaching = false;
            context.AllowCacheLookup = false;
            context.AllowCacheStorage = false;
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
