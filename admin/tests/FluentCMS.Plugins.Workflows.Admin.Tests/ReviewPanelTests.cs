using Bunit;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Workflows.Admin.Tests;

public sealed class ReviewPanelTests : WorkflowsTestContext
{
    private static readonly string Read = $"GET workflows/entries/article/{Entry}";
    private static readonly string Transition = $"POST workflows/entries/article/{Entry}/transitions/";
    private static readonly string InReview = EntryRead("review", $"{Approve},{Reject}", history: Move("submit", "draft", "review", comment: "Please check the second paragraph."));

    private readonly List<EntryPanelSummary?> summaries = [];
    private int changes;

    public ReviewPanelTests()
    {
        Server.Answers[$"GET content/article/{Entry}"] = _ => $$"""{ "id": "{{Entry}}", "type": "article", "version": 3, "status": "draft", "title": "Release notes" }""";
        Server.Answers[$"GET workflows/entries/article/{Entry}/assignable"] = _ => $$"""{ "items": [{ "id": "{{Ada}}", "name": "Ada Lindqvist" }], "hasMore": false }""";
    }

    // The first line by case (W29), which is the line the panel gives to the editor too.
    public static TheoryData<string, string> Lines => new()
    {
        { EntryRead("draft", Submit), "Not sent for review yet" },
        // The type got another workflow, or its former one back: the moves are kept, and none of them is of this one.
        { EntryRead("draft", Submit, history: Move("submit", "draft", "review", comment: "Please look."), entered: false), "Not sent for review yet" },
        { EntryRead("draft", Submit, history: Move(null, "review", "draft"), entered: false), "Not sent for review yet" },
        // The plugin moved it after an edit in this workflow.
        { EntryRead("draft", Submit, history: Move(null, "review", "draft")), "The review starts again" },
        { EntryRead("draft", Submit, history: Move(null, "approved", "draft", version: 4) + "," + Move("approve", "review", "approved")), "The review starts again" },
        { EntryRead("draft", Submit, history: Move("reject", "review", "draft", "Ada Lindqvist")), "Sent back by Ada Lindqvist" },
        { EntryRead("approved", history: Move("approve", "review", "approved")), "Version 3 is approved" },
        { EntryRead("review", $"{Approve},{Reject}", history: Move(null, "draft", "review", origin: "mcp")), "An agent’s draft waits for a decision" },
        { EntryRead("review", $"{Approve},{Reject}", Assignee(Elena, "Elena Marsh"), Move("submit", "draft", "review")), "Waiting for your decision" },
        { EntryRead("review", $"{Approve},{Reject}", history: Move("submit", "draft", "review")), "Waiting for a decision" },
        { EntryRead("review", $"{Approve},{Reject}", Assignee(Ada, "Ada Lindqvist") + "," + Assignee(Jonas, "Jonas Weber"), Move("submit", "draft", "review")), "Waiting for Ada Lindqvist and Jonas Weber" },
        { EntryRead("review", Reject, history: Move("submit", "draft", "review"), secondPerson: "\"approve\""), "Waiting for a second person" },
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void TheFirstLineSaysWhatTheEntryWaitsFor(string read, string line)
    {
        var panel = Show(read);

        FirstLine(panel).ShouldBe(line);
        summaries.ShouldHaveSingleItem().ShouldBe(new EntryPanelSummary("Review", line) { Icon = "circle-check" });
    }

    [Fact]
    public void TheMovesOfAFormerWorkflowAreEarlierOnes()
    {
        var panel = Show(EntryRead("draft", Submit, history: Move("submit", "draft", "review", comment: "Please look."), entered: false));

        panel.FindAll(".admin-comment--lead").ShouldBeEmpty();
        panel.Find(".fl-timeline__item").TextContent.ShouldContain("Jonas Weber moved version 3 to In review");
    }

    // The former workflow has a stage of the same name, which this one's display name does not tell of.
    [Fact]
    public void AMoveOfAFormerWorkflowNamesIt()
    {
        var panel = Show(EntryRead("review", $"{Approve},{Reject}", history: Move("submit", "draft", "review") + "," + Move("clear", "intake", "review", workflow: "legal")));
        panel.Find(".fl-timeline__item").TextContent.ShouldContain("moved version 3 to review");
        panel.Find(".fl-timeline__detail").TextContent.ShouldBe("Former workflow legal");

        panel.FindAll("button.fl-link--standalone").Single(button => button.TextContent.Contains("Review history", StringComparison.Ordinal)).Click();

        panel.WaitForAssertion(() => panel.FindAll("#workflow-history-drawer .fl-timeline__item").Count.ShouldBe(2));
        var moves = panel.FindAll("#workflow-history-drawer .fl-timeline__item");
        moves[0].TextContent.ShouldNotContain("Former workflow");
        moves[1].QuerySelectorAll(".fl-timeline__detail").Select(detail => detail.TextContent).ShouldBe(["Clear, from intake", "Former workflow legal"]);
    }

    // The stages of the present workflow say nothing of a move in the former one: intake is not gone, and draft may not have
    // been its stage of an edit.
    [Theory]
    [InlineData("System", "admin", "intake", "review", "The system moved version 3 to review")]
    [InlineData("System", "admin", "review", "draft", "The system moved version 3 to draft")]
    [InlineData("System", "mcp", "intake", "review", "The system moved version 3 to review")]
    [InlineData("Jonas Weber", "mcp", "intake", "draft", "Jonas Weber saved version 3, which entered draft")]
    [InlineData("Jonas Weber", "admin", "review", "intake", "Jonas Weber saved version 3, so the entry went back to intake")]
    public void AMoveThatNobodyTookInAFormerWorkflowIsNotReadByThePresentOne(string by, string origin, string from, string to, string sentence)
    {
        var panel = Show(EntryRead("draft", Submit, history: Move(null, from, to, by, origin, workflow: "legal"), entered: false));

        var move = panel.Find(".fl-timeline__item").TextContent;
        move.ShouldContain(sentence);
        move.ShouldContain("Former workflow legal");
        move.ShouldNotContain("no longer in the workflow");
    }

    // The caller holds the permission of approve and of assign, and the server withholds both for another reason than four eyes.
    [Fact]
    public void AStepTheServerWithholdsIsNotPutDownToFourEyes()
    {
        var panel = Show(EntryRead("review", history: Move("submit", "draft", "review"), mayAssign: false));

        FirstLine(panel).ShouldBe("Waiting for a decision");
        panel.FindAll(".fl-alert").ShouldBeEmpty();
        panel.FindAll("button.fl-link:not(.fl-link--standalone)").ShouldBeEmpty();
    }

    [Fact]
    public void AStageThatIsGoneIsNotToldAsASave()
    {
        var panel = Show(EntryRead("draft", Submit, history: Move(null, "signed-off", "draft", by: "System")));

        panel.Find("[role=status]").TextContent.ShouldContain("The stage “signed-off” is no longer in the workflow, so the entry went back to Draft");
        panel.Markup.ShouldNotContain("saved version");
    }

    [Fact]
    public void ASecondStepDoesNotReplaceTheOneWhoseDialogIsOnItsWay()
    {
        var title = new TaskCompletionSource();
        Server.Holds[$"GET content/article/{Entry}"] = title.Task;
        var panel = Show(InReview);

        panel.FindAll("[role=group] button")[0].Click();
        panel.WaitForAssertion(() => panel.FindAll("[role=group] button")[0].GetAttribute("aria-busy").ShouldBe("true"));
        panel.FindAll("[role=group] button")[1].Click();
        title.SetResult();

        panel.WaitForAssertion(() => panel.Find("#workflow-step-dialog h2").TextContent.ShouldBe("Approve version 3"));
        panel.Settle();
        panel.Find("#workflow-step-dialog h2").TextContent.ShouldBe("Approve version 3");
    }

    [Fact]
    public void ATypeWithoutAWorkflowDrawsNothing()
    {
        Server.Answers[Read] = _ => throw Problem(404, "FCMS1821");

        var panel = Show(null);

        panel.Markup.ShouldBeEmpty();
        summaries.ShouldBeEmpty();
    }

    // Only a type known to have a workflow says that its read failed.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailedReadIsToldForATypeWithAWorkflow(bool hasWorkflow)
    {
        Server.Answers[Read] = _ => throw new HttpRequestException();
        if (!hasWorkflow)
        {
            Server.Answers["GET workflows"] = _ => """{ "items": [] }""";
        }

        var panel = Show(null);

        panel.FindAll(".fl-alert__title").Select(title => title.TextContent).ShouldBe(hasWorkflow ? ["The review could not be loaded"] : []);
    }

    [Fact]
    public void AStepIsSentWithTheVersionOfTheFormAndTheFormReadsAgain()
    {
        Server.Answers[Transition + "approve"] = _ => EntryRead("approved", history: Move("approve", "review", "approved", "Elena Marsh"));
        var panel = Show(InReview);

        Open(panel, "Approve…");
        panel.Find("#workflow-step-text").TextContent.ShouldBe("Release notes (EN) moves from In review to Approved.");
        panel.Find("#workflow-step-comment").Input("Well done.");
        Take(panel);

        panel.WaitForAssertion(() => FirstLine(panel).ShouldBe("Version 3 is approved"));
        Server.Body(Transition + "approve")!.ToJsonString().ShouldBe("""{"expectedVersion":3,"comment":"Well done.","assignees":[]}""");
        Server.Requests.Last().Locale.ShouldBe("en");
        changes.ShouldBe(1);
        summaries[^1]!.Text.ShouldBe("Version 3 is approved");
    }

    [Fact]
    public void AStepThatNeedsACommentIsNotSentWithoutOne()
    {
        var panel = Show(InReview);

        Open(panel, "Reject…");
        Take(panel);

        panel.Find(".fl-field__error").TextContent.ShouldContain("This step needs a comment.");
        Server.Calls(Transition + "reject").ShouldBeEmpty();
    }

    [Fact]
    public void AServerThatDoesNotAnswerLeavesTheDialogWithItsComment()
    {
        var panel = Show(InReview);

        Open(panel, "Reject…");
        panel.Find("#workflow-step-comment").Input("A source is missing.");
        Take(panel);

        panel.WaitForAssertion(() => panel.Find("#workflow-step-dialog .fl-alert__title").TextContent.ShouldBe("The entry was not moved"));
        panel.Find("#workflow-step-comment").GetAttribute("value").ShouldBe("A source is missing.");
        changes.ShouldBe(0);
    }

    [Fact]
    public void ADraftThatMovedIsReadAgainAndTold()
    {
        var panel = Show(InReview);
        Server.Answers[Transition + "approve"] = _ => throw Problem(409, "FCMS1824");
        Server.Answers[Read] = _ => EntryRead("draft", Submit, history: Move(null, "review", "draft", version: 4), version: 4);

        Open(panel, "Approve…");
        Take(panel);

        panel.WaitForAssertion(() => panel.Find(".fl-alert__title").TextContent.ShouldBe("“Approve” was not taken: the draft changed"));
        panel.Find(".fl-alert").TextContent.ShouldContain("Jonas Weber saved version 4 while you were deciding.");
        FirstLine(panel).ShouldBe("The review starts again");
        changes.ShouldBe(1);
    }

    [Fact]
    public void ABusyEntryTakesTheSameStepAgain()
    {
        var panel = Show(InReview);
        Server.Answers[Transition + "reject"] = _ => throw Problem(409, "FCMS1828");
        Open(panel, "Reject…");
        panel.Find("#workflow-step-comment").Input("A source is missing.");
        Take(panel);
        panel.WaitForAssertion(() => panel.Find(".fl-alert__title").TextContent.ShouldBe("“Reject” was not taken yet"));
        panel.Settle();

        Server.Answers[Transition + "reject"] = _ => EntryRead("draft", Submit, history: Move("reject", "review", "draft", "Elena Marsh"));
        panel.Find(".fl-alert button").Click();

        panel.WaitForAssertion(() => FirstLine(panel).ShouldBe("Sent back by you"));
        Server.Body(Transition + "reject")!["comment"]!.GetValue<string>().ShouldBe("A source is missing.");
        panel.FindAll(".fl-alert").ShouldBeEmpty();
    }

    [Fact]
    public void ARefusedAssigneeIsNamedAtTheField()
    {
        Server.Answers[$"PUT workflows/entries/article/{Entry}/assignees"] = _ => throw Problem(422, "FCMS1832", "assignees[1]");
        var panel = Show(EntryRead("review", Approve, Assignee(Jonas, "Jonas Weber") + "," + Assignee(Ada, "Ada Lindqvist"), Move("submit", "draft", "review")));

        panel.Find("button.fl-link:not(.fl-link--standalone)").Click();
        panel.WaitForAssertion(() => panel.Find("#workflow-assign-text"));
        panel.Settle();
        panel.FindAll("#workflow-assign-dialog .fl-button--primary")[0].Click();

        panel.WaitForAssertion(() => panel.Find("#workflow-assign-dialog .fl-field__error").TextContent.ShouldContain("Ada Lindqvist may no longer take this entry further."));
    }

    [Fact]
    public void AStepWaitsForAFormThatIsNotSaved()
    {
        var panel = Show(InReview, unsaved: true);

        panel.FindAll("[role=group] button").ShouldAllBe(button => button.HasAttribute("disabled"));
        panel.Find(".fl-alert").TextContent.ShouldContain("Saving makes version 4, which goes back to Draft.");
    }

    private IRenderedComponent<ReviewPanel> Show(string? read, bool unsaved = false)
    {
        if (read is not null)
        {
            Server.Answers[Read] = _ => read;
        }

        var panel = Render<ReviewPanel>(parameters => parameters
            .Add(shown => shown.Type, Article).Add(shown => shown.EntryId, Entry).Add(shown => shown.ContentLocale, "en")
            .Add(shown => shown.Version, 3).Add(shown => shown.Status, "draft").Add(shown => shown.HasUnsavedChanges, unsaved)
            .Add(shown => shown.Changed, () => changes++).Add(shown => shown.SummaryChanged, summary => summaries.Add(summary)));
        panel.WaitForState(() => Server.Calls(Read).Any() && !panel.Markup.Contains("aria-busy", StringComparison.Ordinal));
        panel.Settle();
        return panel;
    }

    private static void Open(IRenderedComponent<ReviewPanel> panel, string step)
    {
        panel.FindAll("[role=group] button").Single(button => button.TextContent.Trim() == step).Click();
        panel.WaitForAssertion(() => panel.Find("#workflow-step-text"));
        panel.Settle();
    }

    private static void Take(IRenderedComponent<ReviewPanel> panel) => panel.Find("#workflow-step-dialog .fl-button--primary").Click();

    private static string FirstLine(IRenderedComponent<ReviewPanel> panel) => panel.Find("[role=status] strong").TextContent;
}
