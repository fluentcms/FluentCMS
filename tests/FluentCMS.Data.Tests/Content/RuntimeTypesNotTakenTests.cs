using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Jobs;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Hooks;
using FluentCMS.Jobs;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.RuntimeSchemaDatabase;

namespace FluentCMS.Data.Tests.Content;

// An instance of an older build in a rolling deployment: the definitions in the database have a part that this build does not
// know, so it cannot take them (#4331).
public sealed class RuntimeTypesNotTakenTests : IDisposable
{
    private const string Item = """{ "collections": [{ "name": "item", "localized": true, "fields": [{ "name": "code", "type": "text", "indexed": true }, { "name": "title", "type": "text", "localizable": true }] }] }""";

    private const string Two = """{ "collections": [{ "name": "item", "fields": [{ "name": "code", "type": "text" }] }, { "name": "second", "fields": [{ "name": "code", "type": "text" }] }] }""";

    private static readonly DateTimeOffset Start = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _clock = new(Start);
    private readonly Logs _logs = new();
    private readonly Script _script = new();
    private readonly PluginPermissions _permissions = new();
    private readonly Interruption _interruption = new();
    private readonly Polls _polls = new();
    private readonly RuntimeSchemaDatabase _database;

    public RuntimeTypesNotTakenTests() => _database = new RuntimeSchemaDatabase(cms =>
    {
        cms.Services.AddSingleton<TimeProvider>(_clock);
        cms.Services.AddSingleton<ILoggerProvider>(_logs);
        cms.Services.AddSingleton(_script);
        cms.Services.AddScoped<IAfterCreateHook<ContentDocument>, ScriptHook>();
        cms.Services.AddSingleton<IPermissionProvider>(_permissions);
        cms.Jobs.AddJob<SavingJob, SavingJob.Payload>(SavingJob.Type);
        cms.Services.ConfigureDbContext<CmsDbContext>((_, options) => options.AddInterceptors(_interruption));
        cms.Services.ConfigureDbContext<SystemDbContext>((_, options) => options.AddInterceptors(_polls));
    });

    public void Dispose() => _database.Dispose();

    private RuntimeSchemaKeeper Keeper => _database.Database.Database.Services.GetRequiredService<RuntimeSchemaKeeper>();

    private int Refusals => _logs.Of(9318).Count;

    // What another instance commits: the definitions of now with a change, under the next version.
    private void Store(Action<JsonObject> change) => _database.Database.Read(context => StoreIn(context, change));

    private static int StoreIn(CmsDbContext context, Action<JsonObject> change)
    {
        var row = context.Set<SchemaSourceRow>().AsNoTracking().Single(row => row.Name == RuntimeSchemaKeeper.Source);
        var definitions = JsonNode.Parse(row.Definitions)!.AsObject();
        change(definitions);
        var json = definitions.ToJsonString();
        return context.Set<SchemaSourceRow>().Where(stored => stored.Name == RuntimeSchemaKeeper.Source)
            .ExecuteUpdate(set => set.SetProperty(stored => stored.Definitions, json).SetProperty(stored => stored.Version, row.Version + 1));
    }

    private static JsonObject TypeOf(JsonObject definitions) => definitions["collections"]![0]!.AsObject();

    private static void OfANewerBuild(JsonObject definitions) => TypeOf(definitions)["tomorrow"] = true;

    private static void OfThisBuild(JsonObject definitions)
    {
        var type = TypeOf(definitions);
        type.Remove("tomorrow");
        var id = type["fields"]![0]!["id"]!.GetValue<string>();
        type["fields"]!.AsArray().Add(new JsonObject { ["id"] = id[..^1] + (id[^1] == 'a' ? 'b' : 'a'), ["name"] = "more", ["type"] = "text" });
    }

    private static Task<RuntimeTypesNotTakenException> RefusedAsync(Func<Task> write) => Should.ThrowAsync<RuntimeTypesNotTakenException>(write);

    private async Task<Guid> ItemAsync(string code = "a") => ServiceDatabase.IdOf(await _database.CreateAsync("item", $$"""{ "code": "{{code}}", "title": "One" }"""));

    private Task<object?> ContentAsync(Func<IContentService, Task> work) => _database.ContentAsync<object?>(async content =>
    {
        await work(content);
        return null;
    });

    // Every row a write of an entry leaves, with the values that one changes.
    private string State() => _database.Database.Read(context => string.Join('\n',
    [
        .. context.Documents.IgnoreQueryFilters().AsNoTracking().OrderBy(row => row.DocumentId).ThenBy(row => row.Locale).AsEnumerable().Select(row => JsonSerializer.Serialize(row)),
        .. context.Versions.AsNoTracking().OrderBy(row => row.Id).AsEnumerable().Select(row => JsonSerializer.Serialize(row)),
        .. context.Rows(StorageNames.Entry).AsNoTracking().AsEnumerable().Select(row => JsonSerializer.Serialize(row)).Order(StringComparer.Ordinal),
        .. context.Rows(StorageNames.EntryLocale).AsNoTracking().AsEnumerable().Select(row => JsonSerializer.Serialize(row)).Order(StringComparer.Ordinal),
        .. context.Set<ScheduleRow>().AsNoTracking().OrderBy(row => row.Id).AsEnumerable().Select(row => JsonSerializer.Serialize(row)),
        $"{context.Set<Job>().Count()}",
    ]));

