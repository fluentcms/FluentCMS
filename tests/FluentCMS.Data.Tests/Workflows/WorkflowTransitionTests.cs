using FluentCMS.Content;
using FluentCMS.Core.Events;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Data.Tests.Migrations;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Plugins;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Workflows;

// ADR 0014 on the provider of the run: of two transitions at once one is made, and one is for the version of the draft that
// is there when it is written. The rules of who may take one are tested with the plugin, on SQLite.
public sealed class WorkflowTransitionTests : IAsyncLifetime
{
    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly TransactionGate _beginning = new();
    private readonly IHost _host;

    public WorkflowTransitionTests()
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
                    .Transition("skip", "draft", "approved")
                    .Transition("approve", "review", "approved")
                    .Transition("reject", "review", "draft")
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

    // Both read the entry before either wrote. The first move of an entry adds its state, and a later one changes it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfTwoTransitionsFromOneStageTheOneThatCommitsFirstIsMade(bool first)
    {
        var id = await CreateAsync();
        if (!first)
        {
            await TakeAsync(id, "submit");
        }

        var (late, early) = first ? ("submit", "skip") : ("approve", "reject");

        (await RefusedAsync(id, late, meanwhile: () => TakeAsync(id, early))).ShouldBe("FCMS1823");

        _beginning.Passed.ShouldBeTrue();
        (await StateAsync(id)).Stage.ShouldBe(first ? "approved" : "draft");
        (await MovesAsync(id)).ShouldBe(first ? [early] : ["submit", early]);
    }

    [Fact]
    public async Task OfManyTransitionsAtOnceOneIsMade()
    {
        var id = await CreateAsync();
        var submitted = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => CodeAsync(id, "submit"), Token)));
        var decided = await Task.WhenAll(Enumerable.Range(0, 6).Select(at => Task.Run(() => CodeAsync(id, at % 2 == 0 ? "approve" : "reject"), Token)));

        submitted.Count(code => code is null).ShouldBe(1, string.Join(", ", submitted));
        submitted.OfType<string>().ShouldAllBe(code => code == "FCMS1823");
        // A reject leaves the entry where a submit alone moves it, so nothing follows either.
        decided.Count(code => code is null).ShouldBe(1, string.Join(", ", decided));
        decided.OfType<string>().ShouldAllBe(code => code == "FCMS1823");
        (await MovesAsync(id)).Count.ShouldBe(2);
        (await StateAsync(id)).Revision.ShouldBe(2);
    }

    [Fact]
    public async Task ATransitionWhoseDraftIsSavedAsItsWriteBeginsIsNotMade()
    {
        var id = await CreateAsync();
        await TakeAsync(id, "submit");

        (await RefusedAsync(id, "approve", meanwhile: () => SaveAsync(id, 1))).ShouldBe("FCMS1824");

        ((await StateAsync(id)).Stage, (await MovesAsync(id)).Count).ShouldBe(("review", 1));
    }

    // The handlers of the events and the SQL of the removals.
    [Fact]
    public async Task ASaveMovesTheStateOnAndAPurgeRemovesIt()
    {
        var (id, kept) = (await CreateAsync(), await CreateAsync());
        foreach (var entry in (Guid[])[id, kept])
        {
            await TakeAsync(entry, "submit", comment: new string('\u00e9', 2000));
        }

        await SaveAsync(id, 1);
        await DrainAsync();
        var state = await StateAsync(id);
        (state.Stage, state.Version).ShouldBe(("draft", 2));
        (await MovesAsync(id)).ShouldBe(["submit", null]);

        await RunAsync<IContentService>(content => content.DeleteAsync("article", id, Token));
        await RunAsync<IContentService>(content => content.PurgeAsync("article", id, Token));
        await DrainAsync();

        (await ReadAsync(rows => rows.Set<WorkflowState>().Select(row => row.DocumentId))).ShouldBe([kept]);
        (await ReadAsync(rows => rows.Set<WorkflowTask>().Select(row => row.DocumentId))).ShouldBe([kept]);
        (await ReadAsync(rows => rows.Set<WorkflowMove>().Select(row => row.DocumentId))).ShouldBe([kept]);
    }

    // A type taken off its workflow loses its states and tasks, and keeps the history.
    [Fact]
    public async Task ATypeThatNoLongerUsesTheWorkflowLosesItsStates()
    {
        var id = await CreateAsync();
        await TakeAsync(id, "submit");
        await RunAsync<WorkflowStore>(store => store.RemoveAttachedAsync(DefaultSite.Id, "article", "editorial", DateTimeOffset.UtcNow.AddMinutes(1), Token));

        (await ReadAsync(rows => rows.Set<WorkflowState>().Select(row => row.DocumentId))).ShouldBeEmpty();
        (await ReadAsync(rows => rows.Set<WorkflowTask>().Select(row => row.DocumentId))).ShouldBeEmpty();
        (await MovesAsync(id)).ShouldBe(["submit"]);
    }

    private async Task<Guid> CreateAsync()
    {
        var id = Guid.Empty;
        await RunAsync<IContentService>(async content => id = (Guid)(await content.CreateAsync("article", new ContentDocument { ["title"] = "One" }, Token))["id"]!);
        return id;
    }

    private Task SaveAsync(Guid id, int version) =>
        RunAsync<IContentService>(content => content.PatchAsync("article", id, new ContentDocument { ["title"] = $"After {version}" }, version, Token));

    private Task TakeAsync(Guid id, string transition, string? comment = null) =>
        RunAsync<IWorkflowService>(workflows => workflows.TransitionAsync("article", id, transition, new WorkflowTransitionRequest(1, comment), cancellationToken: Token));

    // Takes a transition with something done as its transaction begins, which is after it read the entry and its state.
    private async Task<string> RefusedAsync(Guid id, string transition, Func<Task> meanwhile)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        _beginning.Context = scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>();
        _beginning.At = meanwhile;
        using var system = Begin(scope.ServiceProvider);
        return (await Should.ThrowAsync<PluginException>(() => scope.ServiceProvider.GetRequiredService<IWorkflowService>()
            .TransitionAsync("article", id, transition, new WorkflowTransitionRequest(1), cancellationToken: Token))).Code;
    }

    // Null for a transition that was made.
    private async Task<string?> CodeAsync(Guid id, string transition)
    {
        try
        {
            await TakeAsync(id, transition);
            return null;
        }
        catch (PluginException refused)
        {
            return refused.Code;
        }
    }

    private async Task<WorkflowState> StateAsync(Guid id) => (await ReadAsync(rows => rows.Set<WorkflowState>().Where(state => state.DocumentId == id))).ShouldHaveSingleItem();

    private Task<List<string?>> MovesAsync(Guid id) =>
        ReadAsync(rows => rows.Set<WorkflowMove>().Where(move => move.DocumentId == id).OrderBy(move => move.OccurredAt).Select(move => move.Transition));

    private async Task<List<T>> ReadAsync<T>(Func<PluginDbContext<WorkflowsPlugin>, IQueryable<T>> query)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>()).ToListAsync(Token);
    }

    private async Task DrainAsync()
    {
        while (await _host.Services.GetRequiredService<OutboxDrainer>().DrainAsync(Token) > 0)
        {
        }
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
