using System.Globalization;
using FluentCMS.Client;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// One list of URLs for the index and every numbered file, so that a file the output cache does not hold reads nothing of
// its own. It is current as long as a small marker, put in the output cache store under the sitemap's tags, is there: the
// marker goes when the app evicts one of the tags or when its time ends. With no output cache, only the requests that
// arrive while a list is read share it.
internal sealed class SitemapSource(IServiceProvider services)
{
    // Long, since eviction by tag is what refreshes a sitemap.
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(6);

    public const string Tag = "sitemap";

    private readonly string key = $"FluentCMS.Rendering.Sitemap:{Guid.NewGuid():N}";
    private readonly Lock sync = new();
    private Task<Snapshot>? latest;

    internal sealed record Snapshot(IReadOnlyList<Sitemap.Url> Urls, byte[] Marker, DateTimeOffset Expires);

    public static string[] Tags(RenderingOptions options) => [Tag, .. options.Routes.All.Where(route => route.Sitemap).Select(route => route.Type)];

    public async Task<Snapshot> GetAsync(TimeSpan lifetime, CancellationToken cancellationToken)
    {
        Task<Snapshot>? seen;
        lock (sync)
        {
            seen = latest;
        }

        var stale = seen is null || (seen.IsCompleted && (!seen.IsCompletedSuccessfully || !await IsCurrentAsync(seen.Result, cancellationToken)));
        Task<Snapshot> task;
        lock (sync)
        {
            // Another request may have started the next read meanwhile. It runs on its own, since others wait for it too.
            if (stale && latest == seen)
            {
                latest = Task.Run(() => ReadAsync(lifetime), CancellationToken.None);
            }

            task = latest!;
        }

        return await task.WaitAsync(cancellationToken);
    }

    public async ValueTask<bool> IsCurrentAsync(Snapshot snapshot, CancellationToken cancellationToken) =>
        services.GetService<IOutputCacheStore>() is { } store
        && await store.GetAsync(key, cancellationToken) is { } marker
        && marker.AsSpan().SequenceEqual(snapshot.Marker);

    // Instances that share an output cache each read a list of their own, so one can have fewer files than the index another
    // of them put in the cache. Each file an index names is kept beside it, under the same tags, in an entry of its own and
    // for the whole lifetime of a list: another index can only add files or time, whichever of the two the cache ends with.
    public async ValueTask KeepIndexAsync(int files, RenderingOptions options, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        if (services.GetService<IOutputCacheStore>() is { } store)
        {
            var tags = Tags(options);
            for (var file = 1; file <= files; file++)
            {
                await store.SetAsync(FileKey(file), [1], tags, lifetime, cancellationToken);
            }
        }
    }

    public async ValueTask<bool> IsInCachedIndexAsync(int file, CancellationToken cancellationToken) =>
        services.GetService<IOutputCacheStore>() is { } store && await store.GetAsync(FileKey(file), cancellationToken) is not null;

    // The same for every instance of the app, unlike the key of a list's marker.
    private static string FileKey(int file) => string.Create(CultureInfo.InvariantCulture, $"FluentCMS.Rendering.Sitemap:File:{file}");

    private async Task<Snapshot> ReadAsync(TimeSpan lifetime)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var options = provider.GetRequiredService<IOptions<RenderingOptions>>().Value;
        var marker = Guid.NewGuid().ToByteArray();
        var expires = DateTimeOffset.UtcNow + lifetime;

        // Put before the read, so that an eviction during it leaves the list stale.
        if (provider.GetService<IOutputCacheStore>() is { } store)
        {
            await store.SetAsync(key, marker, Tags(options), lifetime, CancellationToken.None);
        }

        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Sitemap));
        var urls = await Sitemap.ReadAsync(provider.GetRequiredService<FluentCmsClient>(), options, logger, CancellationToken.None);
        return new Snapshot(urls, marker, expires);
    }
}