    private static BulkRequest Bulk(BulkOperation operation, Guid id) => new() { Operation = operation, Items = [new BulkItem(id)] };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryWriteOfAnEntryIsRefusedAndChangesNothing(bool known)
    {
        await _database.ApplyAsync(Item);
        var draft = await ItemAsync();
        var published = await ItemAsync("b");
        await _database.PublishAsync("item", published);
        await _database.PatchAsync("item", published, """{ "code": "c" }""");
        var trashed = await ItemAsync("d");
        await ContentAsync(content => content.DeleteAsync("item", trashed, Token));
        await ContentAsync(content => content.ScheduleAsync("item", draft, ScheduleRequest.At(ScheduleAction.Publish, Start.AddHours(1)), cancellationToken: Token));
        Store(OfANewerBuild);
        if (known)
        {
            await Keeper.RefreshAsync(Token);
        }

        var before = State();
        var values = new ContentDocument { ["code"] = "x", ["title"] = "X" };
        var writes = new (string Name, Func<IContentService, Task> Write)[]
        {
            ("create", content => content.CreateAsync("item", values, Token)),
            ("update", content => content.UpdateAsync("item", draft, values, 1, cancellationToken: Token)),
            ("patch", content => content.PatchAsync("item", draft, values, 1, Token)),
            ("publish", content => content.PublishAsync("item", draft, cancellationToken: Token)),
            ("unpublish", content => content.UnpublishAsync("item", published, cancellationToken: Token)),
            ("discard", content => content.DiscardDraftAsync("item", published, cancellationToken: Token)),
            ("schedule", content => content.ScheduleAsync("item", published, ScheduleRequest.At(ScheduleAction.Unpublish, Start.AddHours(1)), cancellationToken: Token)),
            ("cancel", content => content.CancelScheduleAsync("item", draft, ScheduleAction.Publish, cancellationToken: Token)),
            ("version", content => content.RestoreVersionAsync("item", published, 1, cancellationToken: Token)),
            ("trash", content => content.DeleteAsync("item", draft, Token)),
            ("restore", content => content.RestoreAsync("item", trashed, Token)),
            ("purge", content => content.PurgeAsync("item", trashed, Token)),
            ("bulk create", content => content.BulkAsync("item", new BulkRequest { Operation = BulkOperation.Create, Entries = [values] }, Token)),
            ("bulk publish", content => content.BulkAsync("item", Bulk(BulkOperation.Publish, draft), Token)),
            ("bulk delete", content => content.BulkAsync("item", Bulk(BulkOperation.Delete, draft), Token)),
            ("a type this instance does not know", content => content.CreateAsync("tomorrow", values, Token)),
        };
        foreach (var (name, write) in writes)
        {
            (await Record.ExceptionAsync(() => ContentAsync(write))).ShouldBeOfType<RuntimeTypesNotTakenException>(name);
        }

        await RefusedAsync(() => _database.Database.AsAsync(ServiceDatabase.Editor, services =>
            services.GetRequiredService<ContentService>().SetAutosaveAsync("item", null, 0, JsonSerializer.SerializeToElement(new { code = "x" }), ContentService.NoAutosaveTag, Token)));
        await RefusedAsync(() => _database.Database.AsAsync(Principal.System, async services =>
        {
            services.GetRequiredService<TransferImportMode>().Active = true;
            var entry = new TransferEntryLocale("en", EntryStatus.Draft, 1, null, Start, Guid.Empty, Start, Guid.Empty, null, null, new JsonObject { ["code"] = "x" }, null);
            return await services.GetRequiredService<ContentService>().ImportAsync("item", new TransferEntry(Guid.NewGuid(), [entry]), false, false, Token);
        }, origin: Origin.Import));

        State().ShouldBe(before);
        Refusals.ShouldBe(1);
    }

    [Fact]
    public async Task TypesOfClassesAreWrittenAndAWriteTheyMakeOfSuchAnEntryIsRefused()
    {
        await _database.ApplyAsync(Item);
        Store(OfANewerBuild);

        await _database.CreateAsync("article", """{ "title": "One" }""");

        Exception? nested = null;
        _script.After = async content =>
        {
            _script.After = null;
            nested = await Record.ExceptionAsync(() => content.CreateAsync("item", new ContentDocument { ["code"] = "x" }, Token));
        };
        await _database.CreateAsync("article", """{ "title": "Two" }""");

        nested.ShouldBeOfType<RuntimeTypesNotTakenException>();
        _database.Database.Read(context => context.Documents.IgnoreQueryFilters().Count(row => row.Type == "item")).ShouldBe(0);
        _database.Database.Read(context => context.Documents.IgnoreQueryFilters().Count(row => row.Type == "article")).ShouldBe(2);
    }

