using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using FluentCMS.Events;
using FluentCMS.Jobs;
using FluentCMS.Media;
using FluentCMS.Settings;
using FluentCMS.Sites;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace FluentCMS.Plugins.Media;

// A preset of the library was written or deleted, staged in that transaction. Of this plugin alone.
internal sealed record MediaPresetsChanged(Guid LibraryId) : CmsEvent;

// The output cache tags of GET /api/delivery/v1/media/{id}: one per asset, which the events that change what the route
// answers evict through the outbox, and one per library for its presets and sources, whose URLs the answers carry,
// which a change to a preset or to the media settings evicts (MediaSettingsEviction). Each eviction raises
// CacheInvalidatedEvent with its tags, as core's does, for a CDN to purge the same. That event is published and not staged,
// since it follows an eviction and no write. A change to a preset evicts before its request is answered, and again through
// the outbox, so that a stop right after the change leaves no old copy. An upload evicts nothing, since
// only a 200 is kept. Site is core's tag of the site, which core's policy adds to the stored copy.
internal sealed class MediaCache(IOutputCacheStore store, IEventBus events, IOptions<DeliveryCacheControl> delivery)
    : IOutboxEventHandler<MediaAssetUpdatedEvent>,
      IOutboxEventHandler<MediaAssetMovedEvent>,
      IOutboxEventHandler<MediaAssetReplacedEvent>,
      IOutboxEventHandler<MediaAssetDeletedEvent>,
      IOutboxEventHandler<MediaPresetsChanged>
{
    public static string Asset(Guid id) => $"media:{id:D}";

    public static string Presets(Guid site) => $"media-presets:{site:D}";

    public static string Site(Guid site) => $"site:{site:D}";

    public ValueTask HandleAsync(MediaAssetUpdatedEvent message, EventDelivery delivery, CancellationToken cancellationToken) => EvictAsync(message, cancellationToken);

    public ValueTask HandleAsync(MediaAssetMovedEvent message, EventDelivery delivery, CancellationToken cancellationToken) => EvictAsync(message, cancellationToken);

    public ValueTask HandleAsync(MediaAssetReplacedEvent message, EventDelivery delivery, CancellationToken cancellationToken) => EvictAsync(message, cancellationToken);

    public ValueTask HandleAsync(MediaAssetDeletedEvent message, EventDelivery delivery, CancellationToken cancellationToken) => EvictAsync(message, cancellationToken);

    public ValueTask HandleAsync(MediaPresetsChanged message, EventDelivery delivery, CancellationToken cancellationToken) => EvictAsync([Presets(message.LibraryId)], cancellationToken);

    public bool Evicts => delivery.Value.Invalidates;

    public async ValueTask EvictAsync(string[] tags, CancellationToken cancellationToken)
    {
        if (!Evicts)
        {
            return;
        }

        foreach (var tag in tags)
        {
            await store.EvictByTagAsync(tag, cancellationToken);
        }

        await events.PublishAsync(new CacheInvalidatedEvent(tags), cancellationToken);
    }

    private ValueTask EvictAsync(MediaAssetEvent message, CancellationToken cancellationToken) => EvictAsync([Asset(message.AssetId)], cancellationToken);
}

// The limits and responsiveWidths of the media settings decide which presets and sources an answer lists, so a change to
// them, or a reset, evicts the presets' tag of the libraries whose answers read them, through the outbox: the library of
// the site for a site's settings, and every library with an asset for the instance's, which the sites inherit. With a
// shared library that tag is every site's, so a change in one site evicts the copies of all. A job then evicts the same
// tags again (MediaSettingsEvictionJob).
internal sealed class MediaSettingsEviction(MediaCache cache, MediaLibraries libraries, PluginDbContext<MediaPlugin> database, ISettings<MediaSettings> settings, IJobScheduler scheduler, TimeProvider time)
    : IOutboxEventHandler<SettingsChangedEvent>
{
    public async ValueTask HandleAsync(SettingsChangedEvent message, EventDelivery delivery, CancellationToken cancellationToken)
    {
        if (!cache.Evicts || !string.Equals(message.Area, MediaSettings.Area, StringComparison.Ordinal))
        {
            return;
        }

        var site = message.Source.SiteId;
        List<Guid> reached = site == Guid.Empty
            ? await database.Set<Asset>().AsNoTracking().Where(asset => asset.DeletedAt == null).Select(asset => asset.SiteId).Distinct().ToListAsync(cancellationToken)
            : [(await libraries.OfAsync(new SiteId(site), cancellationToken)).Value];
        if (reached.Count > 0)
        {
            string[] tags = [.. reached.Select(MediaCache.Presets)];
            await cache.EvictAsync(tags, cancellationToken);
            var now = time.GetUtcNow();
            foreach (var delay in MediaSettingsEvictionJob.DelaysFor(settings.CacheDuration))
            {
                await scheduler.ScheduleAsync<MediaSettingsEvictionJob, MediaSettingsEvictionPayload>(new MediaSettingsEvictionPayload(tags), now + delay, cancellationToken: cancellationToken);
            }
        }
    }
}

