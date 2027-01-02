using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Events;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Data.Tests.Jobs;
using FluentCMS.Data.Tests.Migrations;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Data.Tests.Sites;
using FluentCMS.Events;
using FluentCMS.Jobs;
using FluentCMS.Media;
using FluentCMS.Plugins;
using FluentCMS.Plugins.Mcp;
using FluentCMS.Plugins.Media;
using FluentCMS.Plugins.MultiSite;
using FluentCMS.Plugins.Webhooks;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Events;

// ADR 0018: each write of the media, webhooks, MCP and multi-site plugins that raises an event stages it in its
// transaction, so a host that stops right after the commit still delivers it, and a write that does not commit tells nobody.
public sealed class PluginWriteEventTests : IAsyncLifetime
{
    private const string Hook = "https://93.184.215.14/hook";

    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABAAAAAJCAIAAAC0SDtlAAAAFElEQVR42mPQztlAEmIY1TAoNAAALmO38Z6fgBcAAAAASUVORK5CYII=");

    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly DirectoryInfo _media = Directory.CreateTempSubdirectory("fluentcms-data-media-");
    private readonly Seen _seen = new();
    private readonly JobFaults _faults = new();
    private readonly CommitGate _gate;
    private readonly IHost _host;

    public PluginWriteEventTests()
    {
        _gate = new CommitGate(_faults);
        _host = NewHost();
    }

    // The writes of each plugin, and the events each raises. A write of more than one commit raises one with each.
    private static readonly Dictionary<string, (string Write, string[] Events)[]> Writes = new()
    {
        ["media"] =
        [
            ("media.upload", [nameof(MediaAssetUploadedEvent)]),
            ("media.import", [nameof(MediaAssetUploadedEvent)]),
            ("media.update", [nameof(MediaAssetUpdatedEvent)]),
            ("media.move", [nameof(MediaAssetMovedEvent)]),
            ("media.replace", [nameof(MediaAssetReplacedEvent)]),
            ("media.delete", [nameof(MediaAssetDeletedEvent)]),
            ("media.preset.add", [nameof(MediaPresetsChanged)]),
            ("media.preset.change", [nameof(MediaPresetsChanged)]),
            ("media.preset.delete", [nameof(MediaPresetsChanged)]),
        ],
        ["webhooks"] =
        [
            ("webhooks.create", [nameof(WebhookCreatedEvent)]),
            ("webhooks.update", [nameof(WebhookUpdatedEvent)]),
            ("webhooks.disable", [nameof(WebhookUpdatedEvent)]),
            ("webhooks.delete", [nameof(WebhookDeletedEvent)]),
            ("webhooks.dead", [nameof(WebhookDeadEvent)]),
            ("webhooks.failing", [nameof(WebhookDeadEvent), nameof(WebhookDisabledEvent)]),
        ],
        ["mcp"] =
        [
            ("mcp.instruction.add", [nameof(McpInstructionSavedEvent)]),
            ("mcp.instruction.change", [nameof(McpInstructionSavedEvent)]),
            ("mcp.instruction.delete", [nameof(McpInstructionDeletedEvent)]),
            ("mcp.prompt.create", [nameof(McpPromptCreatedEvent)]),
            ("mcp.prompt.update", [nameof(McpPromptUpdatedEvent)]),
            ("mcp.prompt.delete", [nameof(McpPromptDeletedEvent)]),
        ],
        ["multi-site"] =
        [
            ("sites.host.add", [nameof(SiteUpdatedEvent)]),
            ("sites.host.update", [nameof(SiteUpdatedEvent)]),
            ("sites.host.remove", [nameof(SiteUpdatedEvent)]),
        ],
    };