    [Fact]
    public async Task ReadsGoOnWithTheTypesOfBefore()
    {
        await _database.ApplyAsync(Item);
        var id = await ItemAsync();
        await _database.RunJobsAsync();
        Store(OfANewerBuild);
        await Keeper.RefreshAsync(Token);

        (await _database.DraftAsync("item", id))!["code"].ShouldBe("a");
        var found = await _database.ContentAsync(content => content.QueryAsync("item", new ContentQuery
        {
            Status = QueryStatus.Draft,
            Filter = new FieldFilter("code", FilterOperator.Equal, "a"),
            Sort = [new SortField("code")],
        }, Token));
        found.Items.ShouldHaveSingleItem()["title"].ShouldBe("One");
        (await _database.ContentAsync(content => content.GetVersionsAsync("item", id, cancellationToken: Token))).ShouldNotBeEmpty();
        await Should.ThrowAsync<ValidationException>(() => _database.ContentAsync(content => content.GetVersionsAsync("tomorrow", id, cancellationToken: Token)));
    }

    [Fact]
    public async Task ItSavesAgainOnceALaterVersionIsOneItTakesAndSaysEachRefusedVersionOnce()
    {
        await _database.ApplyAsync(Item);
        Store(OfANewerBuild);
        await RefusedAsync(() => ItemAsync());
        await Keeper.RefreshAsync(Token);
        await Keeper.RefreshAsync(Token);
        Refusals.ShouldBe(1);

        Store(OfANewerBuild);
        await RefusedAsync(() => ItemAsync());
        await Keeper.RefreshAsync(Token);
        Refusals.ShouldBe(2);

        Store(OfThisBuild);
        await ItemAsync();
        await Keeper.RefreshAsync(Token);
        _database.InForce.FindContentType("item")!.FindField("more").ShouldNotBeNull();
        await ItemAsync("b");
        Refusals.ShouldBe(2);
    }

    // Merely behind: the definitions are of its own build and it has not followed them yet.
    [Fact]
    public async Task AnInstanceThatIsOnlyBehindSavesAndFollows()
    {
        await _database.ApplyAsync(Item);
        Store(OfThisBuild);

        var id = await ItemAsync();
        await _database.PublishAsync("item", id);
        await Keeper.RefreshAsync(Token);
        await _database.PatchAsync("item", id, """{ "more": "text" }""");

        (await _database.DraftAsync("item", id))!["more"].ShouldBe("text");
        Refusals.ShouldBe(0);
    }

    [Fact]
    public async Task InstancesOfOneBuildSaveWhicheverOfThemChangedTheDefinitionsAndSoDoesOneStartedAfterwards()
    {
        await _database.ApplyAsync(Item);
        await using var other = _database.Database.Database.NewInstance(ServiceDatabase.Schema);
        await other.GetRequiredService<RuntimeSchemaKeeper>().BeginAsync(Token);
        Task SaveAsync(IServiceProvider instance) => ServiceDatabase.AsAsync(instance.CreateScope(), Principal.System, services =>
            services.GetRequiredService<IContentService>().CreateAsync("item", new ContentDocument { ["code"] = "other" }, Token), "en", null, Origin.Job);

        await SaveAsync(other);
        await _database.ChangeAsync("item", type => type["fields"]!.AsArray().Add(new JsonObject { ["name"] = "more", ["type"] = "text", ["indexed"] = true }));
        await ItemAsync();
        await SaveAsync(other);

        await using var restarted = _database.Database.Database.NewInstance(ServiceDatabase.Schema);
        await restarted.GetRequiredService<RuntimeSchemaKeeper>().BeginAsync(Token);
        await SaveAsync(restarted);
        Refusals.ShouldBe(0);
    }

    [Fact]
    public async Task DefinitionsThatWereRolledBackRefuseNothing()
    {
        await _database.ApplyAsync(Item);
        using (var scope = _database.Database.Database.NewScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            StoreIn(context, OfANewerBuild).ShouldBe(1);
            if (!TestProvider.IsSqlite)
            {
                await ItemAsync();
            }

            await transaction.RollbackAsync(Token);
        }

        await ItemAsync("b");
        await Keeper.RefreshAsync(Token);
        await ItemAsync("c");
        Refusals.ShouldBe(0);
    }

    // The newer definitions commit once the write has passed its first check and made its rows.
    [Fact]
    public async Task DefinitionsStoredWhileAWriteRunsRefuseIt()
    {
        Assert.SkipWhen(TestProvider.IsSqlite, TestProvider.ServerOnlyReason("a commit beside an open write"));
        await _database.ApplyAsync(Item);
        var before = State();
        var stored = 0;
        _script.After = _ =>
        {
            stored++;
            Store(OfANewerBuild);
            return Task.CompletedTask;
        };

        await RefusedAsync(() => ItemAsync());

        stored.ShouldBe(1);
        State().ShouldBe(before);
    }

