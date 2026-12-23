using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

public sealed class QueueTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new();

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task ItListsWhatWaitsForTheCallerTheLongestWaitingFirst()
    {
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var (first, second, draft, approved) = (await author.CreateAsync(title: "First"), await author.CreateAsync("page", "Second"), await author.CreateAsync(), await author.CreateAsync());
        await author.TakeAsync(_workflows, second, "submit", type: "page");
        await author.TakeAsync(_workflows, first, "submit", assignees: editor);
        await author.TakeAsync(_workflows, approved, "submit");
        await editor.TakeAsync(_workflows, approved, "approve");

        var page = await editor.QueueAsync();
        page.NextCursor.ShouldBeNull();
        page.Items.Select(item => (item.EntryId, item.Label, item.Stage.Name)).ShouldBe([(second, "Second", "review"), (first, "First", "review"), (approved, "One", "approved")]);
        var item = page.Items[1];
        (item.Type, item.Locale, item.Version, item.Workflow, item.EnteredBy!.Id, item.Assignees[0].Id).ShouldBe(("article", "en", 1, "editorial", author.Principal.Id, editor.Principal.Id));
        // An author holds the transition out of the first stage alone, and an entry that never moved has no state.
        (await author.QueuedAsync()).ShouldBeEmpty();
        (await author.WorkflowAsync(draft)).Stage.Name.ShouldBe("draft");
    }

    [Fact]
    public async Task TheFiltersNarrowIt()
    {
        await _workflows.AddLocaleAsync("fr");
        var (author, editor, other) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var (mine, theirs, free, page) = (await author.CreateAsync(), await author.CreateAsync(), await author.CreateAsync(), await author.CreateAsync("page"));
        await author.AddFrenchAsync(free);
        await author.TakeAsync(_workflows, mine, "submit", assignees: editor);
        await author.TakeAsync(_workflows, theirs, "submit", assignees: other);
        await author.TakeAsync(_workflows, free, "submit", locale: "fr");
        await author.TakeAsync(_workflows, page, "submit", type: "page");
        await other.TakeAsync(_workflows, page, "approve", type: "page");

        (await editor.QueuedAsync(new() { Assignee = "me" })).ShouldBe([mine]);
        (await editor.QueuedAsync(new() { Assignee = other.Principal.Id.ToString("D") })).ShouldBe([theirs]);
        (await editor.QueuedAsync(new() { Assignee = "none" })).ShouldBe([free, page]);
        (await editor.QueuedAsync(new() { Stage = "review" })).ShouldBe([mine, theirs, free]);
        (await editor.QueuedAsync(new() { Stage = "approved" })).ShouldBe([page]);
        (await editor.QueuedAsync(new() { Type = "page" })).ShouldBe([page]);
        (await editor.QueuedAsync(new() { Locale = "fr" })).ShouldBe([free, page]);
        (await editor.QueuedAsync(new() { Stage = "other" })).ShouldBeEmpty();
        (await editor.QueuedAsync(new() { Type = "other" })).ShouldBeEmpty();
        (await InvalidAsync(() => editor.QueueAsync(new() { Assignee = "him" }))).ShouldBe("FCMS1830");
        (await InvalidAsync(() => editor.QueueAsync(new() { PageSize = 101 }))).ShouldBe("FCMS1830");
        (await InvalidAsync(() => editor.QueueAsync(new() { Cursor = "nonsense" }))).ShouldBe("FCMS1830");

        // Assigned to somebody who may not take it any more is assigned to nobody.
        await _workflows.TakeRolesAsync(other);
        (await editor.QueuedAsync(new() { Assignee = "none" })).ShouldBe([theirs, free, page]);
        (await editor.QueuedAsync(new() { Assignee = other.Principal.Id.ToString("D") })).ShouldBeEmpty();
    }

    // What the caller may not read is neither listed nor told by a page: the pages hold every entry the caller may read, once.
    [Fact]
    public async Task ItHoldsNothingTheCallerMayNotReadAndPagesOverTheRest()
    {
        await _workflows.AddLocaleAsync("fr");
        var admin = await _workflows.UserAsync("Super Admin");
        var popular = await _workflows.UserAsync(("content.article.read", new PermissionConstraints { RowRule = WorkflowHost.PopularRule }), ("workflows.editorial.approve", null));
        var french = await _workflows.UserAsync(("content.article.read", new PermissionConstraints { Locales = ["fr"] }), ("workflows.editorial.approve", null));
        var pages = await _workflows.UserAsync(("content.page.read", null), ("workflows.editorial.approve", null));
        List<Guid> read = [];
        for (var at = 0; at < 12; at++)
        {
            var id = await admin.CreateAsync(views: at % 3 == 0 ? 9 : 1);
            if (at == 0)
            {
                await admin.AddFrenchAsync(id);
            }

            await admin.TakeAsync(_workflows, id, "submit");
            if (at % 3 == 0)
            {
                read.Add(id);
            }
        }

        await admin.TakeAsync(_workflows, read[0], "submit", locale: "fr");

        (await popular.QueuedAsync(new() { PageSize = 1, Locale = "en" })).ShouldBe(read);
        (await popular.QueuedAsync(new() { PageSize = 3, Locale = "en" })).ShouldBe(read);
        (await popular.QueueAsync(new() { PageSize = 4, Locale = "en" })).Items.Count.ShouldBe(4);
        (await french.QueueAsync()).Items.Select(item => (item.EntryId, item.Locale)).ShouldBe([(read[0], "fr")]);
        (await pages.QueuedAsync()).ShouldBeEmpty();
    }

    // Row rules and locales of the update decide who may leave the first stage, and four eyes who may approve.
    [Fact]
    public async Task ItHoldsOnlyWhatTheCallerMayTakeFurther()
    {
        await using var workflows = new WorkflowHost(plugin => plugin.Add("one", "One", flow => flow
            .Stage("draft", "Draft").Stage("review", "In review").Stage("done", "Done", stage => stage.RequiredForPublish())
            .Transition("submit", "draft", "review").Transition("approve", "review", "done").Transition("back", "done", "draft").ForTypes("article")));
        var admin = await workflows.UserAsync("Super Admin");
        var reviewer = await workflows.UserAsync("Super Admin");
        var popular = await workflows.UserAsync(("content.article.read", null), ("content.article.update", new PermissionConstraints { RowRule = WorkflowHost.PopularRule }), ("workflows.one.submit", null));
        var reader = await workflows.UserAsync(("content.article.read", null), ("workflows.one.submit", null));
        var (one, two) = (await admin.CreateAsync(views: 1), await admin.CreateAsync(views: 9));
        foreach (var id in (Guid[])[one, two])
        {
            await admin.TakeAsync(workflows, id, "submit");
        }

        (await admin.QueuedAsync()).ShouldBeEmpty();
        (await reviewer.QueuedAsync()).ShouldBe([one, two]);
        foreach (var id in (Guid[])[one, two])
        {
            await reviewer.TakeAsync(workflows, id, "approve");
            await reviewer.TakeAsync(workflows, id, "back");
        }

        (await popular.QueuedAsync()).ShouldBe([two]);
        (await reader.QueuedAsync()).ShouldBeEmpty();
        (await admin.QueuedAsync()).ShouldBe([one, two]);
    }

    // The draft moved on, and no handler has run.
    [Fact]
    public async Task AStaleEntryIsNotAtTheStageItLeft()
    {
        var (admin, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var id = await admin.CreateAsync();
        await admin.TakeAsync(_workflows, id, "submit", assignees: editor);
        await admin.EditAsync(id, 1, "Two");

        (await editor.QueuedAsync(new() { Stage = "review" })).ShouldBeEmpty();
        (await editor.QueuedAsync(new() { Assignee = "me" })).ShouldBeEmpty();
        var item = (await editor.QueueAsync()).Items.ShouldHaveSingleItem();
        (item.Stage.Name, item.Version, item.Label, item.EnteredBy, item.Assignees.Count).ShouldBe(("draft", 2, "Two", null, 0));

        await _workflows.PumpAsync();
        (await editor.QueuedAsync(new() { Stage = "draft" })).ShouldBe([id]);
        (await editor.QueuedAsync(new() { Stage = "review" })).ShouldBeEmpty();
    }

    // The save of one locale moves the draft of another on, for which there is no event.
    [Fact]
    public async Task ASharedFieldMovesTheStoredStateOfTheOtherLocales()
    {
        await _workflows.AddLocaleAsync("fr");
        var (admin, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var id = await admin.CreateAsync();
        await admin.AddFrenchAsync(id);
        await admin.TakeAsync(_workflows, id, "submit", locale: "fr");
        await editor.TakeAsync(_workflows, id, "approve", locale: "fr");
        await _workflows.PumpAsync();
        (await _workflows.StateAsync(id, "fr"))!.Stage.ShouldBe("approved");

        var version = (await admin.WorkflowAsync(id)).Version;
        await admin.Content().PatchAsync("article", id, new ContentDocument { ["tagline"] = "For all" }, version, Token);
        await _workflows.PumpAsync();

        (await _workflows.StateAsync(id, "fr"))!.Stage.ShouldBe("draft");
        (await editor.QueuedAsync(new() { Locale = "fr", Stage = "draft" })).ShouldBe([id]);
    }

    [Fact]
    public async Task ItIsOfItsSiteAndLeavesOutTheTrash()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var site = await _workflows.SiteAsync();
        var (here, there, term, trashed) = (await admin.CreateAsync(), await admin.In(site).CreateAsync(), await admin.CreateAsync("term", "Word"), await admin.CreateAsync());
        await admin.TakeAsync(_workflows, here, "submit");
        await admin.In(site).TakeAsync(_workflows, there, "submit");
        await admin.TakeAsync(_workflows, term, "submit", type: "term");
        await admin.TakeAsync(_workflows, trashed, "submit");
        await admin.Content().DeleteAsync("article", trashed, Token);
        var limited = (await _workflows.UserAsync(("content.*.*", new PermissionConstraints { Sites = [site] }), ("workflows.editorial.*", new PermissionConstraints { Sites = [site] }))).In(site);

        (await admin.QueuedAsync()).ShouldBe([here, term]);
        (await admin.In(site).QueuedAsync()).ShouldBe([there, term]);
        // Every site shares a global entry, and a grant in one does not move it.
        (await limited.QueuedAsync()).ShouldBe([there]);
    }

    [Fact]
    public async Task AStageThatIsGoneIsReadAsTheFirst()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();
        await admin.TakeAsync(_workflows, id, "submit");
        await _workflows.RenameStoredStageAsync(id, "gone");

        (await admin.QueueAsync()).Items.ShouldHaveSingleItem().Stage.Name.ShouldBe("draft");
        (await admin.QueuedAsync(new() { Stage = "review" })).ShouldBeEmpty();
        await _workflows.RenameStoredStageAsync(id, "in-review");
        (await admin.QueuedAsync(new() { Stage = "review" })).ShouldBe([id]);
    }
}
