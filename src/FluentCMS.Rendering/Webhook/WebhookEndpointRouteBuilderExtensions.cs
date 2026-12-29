using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

public static partial class WebhookEndpointRouteBuilderExtensions
{
    private const int MaxBodyBytes = 1024 * 1024;

    // The target of a webhook of the CMS: it checks the signature and evicts from the output cache what a change of the
    // published content touches, by the name of its type, by entry:<id>, or every answer when the change names neither.
    // An eviction that runs twice does no harm, so no delivery id is kept.
    public static IEndpointConventionBuilder MapFluentCmsWebhook(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var services = endpoints.ServiceProvider;
        var mapped = services.GetService<WebhookMapped>()
            ?? throw new InvalidOperationException("Call AddFluentCmsRendering before MapFluentCmsWebhook.");
        var options = services.GetRequiredService<IOptions<RenderingOptions>>().Value.Webhook;
        if (services.GetService<IOutputCacheStore>() is null)
        {
            throw new InvalidOperationException("MapFluentCmsWebhook evicts pages from the output cache, and the app has none: call builder.Services.AddOutputCache() and app.UseOutputCache().");
        }

        mapped.IsMapped = true;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WebhookEndpointRouteBuilderExtensions));
        if (string.IsNullOrEmpty(options.Secret))
        {
            NoSecret(logger, options.Path);

            // Mapped all the same, so that the delivery log of the CMS shows the reason and not a page.
            return endpoints.MapPost(options.Path, context => ErrorAsync(context, StatusCodes.Status404NotFound, "The webhook has no secret."));
        }

        var secret = options.Secret;
        return endpoints.MapPost(options.Path, context => ReceiveAsync(context, secret, logger));
    }

    private static async Task ReceiveAsync(HttpContext context, string secret, ILogger logger)
    {
        var header = context.Request.Headers["X-FluentCMS-Signature"];
        if (WebhookSignature.Parse(header.Count == 1 ? header[0] : null) is not { } signature)
        {
            await RefuseAsync(context, logger, "it is missing or malformed");
            return;
        }

        if (!signature.IsFresh(context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()))
        {
            await RefuseAsync(context, logger, "its time is more than five minutes from the app's clock");
            return;
        }

        if (await ReadBodyAsync(context.Request, context.RequestAborted) is not { } body)
        {
            await ErrorAsync(context, StatusCodes.Status413PayloadTooLarge, "The body is too large.");
            return;
        }

        if (!signature.Matches(body, secret))
        {
            await RefuseAsync(context, logger, "it does not match the secret");
            return;
        }

        // The signature covers the body and not the X-FluentCMS-Event header, so the event is the body's.
        if (WebhookPayload.Parse(body) is not { } payload)
        {
            await ErrorAsync(context, StatusCodes.Status400BadRequest, "The body is not a webhook payload.");
            return;
        }

        if (TagsOf(payload) is not { } tags)
        {
            await ErrorAsync(context, StatusCodes.Status400BadRequest, "The event does not name what changed.");
            return;
        }

        var cache = context.RequestServices.GetRequiredService<IOutputCacheStore>();
        foreach (var tag in tags)
        {
            // Not cancelled with the request: a sender that stops waiting must not leave some of the tags cached.
            await cache.EvictByTagAsync(tag, CancellationToken.None);
        }

        await context.Response.WriteAsJsonAsync(new { evicted = tags }, context.RequestAborted);
    }

    // The tags to evict: none for an event that changes nothing published, such as a ping or a saved draft, and null for one
    // that lacks what it should name.
    private static HashSet<string>? TagsOf(WebhookPayload payload) => payload.Event switch
    {
        "content.published" or "content.unpublished" or "content.trashed" or "content.restored" or "content.purged" =>
            payload is { Type: { } type, DocumentId: { } id } ? [type, $"entry:{id:D}"] : null,

        // A page does not say which images it shows.
        "media.updated" or "media.replaced" or "media.deleted" => [WebhookCachePolicy.EveryAnswer],
        "cache.invalidated" => payload is { Tags: null, Types: null } ? null : InvalidatedBy(payload.Tags ?? [], payload.Types ?? []),
        _ => [],
    };

    // The tags of the CMS: type:<site>:<type>, entry:<id>, site:<id>, media:<id> and media-presets:<site>.
    private static HashSet<string> InvalidatedBy(IReadOnlyList<string> tags, IReadOnlyList<string> types)
    {
        HashSet<string> evicted = new(types, StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            var parts = tag.Split(':', 3);
            switch (parts[0])
            {
                case "type" when parts.Length == 3:
                    evicted.Add(parts[2]);
                    break;
                case "entry":
                    evicted.Add(tag);
                    break;
                case "media" or "media-presets":
                    evicted.Add(WebhookCachePolicy.EveryAnswer);
                    break;
                case "site":
                    evicted.Add(WebhookCachePolicy.EveryAnswer);
                    evicted.Add(SitemapSource.Tag);
                    break;
            }
        }

        return evicted;
    }

    // Null for a body over the limit. The bytes are counted as they arrive, since a chunked body has no Content-Length.
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (body.Length + read > MaxBodyBytes)
            {
                return null;
            }

            body.Write(buffer, 0, read);
        }

        return body.ToArray();
    }

    private static Task RefuseAsync(HttpContext context, ILogger logger, string reason)
    {
        Refused(logger, reason);
        return ErrorAsync(context, StatusCodes.Status401Unauthorized, "The signature is not valid.");
    }

    private static Task ErrorAsync(HttpContext context, int status, string error)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { error }, context.RequestAborted);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "FluentCms:Rendering:Webhook:Secret is not set, so the webhook at {Path} answers 404 and evicts nothing.")]
    private static partial void NoSecret(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A webhook delivery was refused for its signature: {Reason}.")]
    private static partial void Refused(ILogger logger, string reason);
}
