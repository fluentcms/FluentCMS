using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using FluentCMS.Content;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Events;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.MultiSite.Tests.MultiSiteTesting;

namespace FluentCMS.Plugins.MultiSite.Tests;

// The map of host names is kept on each instance for 30 seconds. Two hosts on one database file are two instances: the
// one that writes drops its copy at once, and the other reads the change when its copy expires.
public sealed class HostMapTests : IAsyncLifetime
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluentcms-multi-site-db-");
    private readonly Instance _writer;
    private readonly Instance _other;

    public HostMapTests()
    {
        var file = Path.Combine(_directory.FullName, "cms.db");
        _writer = new Instance(file);
        _other = new Instance(file);
    }

    // One after the other, so that the first has applied the migrations when the second starts.
    public ValueTask InitializeAsync()
    {
        _ = _writer.Host.Services;
        _ = _other.Host.Services;
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync();
        await _other.DisposeAsync();
        try
        {
            _directory.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task AHostChangeIsSeenAtOnceByTheInstanceThatWroteItAndWithin30SecondsByAnother()
    {
        using var admin = await AdminAsync(_writer.Host);
        var site = await CreateSiteAsync(admin);
        var name = HostName();
        (await SiteOfAsync(_writer.Host, name)).ShouldBe(DefaultSite.Id);
        (await SiteOfAsync(_other.Host, name)).ShouldBe(DefaultSite.Id);

        await AddHostAsync(admin, site, name);

        (await SiteOfAsync(_writer.Host, name)).ShouldBe(site);
        (await SiteOfAsync(_other.Host, name)).ShouldBe(DefaultSite.Id);
        _other.Host.Time.Advance(SiteHostMap.CacheDuration - TimeSpan.FromSeconds(1));
        (await SiteOfAsync(_other.Host, name)).ShouldBe(DefaultSite.Id);
        _other.Host.Time.Advance(TimeSpan.FromSeconds(1));
        (await SiteOfAsync(_other.Host, name)).ShouldBe(site);

        await SendAsync(admin, HttpMethod.Delete, $"{SitesRoute}/{site}/hosts/{name}", expected: HttpStatusCode.NoContent);

        (await SiteOfAsync(_writer.Host, name)).ShouldBe(DefaultSite.Id);
        (await SiteOfAsync(_other.Host, name)).ShouldBe(site);
        _other.Host.Time.Advance(SiteHostMap.CacheDuration);
        (await SiteOfAsync(_other.Host, name)).ShouldBe(DefaultSite.Id);
    }

    [Fact]
    public async Task AHostChangeRaisesSiteUpdatedEventForItsSite()
    {
        using var admin = await AdminAsync(_writer.Host);
        var site = await CreateSiteAsync(admin);
        var slug = (await SendAsync(admin, HttpMethod.Get, $"{SitesRoute}/{site}"))!["slug"]!.GetValue<string>();
        var name = HostName();
        _writer.Updates.Clear();

        await AddHostAsync(admin, site, name);
        await SendAsync(admin, HttpMethod.Delete, $"{SitesRoute}/{site}/hosts/{name}", expected: HttpStatusCode.NoContent);

        _writer.Updates.Select(update => (update.SiteId, update.Slug, update.Source.SiteId)).ShouldBe([(site, slug, site), (site, slug, site)]);
    }

    // The handlers of a host change run inside its commit. Where the plugin is off in the site its own do not, and the host
    // names of the site resolve all the same, so the map is dropped before any handler, however long one takes.
    [Fact]
    public async Task AHostNameMovedToASiteWithoutThePluginReadsItsNewSiteWhileAHandlerOfTheChangeStillRuns()
    {
        using var admin = await AdminAsync(_writer.Host);
        var (from, to) = (await CreateSiteAsync(admin), await CreateSiteAsync(admin));
        var name = HostName();
        await AddHostAsync(admin, from, name);
        await DeleteLeavingTheHostsAsync(from);
        await SendAsync(admin, HttpMethod.Put, $"/api/management/v1/plugins/multi-site/sites/{to}", new { enabled = false });
        var map = _writer.Host.Services.GetRequiredService<SiteHostMap>();
        (await map.ResolveAsync(name, Token)).ShouldBe(new SiteId(from));
        _writer.Held.Site = to;

        var moving = AddHostAsync(admin, to, name);
        try
        {
            await _writer.Held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
            (await map.ResolveAsync(name, Token)).ShouldBe(new SiteId(to));
            (await SiteOfAsync(_writer.Host, name)).ShouldBe(to);
            moving.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            _writer.Held.Release.TrySetResult();
        }

        await moving;
    }

    // The activity handlers of a plugin belong to no plugin in the outbox, so its state in the site holds none back.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHostChangeHasItsActivityRowWhereThePluginIsOffBeforeItOrBeforeItsDelivery(bool before)
    {
        using var admin = await AdminAsync(_writer.Host);
        var site = await CreateSiteAsync(admin);
        var name = HostName();
        if (before)
        {
            await DisableAsync();
        }

        await AddHostAsync(admin, site, name);
        if (!before)
        {
            await DisableAsync();
        }

        (await ActivityAsync(_writer.Host, site)).Where(row => row.Hostname is not null).ShouldBe([("site.host-added", name, site)]);

        Task DisableAsync() => SendAsync(admin, HttpMethod.Put, $"/api/management/v1/plugins/multi-site/sites/{site}", new { enabled = false });
    }

    [Fact]
    public async Task AnotherHostNameCanBeChangedWhileAHandlerOfAHostChangeStillRuns()
    {
        using var admin = await AdminAsync(_writer.Host);
        var (first, second) = (await CreateSiteAsync(admin), await CreateSiteAsync(admin));
        _writer.Held.Site = first;

        var changing = AddHostAsync(admin, first, HostName());
        try
        {
            await _writer.Held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
            await AddHostAsync(admin, second, HostName()).WaitAsync(TimeSpan.FromSeconds(30), Token);
            changing.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            _writer.Held.Release.TrySetResult();
        }

        await changing;
    }

    // The handlers of a host change run as its transaction commits, so the map is dropped before the first of them.
    [Fact]
    public async Task AHandlerOfAHostChangeResolvesTheHostNameByTheNewRows()
    {
        using var admin = await AdminAsync(_writer.Host);
        var site = await CreateSiteAsync(admin);
        var name = HostName();
        (await SiteOfAsync(_writer.Host, name)).ShouldBe(DefaultSite.Id);
        _writer.Resolutions.Host = name;

        await AddHostAsync(admin, site, name);
        await SendAsync(admin, HttpMethod.Delete, $"{SitesRoute}/{site}/hosts/{name}", expected: HttpStatusCode.NoContent);

        _writer.Resolutions.Sites.ShouldBe([new SiteId(site), null]);
    }

    // A site that was deleted without its hosts being removed, as when the instance stops in between: its host name reads
    // the default site, and another site may take the name, which is seen as any host change is, whatever the instances
    // keep of the site that is gone.
    [Fact]
    public async Task AHostNameLeftBehindByADeletedSiteReadsTheDefaultSiteAndIsFreeForAnother()
    {
        using var admin = await AdminAsync(_writer.Host);
        var site = await CreateSiteAsync(admin);
        var name = HostName();
        await AddHostAsync(admin, site, name);
        await DeleteLeavingTheHostsAsync(site);

        (await SiteOfAsync(_writer.Host, name)).ShouldBe(DefaultSite.Id);
        (await SiteOfAsync(_other.Host, name)).ShouldBe(DefaultSite.Id);

        var other = await CreateSiteAsync(admin);
        await AddHostAsync(admin, other, name);
        (await SiteOfAsync(_writer.Host, name)).ShouldBe(other);
        (await SiteOfAsync(_other.Host, name)).ShouldBe(DefaultSite.Id);
        _other.Host.Time.Advance(SiteHostMap.CacheDuration);
        (await SiteOfAsync(_other.Host, name)).ShouldBe(other);
    }

    // That the site of a host name is gone is kept as long as that a site exists would be, on every instance, so a request
    // on such a host name reads no site until then.
    [Fact]
    public async Task AHostNameLeftBehindByADeletedSiteReadsNoSiteWhileItsAbsenceIsKept()
    {
        using var admin = await AdminAsync(_writer.Host);
        var site = await CreateSiteAsync(admin);
        var name = HostName();
        await AddHostAsync(admin, site, name);
        await DeleteLeavingTheHostsAsync(site);

        foreach (var instance in new[] { _writer, _other })
        {
            (await instance.SiteReads.CountAsync(() => SiteOfAsync(instance.Host, name))).ShouldBeGreaterThan(0);
            (await instance.SiteReads.CountAsync(() => SiteOfAsync(instance.Host, name))).ShouldBe(0);
            instance.Host.Time.Advance(SiteCache.CacheDuration - TimeSpan.FromSeconds(1));
            (await instance.SiteReads.CountAsync(() => SiteOfAsync(instance.Host, name))).ShouldBe(0);
            instance.Host.Time.Advance(TimeSpan.FromSeconds(1));
            (await instance.SiteReads.CountAsync(() => SiteOfAsync(instance.Host, name))).ShouldBeGreaterThan(0);
        }
    }

    // A key, a header or a parameter can name any id, so that one names no site is never kept: each request reads the site
    // again, and the cache holds nothing for the id.
    [Theory]
    [InlineData("apiKey")]
    [InlineData("X-Cms-Site")]
    [InlineData("site")]
    public async Task AMissingSiteNamedByAKeyAHeaderOrAParameterIsReadEveryTimeAndNotKept(string source)
    {
        var missing = Guid.CreateVersion7();
        var request = source switch
        {
            "apiKey" => new SiteRequest { ApiKeySite = new SiteId(missing) },
            "X-Cms-Site" => new SiteRequest { Header = missing.ToString() },
            _ => new SiteRequest { Parameter = missing.ToString() },
        };

        for (var i = 0; i < 2; i++)
        {
            var reads = await _writer.SiteReads.CountAsync(async () =>
            {
                var error = (await Should.ThrowAsync<ValidationException>(() => ResolveAsync(_writer.Host, request))).Errors.ShouldHaveSingleItem();
                (error.Path, error.Code).ShouldBe((source, "FCMS2301"));
            });
            reads.ShouldBeGreaterThan(0);
        }

        _writer.Host.Services.GetRequiredService<SiteCache>().TryGet<bool>(SiteCache.SiteKey(missing), out _).ShouldBeFalse();
    }

    // A host in the stored form is found as it is, and one that no site has is found in that form to be no one's, so
    // neither puts anything on the heap once the map is read. Unoptimised code keeps the async state machines on the heap.
    [Fact]
    public async Task AHostNameInTheStoredFormIsLookedUpWithoutAllocating()
    {
        Assert.SkipWhen(
            typeof(SiteHostMap).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled == true,
            "The plugin is built without optimisation, whose async state machines are classes and allocate.");

        using var admin = await AdminAsync(_writer.Host);
        var site = new SiteId(await CreateSiteAsync(admin));
        var name = HostName();
        var unknown = HostName();
        await AddHostAsync(admin, site.Value, name);
        var map = _writer.Host.Services.GetRequiredService<SiteHostMap>();
        var token = Token;
        (await map.ResolveAsync(name, token)).ShouldBe(site);
        Lookups(map, site, name, unknown, token).ShouldBeTrue();

        var before = GC.GetAllocatedBytesForCurrentThread();
        var found = Lookups(map, site, name, unknown, token);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        found.ShouldBeTrue();
        allocated.ShouldBe(0);

        static bool Lookups(SiteHostMap map, SiteId site, string name, string unknown, CancellationToken token)
        {
            var found = true;
            for (var i = 0; i < 100; i++)
            {
                var known = map.ResolveAsync(name, token);
                var none = map.ResolveAsync(unknown, token);
                found &= known.IsCompletedSuccessfully && known.Result == site && none.IsCompletedSuccessfully && none.Result is null;
            }

            return found;
        }
    }

    // #3306: the requests that find the map expired at once share one read of the host names.
    [Fact]
    public async Task RequestsThatFindTheMapExpiredAtOnceReadItOnce()
    {
        var map = _other.Host.Services.GetRequiredService<SiteHostMap>();
        var name = HostName();
        (await map.ResolveAsync(name, Token)).ShouldBeNull();

        _other.Host.Time.Advance(SiteHostMap.CacheDuration);
        _other.HostReads.Hold();

        // A call returns once it has joined the read under way or begun its own, so all twenty have found the map expired
        // before the read is let go.
        var requests = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Factory.StartNew(
            () => map.ResolveAsync(name, Token).AsTask(),
            Token,
            TaskCreationOptions.None,
            TaskScheduler.Default))).WaitAsync(TimeSpan.FromSeconds(30), Token);
        _other.HostReads.Release();

        (await Task.WhenAll(requests)).ShouldAllBe(site => site == null);
        _other.HostReads.Count.ShouldBe(1);
    }

    private async Task DeleteLeavingTheHostsAsync(Guid site)
    {
        await using var scope = _writer.Host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SiteManager>().DeleteAsync(site, Token);
    }

    private static Task<Guid> SiteOfAsync(FluentCmsTestHost host, string hostname) => ResolveAsync(host, new SiteRequest { Host = hostname });

    private static async Task<Guid> ResolveAsync(FluentCmsTestHost host, SiteRequest request)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ISiteResolver>().ResolveAsync(request, Token)).Value;
    }

    private sealed class Instance : MultiSiteHost
    {
        public Instance(string file)
            : base(file)
        {
            Host.WithServices(services => services.AddSingleton(Updates).AddSingleton(Resolutions).AddSingleton(Held)).Configure(cms =>
            {
                cms.Events.Handlers.Timeout = TimeSpan.FromMinutes(2);
                cms.Events.AddHandler<SiteUpdatedEvent, Holder>();
                cms.Events.AddHandler<SiteUpdatedEvent, Recorder>();
                cms.Events.AddHandler<SiteUpdatedEvent, Resolver>();
                cms.Services.ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(SiteReads));
                cms.Services.ConfigureDbContext<PluginDbContext<MultiSitePlugin>>(options => options.AddInterceptors(HostReads));
            });
        }

        public List<SiteUpdatedEvent> Updates { get; } = [];

        public Resolutions Resolutions { get; } = new();

        public Held Held { get; } = new();

        public SiteReads SiteReads { get; } = new();

        public HeldReads HostReads { get; } = new("cms_multi_site_host");
    }

    // The commands of core's context that read cms_site, counted for one call and none that runs beside it.
    private sealed class SiteReads : DbCommandInterceptor
    {
        private readonly AsyncLocal<StrongBox<int>?> _reads = new();

        public async Task<int> CountAsync(Func<Task> call)
        {
            var reads = new StrongBox<int>();
            _reads.Value = reads;
            await call();
            return Volatile.Read(ref reads.Value);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        private void Count(DbCommand command)
        {
            if (_reads.Value is { } reads && command.CommandText.Contains("\"cms_site\"", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref reads.Value);
            }
        }
    }

    private sealed class Recorder(List<SiteUpdatedEvent> updates) : IEventHandler<SiteUpdatedEvent>
    {
        public ValueTask HandleAsync(SiteUpdatedEvent message, CancellationToken cancellationToken)
        {
            updates.Add(message);
            return ValueTask.CompletedTask;
        }
    }

    // A handler of the changes to one site that runs until the test releases it.
    private sealed class Held
    {
        public Guid? Site { get; set; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Holder(Held held) : IEventHandler<SiteUpdatedEvent>
    {
        public async ValueTask HandleAsync(SiteUpdatedEvent message, CancellationToken cancellationToken)
        {
            if (message.SiteId == held.Site)
            {
                held.Entered.TrySetResult();
                await held.Release.Task.WaitAsync(cancellationToken);
            }
        }
    }

    // The site of a host name as each handler of a host change finds it.
    private sealed class Resolutions
    {
        public string? Host { get; set; }

        public List<SiteId?> Sites { get; } = [];
    }

    private sealed class Resolver(Resolutions resolutions, SiteHostMap map) : IEventHandler<SiteUpdatedEvent>
    {
        public async ValueTask HandleAsync(SiteUpdatedEvent message, CancellationToken cancellationToken)
        {
            if (resolutions.Host is { } host)
            {
                resolutions.Sites.Add(await map.ResolveAsync(host, cancellationToken));
            }
        }
    }

    // Counts the reads of one table once held, also those that come after the release, and keeps each waiting until
    // released, so that whatever reads it while one read is under way is seen.
    private sealed class HeldReads(string table) : DbCommandInterceptor
    {
        private TaskCompletionSource? _release;
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Hold()
        {
            _count = 0;
            _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Release() => Volatile.Read(ref _release)?.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _release) is { } release && command.CommandText.Contains(table, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
                await release.Task;
            }

            return result;
        }
    }
}
