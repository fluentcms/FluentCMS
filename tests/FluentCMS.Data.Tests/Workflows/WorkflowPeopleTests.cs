using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Events;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Data.Tests.Migrations;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Events;
using FluentCMS.Plugins;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Workflows;

// Assignees, the queue and the notifications of ADR 0014 on the provider of the run: the order and the paging of the SQL,
// and what is written when two requests or two runs of a job meet. Who may do what is tested with the plugin, on SQLite.
public sealed class WorkflowPeopleTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly TransactionGate _beginning = new();
    private readonly IHost _host;

    public WorkflowPeopleTests()
    {
        _host = _database.CreateHost(
            ArticleSchemas.Titled,
            "Production",
            GeneratedMigrations.CompileFirst(ArticleSchemas.Titled),
            configure: cms =>
            {
                cms.AddPlugin<WorkflowsPlugin>(workflows => workflows.Add("editorial", "Editorial review", workflow => workflow
                    .Stage("draft", "Draft")
                    .Stage("review", "In review")
                    .Stage("approved", "Approved", stage => stage.RequiredForPublish())
                    .Transition("submit", "draft", "review")
                    .Transition("approve", "review", "approved")
                    .Transition("reject", "review", "draft")
                    .AgentDraftStage("review")
                    .ForTypes("article")));
                cms.Services.ConfigureDbContext<PluginDbContext<WorkflowsPlugin>>(options => options.AddInterceptors(_beginning));
            });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);

    public ValueTask DisposeAsync()
    {
        _host.Dispose();
        _database.Dispose();
        return ValueTask.CompletedTask;
    }

    // Entries that entered their stage at one moment are told apart by their id, in the order of the server, which on SQL
    // Server is not that of .NET. Between them are states whose entry nobody can read, more than one request looks at.
    [Fact]
    public async Task ThePagesOfTheQueueHoldEachEntryOnceWhateverTheirSize()
    {
        List<Guid> ids = [];
        for (var at = 0; at < 9; at++)
        {
            ids.Add(await CreateAsync());
        }

        await WriteAsync(
        [
            .. ids.Take(5).Select(id => StateOf(id, Start)),
            .. Enumerable.Range(0, WorkflowQueue.MaxExamined + 30).Select(at => StateOf(Guid.NewGuid(), Start.AddMinutes(at / 200))),
            .. ids.Skip(5).Select((id, at) => StateOf(id, Start.AddHours(1 + (at / 2)))),
            StateOf(await CreateAsync(), Start, "approved"),
        ]);

        // The type is not localized, so a locale narrows the queue to where its entries are read.
        foreach (var (size, locale) in ((int, string?)[])[(1, null), (2, "en"), (4, null), (100, "en")])
        {
            List<Guid> found = [];
            var requests = 0;
            for (string? cursor = null; ;)
            {
                var page = await QueueAsync(new WorkflowQueueQuery { PageSize = size, Cursor = cursor, Locale = locale });
                requests++;
                page.Items.Count.ShouldBeLessThanOrEqualTo(size);
                found.AddRange(page.Items.Select(item => item.EntryId));
                if ((cursor = page.NextCursor) is null)
                {
                    break;
                }
            }

            found.Count.ShouldBe(9, $"{size} a page");
            found.ShouldBe(ids, ignoreOrder: true);
            found.Skip(5).Take(2).ShouldBe(ids.Skip(5).Take(2), ignoreOrder: true);
            requests.ShouldBeGreaterThan(1);
        }
    }

    [Fact]
    public async Task AnAssigneeFiltersTheQueueInTheDatabase()
    {
        var (ann, bob) = (await UserAsync("ann"), await UserAsync("bob"));
        var (mine, theirs, free) = (await CreateAsync(), await CreateAsync(), await CreateAsync());
        await TakeAsync(mine, "submit", ann);
        await TakeAsync(theirs, "submit", bob);
        await TakeAsync(free, "submit");

        (await QueueAsync(new WorkflowQueueQuery { Assignee = ann.ToString("D") })).Items.ShouldHaveSingleItem().EntryId.ShouldBe(mine);
        (await QueueAsync(new WorkflowQueueQuery { Assignee = "none" })).Items.ShouldHaveSingleItem().EntryId.ShouldBe(free);
        (await QueueAsync(new WorkflowQueueQuery())).Items.Select(item => item.EntryId).ShouldBe([mine, theirs, free]);
    }

    // The entry takes a transition as the write of its assignment begins. What it is now decides again.
    [Fact]
    public async Task AnEntryThatMovesMeanwhileIsNotAssignedAtTheStageItLeft()
    {
        var ann = await UserAsync("ann");
        var id = await CreateAsync();
        await TakeAsync(id, "submit");

        var code = await AssignMeanwhileAsync(id, ann, () => TakeAsync(id, "approve"));

        // Nobody takes an approved entry further, so it is assigned to nobody.
        _beginning.Passed.ShouldBeTrue();
        code.ShouldBe("FCMS1832");
        (await ReadAsync(rows => rows.Set<WorkflowAssignment>())).ShouldBeEmpty();
        (await ReadAsync(rows => rows.Set<WorkflowNotification>().Where(row => row.Kind == NotificationKind.Assigned))).ShouldBeEmpty();
    }

    [Fact]
    public async Task AssignmentsAtOnceOfAnEntryThatNeverMovedLeaveOneOfThem()
    {
        var (ann, bob) = (await UserAsync("ann"), await UserAsync("bob"));
        var id = await CreateAsync();

        await AssignMeanwhileAsync(id, ann, () => AssignAsync(id, bob));
        (await ReadAsync(rows => rows.Set<WorkflowAssignment>())).ShouldHaveSingleItem().UserId.ShouldBe(ann);
        var state = (await ReadAsync(rows => rows.Set<WorkflowState>())).ShouldHaveSingleItem();
        (state.Version, state.Revision).ShouldBe((WorkflowState.NeverMoved, 2));

        await Task.WhenAll(Enumerable.Range(0, 6).Select(at => Task.Run(
            async () =>
            {
                try
                {
                    await AssignAsync(id, at % 2 == 0 ? ann : bob);
                }
                catch (PluginException busy) when (busy.Code == "FCMS1828")
                {
                }
            },
            Token)));
        (await ReadAsync(rows => rows.Set<WorkflowAssignment>())).ShouldHaveSingleItem();
    }

    // A transition with assignees is one write: when it is refused, neither its assignees nor its notifications are there.
    [Fact]
    public async Task ATransitionThatIsNotMadeTellsNobody()
    {
        var ann = await UserAsync("ann");
        var id = await CreateAsync();

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            _beginning.Context = scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>();
            _beginning.At = () => RunAsync<IContentService>(content => content.PatchAsync("article", id, new ContentDocument { ["title"] = "Two" }, 1, Token));
            using var system = Begin(scope.ServiceProvider);
            (await Should.ThrowAsync<PluginException>(() => scope.ServiceProvider.GetRequiredService<IWorkflowService>()
                .TransitionAsync("article", id, "submit", new WorkflowTransitionRequest(1, Assignees: [ann]), cancellationToken: Token))).Code.ShouldBe("FCMS1824");
        }

        (await ReadAsync(rows => rows.Set<WorkflowAssignment>())).ShouldBeEmpty();
        (await ReadAsync(rows => rows.Set<WorkflowNotification>())).ShouldBeEmpty();
    }

    // Of many runs of the job of one notification, one may send it, and after a failure one again.
    [Fact]
    public async Task OneRunClaimsAnEmail()
    {
        var ann = await UserAsync("ann");
        await TakeAsync(await CreateAsync(), "submit", ann);
        var id = (await ReadAsync(rows => rows.Set<WorkflowNotification>())).ShouldHaveSingleItem().Id;

        (await ClaimAsync()).ShouldBe(1);
        (await ClaimAsync()).ShouldBe(0);
        await RunAsync<WorkflowStore>(store => store.ReleaseEmailAsync(id));
        (await ClaimAsync()).ShouldBe(1);

        async Task<int> ClaimAsync()
        {
            var claims = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(
                async () =>
                {
                    var claimed = false;
                    await RunAsync<WorkflowStore>(async store => claimed = await store.ClaimEmailAsync(id, Token));
                    return claimed;
                },
                Token)));
            return claims.Count(claimed => claimed);
        }
    }

    [Fact]
    public async Task ThePreferenceOfAUserIsOneRow()
    {
        var ann = await UserAsync("ann");
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => RunAsync<WorkflowStore>(store => store.SetWantsEmailAsync(ann, false, Token)), Token)));

        (await ReadAsync(rows => rows.Set<WorkflowPreference>())).ShouldHaveSingleItem().Email.ShouldBeFalse();
    }

    // The SQL of the pages of the notifications, their marks and each removal.
    [Fact]
    public async Task NotificationsArePagedMarkedAndRemoved()
    {
        var (ann, bob) = (await UserAsync("ann"), await UserAsync("bob"));
        var purged = await CreateAsync();
        await TakeAsync(purged, "submit", ann, bob);
        await WriteAsync([.. Enumerable.Range(0, 7).Select(at => new WorkflowNotification { Id = Guid.NewGuid(), UserId = ann, SiteId = DefaultSite.Id, Kind = NotificationKind.Moved, Type = "article", DocumentId = Guid.CreateVersion7(), Locale = "en", CreatedAt = Start })]);
        List<Guid> found = [];
        await RunAsync<WorkflowStore>(async store =>
        {
            (DateTimeOffset, Guid)? before = null;
            while (await store.NotificationsAsync(ann, DefaultSite.Id, before, 3, Token) is { Count: > 0 } page)
            {
                found.AddRange(page.Select(row => row.Id));
                before = (page[^1].CreatedAt, page[^1].Id);
            }
        });
        found.Count.ShouldBe(8);
        found.ShouldBeUnique();

        await RunAsync<WorkflowStore>(async store => (await store.MarkReadAsync(bob, DefaultSite.Id, found, Token)).ShouldBe(0));
        await RunAsync<WorkflowStore>(async store => (await store.MarkReadAsync(ann, DefaultSite.Id, null, Token)).ShouldBe(8));
        await RunAsync<WorkflowStore>(async store => (await store.PruneNotificationsAsync(Start.AddDays(1), Token)).ShouldBe(7));
        await RunAsync<WorkflowStore>(store => store.SetWantsEmailAsync(bob, false, Token));
        await RunAsync<WorkflowStore>(async store => (await store.RemoveUserAsync(bob, Token)).ShouldBe(2));
        (await ReadAsync(rows => rows.Set<WorkflowNotification>())).ShouldHaveSingleItem().UserId.ShouldBe(ann);
        (await ReadAsync(rows => rows.Set<WorkflowAssignment>())).ShouldHaveSingleItem().UserId.ShouldBe(ann);

        (await ReadAsync(rows => rows.Set<WorkflowPreference>())).ShouldHaveSingleItem().Email.ShouldBeFalse();

        await RunAsync<IContentService>(content => content.DeleteAsync("article", purged, Token));
        await RunAsync<IContentService>(content => content.PurgeAsync("article", purged, Token));
        while (await _host.Services.GetRequiredService<OutboxDrainer>().DrainAsync(Token) > 0)
        {
        }

        (await ReadAsync(rows => rows.Set<WorkflowNotification>())).ShouldBeEmpty();
        (await ReadAsync(rows => rows.Set<WorkflowAssignment>())).ShouldBeEmpty();
    }

    // The agent saves again as the write of the move begins, and the events of both saves arrive many times at once.
    [Fact]
    public async Task ADraftOfAnAgentIsMovedOnceAndTellsItsReviewersOnce()
    {
        var (ann, bob) = (await UserAsync("ann"), await UserAsync("bob"));
        var id = Guid.Empty;
        await RunAsAgentAsync(bob, async content => id = (Guid)(await content.CreateAsync("article", new ContentDocument { ["title"] = "One" }, Token))["id"]!);

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            _beginning.Context = scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>();
            _beginning.At = () => RunAsAgentAsync(bob, content => content.PatchAsync("article", id, new ContentDocument { ["title"] = "Two" }, 1, Token));
            using var system = Begin(scope.ServiceProvider);
            await scope.ServiceProvider.GetRequiredService<WorkflowService>().RewriteStaleAsync(SavedBy(bob, id, 1), Token);
        }

        _beginning.Passed.ShouldBeTrue();
        await AssertAsync(1);
        await DeliverAsync(id, 1, 2);
        await AssertAsync(1);

        await RunAsAgentAsync(bob, async content => id = (Guid)(await content.CreateAsync("article", new ContentDocument { ["title"] = "One" }, Token))["id"]!);
        await DeliverAsync(id, 1);
        await AssertAsync(2);

        async Task AssertAsync(int entries)
        {
            (await ReadAsync(rows => rows.Set<WorkflowMove>())).Count.ShouldBe(entries);
            var rows = await ReadAsync(rows => rows.Set<WorkflowNotification>());
            rows.Select(row => (row.UserId, row.Kind)).ShouldBe(Enumerable.Repeat((ann, NotificationKind.Waiting), entries));
            var state = (await ReadAsync(rows => rows.Set<WorkflowState>().Where(state => state.DocumentId == id))).ShouldHaveSingleItem();
            (state.Stage, state.Version, state.EnteredById).ShouldBe(("review", entries == 1 ? 2 : 1, bob));
        }

        Task DeliverAsync(Guid entry, params int[] versions) => Task.WhenAll(Enumerable.Range(0, 6).Select(at => Task.Run(
            () => RunAsync<WorkflowService>(workflows => workflows.RewriteStaleAsync(SavedBy(bob, entry, versions[at % versions.Length]), Token)),
            Token)));
    }

    // A reviewer who has not read that a draft waits is told no more of it, in the transaction of the move.
    [Fact]
    public async Task AReviewerHasOneUnreadNoticeThatAnEntryWaits()
    {
        var (ann, bob, eve) = (await UserAsync("ann"), await UserAsync("bob"), await UserAsync("eve"));
        var id = Guid.Empty;
        await RunAsAgentAsync(bob, async content => id = (Guid)(await content.CreateAsync("article", new ContentDocument { ["title"] = "One" }, Token))["id"]!);
        await RunAsync<WorkflowService>(workflows => workflows.RewriteStaleAsync(SavedBy(bob, id, 1), Token));

        await SaveAsync(1);
        (await ToldAsync()).ShouldBe([ann, eve], ignoreOrder: true);
        await RunAsync<WorkflowStore>(store => store.MarkReadAsync(ann, DefaultSite.Id, null, Token));
        await SaveAsync(2);
        await SaveAsync(3);

        (await ToldAsync()).ShouldBe([ann, ann, eve], ignoreOrder: true);
        (await ReadAsync(rows => rows.Set<WorkflowMove>())).Count.ShouldBe(4);

        async Task SaveAsync(int version)
        {
            await RunAsAgentAsync(bob, content => content.PatchAsync("article", id, new ContentDocument { ["title"] = $"Title {version}" }, version, Token));
            await RunAsync<WorkflowService>(workflows => workflows.RewriteStaleAsync(SavedBy(bob, id, version + 1), Token));
        }

        async Task<List<Guid>> ToldAsync() => [.. (await ReadAsync(rows => rows.Set<WorkflowNotification>())).Select(row => row.UserId)];
    }

    // The event of a save finds the state at a later version. Only a transition, or the stage itself, says that it was dealt with.
    [Fact]
    public async Task ASaveOfAnAgentIsDoneWithOnceItWasAtTheStageOrTookATransition()
    {
        var bob = await UserAsync("bob");
        var id = Guid.Empty;
        await RunAsync<IContentService>(async content => id = (Guid)(await content.CreateAsync("article", new ContentDocument { ["title"] = "One" }, Token))["id"]!);
        await TakeAsync(id, "submit");
        for (var version = 1; version <= 2; version++)
        {
            await RunAsAgentAsync(bob, content => content.PatchAsync("article", id, new ContentDocument { ["title"] = $"Title {version}" }, version, Token));
        }

        await RunAsync<WorkflowService>(workflows => workflows.RewriteStaleAsync(new EntryDraftSavedEvent("article", id, "", 3) { Source = SavedBy(bob, id, 3).Source with { Origin = Origin.Api } }, Token));
        (await StageAsync()).ShouldBe(("draft", 3));

        await RunAsync<WorkflowService>(workflows => workflows.RewriteStaleAsync(SavedBy(bob, id, 2), Token));
        (await StageAsync()).ShouldBe(("review", 3));

        await RunAsync<IWorkflowService>(workflows => workflows.TransitionAsync("article", id, "reject", new WorkflowTransitionRequest(3), cancellationToken: Token));
        await RunAsync<WorkflowService>(workflows => workflows.RewriteStaleAsync(SavedBy(bob, id, 2), Token));
        (await StageAsync()).ShouldBe(("draft", 3));

        // The transition out of the stage is what tells that a person has the draft, and the move of an edit is not one.
        var workflow = _host.Services.GetRequiredService<WorkflowDefinitions>().Workflows[0];
        await RunAsync<WorkflowStore>(async store =>
            (await store.LastOutOfAsync(new WorkflowSubject("article", id, "", new SiteId(DefaultSite.Id)), workflow, workflow.AgentDraftStage!, Token)).ShouldNotBeNull().Transition.ShouldBe("reject"));

        async Task<(string, int)> StageAsync()
        {
            var state = (await ReadAsync(rows => rows.Set<WorkflowState>())).ShouldHaveSingleItem();
            return (state.Stage, state.Version);
        }
    }

    private static EntryDraftSavedEvent SavedBy(Guid user, Guid id, int version) => new("article", id, "", version)
    {
        Source = new EventSource(Start, DefaultSite.Id, user, "bob", PrincipalKind.AdminUser, Origin.Mcp, "", "agent"),
    };

    private async Task RunAsAgentAsync(Guid user, Func<IContentService, Task> work)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var operations = scope.ServiceProvider.GetRequiredService<IOperationContextAccessor>();
        using var system = Begin(scope.ServiceProvider);
        var principal = new Principal(PrincipalKind.AdminUser, user, "bob", [KeyValuePair.Create("scope", "management")]);
        operations.Current = operations.Current! with { Principal = principal, Origin = Origin.Mcp, ClientId = "agent", Locale = DefaultSite.Locale };
        await work(scope.ServiceProvider.GetRequiredService<IContentService>());
    }

    private static WorkflowState StateOf(Guid id, DateTimeOffset at, string stage = "review") => new()
    {
        DocumentId = id,
        Locale = "",
        SiteId = DefaultSite.Id,
        Type = "article",
        Workflow = "editorial",
        Stage = stage,
        Version = 1,
        EnteredAt = at,
        EnteredByKind = PrincipalKind.AdminUser,
        EnteredById = Guid.CreateVersion7(),
        EnteredByName = "Ann",
    };

    private async Task<Guid> UserAsync(string name)
    {
        var user = new CmsUser { UserName = name, Email = $"{name}@example.com" };
        await RunAsync<CmsUserManager>(async users =>
        {
            (await users.CreateAsync(user)).Succeeded.ShouldBeTrue();
            (await users.AddToRolesAsync(user, [BuiltInRoles.SuperAdmin])).Succeeded.ShouldBeTrue();
        });
        return user.Id;
    }

    private async Task<Guid> CreateAsync()
    {
        var id = Guid.Empty;
        await RunAsync<IContentService>(async content => id = (Guid)(await content.CreateAsync("article", new ContentDocument { ["title"] = "One" }, Token))["id"]!);
        return id;
    }

    private Task TakeAsync(Guid id, string transition, params Guid[] assignees) =>
        RunAsync<IWorkflowService>(workflows => workflows.TransitionAsync("article", id, transition, new WorkflowTransitionRequest(1, Assignees: assignees), cancellationToken: Token));

    private Task AssignAsync(Guid id, Guid user) =>
        RunAsync<IWorkflowService>(workflows => workflows.AssignAsync("article", id, new WorkflowAssignRequest([user]), cancellationToken: Token));

    // Assigns with something done as the transaction begins. Null when it was assigned, else the code of the refusal.
    private async Task<string?> AssignMeanwhileAsync(Guid id, Guid user, Func<Task> meanwhile)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        _beginning.Context = scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>();
        _beginning.At = meanwhile;
        using var system = Begin(scope.ServiceProvider);
        try
        {
            await scope.ServiceProvider.GetRequiredService<IWorkflowService>().AssignAsync("article", id, new WorkflowAssignRequest([user]), cancellationToken: Token);
            return null;
        }
        catch (ValidationException refused)
        {
            return refused.Errors.ShouldHaveSingleItem().Code;
        }
    }

    private async Task<WorkflowQueuePage> QueueAsync(WorkflowQueueQuery query)
    {
        WorkflowQueuePage? page = null;
        await RunAsync<IWorkflowService>(async workflows => page = await workflows.QueueAsync(query, Token));
        return page!;
    }

    private async Task WriteAsync(IReadOnlyList<object> rows)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>();
        database.AddRange(rows);
        await database.SaveChangesAsync(Token);
    }

    private async Task<List<T>> ReadAsync<T>(Func<PluginDbContext<WorkflowsPlugin>, IQueryable<T>> query)
        where T : class
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>()).AsNoTracking().ToListAsync(Token);
    }

    private async Task RunAsync<TService>(Func<TService, Task> work)
        where TService : notnull
    {
        await using var scope = _host.Services.CreateAsyncScope();
        using var system = Begin(scope.ServiceProvider);
        await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static IDisposable Begin(IServiceProvider services) =>
        SystemOperation.Begin(services.GetRequiredService<IOperationContextAccessor>(), services.GetRequiredService<TimeProvider>(), Origin.Job, new SiteId(DefaultSite.Id));
}
