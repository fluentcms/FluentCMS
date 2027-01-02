using System.Globalization;
using FluentCMS.Client;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// One list of URLs for the index and every numbered file, so that a file the output cache does not hold reads nothing of
// its own. It is current until its time ends, as long as a small marker, put in the output cache store under the sitemap's
// tags, is there: the marker goes when the app evicts one of the tags. With no output cache, only the requests that
// arrive while a list is read share it.
internal sealed class SitemapSource(IServiceProvider services)
{
    // Long, since eviction by tag is what refreshes a sitemap.
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(6);

    // For a list that leaves out an entry for what its route made of it. The mend may be a new version of the app, which
    // evicts nothing. A list that still leaves out the same entries lasts as long as they have been left out, so that one
    // that nobody mends does not have a large site read again and again.
    public static readonly TimeSpan IncompleteLifetime = TimeSpan.FromMinutes(5);

    public const string Tag = "sitemap";

    private readonly string key = $"FluentCMS.Rendering.Sitemap:{Guid.NewGuid():N}";
    private readonly TimeProvider clock = services.GetRequiredService<TimeProvider>();
    private readonly Lock sync = new();
    private Task<Snapshot>? latest;

    // The entries the last list left out, and since when it was these or more. Only a read uses it, and one runs at a time.
    private (DateTimeOffset Since, IReadOnlySet<Guid> Entries)? leftOut;

    internal sealed record Snapshot(IReadOnlyList<Sitemap.Url> Urls, byte[] Marker, DateTimeOffset Expires)
    {
        // Carried by the answers made from this list and by nothing else.
        public string Tag { get; } = $"{SitemapSource.Tag}:{Convert.ToHexStringLower(Marker)}";
    }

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

    public TimeSpan Remaining(Snapshot snapshot) => snapshot.Expires - clock.GetUtcNow();

    public async ValueTask<bool> IsCurrentAsync(Snapshot snapshot, CancellationToken cancellationToken) =>
        Remaining(snapshot) > TimeSpan.Zero
        && services.GetService<IOutputCacheStore>() is { } store
        && await store.GetAsync(key, cancellationToken) is { } marker
        && marker.AsSpan().SequenceEqual(snapshot.Marker);

    // The output cache stores an answer after the last check of its list, so an eviction between the two misses it.
    public async Task EvictIfStaleAsync(Snapshot snapshot)
    {
        if (services.GetService<IOutputCacheStore>() is { } store && !await IsCurrentAsync(snapshot, CancellationToken.None))
        {
            await store.EvictByTagAsync(snapshot.Tag, CancellationToken.None);
        }
    }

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
        var expires = clock.GetUtcNow() + lifetime;

        // Put before the read, so that an eviction during it leaves the list stale.
        if (provider.GetService<IOutputCacheStore>() is { } store)
        {
            await store.SetAsync(key, marker, Tags(options), lifetime, CancellationToken.None);
        }

        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Sitemap));
        var (urls, missing) = await Sitemap.ReadAsync(
            provider.GetRequiredService<FluentCmsClient>(), options, provider.GetRequiredService<WarnedFailures>(), logger, CancellationToken.None);
        if (missing.Count == 0)
        {
            leftOut = null;
            return new Snapshot(urls, marker, expires);
        }

        var now = clock.GetUtcNow();
        var since = leftOut is { } before && missing.IsSubsetOf(before.Entries) ? before.Since : now;
        leftOut = (since, missing);
        var soon = now + (now - since > IncompleteLifetime ? now - since : IncompleteLifetime);
        return new Snapshot(urls, marker, expires < soon ? expires : soon);
    }
}
