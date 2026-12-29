using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Rendering;

// A base policy of the output cache, for an app that maps the webhook: every answer it stores carries one tag, since a
// change of an image or of the whole site names no type that a page could be tagged with.
internal sealed class WebhookCachePolicy : IOutputCachePolicy
{
    // Not the name of a type, which has no colon.
    public const string EveryAnswer = "fluentcms:all";

    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        if (context.HttpContext.RequestServices.GetRequiredService<WebhookMapped>().IsMapped)
        {
            context.Tags.Add(EveryAnswer);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;

    public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;
}

internal sealed class WebhookMapped
{
    public bool IsMapped { get; set; }
}
