using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Sites;
using FluentCMS.Publishing;
using FluentCMS.Sites;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

public sealed class TransitionTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new();

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task ADraftIsPublishedOnceItWasSubmittedAndApprovedBySomebodyElse()
    {
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();

        var atStart = await author.WorkflowAsync(id);
        (atStart.Stage.Name, atStart.Version, atStart.EnteredVersion, atStart.Stale, atStart.EnteredBy, atStart.Locale).ShouldBe(("draft", 1, null, false, null, "en"));
        atStart.Transitions.Select(transition => transition.Name).ShouldBe(["submit"]);
        atStart.Tasks.ShouldBe([new WorkflowTaskInfo("approval", "approval", "open")]);
        atStart.History.ShouldBeEmpty();
        atStart.Gate.ShouldBe(new WorkflowGateInfo(false, "FCMS1820", "The draft is at the stage 'Draft' of the workflow 'Editorial review', and is published from 'Approved'.", false));
        (await _workflows.StateAsync(id)).ShouldBeNull();
        (await GateAsync(() => editor.PublishAsync(id))).ShouldBe("FCMS1820");

        var submitted = await author.TakeAsync(_workflows, id, "submit", comment: "  Please look.  ");
        (submitted.Stage.Name, submitted.EnteredVersion, submitted.EnteredBy).ShouldBe(("review", 1, new WorkflowActor(PrincipalKind.AdminUser, author.Principal.Id, author.Principal.Name)));
        submitted.Transitions.ShouldBeEmpty();
        (await GateAsync(() => editor.PublishAsync(id))).ShouldBe("FCMS1820");

        (await editor.WorkflowAsync(id)).Transitions.Select(transition => transition.Name).ShouldBe(["approve", "reject"]);
        var approved = await editor.TakeAsync(_workflows, id, "approve");
        (approved.Stage, approved.Gate).ShouldBe((new WorkflowStageInfo("approved", "Approved", true), new WorkflowGateInfo(true, null, null, false)));
        approved.History.Select(move => (move.Transition, move.From, move.To, move.Version, move.Actor.Id, move.Comment)).ShouldBe(
        [
            ("approve", "review", "approved", 1, editor.Principal.Id, null),
            ("submit", "draft", "review", 1, author.Principal.Id, "Please look."),
        ]);

        await editor.PublishAsync(id);

        (await editor.WorkflowAsync(id)).Stage.Name.ShouldBe("approved");
        await editor.PublishAsync(id);
    }

    [Fact]
    public async Task ATransitionIsForTheVersionItsCallerRead()
    {
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");
        await author.EditAsync(id, 1, "Two");

        (await RefusedAsync(() => editor.TakeAsync(_workflows, id, "approve", version: 1))).ShouldBe("FCMS1824");
        // The edit took the entry out of review, so there is nothing to approve in the new version either.
        (await RefusedAsync(() => editor.TakeAsync(_workflows, id, "approve", version: 2))).ShouldBe("FCMS1823");
        (await InvalidAsync(() => editor.RunAsync<IWorkflowService, EntryWorkflow>(workflows => workflows.TransitionAsync("article", id, "submit", new WorkflowTransitionRequest(null), cancellationToken: Token)))).ShouldBe("FCMS1830");
        (await _workflows.StateAsync(id))!.Version.ShouldBe(1);
    }

    [Fact]
    public async Task ATransitionLeavesTheStageTheEntryIsAt()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await (await _workflows.UserAsync("Author")).CreateAsync();

        (await RefusedAsync(() => admin.TakeAsync(_workflows, id, "approve"))).ShouldBe("FCMS1823");
        (await RefusedAsync(() => admin.TakeAsync(_workflows, id, "reject", comment: "No."))).ShouldBe("FCMS1823");
        (await RefusedAsync(() => admin.TakeAsync(_workflows, id, "clear"))).ShouldBe("FCMS1822");
        await admin.TakeAsync(_workflows, id, "submit");
        (await RefusedAsync(() => admin.TakeAsync(_workflows, id, "submit"))).ShouldBe("FCMS1823");
        (await _workflows.RowsAsync(id)).ShouldBe((1, 1, 1));
    }

    [Fact]
    public async Task ACommentIsRequiredWhereTheTransitionSaysSoAndHoldsAtMost2000Characters()
    {
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        (await InvalidAsync(() => author.TakeAsync(_workflows, id, "submit", comment: new string('x', 2001)))).ShouldBe("FCMS1826");
        (await InvalidAsync(() => author.TakeAsync(_workflows, id, "submit", comment: "a\0b"))).ShouldBe("FCMS1826");
        await author.TakeAsync(_workflows, id, "submit", comment: new string('x', 2000));

        (await InvalidAsync(() => editor.TakeAsync(_workflows, id, "reject"))).ShouldBe("FCMS1825");
        (await InvalidAsync(() => editor.TakeAsync(_workflows, id, "reject", comment: "   "))).ShouldBe("FCMS1825");

        (await editor.TakeAsync(_workflows, id, "reject", comment: "Too short.")).Stage.Name.ShouldBe("draft");
        (await author.WorkflowAsync(id)).History[0].Comment.ShouldBe("Too short.");
    }

    // Two reviewers at once: both read the entry in review, and one of their transitions is made.
    [Fact]
    public async Task OfTwoTransitionsAtOnceOneIsMade()
    {
        var author = await _workflows.UserAsync("Author");
        var (first, second) = (await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        for (var round = 0; round < 5; round++)
        {
            var id = await author.CreateAsync();
            await author.TakeAsync(_workflows, id, "submit");

            var outcomes = await Task.WhenAll(
                Task.Run(() => CodeAsync(first, id, "approve", null), Token),
                Task.Run(() => CodeAsync(second, id, "reject", "No."), Token));

            outcomes.Order().ShouldBe(["", "FCMS1823"]);
            (await _workflows.RowsAsync(id)).ShouldBe((1, 1, 2));
        }
    }

    [Fact]
    public async Task AnUnlocalizedTypeHasOneStateAndAGlobalOneNoSite()
    {
        var (admin, other) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Super Admin"));
        await _workflows.AddLocaleAsync("fr");
        var page = await admin.CreateAsync("page");
        await admin.TakeAsync(_workflows, page, "submit", type: "page", locale: "fr");
        var approved = await other.TakeAsync(_workflows, page, "approve", type: "page", locale: "en");
        (approved.Locale, approved.Stage.Name).ShouldBe(("", "approved"));
        (await _workflows.StateAsync(page, ""))!.SiteId.ShouldBe(DefaultSite.Id);
        await admin.PublishAsync(page, "page");

        // A state of a global type is of the entry, whichever site moves it.
        var site = await _workflows.SiteAsync();
        var term = await admin.CreateAsync("term");
        await admin.In(site).TakeAsync(_workflows, term, "submit", type: "term");
        (await _workflows.StateAsync(term, ""))!.SiteId.ShouldBeNull();
        await other.TakeAsync(_workflows, term, "approve", type: "term");
        await admin.In(site).PublishAsync(term, "term");
    }

    [Fact]
    public async Task EachLocaleHasAStageOfItsOwn()
    {
        var (admin, other) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Super Admin"));
        await _workflows.AddLocaleAsync("fr");
        var id = await admin.CreateAsync();
        await admin.AddFrenchAsync(id);

        await admin.TakeAsync(_workflows, id, "submit", locale: "en");
        await other.TakeAsync(_workflows, id, "approve", locale: "en");

        (await admin.WorkflowAsync(id, locale: "fr")).Stage.Name.ShouldBe("draft");
        await admin.PublishAsync(id, locale: "en");
        (await GateAsync(() => admin.PublishAsync(id, locale: "fr"))).ShouldBe("FCMS1820");
        (await InvalidAsync(() => admin.WorkflowAsync(id, locale: "all"))).ShouldBe("FCMS1830");
    }

    // A transition for an agent is the definition's to allow, whatever the permissions of its user.
    [Fact]
    public async Task AnAgentTakesATransitionThatAllowsAgentsAlone()
    {
        var user = await _workflows.Host.CreateUserAsync("Super Admin", cancellationToken: Token);
        var agent = _workflows.Host.As(user, Origin.Mcp);
        var author = await _workflows.UserAsync("Author");
        var id = await author.CreateAsync();

        (await agent.TakeAsync(_workflows, id, "submit")).Transitions.ShouldBeEmpty();
        await author.EditAsync(id, 1, "Two");
        await author.TakeAsync(_workflows, id, "submit");

        (await RefusedAsync(() => agent.TakeAsync(_workflows, id, "approve"))).ShouldBe("FCMS1831");
        (await agent.WorkflowAsync(id)).History[^1].Origin.ShouldBe(Origin.Mcp);
    }

    [Fact]
    public async Task AScheduleWaitsForTheReviewAndABypassNeedsItsPermission()
    {
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var bypasser = await _workflows.UserAsync(("content.article.*", null), ("workflows.editorial.bypass", null));
        var id = await author.CreateAsync();
        var schedule = ScheduleRequest.At(ScheduleAction.Publish, _workflows.Host.Time.GetUtcNow().AddHours(1));

        (await GateAsync(() => editor.Content().ScheduleAsync("article", id, schedule, cancellationToken: Token))).ShouldBe("FCMS1820");
        (await GateAsync(() => editor.Content().PublishAsync("article", id, new PublishOptions { BypassGate = true }, Token))).ShouldBe("FCMS1820");
        (await bypasser.WorkflowAsync(id)).Gate.CanBypass.ShouldBeTrue();
        await bypasser.Content().PublishAsync("article", id, new PublishOptions { BypassGate = true }, Token);

        // The draft was published past the gate, which leaves the entry at its stage.
        (await author.WorkflowAsync(id)).Stage.Name.ShouldBe("draft");
        (await _workflows.ActivityAsync("content.publish_gate_bypassed")).ShouldHaveSingleItem().Details!.ShouldContain("workflows.editorial.bypass");
    }

    private async Task<string> CodeAsync(Testing.TestActor actor, Guid id, string transition, string? comment)
    {
        try
        {
            await actor.TakeAsync(_workflows, id, transition, version: 1, comment: comment);
            return "";
        }
        catch (PluginException refused)
        {
            return refused.Code;
        }
    }
}
