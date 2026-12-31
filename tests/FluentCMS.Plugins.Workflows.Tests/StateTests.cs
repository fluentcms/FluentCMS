using FluentCMS.Content;
using FluentCMS.Core.Sites;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

// What becomes of a state when the draft, the definition or the settings change. Nothing is delivered from the outbox until
// PumpAsync, so a test that has not called it shows what holds without a handler.
public sealed class StateTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new();

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    public static TheoryData<string> Changes => ["save", "no-op", "restore", "discard", "shared"];

    // An approval is of one version. Every way to move the draft on closes the gate at once, before any handler has run.
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task AChangeOfTheDraftEndsItsApprovalBeforeAnyHandlerHasRun(string change)
    {
        var (admin, id) = await ApprovedAsync(published: change == "discard", french: change == "shared");

        await ChangeAsync(admin, id, change);

        (await _workflows.StateAsync(id))!.Stage.ShouldBe("approved");
        var stale = await admin.WorkflowAsync(id);
        (stale.Stage.Name, stale.Stale, stale.Gate.Code).ShouldBe(("draft", true, "FCMS1820"));
        stale.Version.ShouldBeGreaterThan(stale.EnteredVersion!.Value);
        (await GateAsync(() => admin.PublishAsync(id))).ShouldBe("FCMS1820");
    }

    [Fact]
    public async Task TheHandlerOfASaveMovesTheStoredStateToTheStageOfAnEdit()
    {
        var (admin, id) = await ApprovedAsync();
        await admin.EditAsync(id, 1, "Two");

        await _workflows.PumpAsync();

        var state = (await _workflows.StateAsync(id))!;
        (state.Stage, state.Version, state.EnteredById).ShouldBe(("draft", 2, admin.Principal.Id));
        var read = await admin.WorkflowAsync(id);
        (read.Stage.Name, read.Stale).ShouldBe(("draft", false));
        (read.History[0].Transition, read.History[0].From, read.History[0].To, read.History[0].Version).ShouldBe((null, "approved", "draft", 2));
        var row = (await _workflows.ActivityAsync("workflows.stage_changed"))[^1];
        (row.ActorId, row.TargetId, row.Locale).ShouldBe((admin.Principal.Id, id.ToString("D"), "en"));
        row.Details!.ShouldContain("\"approved\"");

        // At the stage of an edit already, so the next edit moves nothing on.
        await admin.EditAsync(id, 2, "Three");
        await _workflows.PumpAsync();
        ((await _workflows.StateAsync(id))!.Version, (await _workflows.RowsAsync(id)).Moves).ShouldBe((3, 3));
    }

    // The save was delivered after the entry was submitted at the version it made.
    [Fact]
    public async Task AHandlerThatRunsLateDoesNotUndoATransition()
    {
        var (admin, id) = await ApprovedAsync();
        await admin.EditAsync(id, 1, "Two");
        await admin.TakeAsync(_workflows, id, "submit");

        await _workflows.PumpAsync();

        ((await _workflows.StateAsync(id))!.Stage, (await admin.WorkflowAsync(id)).Stale).ShouldBe(("review", false));
    }

    [Fact]
    public async Task AnEditGoesToTheStageThatTheWorkflowNames()
    {
        await using var workflows = new WorkflowHost(plugin => plugin.Add("one", "One", flow => flow
            .Stage("draft", "Draft").Stage("review", "In review").Stage("done", "Done", stage => stage.RequiredForPublish())
            .Transition("submit", "draft", "review").Transition("approve", "review", "done")
            .OnEdit("review").ForTypes("article")));
        var (author, reviewer) = (await workflows.UserAsync("Super Admin"), await workflows.UserAsync("Super Admin"));
        var id = await author.CreateAsync();
        // An entry that never moved is at the first stage, however often it is saved.
        await author.EditAsync(id, 1, "Two");
        (await author.WorkflowAsync(id)).Stage.Name.ShouldBe("draft");
        await author.TakeAsync(workflows, id, "submit");
        await reviewer.TakeAsync(workflows, id, "approve");
        await author.EditAsync(id, 2, "Three");

        (await author.WorkflowAsync(id)).Stage.Name.ShouldBe("review");
        (await RefusedAsync(() => author.TakeAsync(workflows, id, "approve"))).ShouldBe("FCMS1827");
        (await reviewer.TakeAsync(workflows, id, "approve")).Stage.Name.ShouldBe("done");
    }

    [Fact]
    public async Task AStageKeepsItsEntriesUnderAFormerName()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();
        await admin.TakeAsync(_workflows, id, "submit");
        await _workflows.RenameStoredStageAsync(id, "in-review");

        (await admin.WorkflowAsync(id)).Stage.Name.ShouldBe("review");
        (await (await _workflows.UserAsync("Editor")).TakeAsync(_workflows, id, "approve")).Stage.Name.ShouldBe("approved");
    }

    [Fact]
    public async Task AStageThatIsGoneIsReadAsTheFirstAndRewrittenOnce()
    {
        var (admin, id) = await ApprovedAsync();
        await _workflows.RenameStoredStageAsync(id, "signed-off");

        (await GateAsync(() => admin.PublishAsync(id))).ShouldBe("FCMS1820");
        (await _workflows.StateAsync(id))!.Stage.ShouldBe("signed-off");
        var read = await admin.WorkflowAsync(id);
        (read.Stage.Name, read.Stale, read.EnteredBy!.Kind, read.History[0].From, read.History[0].Transition).ShouldBe(("draft", false, PrincipalKind.System, "signed-off", null));
        await admin.WorkflowAsync(id);

        (await _workflows.StateAsync(id))!.Stage.ShouldBe("draft");
        (await _workflows.RowsAsync(id)).Moves.ShouldBe(3);
        var row = (await _workflows.ActivityAsync("workflows.stage_changed"))[^1];
        (row.ActorType, row.Details!.Contains("signed-off", StringComparison.Ordinal)).ShouldBe((PrincipalKind.System, true));
    }

    [Fact]
    public async Task ASettingOfTheSiteOverridesTheDefaultAndTheDefaultTheCode()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var site = await _workflows.SiteAsync();
        var (here, there) = (await admin.CreateAsync(), await admin.In(site).CreateAsync());
        await _workflows.AttachAsync(null, ("article", "legal"), ("note", "legal"));
        await _workflows.AttachAsync(site, ("article", "none"));

        (await admin.WorkflowAsync(here)).Workflow.ShouldBe("legal");
        (await RefusedAsync(() => admin.In(site).WorkflowAsync(there))).ShouldBe("FCMS1821");
        await admin.In(site).PublishAsync(there);
        // What a site leaves out it takes from the default, and the default from the code.
        (await admin.In(site).WorkflowAsync(await admin.In(site).CreateAsync("note"), "note")).Workflow.ShouldBe("legal");
        (await admin.In(site).WorkflowAsync(await admin.In(site).CreateAsync("page"), "page")).Workflow.ShouldBe("editorial");
    }

    // Every site shares the entries of a global type, so one site cannot take the review away from the others.
    [Fact]
    public async Task AGlobalTypeTakesTheDefaultWhateverASiteSays()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync("term");
        await _workflows.AttachAsync(new SiteId(DefaultSite.Id), ("term", "none"));

        (await GateAsync(() => admin.PublishAsync(id, "term"))).ShouldBe("FCMS1820");
        await _workflows.AttachAsync(null, ("term", "none"));
        await admin.PublishAsync(id, "term");
    }

    [Fact]
    public async Task ASettingThatNamesAWorkflowTheHostDoesNotHaveClosesTheGate()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync("note");
        await _workflows.AttachAsync(null, ("note", "missing"));

        (await GateAsync(() => admin.PublishAsync(id, "note"))).ShouldBe("FCMS1829");
        (await RefusedAsync(() => admin.WorkflowAsync(id, "note"))).ShouldBe("FCMS1829");
        await Should.ThrowAsync<ValidationException>(() => _workflows.AttachAsync(null, ("note", "Not a name")));
    }

    [Fact]
    public async Task AWorkflowTakenOffATypeGatesNothingAndPutBackStartsOver()
    {
        var (admin, id) = await ApprovedAsync();
        await _workflows.AttachAsync(null, ("article", "none"));
        await _workflows.PumpAsync();
        var fresh = await admin.CreateAsync();
        await admin.PublishAsync(fresh);
        await _workflows.AttachAsync(null);
        await _workflows.PumpAsync();

        var read = await admin.WorkflowAsync(id);
        (read.Stage.Name, read.EnteredVersion, read.History.Count).ShouldBe(("draft", null, 2));
        (await GateAsync(() => admin.PublishAsync(id))).ShouldBe("FCMS1820");
        (await _workflows.RowsAsync(id)).ShouldBe((0, 0, 2));
    }

    // Without the handler of the settings, a state of another workflow is still none of this one's.
    [Fact]
    public async Task AStateOfAnotherWorkflowIsNotReadAsOneOfThis()
    {
        var (admin, id) = await ApprovedAsync();
        await _workflows.AttachAsync(null, ("article", "legal"));

        (await GateAsync(() => admin.PublishAsync(id))).ShouldBe("FCMS1820");
        var cleared = await admin.TakeAsync(_workflows, id, "clear");
        cleared.Stage.Name.ShouldBe("cleared");
        cleared.History.Select(move => move.Workflow).ShouldBe(["legal", "editorial", "editorial"]);
        await _workflows.PumpAsync();

        (await _workflows.StateAsync(id))!.Workflow.ShouldBe("legal");
        await admin.PublishAsync(id);
    }

    [Fact]
    public async Task TrashKeepsTheRowsAndAPurgeRemovesThemInEveryLocale()
    {
        var (admin, id) = await ApprovedAsync(french: true);
        await admin.TakeAsync(_workflows, id, "submit", locale: "fr");
        var (_, kept) = await ApprovedAsync();
        await admin.Content().DeleteAsync("article", id, Token);
        await _workflows.PumpAsync();
        await admin.Content().RestoreAsync("article", id, Token);
        (await admin.WorkflowAsync(id)).Stage.Name.ShouldBe("approved");

        await admin.Content().DeleteAsync("article", id, Token);
        await admin.Content().PurgeAsync("article", id, Token);
        await _workflows.PumpAsync();

        (await _workflows.RowsAsync(id)).ShouldBe((0, 0, 0));
        (await _workflows.RowsAsync(kept)).ShouldBe((1, 1, 2));
    }

    // While the plugin is off in a site its handlers hear nothing, and an approval still ends with a save.
    [Fact]
    public async Task ASiteWithoutThePluginHasNoGateAndAnApprovalDoesNotOutliveASaveMeanwhile()
    {
        var (admin, id) = await ApprovedAsync();
        await _workflows.SetEnabledAsync(false);
        await admin.EditAsync(id, 1, "Two");
        await admin.PublishAsync(await admin.CreateAsync());
        await _workflows.PumpAsync();
        await _workflows.SetEnabledAsync(true);

        (await GateAsync(() => admin.PublishAsync(id))).ShouldBe("FCMS1820");
    }

    // An article of the admin, approved by another.
    private async Task<(TestActor Admin, Guid Id)> ApprovedAsync(bool published = false, bool french = false)
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();
        if (french)
        {
            await _workflows.AddLocaleAsync("fr");
            await admin.AddFrenchAsync(id);
        }

        await admin.TakeAsync(_workflows, id, "submit");
        var approver = await _workflows.UserAsync("Super Admin");
        await approver.TakeAsync(_workflows, id, "approve");
        if (published)
        {
            await admin.PublishAsync(id);
            await admin.EditAsync(id, 1, "Two");
            await admin.TakeAsync(_workflows, id, "submit");
            await approver.TakeAsync(_workflows, id, "approve");
        }

        // What moves the entry next is later than the approval.
        _workflows.Host.Time.Advance(TimeSpan.FromSeconds(1));
        return (admin, id);
    }

    private static async Task ChangeAsync(TestActor admin, Guid id, string change)
    {
        var content = admin.Content();
        switch (change)
        {
            case "save":
                await admin.EditAsync(id, 1, "Two");
                break;
            case "no-op":
                await admin.EditAsync(id, 1, "One");
                break;
            case "restore":
                await content.RestoreVersionAsync("article", id, 1, cancellationToken: Token);
                break;
            case "discard":
                await content.DiscardDraftAsync("article", id, cancellationToken: Token);
                break;
            case "shared":
                await admin.In("fr").Content().PatchAsync("article", id, new ContentDocument { ["tagline"] = "Shared" }, 1, Token);
                break;
        }
    }
}