    // The schedule neither fails nor uses an attempt, and runs on an instance that takes the definitions. It waits longer each
    // time, and leaves one attempt and one line in the log.
    [Fact]
    public async Task AScheduleThatComesDueWaitsForAnInstanceThatCanPublish()
    {
        await _database.ApplyAsync(Item);
        await _database.RunJobsAsync();
        var id = await ItemAsync();
        await ContentAsync(content => content.ScheduleAsync("item", id, ScheduleRequest.At(ScheduleAction.Publish, Start.AddHours(1)), cancellationToken: Token));
        var fresh = JobOf(id);
        Store(OfANewerBuild);
        _clock.Advance(TimeSpan.FromHours(1));

        List<double> waits = [];
        for (var round = 0; round < 10; round++)
        {
            (await RunDueAsync()).ShouldBeTrue();
            (await RunDueAsync()).ShouldBeFalse();
            var wait = JobOf(id).RunAt - _clock.GetUtcNow();
            waits.Add(wait.TotalSeconds);
            _clock.Advance(wait);
        }

        waits.ShouldBe([5, 5, 10, 20, 40, 80, 160, 300, 300, 300]);
        var job = JobOf(id);
        (job.MaxAttempts - job.Attempts).ShouldBe(fresh.MaxAttempts);
        _database.Database.Read(context => context.Set<JobAttempt>().AsNoTracking().Where(attempt => attempt.JobId == job.Id).ToList())
            .ShouldHaveSingleItem().Error!.ShouldStartWith("FCMS2416");
        _logs.Of(9524).Count.ShouldBe(1);
        _logs.Of(9501).ShouldBeEmpty();
        Schedule(id).Status.ShouldBe(ScheduleRow.Pending);
        _database.Document(id).PublishedVersion.ShouldBeNull();

        Store(definitions => TypeOf(definitions).Remove("tomorrow"));
        await Keeper.RefreshAsync(Token);
        (await RunDueAsync()).ShouldBeTrue();
        Schedule(id).Status.ShouldBe(ScheduleRow.Executed);
        _database.Document(id).PublishedVersion.ShouldNotBeNull();
    }

    private Job JobOf(Guid id)
    {
        var job = Schedule(id).JobId;
        return _database.Database.Read(context => context.Set<Job>().AsNoTracking().Single(row => row.Id == job));
    }

    private ScheduleRow Schedule(Guid id) => _database.Database.Read(context => context.Set<ScheduleRow>().AsNoTracking().Single(row => row.DocumentId == id));

    private Task<bool> RunDueAsync() => _database.Database.Database.Services.GetRequiredService<JobExecutor>().RunNextAsync(JobRunnerOptions.DefaultQueue, "worker", Token);

    // The jobs that rewrite entries after a change of the definitions.
    [Fact]
    public async Task TheJobsOfAChangeWaitToo()
    {
        await _database.ApplyAsync(Item);
        await _database.RunJobsAsync();
        await ItemAsync();
        await _database.RetireFieldAsync("item", "code");
        await _database.PurgeFieldAsync(_database.IdOf("item", "code"));
        var job = _database.Waiting().Single(job => job.Type == FieldPurgeJob.Type);
        Store(OfANewerBuild);
        _clock.Advance(job.RunAt - _clock.GetUtcNow());

        while (await RunDueAsync())
        {
        }

        var waiting = _database.Waiting().Single(one => one.Id == job.Id);
        waiting.Status.ShouldBe(JobStatus.Pending);
        (waiting.MaxAttempts - waiting.Attempts).ShouldBe(job.MaxAttempts);
        waiting.RunAt.ShouldBe(_clock.GetUtcNow() + TimeSpan.FromSeconds(5));
    }

    // Definitions stored while the job runs: what it cannot purge for that reason is no failure of the entry.
    [Fact]
    public async Task ThePurgeOfATypeEndsAtTheFirstEntryItMayNotWrite()
    {
        await _database.ApplyAsync(Item);
        await ItemAsync();
        await ItemAsync("b");
        await _database.ChangeAsync("item", type => type["retired"] = true);
        await _database.PurgeTypeAsync(_database.IdOf("item"));
        var job = _database.Waiting().Single(job => job.Type == TypePurgeJob.Type);
        _interruption.BeforeEntries = () => Store(OfANewerBuild);

        await RefusedAsync(() => _database.RunOneAsync(job));

        _interruption.BeforeEntries.ShouldBeNull();
        _logs.Of(9430).ShouldBeEmpty();
        _database.Database.Read(context => context.Documents.IgnoreQueryFilters().Count(row => row.Type == "item")).ShouldBe(2);
    }

    // The job then ends as one for another instance, which finds only what is left.
    [Fact]
    public async Task ThePurgeOfTheTrashLeavesSuchATypeWholeAndGoesOnWithTheOthers()
    {
        await _database.ApplyAsync(Item);
        foreach (var (type, entry) in new[] { ("item", """{ "code": "a" }"""), ("item", """{ "code": "b" }"""), ("article", """{ "title": "One" }""") })
        {
            var id = ServiceDatabase.IdOf(await _database.CreateAsync(type, entry));
            await ContentAsync(content => content.DeleteAsync(type, id, Token));
        }

        Store(OfANewerBuild);
        _clock.Advance(TimeSpan.FromDays(60));

        await _database.AsSystemAsync<object?>(async services =>
        {
            var context = new JobContext(Guid.NewGuid(), TrashPurgeJob.Type, "default", 1, 3, services.GetRequiredService<IOperationContextAccessor>().Current!, Token);
            await RefusedAsync(() => services.GetRequiredService<TrashPurgeJob>().ExecuteAsync(new TrashPurgePayload(500, 100), context));
            return null;
        });

        _logs.Of(9424).ShouldBeEmpty();
        _logs.Of(9423).ShouldBeEmpty();
        _database.Database.Read(context => context.Documents.IgnoreQueryFilters().Select(row => row.Type).ToList()).ShouldBe(["item", "item"], ignoreOrder: true);
    }