internal sealed record MediaSettingsEvictionPayload(string[] Tags);

// Another instance keeps the settings it read before the change for the settings cache's duration, and when the instances
// share the output cache, a read there after the first eviction keeps a copy made with them. So the job runs once that
// duration is over, and Margin after it for a response that was being made then. With a long duration it also runs after
// FirstDelay, since most instances read the change long before their last moment to, and a copy from before that goes then.
// Each change has jobs of its own, which a later change neither replaces nor moves: with changes that follow each other
// within the duration, one job that moved with them would leave the copies from before the first of them until the last.
internal sealed class MediaSettingsEvictionJob(MediaCache cache) : IJob<MediaSettingsEvictionPayload>
{
    public const string Type = "media.cache.settings-again";

    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromMinutes(5);

    public static IReadOnlyList<TimeSpan> DelaysFor(TimeSpan cacheDuration) =>
        cacheDuration <= FirstDelay - Margin ? [FirstDelay] : [FirstDelay, cacheDuration + Margin];

    public async Task ExecuteAsync(MediaSettingsEvictionPayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);

        await cache.EvictAsync(payload.Tags, context.CancellationToken);
    }
}

// The answer of the Delivery route, with the cache headers of a content read (4.10): an ETag that hashes the body, no
// Last-Modified, the Cache-Control of the Delivery API, shared only for a public asset read without credentials, and the
// Vary of content. The tags go on a copy the output cache keeps, beside the site's that core adds, and with the site's in
// the tag header when one is configured. The presets' tag is the library's, which is the asset's site and, when the
// sites share a library, not the site of the request. A response the output cache is about to store is sent whole even to a matching
// If-None-Match, so that the copy exists for the next request.
internal sealed class MediaDeliveryResponse(MediaDelivery delivered, Guid site, bool shared) : IResult
{
    public const string Vary = "Authorization, X-Api-Key, X-Cms-Site, X-Cms-Locale";

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var services = httpContext.RequestServices;
        var json = services.GetService<IOptions<JsonOptions>>()?.Value.SerializerOptions ?? JsonSerializerOptions.Web;
        var asset = delivered.Asset;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new DeliveredAsset(asset.Id, asset.FileName, asset.MimeType, asset.Size, asset.Width, asset.Height, asset.Title, asset.Locale, asset.Alt, asset.Caption, asset.Credit, asset.Tags, asset.FocalPoint, asset.IsPrivate, asset.CreatedAt, asset.UpdatedAt, delivered.Urls),
            json);
        var etag = new EntityTagHeaderValue($"\"{Base64Url.EncodeToString(SHA256.HashData(bytes).AsSpan(0, 16))}\"");

        var response = httpContext.Response;
        response.GetTypedHeaders().ETag = etag;
        var cacheControl = services.GetRequiredService<IOptions<DeliveryCacheControl>>().Value;
        response.Headers.CacheControl = shared ? cacheControl.Shared : cacheControl.Private;
        response.Headers.Vary = Vary;

        var cache = httpContext.Features.Get<IOutputCacheFeature>()?.Context;
        if (cache is { EnableOutputCaching: true })
        {
            cache.Tags.Add(MediaCache.Asset(asset.Id));
            cache.Tags.Add(MediaCache.Presets(asset.SiteId));
        }

        if (cacheControl.TagHeader is { } header)
        {
            response.Headers[header] = cacheControl.TagHeaderValue([MediaCache.Site(site), MediaCache.Asset(asset.Id), MediaCache.Presets(asset.SiteId)]);
        }

        if (cache is not { EnableOutputCaching: true, AllowCacheStorage: true } && Matches(httpContext.Request, etag))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength = bytes.Length;
        await response.Body.WriteAsync(bytes, httpContext.RequestAborted);
    }

    private static bool Matches(HttpRequest request, EntityTagHeaderValue etag) =>
        request.Headers.IfNoneMatch.Count > 0
        && EntityTagHeaderValue.TryParseList(request.Headers.IfNoneMatch, out var tags)
        && tags.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(etag, useStrongComparison: false));

    // What a client reads of an asset: no site, folder, checksum or the ids of the people who uploaded and changed it.
    internal sealed record DeliveredAsset(
        Guid Id,
        string FileName,
        string MimeType,
        long Size,
        int? Width,
        int? Height,
        string? Title,
        string Locale,
        string? Alt,
        string? Caption,
        string? Credit,
        IReadOnlyList<string> Tags,
        MediaFocalPoint? FocalPoint,
        bool IsPrivate,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        MediaUrls? Urls);
}