    public static TheoryData<string> Plugins => [.. Writes.Keys];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);

    public ValueTask DisposeAsync()
    {
        _host.Dispose();
        _database.Dispose();
        _media.Delete(recursive: true);
        return ValueTask.CompletedTask;
    }

    // One database and two hosts for the writes of a plugin, since a start costs more than all of them.
    [Theory]
    [MemberData(nameof(Plugins))]
    public async Task AStopRightAfterTheCommitLeavesTheEventForAnotherHost(string plugin)
    {
        using var other = NewHost();
        foreach (var (write, events) in Writes[plugin])
        {
            var run = await PreparedAsync(write);

            // Nobody hears how the write ends, since its process is gone.
            _gate.StopAfter = events.Length;
            _ = await Record.ExceptionAsync(run);
            _gate.StopAfter.ShouldBe(0, write);
            _faults.Recover();
            _seen.Deliveries.ShouldBeEmpty(write);
            var told = _seen.Events.Select(message => message.EventId).ToList();
            _seen.Events.Clear();

            (await other.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token)).ShouldBeTrue(write);
            await DrainAsync(other);

            _seen.Events.Select(message => message.GetType().Name).ShouldBe(events, write);
            _seen.Events.Select(message => message.EventId).ShouldBe(told, write);
            _seen.Events.ShouldAllBe(message => message.Source.SiteId == DefaultSite.Id, write);
        }
    }

    // Multi-site did so before its events were staged, too: this keeps it so.
    [Theory]
    [MemberData(nameof(Plugins))]
    public async Task AWriteThatDoesNotCommitChangesNothingAndTellsNobody(string plugin)
    {
        foreach (var (write, events) in Writes[plugin])
        {
            var run = await PreparedAsync(write);

            // Of two commits the first, of the delivery, stands.
            var deliveries = events.Length == 1;
            var stored = await StoredAsync(deliveries);

            _gate.RefuseAt = events.Length;
            _ = await Record.ExceptionAsync(run);
            _gate.RefuseAt.ShouldBe(0, write);
            (await StoredAsync(deliveries)).ShouldBe(stored, write);
            await _host.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token);
            await DrainAsync(_host);

            string[] before = events[..^1];
            _seen.Events.Select(message => message.GetType().Name).ShouldBe([.. before, .. before], write);
        }
    }

    // The row that names the host is written from an event of the plugin's own, staged beside that of the site.
    [Fact]
    public async Task AHostChangeHasItsActivityRowWhenItCommitsAndOnlyThen()
    {
        using var other = NewHost();
        Dictionary<string, string> actions = new() { ["sites.host.add"] = "site.host-added", ["sites.host.update"] = "site.host-updated", ["sites.host.remove"] = "site.host-removed" };
        foreach (var (write, action) in actions)
        {
            var run = await PreparedAsync(write);
            var before = await HostRowsAsync();
            _gate.RefuseAt = 1;
            _ = await Record.ExceptionAsync(run);
            _gate.RefuseAt.ShouldBe(0, write);
            await _host.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token);
            await DrainAsync(_host);
            (await HostRowsAsync()).Count.ShouldBe(before.Count, write);

            run = await PreparedAsync(write);
            var known = (await HostRowsAsync()).Select(row => row.Id).ToHashSet();
            _gate.StopAfter = 1;
            _ = await Record.ExceptionAsync(run);
            _gate.StopAfter.ShouldBe(0, write);
            _faults.Recover();
            await other.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token);
            await DrainAsync(other);

            var row = (await HostRowsAsync()).Where(row => !known.Contains(row.Id)).ShouldHaveSingleItem(write);
            row.Action.ShouldBe(action);
            (row.SiteId, row.TargetType, row.TargetId, row.TargetLabel, row.Origin).ShouldBe((DefaultSite.Id, "site", DefaultSite.Id.ToString("D"), DefaultSite.Slug, Origin.Job));
            JsonNode.Parse(row.Details!)!["hostname"]!.GetValue<string>().ShouldEndWith(".example.com");
        }
    }

    private async Task<List<ActivityRow>> HostRowsAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<ActivityRow>().AsNoTracking().Where(row => row.Action.StartsWith("site.host-")).ToListAsync(Token);
    }

    // Every row the writes may add, change or remove.
    private async Task<List<string>> StoredAsync(bool deliveries)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        List<string> rows = [];
        await ReadAsync<MediaPlugin, Asset>();
        await ReadAsync<MediaPlugin, Preset>();
        await ReadAsync<WebhooksPlugin, Webhook>();
        await ReadAsync<McpPlugin, McpInstruction>();
        await ReadAsync<McpPlugin, McpPrompt>();
        await ReadAsync<MultiSitePlugin, SiteHost>();
        if (deliveries)
        {
            await ReadAsync<WebhooksPlugin, WebhookDelivery>();
        }

        rows.Sort(StringComparer.Ordinal);
        return rows;

        async Task ReadAsync<TPlugin, TRow>()
            where TPlugin : class, IPlugin
            where TRow : class =>
            rows.AddRange((await scope.ServiceProvider.GetRequiredService<PluginDbContext<TPlugin>>().Set<TRow>().AsNoTracking().ToListAsync(Token)).Select(row => $"{typeof(TRow).Name} {JsonSerializer.Serialize(row)}"));
    }

    // What the write needs is there and heard of, and nothing else is left to deliver.
    private async Task<Func<Task>> PreparedAsync(string write)
    {
        var run = await PrepareAsync(write);
        await DrainAsync(_host);
        _seen.Events.Clear();
        _seen.Deliveries.Clear();
        return run;
    }

    private async Task<Func<Task>> PrepareAsync(string write)
    {
        var (site, name) = (DefaultSite.Id, $"n-{Guid.NewGuid():N}");
        switch (write)
        {
            case "media.upload":
                return () => RunAsync<MediaService>(media => media.UploadAsync(Upload(), Token));
            case "media.import":
                return () => RunAsync<MediaTransfer>(transfer => transfer.ImportAsync(AssetPackage(), Token));
            case "media.update":
            {
                var id = await AssetAsync();
                return () => RunAsync<MediaService>(media => media.UpdateAsync(id, new MediaAssetChanges { Title = "Dot" }, Token));
            }

            case "media.move":
            {
                var (id, folder) = (await AssetAsync(), Guid.Empty);
                await RunAsync<MediaService>(async media => folder = (await media.CreateFolderAsync(name, null, Token)).Id);
                return () => RunAsync<MediaService>(media => media.MoveAsync(id, folder, Token));
            }

            case "media.replace":
            {
                var id = await AssetAsync();
                return () => RunAsync<MediaService>(media => media.ReplaceAsync(id, new MediaUploadFile("dot.png", new MemoryStream(Png)), Token));
            }

            case "media.delete":
            {
                var id = await AssetAsync();
                return () => RunAsync<MediaService>(media => media.DeleteAsync(id, force: false, expectedVersion: null, Token));
            }

            case "media.preset.add":
                return () => PresetAsync(name, 100);
            case "media.preset.change":
                await PresetAsync(name, 100);
                return () => PresetAsync(name, 200);
            case "media.preset.delete":
                await PresetAsync(name, 100);
                return () => RunAsync<MediaService>(media => media.DeletePresetAsync(name, Token));

            case "webhooks.create":
                return () => RunAsync<WebhookService>(webhooks => webhooks.CreateAsync(Webhook($"n-{Guid.NewGuid():N}"), Token));
            case "webhooks.update":
            {
                var id = await WebhookAsync();
                return () => RunAsync<WebhookService>(webhooks => webhooks.UpdateAsync(id, Webhook(name), 1, Token));
            }

            case "webhooks.disable":
            {
                var id = await WebhookAsync();
                return () => RunAsync<WebhookService>(webhooks => webhooks.SetEnabledAsync(id, enabled: false, expectedVersion: null, Token));
            }

            case "webhooks.delete":
            {
                var id = await WebhookAsync();
                return () => RunAsync<WebhookService>(webhooks => webhooks.DeleteAsync(id, Token));
            }

            case "webhooks.dead":
                return await AbandonedAsync(TimeSpan.FromHours(1));
            case "webhooks.failing":
                return await AbandonedAsync(TimeSpan.FromDays(3));

            case "mcp.instruction.add":
                await NoInstructionAsync();
                return () => InstructionAsync("Titles are sentence case.", 0);
            case "mcp.instruction.change":
                await NoInstructionAsync();
                await InstructionAsync("Titles are sentence case.", 0);
                return () => InstructionAsync("Titles are short.", 1);
            case "mcp.instruction.delete":
                await NoInstructionAsync();
                await InstructionAsync("Titles are sentence case.", 0);
                return () => RunAsync<McpInstructionService>(instructions => instructions.DeleteAsync(null, null, Token));
            case "mcp.prompt.create":
                return () => RunAsync<McpPromptService>(prompts => prompts.CreateAsync(Prompt($"n-{Guid.NewGuid():N}"), Token));
            case "mcp.prompt.update":
            {
                var id = await PromptAsync();
                return () => RunAsync<McpPromptService>(prompts => prompts.UpdateAsync(id, Prompt(name), 1, Token));
            }

            case "mcp.prompt.delete":
            {
                var id = await PromptAsync();
                return () => RunAsync<McpPromptService>(prompts => prompts.DeleteAsync(id, null, Token));
            }

            case "sites.host.add":
                return () => HostAsync($"www.{name}.example.com");
            case "sites.host.update":
                await HostAsync($"www.{name}.example.com");
                await HostAsync($"{name}.example.com");
                return () => RunAsync<SiteHostService>(hosts => hosts.UpdateAsync(site, $"{name}.example.com", new SiteHostChange(true), Token));
            case "sites.host.remove":
                await HostAsync($"www.{name}.example.com");
                await HostAsync($"{name}.example.com");
                return () => RunAsync<SiteHostService>(hosts => hosts.RemoveAsync(site, $"{name}.example.com", Token));
            default:
                throw new ArgumentOutOfRangeException(nameof(write), write, "No such write.");
        }
    }

    private static MediaUpload Upload() => new(null, [new MediaUploadFile("dot.png", new MemoryStream(Png))]);

    private async Task<Guid> AssetAsync()
    {
        var id = Guid.Empty;
        await RunAsync<MediaService>(async media => id = (await media.UploadAsync(Upload(), Token))[0].Id);
        return id;
    }

    private static PluginSiteHoldTests.Package AssetPackage()
    {
        var (asset, now) = (Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        var file = $"files/{asset:N}/original.png";
        return new PluginSiteHoldTests.Package(new SiteId(DefaultSite.Id), new Dictionary<string, byte[]>
        {
            ["assets.jsonl"] = Encoding.UTF8.GetBytes($$"""{"id":"{{asset}}","fileName":"dot.png","mimeType":"image/png","size":{{Png.Length}},"checksum":"{{Convert.ToHexStringLower(SHA256.HashData(Png))}}","alt":{},"caption":{},"tags":[],"createdAt":"{{now:O}}","createdBy":"{{Guid.Empty}}","updatedAt":"{{now:O}}","updatedBy":"{{Guid.Empty}}","file":"{{file}}"}""" + "\n"),
            [file] = Png,
        });
    }

    private Task PresetAsync(string name, int width) => RunAsync<MediaService>(media => media.SetPresetAsync(name, new MediaImageOptions { Width = width }, Token));

    private static WebhookRequest Webhook(string name) => new(name, Hook, ["content.published"], null, null, null, null);

    private async Task<Guid> WebhookAsync()
    {
        var id = Guid.Empty;
        await RunAsync<WebhookService>(async webhooks => id = (await webhooks.CreateAsync(Webhook($"n-{Guid.NewGuid():N}"), Token)).Id);
        return id;
    }

    // The last attempt of a delivery, claimed the time given ago by a worker that stopped before it recorded the result. The
    // job finds it abandoned and records the delivery dead, without sending anything.
    private async Task<Func<Task>> AbandonedAsync(TimeSpan ago)
    {
        var (webhook, claimed) = (Guid.CreateVersion7(), DateTimeOffset.UtcNow - ago);
        var attempt = new WebhookAttempt(webhook, Guid.CreateVersion7(), Guid.CreateVersion7(), "content.published", WebhookDeliveryJob.Retries.Count + 1, Manual: false, "{}");
        await RunAsync<PluginDbContext<WebhooksPlugin>>(async database =>
        {
            database.Add(new Webhook { Id = webhook, SiteId = DefaultSite.Id, Name = $"n-{webhook:N}", Url = Hook, Secret = "protected", Enabled = true, CreatedAt = claimed, UpdatedAt = claimed });
            await database.SaveChangesAsync(Token);
            database.Add(new WebhookDelivery
            {
                Id = Guid.CreateVersion7(),
                DeliveryId = attempt.DeliveryId,
                WebhookId = webhook,
                EventId = attempt.EventId,
                Event = attempt.Event,
                Attempt = attempt.Attempt,
                State = DeliveryStates.Pending,
                RequestBody = attempt.Body,
                CreatedAt = claimed,
            });
            await database.SaveChangesAsync(Token);
        });

        var operation = new OperationContext(Principal.System, Origin.Job, new SiteId(DefaultSite.Id), "en", null, "test", DateTimeOffset.UtcNow);
        return () => RunAsync<WebhookDeliveryJob>(job => job.ExecuteAsync(attempt, new JobContext(Guid.CreateVersion7(), WebhookDeliveryJob.Type, WebhookDeliveryJob.Queue, 1, 1, operation, Token)));
    }

    // The site has one text for every type, so what the write before left goes first.
    private Task NoInstructionAsync() => RunAsync<PluginDbContext<McpPlugin>>(database => database.Set<McpInstruction>().ExecuteDeleteAsync(Token));

    private Task InstructionAsync(string text, int version) => RunAsync<McpInstructionService>(instructions => instructions.SaveAsync(null, new McpInstructionRequest(text), version, Token));

    private static McpPromptRequest Prompt(string name) => new(name, null, null, null, "Sum it up.");

    private async Task<Guid> PromptAsync()
    {
        var id = Guid.Empty;
        await RunAsync<McpPromptService>(async prompts => id = (await prompts.CreateAsync(Prompt($"n-{Guid.NewGuid():N}"), Token)).Id);
        return id;
    }

    private Task HostAsync(string name) => RunAsync<SiteHostService>(hosts => hosts.AddAsync(DefaultSite.Id, new SiteHostRequest(name, null), Token));

    private async Task RunAsync<TService>(Func<TService, Task> work)
        where TService : class
    {
        await using var scope = _host.Services.CreateAsyncScope();
        using var system = SystemOperation.Begin(scope.ServiceProvider.GetRequiredService<IOperationContextAccessor>(), scope.ServiceProvider.GetRequiredService<TimeProvider>(), Origin.Job, new SiteId(DefaultSite.Id));
        await work(ActivatorUtilities.GetServiceOrCreateInstance<TService>(scope.ServiceProvider));
    }

    private static async Task DrainAsync(IHost host)
    {
        while (await host.Services.GetRequiredService<OutboxDrainer>().DrainAsync(Token) > 0)
        {
        }
    }

    private IHost NewHost() => _database.CreateHost(
        ArticleSchemas.Titled,
        "Production",
        GeneratedMigrations.CompileFirst(ArticleSchemas.Titled),
        new Dictionary<string, string?> { ["FluentCms:Media:Local:Root"] = _media.FullName, ["FluentCms:Webhooks:DisableAfter"] = "1.00:00:00" },
        configure: cms =>
        {
            cms.Services.AddSingleton(_seen);
            cms.Activity.Enabled = true;
            cms.Events.Handlers.Timeout = TimeSpan.FromMinutes(1);
            AddPlugin<MediaPlugin>(cms);
            AddPlugin<WebhooksPlugin>(cms);
            AddPlugin<McpPlugin>(cms);
            AddPlugin<MultiSitePlugin>(cms);
            Listen<MediaAssetUploadedEvent>(cms);
            Listen<MediaAssetUpdatedEvent>(cms);
            Listen<MediaAssetMovedEvent>(cms);
            Listen<MediaAssetReplacedEvent>(cms);
            Listen<MediaAssetDeletedEvent>(cms);
            Listen<MediaPresetsChanged>(cms);
            Listen<WebhookCreatedEvent>(cms);
            Listen<WebhookUpdatedEvent>(cms);
            Listen<WebhookDeletedEvent>(cms);
            Listen<WebhookDeadEvent>(cms);
            Listen<WebhookDisabledEvent>(cms);
            Listen<McpInstructionSavedEvent>(cms);
            Listen<McpInstructionDeletedEvent>(cms);
            Listen<McpPromptCreatedEvent>(cms);
            Listen<McpPromptUpdatedEvent>(cms);
            Listen<McpPromptDeletedEvent>(cms);
            Listen<SiteUpdatedEvent>(cms);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(_faults));
        });

    // A process that is gone reaches neither the system tables nor the plugin's.
    private void AddPlugin<TPlugin>(FluentCmsBuilder cms)
        where TPlugin : class, IPlugin, new()
    {
        cms.AddPlugin<TPlugin>();
        cms.Services.ConfigureDbContext<PluginDbContext<TPlugin>>(options => options.AddInterceptors(_gate, _faults));
    }

    private static void Listen<TEvent>(FluentCmsBuilder cms)
        where TEvent : CmsEvent
    {
        cms.Events.AddHandler<TEvent, Told<TEvent>>();
        cms.Events.AddOutboxHandler<TEvent, Delivered<TEvent>>($"test.{typeof(TEvent).Name}");
    }

    private sealed class Told<TEvent>(Seen seen) : IEventHandler<TEvent>
        where TEvent : CmsEvent
    {
        public ValueTask HandleAsync(TEvent message, CancellationToken cancellationToken) => seen.HeardAsync("told", message, null, cancellationToken);
    }

    private sealed class Delivered<TEvent>(Seen seen) : IOutboxEventHandler<TEvent>
        where TEvent : CmsEvent
    {
        public ValueTask HandleAsync(TEvent message, EventDelivery delivery, CancellationToken cancellationToken) => seen.HeardAsync("delivered", message, delivery, cancellationToken);
    }

    // Stops the process right after the nth commit of a plugin's transaction from now, or refuses the nth; zero once it has.
    private sealed class CommitGate(JobFaults faults) : DbTransactionInterceptor
    {
        public int StopAfter { get; set; }

        public int RefuseAt { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            RefuseAt > 0 && --RefuseAt == 0 ? throw new InvalidOperationException("The commit is refused.") : ValueTask.FromResult(result);

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (StopAfter > 0 && --StopAfter == 0)
            {
                faults.FailEverything();
            }

            return Task.CompletedTask;
        }
    }
}