    // What a plugin adds to a model fails for a while: nothing says that the definitions are of another build.
    [Fact]
    public async Task AFailureOfAPluginIsTriedAgainAndRefusesNothingMeanwhile()
    {
        await _database.ApplyAsync(Item);
        Store(OfThisBuild);
        _permissions.Fails = new TimeoutException("The store of the permissions is away.");

        await ItemAsync();
        await Keeper.RefreshAsync(Token);
        await ItemAsync("b");
        _clock.Advance(TimeSpan.FromSeconds(5));
        await Keeper.RefreshAsync(Token);
        await ItemAsync("c");
        Keeper.Version.ShouldBe(1);
        _logs.Of(9326).Count.ShouldBe(1);

        _permissions.Fails = null;
        _clock.Advance(TimeSpan.FromSeconds(5));
        await Keeper.RefreshAsync(Token);

        Keeper.Version.ShouldBe(2);
        await ItemAsync("d");
        Refusals.ShouldBe(0);
    }

    // A plugin can also fail as definitions that core refuses do, so a refused version is tried again at the next poll.
    [Fact]
    public async Task ARefusalThatAPluginCausedEndsWithTheNextPoll()
    {
        await _database.ApplyAsync(Item);
        Store(OfThisBuild);
        _permissions.Extra = new Permission("content.extra", "Not a name for a plugin.");
        await RefusedAsync(() => ItemAsync());
        await Keeper.RefreshAsync(Token);
        _clock.Advance(TimeSpan.FromSeconds(5));
        await Keeper.RefreshAsync(Token);
        await RefusedAsync(() => ItemAsync());

        _permissions.Extra = null;
        _clock.Advance(TimeSpan.FromSeconds(5));
        await Keeper.RefreshAsync(Token);

        Keeper.Version.ShouldBe(2);
        await ItemAsync();
        Refusals.ShouldBe(1);
    }

    // The definitions fit, and the instance cannot put them in force: the state of the indexes is not one it reads.
    [Fact]
    public async Task AnInstanceThatCannotFollowSavesForAThirdOfTheWaitOfTheFillAndThenRefusesUntilItFollows()
    {
        var times = _database.Database.Database.Services.GetRequiredService<RuntimeSchemaTimes>();
        times.Behind.ShouldBe(TimeSpan.FromSeconds(20));
        (times.Behind * 2).ShouldBeLessThan(times.PurgeDelay);
        times.Behind.ShouldBeGreaterThan(times.Refresh * 2);
        await _database.ApplyAsync(Item);
        var state = IndexState();
        StoreIndexState("[]");
        Store(OfThisBuild);

        await Should.ThrowAsync<JsonException>(() => Keeper.RefreshAsync(Token));
        await ItemAsync();
        _clock.Advance(times.Behind - TimeSpan.FromMilliseconds(1));
        await Should.ThrowAsync<JsonException>(() => Keeper.RefreshAsync(Token));
        await ItemAsync("b");

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await RefusedAsync(() => ItemAsync("c"));
        await Should.ThrowAsync<JsonException>(() => Keeper.RefreshAsync(Token));
        await RefusedAsync(() => ItemAsync("c"));
        await _database.CreateAsync("article", """{ "title": "One" }""");
        await _database.AsSystemAsync<object?>(async services =>
        {
            await RefusedAsync(() => services.GetRequiredService<RuntimeSchemaWork>().BeginAsync(2, Token));
            return null;
        });
        _logs.Of(9327).Count.ShouldBe(1);

        StoreIndexState(state);
        await Keeper.RefreshAsync(Token);
        await ItemAsync("c");
        Keeper.Version.ShouldBe(2);
        Refusals.ShouldBe(0);
    }

    // The poll cannot even read the version, while the saves can.
    [Fact]
    public async Task AnInstanceWhosePollFailsSaysSoOnceItsSavesAreRefused()
    {
        await _database.ApplyAsync(Item);
        _polls.Fail = true;
        Store(OfThisBuild);
        _clock.Advance(TimeSpan.FromSeconds(20));
        await Should.ThrowAsync<InvalidOperationException>(() => Keeper.RefreshAsync(Token));
        _logs.Of(9327).ShouldBeEmpty();

        await RefusedAsync(() => ItemAsync());
        await Should.ThrowAsync<InvalidOperationException>(() => Keeper.RefreshAsync(Token));
        await Should.ThrowAsync<InvalidOperationException>(() => Keeper.RefreshAsync(Token));
        _logs.Of(9327).Count.ShouldBe(1);

        _polls.Fail = false;
        await Keeper.RefreshAsync(Token);
        await ItemAsync();
    }

