using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

public sealed class AssigneeTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new();

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task ATransitionAssignsTheEntryUntilItsStageChanges()
    {
        var (author, ann, bob) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();

        var submitted = await author.TakeAsync(_workflows, id, "submit", assignees: [ann, bob, ann]);
        submitted.Assignees.Select(assignee => assignee.Id).ShouldBe([ann.Principal.Id, bob.Principal.Id], ignoreOrder: true);
        (await bob.WorkflowAsync(id)).Assignees.Count.ShouldBe(2);

        (await ann.TakeAsync(_workflows, id, "reject", comment: "No.")).Assignees.ShouldBeEmpty();
        (await _workflows.AssigneeRowsAsync(id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AssigningReplacesTheAssigneesAndTellsTheActivityLogWhoTheyAre()
    {
        var (editor, ann, bob) = (await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await editor.CreateAsync();
        await editor.TakeAsync(_workflows, id, "submit");

        await editor.AssignAsync(_workflows, id, ann);
        (await editor.AssignAsync(_workflows, id, bob)).Assignees.ShouldHaveSingleItem().Id.ShouldBe(bob.Principal.Id);
        // The same again changes nothing, so a request that is sent twice tells nobody twice.
        await editor.AssignAsync(_workflows, id, bob);
        (await editor.AssignAsync(_workflows, id)).Assignees.ShouldBeEmpty();

        var rows = await _workflows.ActivityAsync("workflows.assigned");
        rows.Count.ShouldBe(3);
        (rows[1].ActorId, rows[1].TargetId, rows[1].Locale).ShouldBe((editor.Principal.Id, id.ToString("D"), "en"));
        rows[1].Details!.ShouldContain(bob.Principal.Id.ToString("D"));
        (await _workflows.NotificationsAsync(bob)).Count(row => row.Kind == NotificationKind.Assigned).ShouldBe(1);
        (await editor.WorkflowAsync(id)).Stage.Name.ShouldBe("review");
    }

    // Who may be assigned: an active admin user who may take the entry out of its stage, in its site and locale.
    [Fact]
    public async Task WhoeverCannotTakeTheEntryFurtherIsRefused()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        await _workflows.AddLocaleAsync("fr");
        var gone = await _workflows.UserAsync("Editor");
        await _workflows.DeactivateAsync(gone);
        TestActor[] refused =
        [
            gone,
            await _workflows.UserAsync("Author"),
            await _workflows.KeyOfAsync(admin),
            await _workflows.UserAsync(("workflows.editorial.approve", null)),
            await _workflows.UserAsync(("content.article.read", null), ("workflows.editorial.submit", null)),
            await _workflows.UserAsync(("content.article.read", new PermissionConstraints { Locales = ["fr"] }), ("workflows.editorial.approve", null)),
            await _workflows.UserAsync(("content.article.read", null), ("workflows.editorial.approve", new PermissionConstraints { Sites = [await _workflows.SiteAsync()] })),
            await _workflows.UserAsync(("content.article.read", new PermissionConstraints { RowRule = WorkflowHost.PopularRule }), ("workflows.editorial.approve", null)),
        ];
        var id = await admin.CreateAsync(views: 1);

        foreach (var user in refused)
        {
            (await InvalidAsync(() => admin.TakeAsync(_workflows, id, "submit", assignees: user))).ShouldBe("FCMS1832");
        }

        await admin.TakeAsync(_workflows, id, "submit");
        foreach (var user in refused)
        {
            (await InvalidAsync(() => admin.AssignAsync(_workflows, id, user))).ShouldBe("FCMS1832");
        }

        (await _workflows.StateAsync(id))!.Stage.ShouldBe("review");
        (await _workflows.AssigneeRowsAsync(id)).ShouldBeEmpty();

        var popular = await admin.CreateAsync(views: 9);
        (await admin.TakeAsync(_workflows, popular, "submit", assignees: refused[^1])).Assignees.ShouldHaveSingleItem();
    }

    // A transition out of the first stage takes the update of the entry.
    [Fact]
    public async Task AtTheFirstStageTheRowRuleOfTheUpdateHoldsToo()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var popular = await _workflows.UserAsync(("content.article.read", null), ("content.article.update", new PermissionConstraints { RowRule = WorkflowHost.PopularRule }), ("workflows.editorial.*", null));
        var (one, two) = (await admin.CreateAsync(views: 1), await admin.CreateAsync(views: 9));

        (await InvalidAsync(() => admin.AssignAsync(_workflows, one, popular))).ShouldBe("FCMS1832");
        (await admin.AssignAsync(_workflows, two, popular)).Assignees.ShouldHaveSingleItem();
        (await admin.WorkflowAsync(two)).Version.ShouldBe(1);
        // Out of any other stage a read is enough.
        (await admin.TakeAsync(_workflows, one, "submit", assignees: popular)).Assignees.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AssigningNeedsItsPermissionWhichForAGlobalTypeHasNoSiteLimit()
    {
        var (admin, author) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Author"));
        var site = await _workflows.SiteAsync();
        var here = new PermissionConstraints { Sites = [site] };
        var limited = (await _workflows.UserAsync(("content.term.*", here), ("workflows.editorial.*", here))).In(site);
        var reviewer = await _workflows.UserAsync(("content.term.read", here), ("workflows.editorial.approve", null));
        var id = await admin.CreateAsync("term");
        await admin.TakeAsync(_workflows, id, "submit", type: "term");
        var article = await author.CreateAsync();

        (await Should.ThrowAsync<PermissionDeniedException>(() => author.AssignAsync(_workflows, article, admin))).Permission.ShouldBe("workflows.editorial.assign");
        (await Should.ThrowAsync<PermissionDeniedException>(() => limited.AssignAsync(_workflows, id, "term", admin))).Permission.ShouldBe("workflows.editorial.assign");
        // Nor is one who holds the transition in a site alone somebody to assign it to.
        (await InvalidAsync(() => admin.In(site).AssignAsync(_workflows, id, "term", limited))).ShouldBe("FCMS1832");
        (await admin.In(site).AssignAsync(_workflows, id, "term", reviewer)).Assignees.ShouldHaveSingleItem();
        await Should.ThrowAsync<EntryNotFoundException>(() => admin.AssignAsync(_workflows, Guid.CreateVersion7(), admin));
    }

    [Fact]
    public async Task AnAssigneeWhoIsDeactivatedOrLosesThePermissionIsNoneAnyMore()
    {
        var (admin, ann, bob, cat) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await admin.CreateAsync();
        await admin.TakeAsync(_workflows, id, "submit", assignees: [ann, bob, cat]);

        await _workflows.DeactivateAsync(ann);
        await _workflows.TakeRolesAsync(bob);

        // Before and after the handler of the deactivation, which removes the rows of the user.
        (await admin.WorkflowAsync(id)).Assignees.ShouldHaveSingleItem().Id.ShouldBe(cat.Principal.Id);
        (await _workflows.AssigneeRowsAsync(id)).Count.ShouldBe(3);
        await _workflows.PumpAsync();
        (await admin.WorkflowAsync(id)).Assignees.ShouldHaveSingleItem().Id.ShouldBe(cat.Principal.Id);
        (await _workflows.AssigneeRowsAsync(id)).ShouldBe([bob.Principal.Id, cat.Principal.Id], ignoreOrder: true);
        (await _workflows.NotificationsAsync(ann)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEditEndsTheAssignmentOfAReviewAtOnce()
    {
        var (admin, ann) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var id = await admin.CreateAsync();
        await admin.TakeAsync(_workflows, id, "submit", assignees: ann);

        await admin.EditAsync(id, 1, "Two");
        (await admin.WorkflowAsync(id)).Assignees.ShouldBeEmpty();
        // An assignment before the handler ran is of the stage of the edit, and the handler leaves it.
        var assigned = await admin.AssignAsync(_workflows, id, ann);
        (assigned.Stage.Name, assigned.Stale, assigned.Assignees.Count).ShouldBe(("draft", false, 1));
        await _workflows.PumpAsync();

        (await admin.WorkflowAsync(id)).Assignees.ShouldHaveSingleItem().Id.ShouldBe(ann.Principal.Id);
        // At the stage of an edit already, so another edit does not end it.
        await admin.EditAsync(id, 2, "Three");
        (await admin.WorkflowAsync(id)).Assignees.Count.ShouldBe(1);
        await _workflows.PumpAsync();
        (await admin.WorkflowAsync(id)).Assignees.Count.ShouldBe(1);
    }

    // The assignment writes the move that the handler of the save has not written yet, and it is still the move of the save.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAssignmentBeforeTheSaveIsHandledNamesWhoSavedInTheHistory(bool byAnAgent)
    {
        var (author, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var (agent, client) = AgentTests.AgentOf(_workflows, author);
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");
        await (byAnAgent ? agent : author).EditAsync(id, 1, "Two");

        var assigned = await editor.AssignAsync(_workflows, id, editor);
        await _workflows.PumpAsync();

        var move = (await editor.WorkflowAsync(id)).History[0];
        (move.Transition, move.From, move.To, move.Version, move.Actor.Id).ShouldBe((null, "review", "draft", 2, author.Principal.Id));
        (move.Origin, move.ClientId).ShouldBe(byAnAgent ? (Origin.Mcp, client) : (Origin.Admin, null));
        assigned.EnteredBy!.Id.ShouldBe(author.Principal.Id);
    }

    // The state that an assignment makes is of no version: with OnEdit at another stage an edit would move the entry there.
    [Fact]
    public async Task AnEntryThatNeverMovedStaysAtTheFirstStageWhenItIsAssigned()
    {
        await using var workflows = new WorkflowHost(plugin => plugin.Add("one", "One", flow => flow
            .Stage("draft", "Draft").Stage("review", "In review").Stage("done", "Done", stage => stage.RequiredForPublish())
            .Transition("submit", "draft", "review", transition => transition.ForAuthors()).Transition("approve", "review", "done")
            .OnEdit("review").ForTypes("article")));
        var (editor, author) = (await workflows.UserAsync("Editor"), await workflows.UserAsync("Author"));
        var id = await author.CreateAsync();

        await editor.AssignAsync(workflows, id, author);
        await author.EditAsync(id, 1, "Two");
        await workflows.PumpAsync();

        var read = await author.WorkflowAsync(id);
        (read.Stage.Name, read.Stale, read.EnteredVersion, read.EnteredBy, read.History.Count, read.Assignees.Count, read.Gate.Code).ShouldBe(("draft", false, null, null, 0, 1, "FCMS1820"));
        (await author.QueuedAsync(new WorkflowQueueQuery { Assignee = "me" })).ShouldBe([id]);
        (await author.TakeAsync(workflows, id, "submit")).Assignees.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARequestNamesItsAssigneesAndNotTooMany()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();

        Task<EntryWorkflow> AssignAsync(IReadOnlyList<Guid>? ids) => admin.RunAsync<IWorkflowService, EntryWorkflow>(workflows => workflows.AssignAsync("article", id, new WorkflowAssignRequest(ids), cancellationToken: Token));

        (await InvalidAsync(() => AssignAsync(null))).ShouldBe("FCMS1830");
        (await InvalidAsync(() => AssignAsync([.. Enumerable.Range(0, 21).Select(_ => Guid.CreateVersion7())]))).ShouldBe("FCMS1832");
        // Nobody takes an approved entry further in a workflow without a way back.
        await _workflows.AttachAsync(null, ("article", "legal"));
        await admin.TakeAsync(_workflows, id, "clear");
        (await InvalidAsync(() => admin.AssignAsync(_workflows, id, admin))).ShouldBe("FCMS1832");
    }
}
