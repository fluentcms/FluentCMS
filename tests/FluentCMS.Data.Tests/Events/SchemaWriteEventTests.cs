using System.Data.Common;
using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Events;
using FluentCMS.Core.Plugins;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Jobs;
using FluentCMS.Data.Tests.Migrations;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Events;
using FluentCMS.Plugins;
using FluentCMS.Plugins.ContentTypes;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Events;

// ADR 0018: the events that a change of the types defined at run time raises are in the transaction of the change, those of
// the content types plugin and those of any other caller of IRuntimeSchema.
public sealed class SchemaWriteEventTests : IAsyncLifetime
{
    private const string Event = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }, { "name": "place", "type": "text" }] }] }""";
    private const string Place = """{ "collections": [{ "name": "place", "fields": [{ "name": "title", "type": "text" }] }] }""";

    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly Seen _seen = new();
    private readonly JobFaults _faults = new();
    private readonly CommitGate _gate;
    private readonly IHost _host;

    public SchemaWriteEventTests()
    {
        _gate = new CommitGate(_faults);
        _host = NewHost();
    }

    // The writes of the content types plugin, and the event each raises.
    private static readonly (string Write, string Event)[] Writes =
    [
        ("type.create", nameof(ContentTypeCreatedEvent)),
        ("type.change", nameof(ContentTypeChangedEvent)),
        ("type.retire", nameof(ContentTypeRetiredEvent)),
        ("type.restore", nameof(ContentTypeRestoredEvent)),
        ("type.delete", nameof(ContentTypeDeletedEvent)),
        ("type.delete.component", nameof(ContentTypeDeletedEvent)),
        ("type.delete.again", nameof(ContentTypeDeletedEvent)),
        ("field.retire", nameof(ContentFieldRetiredEvent)),
        ("field.restore", nameof(ContentFieldRestoredEvent)),
        ("field.delete", nameof(ContentFieldDeletedEvent)),
        ("field.delete.again", nameof(ContentFieldDeletedEvent)),
        ("import", nameof(ContentTypesImportedEvent)),
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);

    public ValueTask DisposeAsync()
    {
        _host.Dispose();
        _database.Dispose();
        return ValueTask.CompletedTask;
    }

    // One database and two hosts for all the writes, since a start costs more than they do.
    [Fact]
    public async Task AStopRightAfterTheCommitLeavesTheEventForAnotherHost()
    {
        using var other = NewHost();
        foreach (var (write, raised) in Writes)
        {
            var run = await PreparedAsync(write);

            _gate.StopAfterCommit = true;
            _ = await Record.ExceptionAsync(run);
            _gate.StopAfterCommit.ShouldBeFalse(write);
            _faults.Recover();
            _seen.Deliveries.ShouldBeEmpty(write);
            var told = _seen.Events.ShouldHaveSingleItem(write);
            _seen.Events.Clear();
            (await PendingAsync()).ShouldBe([(told.EventId, $"test.{raised}")], write);

            (await other.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token)).ShouldBeTrue(write);
            await DrainAsync(other);

            var delivered = _seen.Events.ShouldHaveSingleItem(write);
            delivered.GetType().Name.ShouldBe(raised, write);
            delivered.ShouldBe(told, write);
            delivered.Source.SiteId.ShouldBe(DefaultSite.Id, write);
            VersionOf(delivered).ShouldBe(await VersionAsync(), write);
        }
    }

    [Fact]
    public async Task AChangeThatDoesNotCommitChangesNothingAndTellsNobody()
    {
        foreach (var (write, _) in Writes)
        {
            var run = await PreparedAsync(write);
            var (state, jobs) = (await StateAsync(), await JobsAsync());

            _gate.RefuseCommit = true;
            (await Record.ExceptionAsync(run)).ShouldBeOfType<FormatException>(write);

            _gate.RefuseCommit.ShouldBeFalse(write);
            var after = await StateAsync();
            after.Version.ShouldBe(state.Version, write);
            after.Definitions.ShouldBe(state.Definitions, write);
            (await JobsAsync()).ShouldBe(jobs, write);
            (await PendingAsync()).ShouldBeEmpty(write);
            _seen.Events.ShouldBeEmpty(write);
        }
    }

    [Fact]
    public async Task ASaveThatChangesNothingAndADeletionUnderWayTellNobody()
    {
        await CreateAsync(Event);
        var exported = (await StateAsync()).Definitions;
        await RunAsync<ContentTypesService>(async types => await types.UpdateAsync("event", null, await RequestAsync(exported), Token));
        await RunAsync<ContentTypesService>(async types => await types.ImportAsync(await RequestAsync(exported), Token));
        await RetireAsync(null);
        await DeleteAsync("event");
        await DrainAsync(_host);
        _seen.Events.Select(message => message.GetType()).Distinct().ShouldBe([typeof(ContentTypeCreatedEvent), typeof(ContentTypeRetiredEvent), typeof(ContentTypeDeletedEvent)]);
        _seen.Events.Clear();

        await DeleteAsync("event");

        (await PendingAsync()).ShouldBeEmpty();
        _seen.Events.ShouldBeEmpty();
    }

    // The lock of the change is free by then too, so that a handler may change the types, and one that fails undoes nothing.
    [Fact]
    public async Task AnInProcessHandlerSeesTheNewModelAndMayChangeTheTypes()
    {
        List<string> types = [];
        var pending = 0;
        _seen.Behavior = async (message, delivery) =>
        {
            if (message is Ping && delivery is null)
            {
                pending = (await PendingAsync()).Count;
                await RunAsync<SchemaModel>(model =>
                {
                    types.AddRange(model.ContentTypes.Select(type => type.Name));
                    return Task.CompletedTask;
                });
                await ApplyAsync(Place, null);
                throw new InvalidOperationException("The handler fails.");
            }
        };

        var result = await ApplyAsync(Event, done => [new Ping($"{done.State.Version} {done.Changes.ShouldHaveSingleItem().Type}")]);

        result.State.Version.ShouldBe(1);
        types.ShouldBe(["article", "event"], ignoreOrder: true);
        pending.ShouldBe(1);
        (await VersionAsync()).ShouldBe(2);
        await DrainAsync(_host);
        _seen.Calls.ShouldBe(["ping", "ping-outbox"]);
        _seen.Of<Ping>().ShouldAllBe(ping => ping.Note == "1 event");
    }

    // Roles and keys that name a type outlive it, so what is kept of its name must not go with the request that took it before.
    [Fact]
    public async Task ANameThatAHandlerFreesAgainIsStillRefusedToALaterType()
    {
        await CreateAsync(Event);
        await RenameAsync("event", "occasion");
        _seen.Behavior = async (message, delivery) =>
        {
            if (message is ContentTypeCreatedEvent && delivery is null)
            {
                await RenameAsync("event", "party");
            }
        };

        await CreateAsync(Event);

        TypeId(await StateAsync(), "party").ShouldNotBe(TypeId(await StateAsync(), "occasion"));
        var refused = await Should.ThrowAsync<PluginException>(() => RunAsync<ContentTypesService>(async types => await types.CreateAsync(await RequestAsync(Event) with { ReuseNames = null }, Token)));
        refused.Code.ShouldBe(ContentTypesErrorCodes.NameUsedBefore);
    }

    [Fact]
    public async Task ADeletionThatAHandlerStartsAgainIsKeptWithItsLastJob()
    {
        await CreateAsync(Event);
        await RetireAsync(null);
        var again = false;
        _seen.Behavior = async (message, delivery) =>
        {
            if (message is ContentTypeDeletedEvent && delivery is null && !again)
            {
                again = true;
                await LoseJobsAsync();
                await DeleteAsync("event");
            }
        };

        await DeleteAsync("event");

        again.ShouldBeTrue();
        await RunAsync<Deletions>(async deletions => (await deletions.ReadAsync(Token)).ShouldHaveSingleItem().JobId.ShouldBe((await JobsAsync()).ShouldHaveSingleItem()));
    }

    [Fact]
    public async Task ACallbackIsAskedOnlyOfAChangeThatIsStored()
    {
        var asked = 0;
        IReadOnlyList<CmsEvent> Raise()
        {
            asked++;
            return [new Ping("stored")];
        }

        await Should.ThrowAsync<RuntimeSchemaException>(() => RunAsync<IRuntimeSchema>(runtime => runtime.ApplyAsync(Event, 7, _ => Raise(), Token)));
        await Should.ThrowAsync<RuntimeSchemaException>(() => ApplyAsync("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "nonsense" }] }] }""", _ => Raise()));
        asked.ShouldBe(0);

        await ApplyAsync(Event, _ => Raise());
        asked.ShouldBe(1);
        (await ApplyAsync((await StateAsync()).Definitions, _ => Raise())).State.Version.ShouldBe(1);
        asked.ShouldBe(1);

        await ApplyAsync((await StateAsync()).Definitions.Replace("\"name\": \"event\"", "\"name\": \"event\", \"retired\": true", StringComparison.Ordinal), null);
        var id = TypeId(await StateAsync(), "event");
        RuntimeSchemaPurgeResult? raisedFor = null;
        async Task<RuntimeSchemaPurgeResult> PurgeAsync()
        {
            RuntimeSchemaPurgeResult? result = null;
            await RunAsync<IRuntimeSchema>(async runtime => result = await runtime.PurgeTypeAsync(id, await VersionAsync(), done =>
            {
                raisedFor = done;
                return Raise();
            }, Token));
            return result!;
        }

        var first = await PurgeAsync();
        raisedFor.ShouldBe(first);
        (await PurgeAsync()).JobId.ShouldBe(first.JobId);
        asked.ShouldBe(2);

        // The version stays, and the deletion is asked for anew.
        await LoseJobsAsync();
        var again = await PurgeAsync();
        again.JobId.ShouldNotBe(first.JobId);
        again.State.Version.ShouldBe(first.State.Version);
        raisedFor.ShouldBe(again);
        asked.ShouldBe(3);
        (await PendingAsync()).Count.ShouldBe(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACallbackThatThrowsUndoesTheChange(bool deletedAgain)
    {
        await PreparedAsync(deletedAgain ? "type.delete.again" : "type.delete");
        var (state, id) = (await StateAsync(), TypeId(await StateAsync(), "event"));

        var thrown = await Should.ThrowAsync<InvalidOperationException>(() => RunAsync<IRuntimeSchema>(runtime => runtime.PurgeTypeAsync(id, state.Version, _ => throw new InvalidOperationException("No events."), Token)));

        thrown.Message.ShouldBe("No events.");
        foreach (var raised in new IReadOnlyList<CmsEvent>[] { null!, [null!], [new Ping("one"), null!] })
        {
            await Should.ThrowAsync<NullReferenceException>(() => RunAsync<IRuntimeSchema>(runtime => runtime.PurgeTypeAsync(id, state.Version, _ => raised, Token)));
        }

        (await StateAsync()).ShouldBe(state);
        (await JobsAsync()).ShouldBeEmpty();
        (await PendingAsync()).ShouldBeEmpty();
        _seen.Events.ShouldBeEmpty();
        await DeleteAsync("event");
    }

    [Fact]
    public async Task AnEventHasNoRowForAHandlerOfAPluginThatIsOffInItsSite()
    {
        var dead = new JobDeadLetteredEvent(Guid.CreateVersion7(), "probe", "default", 1, "It failed.");
        await ApplyAsync(Event, _ => [dead]);
        (await PendingAsync()).ShouldBe([(dead.EventId, FailedDeletions.Name)]);
        await RunAsync<PluginAdministration>(plugins => plugins.SetEnabledAsync(ContentTypesPlugin.Name, DefaultSite.Id, enabled: false, Token));
        var before = await PendingAsync();

        await ApplyAsync(Place, _ => [dead with { EventId = Guid.CreateVersion7() }]);

        (await PendingAsync()).ShouldBe(before);
    }

    private static long VersionOf(CmsEvent message) => message switch
    {
        ContentTypeEvent changed => changed.Version,
        ContentTypesImportedEvent imported => imported.Version,
        _ => throw new ArgumentOutOfRangeException(nameof(message), message, "No event of the plugin."),
    };

    // What the write needs is there, and nothing else is left to deliver. No type is left of the write before.
    private async Task<Func<Task>> PreparedAsync(string write)
    {
        await ClearAsync();
        var run = await PrepareAsync(write);
        await RunAsync<SystemDbContext>(database => database.Set<OutboxMessage>().ExecuteDeleteAsync(Token));
        _seen.Events.Clear();
        _seen.Deliveries.Clear();
        return run;
    }

    private async Task<Func<Task>> PrepareAsync(string write)
    {
        switch (write)
        {
            case "type.create":
                return () => CreateAsync(Event);
            case "import":
                return () => RunAsync<ContentTypesService>(async types => await types.ImportAsync(await RequestAsync(Event), Token));
            case "type.delete.component":
                await CreateAsync("""{ "components": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }] }""");
                await RetireAsync(null);
                return () => DeleteAsync("event");
        }

        await CreateAsync(Event);
        switch (write)
        {
            case "type.change":
                return () => RunAsync<ContentTypesService>(async types => await types.AddFieldAsync("event", null, new FieldRequest(await VersionAsync(), Json("""{ "name": "notes", "type": "text" }""")), Token));
            case "type.retire":
                return () => RetireAsync(null);
        }

        if (write.StartsWith("type", StringComparison.Ordinal))
        {
            await RetireAsync(null);
            if (write == "type.restore")
            {
                return () => RetireAsync(null, retired: false);
            }

            if (write == "type.delete.again")
            {
                await DeleteAsync("event");
                await LoseJobsAsync();
            }

            return () => DeleteAsync("event");
        }

        var field = FieldId(await StateAsync(), "place");
        if (write == "field.retire")
        {
            return () => RetireAsync(field);
        }

        await RetireAsync(field);
        if (write == "field.restore")
        {
            return () => RetireAsync(field, retired: false);
        }

        if (write == "field.delete.again")
        {
            await DeleteFieldAsync(field);

            // A value is left, as of a deletion whose job was removed by hand.
            await RunAsync<IContentService>(content => content.CreateAsync("event", new ContentDocument { ["title"] = "Left" }, Token));
            await LeaveValueAsync(field);
            await LoseJobsAsync();
        }

        return () => DeleteFieldAsync(field);
    }

    private Task CreateAsync(string definitions) => RunAsync<ContentTypesService>(async types => await types.CreateAsync(await RequestAsync(definitions), Token));

    private Task RetireAsync(string? field, bool retired = true) => RunAsync<ContentTypesService>(async types => await types.SetRetiredAsync("event", null, field, retired, await VersionAsync(), Token));

    private Task RenameAsync(string name, string to) => RunAsync<ContentTypesService>(async types => await types.UpdateAsync(name, null, await RequestAsync($$"""{ "collections": [{ "name": "{{to}}", "fields": [] }] }"""), Token));

    private Task DeleteAsync(string name) => RunAsync<ContentTypesService>(async types => await types.DeleteTypeAsync(name, null, await VersionAsync(), name, Token));

    private Task DeleteFieldAsync(string field) => RunAsync<ContentTypesService>(async types => await types.DeleteFieldAsync("event", null, field, await VersionAsync(), Token));

    // Every name may be used again, so the writes before do not stand in the way.
    private async Task<TypeRequest> RequestAsync(string definitions) => new(await VersionAsync(), Json(definitions), ["event"]);

    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    private async Task<RuntimeSchemaResult> ApplyAsync(string definitions, Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>>? raise)
    {
        RuntimeSchemaResult? result = null;
        await RunAsync<IRuntimeSchema>(async runtime => result = await runtime.ApplyAsync(definitions, await VersionAsync(), raise, Token));
        return result!;
    }

    private async Task<RuntimeSchemaState> StateAsync()
    {
        RuntimeSchemaState? state = null;
        await RunAsync<IRuntimeSchema>(async runtime => state = await runtime.ReadAsync(Token));
        return state!;
    }

    private async Task<long> VersionAsync() => (await StateAsync()).Version;

    private static JsonElement TypeOf(RuntimeSchemaState state, string name) =>
        Json(state.Definitions).EnumerateObject().SelectMany(group => group.Value.EnumerateArray()).Single(type => type.GetProperty("name").GetString() == name);

    private static string TypeId(RuntimeSchemaState state, string name) => TypeOf(state, name).GetProperty("id").GetString()!;

    private static string FieldId(RuntimeSchemaState state, string name) =>
        TypeOf(state, "event").GetProperty("fields").EnumerateArray().Single(field => field.GetProperty("name").GetString() == name).GetProperty("id").GetString()!;

    private async Task<List<(Guid, string)>> PendingAsync()
    {
        List<(Guid, string)> rows = [];
        await RunAsync<SystemDbContext>(async database => rows = [.. (await database.Set<OutboxMessage>().AsNoTracking().Where(row => row.Status == OutboxStatus.Pending).OrderBy(row => row.Sequence).ToListAsync(Token)).Select(row => (row.EventId, row.Handler))]);
        return rows;
    }

    private async Task<List<Guid>> JobsAsync()
    {
        List<Guid> jobs = [];
        await RunAsync<SystemDbContext>(async database => jobs = await database.Set<Job>().Where(job => job.Type.StartsWith("schema.")).Select(job => job.Id).Order().ToListAsync(Token));
        return jobs;
    }

    private Task LoseJobsAsync() => RunAsync<SystemDbContext>(database => database.Set<Job>().Where(job => job.Type.StartsWith("schema.")).ExecuteDeleteAsync(Token));

    private async Task LeaveValueAsync(string field)
    {
        await RunAsync<CmsDbContext>(async database =>
        {
            foreach (var row in await database.Rows(StorageNames.Entry).AsTracking().ToListAsync(Token))
            {
                row[StorageNames.Data] = ((string)row[StorageNames.Data]).Insert(1, $"\"{field}\":\"Left\",");
            }

            await database.SaveChangesAsync(Token);
        });
    }

    // Ends every deletion, and deletes what the write before left.
    private async Task ClearAsync()
    {
        _gate.StopAfterCommit = _gate.RefuseCommit = false;
        foreach (var type in Json((await StateAsync()).Definitions).EnumerateObject().SelectMany(group => group.Value.EnumerateArray()).ToList())
        {
            if (!type.TryGetProperty("retired", out var retired) || !retired.GetBoolean())
            {
                await RetireAsync(null);
            }

            var id = type.GetProperty("id").GetString()!;
            await RunAsync<RuntimeSchema>(async runtime =>
            {
                await runtime.PurgeTypeAsync(id, (await runtime.ReadAsync(Token)).Version, cancellationToken: Token);
                await runtime.ForgetTypeAsync(id, Token);
            });
        }

        await RunAsync<CmsDbContext>(async database =>
        {
            await database.Rows(StorageNames.Entry).ExecuteDeleteAsync(Token);
            await database.Documents.IgnoreQueryFilters().ExecuteDeleteAsync(Token);
        });
        await LoseJobsAsync();
    }

    private async Task RunAsync<TService>(Func<TService, Task> work)
        where TService : class
    {
        await using var scope = _host.Services.CreateAsyncScope();
        using var system = SystemOperation.Begin(scope.ServiceProvider.GetRequiredService<IOperationContextAccessor>(), scope.ServiceProvider.GetRequiredService<TimeProvider>(), Origin.Job, new SiteId(DefaultSite.Id));
        await work(scope.ServiceProvider.GetRequiredService<TService>());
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
        configure: cms =>
        {
            cms.Services.AddSingleton(_seen);
            cms.Events.Handlers.Timeout = TimeSpan.FromMinutes(1);
            cms.AddPlugin<ContentTypesPlugin>();
            Listen<ContentTypeCreatedEvent>(cms);
            Listen<ContentTypeChangedEvent>(cms);
            Listen<ContentTypeRetiredEvent>(cms);
            Listen<ContentTypeRestoredEvent>(cms);
            Listen<ContentTypeDeletedEvent>(cms);
            Listen<ContentFieldRetiredEvent>(cms);
            Listen<ContentFieldRestoredEvent>(cms);
            Listen<ContentFieldDeletedEvent>(cms);
            Listen<ContentTypesImportedEvent>(cms);
            cms.Events.AddHandler<Ping, PingHandler>();
            cms.Events.AddOutboxHandler<Ping, PingOutbox>("ping");
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(_faults));
            cms.Services.ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(_gate, _faults));
        });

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

    // Stops the process right after the next commit of core's content context, or refuses it; false once it has. Only its lock
    // is given back, so that the next write does not wait for the lease to run out.
    private sealed class CommitGate(JobFaults faults) : DbTransactionInterceptor
    {
        public bool StopAfterCommit { get; set; }

        public bool RefuseCommit { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (RefuseCommit)
            {
                RefuseCommit = false;

                // Of a kind that the plugin answers as a mistake in the definitions when core throws it while it reads them.
                throw new FormatException("The commit is refused.");
            }

            return ValueTask.FromResult(result);
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (StopAfterCommit)
            {
                StopAfterCommit = false;
                faults.Fail(command => !command.CommandText.Contains("cms_lock", StringComparison.Ordinal));
            }

            return Task.CompletedTask;
        }
    }
}