    // One change after another for two minutes, each followed by the next poll.
    [Fact]
    public async Task AnInstanceThatFollowsEachChangeIsNeverTooLateForTheNext()
    {
        await _database.ApplyAsync(Item);
        for (var poll = 0; poll < 24; poll++)
        {
            Store(definitions => TypeOf(definitions)["displayName"] = $"Items {poll}");
            await ItemAsync($"{poll}");
            _clock.Advance(TimeSpan.FromSeconds(5));
            await ItemAsync($"{poll} again");
            await Keeper.RefreshAsync(Token);
        }

        Keeper.Version.ShouldBe(25);
        _logs.Of(9327).ShouldBeEmpty();
    }

    // A scope keeps the model it began with, also when its instance has followed since (#4331).
    [Fact]
    public async Task AScopeThatIsHeldAcrossAChangeSavesForTheSameTimeAndANewOneGoesOn()
    {
        var times = _database.Database.Database.Services.GetRequiredService<RuntimeSchemaTimes>();
        await _database.ApplyAsync(Item);
        await ContentAsync(async content =>
        {
            async Task SaveAsync(string code) => await content.CreateAsync("item", new ContentDocument { ["code"] = code }, Token);
            _clock.Advance(TimeSpan.FromHours(1));
            await Keeper.RefreshAsync(Token);
            await SaveAsync("unchanged");

            Store(OfThisBuild);
            _clock.Advance(TimeSpan.FromSeconds(5));
            await Keeper.RefreshAsync(Token);
            Keeper.Version.ShouldBe(2);
            await SaveAsync("just changed");

            _clock.Advance(times.Behind - TimeSpan.FromSeconds(5) - TimeSpan.FromMilliseconds(1));
            await Keeper.RefreshAsync(Token);
            await SaveAsync("in time");
            _clock.Advance(TimeSpan.FromMilliseconds(1));
            await Keeper.RefreshAsync(Token);
            await RefusedAsync(() => SaveAsync("too late"));
        });

        await ItemAsync("a new scope");
        Keeper.Refuses.ShouldBeFalse();
        _logs.Of(9327).ShouldBeEmpty();
        Refusals.ShouldBe(0);
    }

    // The instance that made the change knows when the definitions before it ended, however long ago it polled.
    [Fact]
    public async Task AScopeThatIsHeldAcrossAChangeOfItsOwnInstanceSavesForTheSameTime()
    {
        await _database.ApplyAsync(Item);
        var changed = await _database.ChangedAsync("item", type => type["displayName"] = "Things");
        _clock.Advance(TimeSpan.FromHours(1));
        using var held = _database.Database.Database.NewScope();
        var model = held.ServiceProvider.GetRequiredService<SchemaModel>();
        var writes = held.ServiceProvider.GetRequiredService<RuntimeTypeWrites>();
        await _database.ApplyAsync(changed);

        await writes.EnsureAsync(model, Token);
        _clock.Advance(TimeSpan.FromSeconds(20));
        await RefusedAsync(() => writes.EnsureAsync(model, Token));
        await ItemAsync();
    }

    // A job works on a model of its own once a type is retired, made from the one in force.
    [Fact]
    public async Task TheScopeOfAJobWithRetiredTypesIsHeldToTheVersionItBeganWith()
    {
        await _database.ApplyAsync(Two);
        await _database.ChangeAsync("second", type => type["retired"] = true);
        await using var held = await _database.Database.Database.Services.GetRequiredService<RuntimeSchemaWork>().BeginAsync(2, Token);
        var model = held.ServiceProvider.GetRequiredService<SchemaModel>();
        model.ShouldNotBeSameAs(_database.InForce);
        var writes = held.ServiceProvider.GetRequiredService<RuntimeTypeWrites>();

        Store(OfThisBuild);
        await Keeper.RefreshAsync(Token);
        Keeper.Version.ShouldBe(3);
        await writes.EnsureAsync(model, Token);
        _clock.Advance(TimeSpan.FromSeconds(20));
        await Keeper.RefreshAsync(Token);

        await RefusedAsync(() => writes.EnsureAsync(model, Token));
    }

    [Fact]
    public async Task AModelThatNobodyToldOfSavesOnlyWhileNoTypesAreDefined()
    {
        using var scope = _database.Database.Database.NewScope();
        var writes = scope.ServiceProvider.GetRequiredService<RuntimeTypeWrites>();
        var unknown = SchemaModelFactory.WithRetiredTypes(new SchemaBuilder(_database.Database.Database.Services.GetRequiredService<IFieldTypeRegistry>()).Build());
        await writes.EnsureAsync(unknown, Token);

        await _database.ApplyAsync(Item);

        await RefusedAsync(() => writes.EnsureAsync(unknown, Token));
    }

    [Fact]
    public async Task AJobThatAChangeFallsIntoRunsAgainOnTheNewTypesWithoutUsingAnAttempt()
    {
        await _database.ApplyAsync(Item);
        await _database.RunJobsAsync();
        var id = await _database.AsSystemAsync(services => services.GetRequiredService<IJobScheduler>()
            .EnqueueAsync<SavingJob, SavingJob.Payload>(new SavingJob.Payload("by a job"), cancellationToken: Token));
        Job Row() => _database.Database.Read(context => context.Set<Job>().AsNoTracking().Single(row => row.Id == id));
        var fresh = Row();
        _script.InJob = async () =>
        {
            _script.InJob = null;
            Store(OfThisBuild);
            await Keeper.RefreshAsync(Token);
            _clock.Advance(TimeSpan.FromMinutes(3));
            await Keeper.RefreshAsync(Token);
        };

        (await RunDueAsync()).ShouldBeTrue();
        var waiting = Row();
        waiting.Status.ShouldBe(JobStatus.Pending);
        (waiting.MaxAttempts - waiting.Attempts).ShouldBe(fresh.MaxAttempts);
        _logs.Of(9524).Count.ShouldBe(1);
        _database.Database.Read(context => context.Documents.IgnoreQueryFilters().Count(row => row.Type == "item")).ShouldBe(0);

        _clock.Advance(waiting.RunAt - _clock.GetUtcNow());
        (await RunDueAsync()).ShouldBeTrue();
        Row().Status.ShouldBe(JobStatus.Succeeded);
        _database.Database.Read(context => context.Documents.IgnoreQueryFilters().Count(row => row.Type == "item")).ShouldBe(1);
    }

    // A fill may run for longer than it may go on by the definitions it began with. It keeps what it did.
    [Fact]
    public async Task AFillThatAChangeFallsIntoHandsTheRestToTheNext()
    {
        await _database.ApplyAsync(Item.Replace(""", "indexed": true""", "", StringComparison.Ordinal));
        await _database.RunJobsAsync();
        foreach (var code in new[] { "a", "b", "c" })
        {
            await ItemAsync(code);
        }

        // In the order of the database, which the fill goes by.
        var ids = _database.Database.Read(context => context.Documents.AsNoTracking().Where(row => row.Type == "item").OrderBy(row => row.DocumentId).Select(row => row.DocumentId).ToList());
        await _database.ChangeAsync("item", type => type["fields"]![0]!["indexed"] = true);
        var job = _database.Waiting().Single(job => job.Type == IndexFillJob.Type);
        _interruption.BeforeEntries = () => Store(OfThisBuild);
        _interruption.BeforeEntry = (ids[1], () => _clock.Advance(TimeSpan.FromSeconds(20)));

        await _database.RunOneAsync(job);

        _interruption.BeforeEntry.ShouldBeNull();
        var rest = _database.Waiting().Single(job => job.Type == IndexFillJob.Type);
        ((IndexFillPayload)JobJson.Deserialize<IndexFillPayload>(rest.Payload)!).From!.Entry.ShouldBe(ids[0]);
        Indexed().ShouldBe([ids[0]]);
        await _database.RunOneAsync(rest);
        Indexed().ShouldBe(ids, ignoreOrder: true);

        List<Guid> Indexed() => _database.Database.Read(context => context.Set<EntryIndexRow>().AsNoTracking().Select(row => row.DocumentId).Distinct().ToList());
    }

    // Nothing says for how long the newer definitions have been there, so the fill may start before the time is up.
    [Fact]
    public async Task AnInstanceThatHasNotPolledForTooLongRefusesTheFirstSaveThatFindsNewerDefinitions()
    {
        await _database.ApplyAsync(Item);
        _clock.Advance(TimeSpan.FromSeconds(45));
        await ItemAsync();

        Store(OfThisBuild);
        await RefusedAsync(() => ItemAsync("b"));
        await Keeper.RefreshAsync(Token);

        await ItemAsync("b");
        Refusals.ShouldBe(0);
        _logs.Of(9327).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnInstanceThatHasNotPolledForLongSavesWhileNothingChanged()
    {
        await _database.ApplyAsync(Item);
        _clock.Advance(TimeSpan.FromDays(1));

        await ItemAsync();
        Keeper.Refuses.ShouldBeFalse();

        // One that has just started has polled, by its start.
        await using var other = _database.Database.Database.NewInstance(cms => cms.Services.AddSingleton<TimeProvider>(_clock));
        await other.GetRequiredService<RuntimeSchemaKeeper>().BeginAsync(Token);
        Store(OfThisBuild);
        _clock.Advance(TimeSpan.FromSeconds(19));
        await ServiceDatabase.AsAsync(other.CreateScope(), Principal.System, services => services.GetRequiredService<IContentService>().CreateAsync("item", new ContentDocument { ["code"] = "other" }, Token), "en", null, Origin.Job);
    }

    // An older build that refuses one version and then finds another: what it says is of the other one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALaterVersionIsReadBeforeItIsSaidToBeLate(bool taken)
    {
        await _database.ApplyAsync(Item);
        Store(OfANewerBuild);
        await Keeper.RefreshAsync(Token);
        _clock.Advance(TimeSpan.FromMinutes(5));
        await Keeper.RefreshAsync(Token);
        Store(taken ? OfThisBuild : OfANewerBuild);

        await RefusedAsync(() => ItemAsync());
        Refusals.ShouldBe(taken ? 1 : 2);
        await Keeper.RefreshAsync(Token);

        _logs.Of(9327).ShouldBeEmpty();
        Keeper.Version.ShouldBe(taken ? 3 : 1);
        if (taken)
        {
            await ItemAsync();
        }
    }

    // A write composes in its transaction, which holds the database on SQLite.
    [Fact]
    public async Task WhatAPluginFailsAtIsNotTriedByEveryWriteAndAPollFindsItWellAtOnce()
    {
        await _database.ApplyAsync(Item);
        Store(OfThisBuild);
        _permissions.Fails = new TimeoutException("The store of the permissions is away.");
        var before = _permissions.Asked;

        await ItemAsync();
        await ItemAsync("b");
        (_permissions.Asked - before).ShouldBe(1);

        _permissions.Fails = null;
        await Keeper.RefreshAsync(Token);
        Keeper.Version.ShouldBe(2);
    }

    // What a later build may rely on to keep 1.5.0 from writing index rows in an older form (decision record 0017).
    [Theory]
    [InlineData("")]
    [InlineData("collections")]
    [InlineData("singletons")]
    [InlineData("components")]
    [InlineData("blocks")]
    public async Task APropertyItDoesNotKnowInTheDefinitionsIsOfANewerBuild(string group)
    {
        var groups = new[] { "collections", "singletons", "components", "blocks" };
        await _database.ApplyAsync($"{{ {string.Join(", ", groups.Select((name, at) => $$""" "{{name}}": [{ "name": "{{(at == 0 ? "item" : $"one-{at}")}}", "fields": [{ "name": "code", "type": "text" }] }]"""))} }}");
        Store(definitions => (group.Length == 0 ? definitions : definitions[group]![0]!.AsObject())["format"] = 2);

        await RefusedAsync(() => ItemAsync());
        _logs.Of(9318).ShouldHaveSingleItem();
    }

    private string IndexState() => _database.Database.Read(context => context.Set<SchemaSourceRow>().AsNoTracking().Single(row => row.Name == RuntimeSchemaKeeper.IndexSource).Definitions);

    private void StoreIndexState(string state) => _database.Database.Read(context => context.Set<SchemaSourceRow>().Where(row => row.Name == RuntimeSchemaKeeper.IndexSource)
        .ExecuteUpdate(set => set.SetProperty(row => row.Definitions, state).SetProperty(row => row.Version, row => row.Version + 1)));

    private sealed class PluginPermissions : IPermissionProvider
    {
        public Exception? Fails { get; set; }

        public Permission? Extra { get; set; }

        public int Asked { get; private set; }

        public IEnumerable<Permission> GetPermissions() => ++Asked > 0 && Fails is { } failure ? throw failure : Extra is { } extra ? [extra] : [];
    }

    // Each runs once, before the next read of entries, and before the next that names the entry.
    private sealed class Interruption : DbCommandInterceptor
    {
        public Action? BeforeEntries { get; set; }

        public (Guid Id, Action Work)? BeforeEntry { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (BeforeEntries is { } work && command.CommandText.Contains("cms_document", StringComparison.Ordinal))
            {
                BeforeEntries = null;
                work();
            }

            if (BeforeEntry is { } entry && command.Parameters.Cast<DbParameter>().Any(parameter => parameter.Value is Guid id ? id == entry.Id : Guid.TryParse(parameter.Value as string, out var text) && text == entry.Id))
            {
                BeforeEntry = null;
                entry.Work();
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class Polls : DbCommandInterceptor
    {
        public bool Fail { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            Fail && command.CommandText.Contains("cms__schema_source", StringComparison.Ordinal) ? throw new InvalidOperationException("The database is away.") : ValueTask.FromResult(result);
    }

    private sealed class Script
    {
        public Func<IContentService, Task>? After { get; set; }

        public Func<Task>? InJob { get; set; }
    }

    // A job of a plugin that works for a while before it saves.
    private sealed class SavingJob(IContentService content, Script script) : IJob<SavingJob.Payload>
    {
        public const string Type = "test.saving";

        public async Task ExecuteAsync(Payload payload, JobContext context)
        {
            await (script.InJob?.Invoke() ?? Task.CompletedTask);
            await content.CreateAsync("item", new ContentDocument { ["code"] = payload.Code }, context.CancellationToken);
        }

        public sealed record Payload(string Code);
    }

    private sealed class ScriptHook(Script script, IServiceProvider services) : IAfterCreateHook<ContentDocument>
    {
        public async ValueTask AfterCreateAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
        {
            if (script.After is { } after)
            {
                await after(services.GetRequiredService<IContentService>());
            }
        }
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<(int Id, string Message)> _logged = new();

        public List<string> Of(int id) => [.. _logged.Where(entry => entry.Id == id).Select(entry => entry.Message)];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _logged.Enqueue((eventId.Id, formatter(state, exception)));

        public void Dispose()
        {
        }
    }
}
