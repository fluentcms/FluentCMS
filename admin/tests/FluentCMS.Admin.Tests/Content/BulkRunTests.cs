using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Actions;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The run of a bulk action (A-30) in its dialog: the ids sent in chunks of 50, one after another, each with its own key that
// a resend carries again, with the progress and the result of each entry as they come; Cancel, which asks first; a chunk that
// fails as a whole; a half's action that throws, hangs or reports late; one run at a time.
public sealed class BulkRunTests : AdminTestContext
{
    private const string Bulk = "content/article/bulk";
    private const int BulkAttempts = 3;

    private readonly StepTime time = new();
    private readonly RecordingAnnouncer announcer = new();
    private readonly FailureLog failures = new();
    private readonly List<(string Key, JsonObject Body)> sent = [];
    private readonly List<string> keys = [];
    private long toggles;

    // The first entry the server does not run, answering its chunk as cancelled; null runs them all.
    private int? cancelFrom;

    public BulkRunTests()
    {
        UseNeutralResources();
        Document.SetupVoid("focusInDialog", _ => true).SetVoidResult();
        Management.SetTypes(MainSite, Type("article", fields: [Field("title", required: true)]));
        Management.Respond = (request, path, body) => path == Bulk ? Answer(request, body!) : null;
    }

    // The answer of the server for each entry, by its number; an entry left out succeeds.
    private Dictionary<int, JsonObject> Outcomes { get; } = [];

    // How many more times the server answers an entry, by its number, as busy past its lock timeout.
    private Dictionary<int, int> Busy { get; } = [];

    // Answers each call before the bulk answer, in turn, while any is left.
    private Queue<Func<HttpResponseMessage>> Failures { get; } = new();

    private BulkProgressService Service => Services.GetRequiredService<BulkProgressService>();

    [Fact]
    public void ThePublishOfASelectionGoesInChunksOfFiftyEachWithItsKeyAndShowsEachResult()
    {
        Outcomes[60] = Failed(422, "FCMS1101", "Video URL is required.");
        var app = Load();

        Run(app, Publish(120));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 119 succeeded, 1 failed."));
        sent.Select(call => Ids(call.Body).Count).ShouldBe([50, 50, 20]);
        sent.Select(call => call.Body["operation"]!.GetValue<string>()).ShouldAllBe(operation => operation == "publish");
        sent.Select(call => call.Key).Distinct().Count().ShouldBe(3);
        sent.SelectMany(call => Ids(call.Body)).ShouldBe([.. Enumerable.Range(1, 120).Select(Key)]);
        Dialog(app).QuerySelector("progress")!.GetAttribute("value").ShouldBe("120");
        Dialog(app).QuerySelector("progress")!.GetAttribute("max").ShouldBe("120");
        Dialog(app).QuerySelector("#bulk-run-status")!.TextContent.ShouldBe("120 of 120");
        Dialog(app).QuerySelector(".fl-dialog__title")!.TextContent.ShouldBe("Publish: Article");

        // The result with a failure shows the failures only, as the mockups draw it.
        FailuresOnly(app).ShouldBeTrue();
        Dialog(app).QuerySelectorAll("tbody tr").Select(row => row.QuerySelector("th")!.TextContent).ShouldBe(["Entry 60"]);
        ShowAll(app);

        var failed = ResultRow(app, "Entry 60");
        failed.TextContent.ShouldContain("Failed");
        failed.TextContent.ShouldContain("Video URL is required.");
        failed.QuerySelector(".fl-badge--danger").ShouldNotBeNull();
        ResultRow(app, "Entry 61").TextContent.ShouldContain("Published");
        ResultRow(app, "Entry 1").TextContent.ShouldContain("Check the related entries.");

        // Progress is announced once per chunk and at the end, not per entry.
        announcer.Messages.ShouldBe(["50 of 120 done, 0 failed.", "100 of 120 done, 1 failed.", "Done: 119 succeeded, 1 failed."]);
    }

    [Theory]
    [InlineData(1, new[] { 1 })]
    [InlineData(50, new[] { 50 })]
    [InlineData(51, new[] { 50, 1 })]
    public void TheChunksEndAtFiftyIds(int count, int[] chunks)
    {
        var app = Load();

        Run(app, Publish(count));

        app.WaitForAssertion(() => Outcome(app).ShouldBe($"Done: {count} succeeded, 0 failed."));
        sent.Select(call => Ids(call.Body).Count).ShouldBe(chunks);
    }

    [Fact]
    public void NoIdsSendNothing()
    {
        var app = Load();

        Run(app, Publish(0));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 0 succeeded, 0 failed."));
        keys.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhileItRunsTheDialogHasNoCloseButtonAndItsEndAnswersTheEntriesLeft()
    {
        Outcomes[3] = Failed(422, "FCMS1101", "Video URL is required.");
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;

        var run = Run(app, Publish(10));

        app.WaitForAssertion(() => Dialog(app).GetAttribute("closedby").ShouldBe("none"));
        Dialog(app).QuerySelector(".fl-dialog__close").ShouldBeNull();
        Dialog(app).GetAttribute("aria-describedby").ShouldBe("bulk-run-status");
        GuardUnload().ShouldBe(true);
        hold.SetResult();

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 9 succeeded, 1 failed."));
        Dialog(app).GetAttribute("closedby").ShouldBe("any");
        Dialog(app).QuerySelector(".fl-dialog__close").ShouldNotBeNull();
        FooterButton(app).GetAttribute("command").ShouldBe("close");
        run.IsCompleted.ShouldBeFalse();

        Close(app);

        app.WaitForAssertion(() => app.FindAll("#bulk-run").ShouldBeEmpty());
        (await Ended(run)).ShouldNotBeNull().Left.ShouldBe([(Id(3), "Entry 3")]);
        app.WaitForAssertion(() => GuardUnload().ShouldBe(false));
    }

    [Fact]
    public void CancelAsksFirstThenStopsAfterTheChunkInFlight()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;

        Run(app, Publish(120));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));
        app.Settle();
        FooterButton(app).Click();

        Alert(app, "Stop the run?").TextContent.ShouldContain("The entries being sent now are still done.");
        Alert(app, "Stop the run?").GetAttribute("role").ShouldBe("alert");
        AlertButton(app, "Stop the run?", "Stop").Click();
        app.WaitForAssertion(() => Alert(app, "Stopping after the entries being sent now."));
        FooterButton(app).HasAttribute("disabled").ShouldBeTrue();

        // The list's own run waits for its chunk in flight however long it takes: no grace ends it before.
        time.GraceWaiting.ShouldBeFalse();
        var renders = app.RenderCount;
        hold.SetResult();

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 50 of 120 done, 0 failed."), TimeSpan.FromSeconds(5));

        // The answer comes outside any event, as in the browser: its 50 results and the 70 not run make a few renders, not
        // one each.
        (app.RenderCount - renders).ShouldBeLessThan(50);
        sent.Count.ShouldBe(1);
        ResultRow(app, "Entry 51").TextContent.ShouldContain("Not run");
        ResultRow(app, "Entry 50").TextContent.ShouldContain("Published");
    }

    [Fact]
    public void KeepRunningAnswersTheQuestionAndTheRunGoesOn()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;

        Run(app, Publish(60));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));
        app.Settle();
        FooterButton(app).Click();
        AlertButton(app, "Stop the run?", "Keep running").Click();

        app.WaitForAssertion(() => Titles(app).ShouldNotContain("Stop the run?"));
        hold.SetResult();
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 60 succeeded, 0 failed."));
        sent.Count.ShouldBe(2);
    }

    [Fact]
    public void EscapeDuringTheRunAsksFirstThenStopStopsAndEscapeWhileStoppingDoesNothing()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;

        Run(app, Publish(120));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));
        Escape(app);

        Alert(app, "Stop the run?").GetAttribute("role").ShouldBe("alert");
        app.Settle();
        AlertButton(app, "Stop the run?", "Stop").Click();
        app.WaitForAssertion(() => Alert(app, "Stopping after the entries being sent now."));
        Escape(app);
        Titles(app).ShouldNotContain("Stop the run?");
        hold.SetResult();

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 50 of 120 done, 0 failed."), TimeSpan.FromSeconds(5));
        sent.Count.ShouldBe(1);
    }

    [Fact]
    public void EscapeAsksAndKeepRunningOrASecondEscapeLetsTheRunGoOn()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;

        Run(app, Publish(60));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));
        Escape(app);
        app.Settle();
        AlertButton(app, "Stop the run?", "Keep running").Click();
        app.WaitForAssertion(() => Titles(app).ShouldNotContain("Stop the run?"));

        Escape(app);
        Alert(app, "Stop the run?");
        Escape(app);
        app.WaitForAssertion(() => Titles(app).ShouldNotContain("Stop the run?"));
        Dialog(app).GetAttribute("closedby").ShouldBe("none");

        hold.SetResult();
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 60 succeeded, 0 failed."));
        sent.Count.ShouldBe(2);
    }

    [Fact]
    public async Task EscapeAfterTheEndAsksNothingAndTheDialogNoLongerRequiresAnAction()
    {
        var app = Load();
        var run = Run(app, Publish(2));
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 0 failed."));

        // The browser closes the dialog on Escape then, as it reports the toggle that Close stands for here.
        Escape(app);
        Titles(app).ShouldNotContain("Stop the run?");
        Dialog(app).GetAttribute("closedby").ShouldBe("any");
        Close(app);

        app.WaitForAssertion(() => app.FindAll("#bulk-run").ShouldBeEmpty());
        (await Ended(run)).ShouldNotBeNull().Left.ShouldBeEmpty();
    }

    [Fact]
    public void LeavingThePageDuringTheRunAsksFirst()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;
        var navigation = Services.GetRequiredService<NavigationManager>();
        Run(app, Publish(60));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));
        var before = navigation.Uri;

        _ = app.InvokeAsync(() => navigation.NavigateTo("users"));
        app.WaitForAssertion(() => Alert(app, "Stop the run?"));
        app.Settle();
        AlertButton(app, "Stop the run?", "Keep running").Click();

        app.WaitForAssertion(() => navigation.Uri.ShouldBe(before));
        hold.SetResult();
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 60 succeeded, 0 failed."));
    }

    [Fact]
    public void AChunkThatFailsAsAWholeIsSentAgainWithTheSameKeyThenTheUserChoosesToTryAgain()
    {
        Failures.Enqueue(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Headers = { RetryAfter = new(TimeSpan.FromSeconds(7)) } });
        Failures.Enqueue(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        Failures.Enqueue(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var app = Load();

        Run(app, Publish(10));

        app.WaitForAssertion(() => Alert(app, "Entries 1 to 10 could not be sent"));
        Alert(app, "Entries 1 to 10 could not be sent").QuerySelector(".fl-alert__text")!.TextContent.ShouldEndWith("Try again, or stop here?");
        keys.Count.ShouldBe(BulkAttempts);

        // The first wait is the one the answer asked for, longer than the 2 s of the backoff; the second is the backoff.
        time.Waits.ShouldContain(TimeSpan.FromSeconds(7));
        time.Waits.ShouldContain(TimeSpan.FromSeconds(4));

        app.Settle();
        AlertButton(app, "Entries 1 to 10 could not be sent", "Try again").Click();

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 10 succeeded, 0 failed."));
        sent.Count.ShouldBe(1);
        keys.Distinct().Count().ShouldBe(1);
        keys.Count.ShouldBe(BulkAttempts + 1);
    }

    [Fact]
    public async Task AChunkLeftUnansweredIsResentWithItsKeyAndIsNotConfirmedWhenTheUserStops()
    {
        for (var attempt = 0; attempt < BulkAttempts; attempt++)
        {
            Failures.Enqueue(() => throw new HttpRequestException("The connection was reset."));
        }

        var app = Load();
        var run = Run(app, Publish(120, BulkOperation.Unpublish, "Unpublish"));
        app.WaitForAssertion(() => Alert(app, "Entries 1 to 50 could not be sent"));
        keys.Count.ShouldBe(BulkAttempts);
        keys.Distinct().Count().ShouldBe(1);

        app.Settle();
        AlertButton(app, "Entries 1 to 50 could not be sent", "Stop").Click();
        app.WaitForAssertion(() => Outcome(app));
        ShowAll(app);

        app.WaitForAssertion(() =>
        {
            Outcome(app).ShouldBe("Stopped: 0 of 120 done, 0 failed.");
            Alert(app, "Stopped: 0 of 120 done, 0 failed.").TextContent.ShouldContain("50 were sent without an answer and may have been done; check them before acting on them again.");
            Titles(app).ShouldContain(title => title.StartsWith("The run stopped. Entries 1 to 50 could not be sent", StringComparison.Ordinal));
            ResultRow(app, "Entry 1").TextContent.ShouldContain("Not confirmed");
            ResultRow(app, "Entry 51").TextContent.ShouldContain("Not run");
        });
        Close(app);
        (await Ended(run)).ShouldNotBeNull().Left.Count.ShouldBe(120);
    }

    [Fact]
    public void AChunkThatTimesOutIsResentWithTheSameKey()
    {
        Failures.Enqueue(() => throw new TaskCanceledException("The attempt timed out.", new TimeoutException()));
        var app = Load();

        Run(app, Publish(10));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 10 succeeded, 0 failed."));
        keys.Count.ShouldBe(2);
        keys.Distinct().Count().ShouldBe(1);
    }

    [Fact]
    public void AnEntryTheCallerMayNotChangeShowsAsRefusedAndTheRunGoesOn()
    {
        Outcomes[2] = Failed(403, "FCMS2001", "Your roles do not let you delete this entry.");
        var app = Load();

        Run(app, Publish(3, BulkOperation.Delete, "Move to trash"));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 1 failed."));
        sent.Single().Body["operation"]!.GetValue<string>().ShouldBe("delete");
        ShowAll(app);
        ResultRow(app, "Entry 2").TextContent.ShouldContain("Refused");
        ResultRow(app, "Entry 3").TextContent.ShouldContain("Moved to trash");
    }

    [Fact]
    public void TheProgressAndTheResultAreReadOutOnlyByTheAnnouncements()
    {
        Outcomes[2] = Failed(422, "FCMS1101", "Video URL is required.");
        var app = Load();

        Run(app, Publish(3));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 1 failed."));
        Dialog(app).QuerySelector("#bulk-run-status")!.HasAttribute("role").ShouldBeFalse();
        Alert(app, "Done: 2 succeeded, 1 failed.").HasAttribute("role").ShouldBeFalse();
        Dialog(app).QuerySelectorAll("[role=status], [role=alert], [aria-live]").ShouldBeEmpty();
        announcer.Messages.ShouldBe(["Done: 2 succeeded, 1 failed."]);
    }

    [Fact]
    public async Task AnEntryThatIsGoneShowsAsNotFoundIsNotCountedAsFailedAndLeavesTheSelection()
    {
        Outcomes[2] = Failed(404, "FCMS2412", "There is no article.");
        Outcomes[3] = Failed(404, "FCMS3104", "A hook found nothing.");
        var app = Load();

        var run = Run(app, Publish(4, BulkOperation.Delete, "Move to trash"));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 1 failed."));
        var gone = "1 was not found and is no longer selected.";
        Alert(app, "Done: 2 succeeded, 1 failed.").TextContent.ShouldContain(gone);
        announcer.Messages[^1].ShouldBe($"Done: 2 succeeded, 1 failed. {gone}");
        ShowAll(app);
        ResultRow(app, "Entry 2").TextContent.ShouldContain("Not found");
        ResultRow(app, "Entry 2").QuerySelector(".fl-badge--danger").ShouldBeNull();
        ResultRow(app, "Entry 3").TextContent.ShouldContain("Failed");

        Close(app);

        (await Ended(run)).ShouldNotBeNull().Left.ShouldBe([(Id(3), "Entry 3")]);
    }

    [Fact]
    public async Task AnEntryThatWasBusyIsSentOnceMoreAfterTheOtherChunksWithAKeyOfItsOwn()
    {
        Busy[7] = 1;
        Busy[60] = 1;
        var app = Load();

        var run = Run(app, Publish(120));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 120 succeeded, 0 failed."));
        sent.Select(call => Ids(call.Body).Count).ShouldBe([50, 50, 20, 2]);
        Ids(sent[^1].Body).ShouldBe([Key(7), Key(60)]);
        sent.Select(call => call.Key).Distinct().Count().ShouldBe(4);
        time.Waits.ShouldContain(BulkRunner.RetryDelay);
        ShowAll(app);
        ResultRow(app, "Entry 7").TextContent.ShouldContain("Published");
        Dialog(app).QuerySelectorAll("tbody tr").Length.ShouldBe(120);

        // A busy entry is neither done nor failed until it is sent again.
        announcer.Messages.ShouldBe(["49 of 120 done, 0 failed.", "98 of 120 done, 0 failed.", "118 of 120 done, 0 failed.", "Done: 120 succeeded, 0 failed."]);

        Close(app);

        (await Ended(run)).ShouldNotBeNull().Left.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEntryStillBusyWhenSentAgainFailsAndStaysSelected()
    {
        Busy[2] = 2;
        var app = Load();

        var run = Run(app, Publish(3));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 1 failed."));
        sent.Select(call => Ids(call.Body).Count).ShouldBe([3, 1]);
        ResultRow(app, "Entry 2").TextContent.ShouldContain("Another write held what this write needed.");
        Dialog(app).QuerySelectorAll("tbody tr").Length.ShouldBe(1);
        announcer.Messages.ShouldBe(["2 of 3 done, 0 failed.", "Done: 2 succeeded, 1 failed."]);

        Close(app);

        (await Ended(run)).ShouldNotBeNull().Left.ShouldBe([(Id(2), "Entry 2")]);
    }

    [Fact]
    public async Task ABusyEntryOfARunThatStoppedIsNotSentAgainAndCountsAsFailed()
    {
        Busy[2] = 1;
        cancelFrom = 31;
        var app = Load();

        var run = Run(app, Publish(120));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 29 of 120 done, 1 failed."));
        sent.Count.ShouldBe(1);
        time.Waits.ShouldNotContain(BulkRunner.RetryDelay);
        ResultRow(app, "Entry 2").TextContent.ShouldContain("Failed");

        Close(app);

        (await Ended(run)).ShouldNotBeNull().Left.ShouldContain((Id(2), "Entry 2"));
    }

    [Fact]
    public async Task ASecondRunCannotStartWhileOneGoesOn()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;
        _ = Run(app, Publish(2));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));

        var second = Run(app, Publish(5));
        second.IsCompleted.ShouldBeTrue();
        (await second).ShouldBeNull();
        await Should.ThrowAsync<InvalidOperationException>(() => app.InvokeAsync(() => { Service.Start("Approve", 3); }));
        hold.SetResult();

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 0 failed."));
        sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ANewRunClosesTheOneThatEndedWithItsResult()
    {
        Outcomes[2] = Failed(422, "FCMS1101", "Video URL is required.");
        var app = Load();
        var first = Run(app, Publish(2));
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 1 succeeded, 1 failed."));

        _ = Run(app, Publish(3));

        (await Ended(first)).ShouldNotBeNull().Left.ShouldBe([(Id(2), "Entry 2")]);
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 1 failed."));
        app.FindAll("dialog#bulk-run").Count.ShouldBe(1);
        sent.Count.ShouldBe(2);
    }

    [Fact]
    public async Task AHalfsStartClosesTheRunThatEnded()
    {
        var app = Load();
        var first = Run(app, Publish(2));
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 0 failed."));

        await app.InvokeAsync(() => { Service.Start("Reindex", 3); });

        (await Ended(first)).ShouldNotBeNull().Left.ShouldBeEmpty();
        app.WaitForAssertion(() => Dialog(app).QuerySelector(".fl-dialog__title")!.TextContent.ShouldBe("Reindex"));
    }

    [Fact]
    public void ARunTheServerCancelledEndsAsAStoppedOne()
    {
        cancelFrom = 31;
        var app = Load();

        Run(app, Publish(120));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 30 of 120 done, 0 failed."));
        Alert(app, "Stopped: 30 of 120 done, 0 failed.").ClassList.ShouldContain("fl-alert--warning");
        sent.Count.ShouldBe(1);
        ResultRow(app, "Entry 31").TextContent.ShouldContain("Not run");
        ResultRow(app, "Entry 51").TextContent.ShouldContain("Not run");
    }

    [Fact]
    public void TheFirstQuestionWithAFailureShowsTheFailuresOnlyAndCloseTakesTheFocusAtTheEnd()
    {
        Outcomes[3] = Failed(422, "FCMS1101", "Video URL is required.");
        var failing = BulkAttempts;
        Management.Respond = (request, path, body) => path != Bulk ? null
            : body!.Contains(Key(51), StringComparison.Ordinal) && failing-- > 0 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Answer(request, body!);
        var app = Load();

        Run(app, Publish(60));

        app.WaitForAssertion(() => Alert(app, "Entries 51 to 60 could not be sent"));
        FailuresOnly(app).ShouldBeTrue();

        // What the user sets after it stays for the rest of the run.
        ShowAll(app);
        app.Settle();
        AlertButton(app, "Entries 51 to 60 could not be sent", "Try again").Click();

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 59 succeeded, 1 failed."));
        FailuresOnly(app).ShouldBeFalse();
        FooterButton(app).Id.ShouldBe("bulk-run-close");
        app.WaitForAssertion(() => FocusCalls().ShouldNotBeEmpty());
        FocusCalls().ShouldAllBe(call => call == "bulk-run bulk-run-close");
    }

    [Fact]
    public void AnAnsweredQuestionGivesTheFocusToTheFootersButtonOnceItCanTakeIt()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;
        Run(app, Publish(120));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));

        app.Settle();
        FooterButton(app).Click();
        AlertButton(app, "Stop the run?", "Keep running").Click();
        app.WaitForAssertion(() => FocusCalls().ShouldBe(["bulk-run bulk-run-close"]));

        // Cancel is disabled while the run stops, so Close takes the focus at the end.
        app.Settle();
        FooterButton(app).Click();
        AlertButton(app, "Stop the run?", "Stop").Click();
        app.WaitForAssertion(() => Alert(app, "Stopping after the entries being sent now."));
        FocusCalls().Count.ShouldBe(1);
        hold.SetResult();

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 50 of 120 done, 0 failed."), TimeSpan.FromSeconds(5));
        app.WaitForAssertion(() => FocusCalls().Count.ShouldBe(2));
    }

    [Fact]
    public void EscapeWhileTheQuestionOfLeavingThePageIsOpenKeepsThePageAndTheRun()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;
        var navigation = Services.GetRequiredService<NavigationManager>();
        Run(app, Publish(60));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));
        var before = navigation.Uri;

        _ = app.InvokeAsync(() => navigation.NavigateTo("users"));
        app.WaitForAssertion(() => Alert(app, "Stop the run?"));
        Escape(app);

        app.WaitForAssertion(() => Titles(app).ShouldNotContain("Stop the run?"));
        navigation.Uri.ShouldBe(before);
        hold.SetResult();
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 60 succeeded, 0 failed."));
    }

    [Fact]
    public void AKeyOtherThanEscapeOrAHeldEscapeAsksNothing()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;
        Run(app, Publish(10));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));

        FooterButton(app).KeyDown(new KeyboardEventArgs { Key = "Enter" });
        FooterButton(app).KeyDown(new KeyboardEventArgs { Key = "Escape", Repeat = true });

        Titles(app).ShouldNotContain("Stop the run?");
        hold.SetResult();
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 10 succeeded, 0 failed."));
    }

    [Fact]
    public async Task LeavingThePageAnsweredWithStopLeavesAndStopsAfterTheChunkInFlight()
    {
        var app = Load();
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;
        var navigation = Services.GetRequiredService<NavigationManager>();
        _ = Run(app, Publish(120));
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));

        _ = app.InvokeAsync(() => navigation.NavigateTo("users"));
        app.WaitForAssertion(() => Alert(app, "Stop the run?"));
        app.Settle();
        await EndUnseenAsync(() => AlertButton(app, "Stop the run?", "Stop").Click());

        navigation.Uri.ShouldEndWith("/users");
        hold.SetResult();
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 50 of 120 done, 0 failed."), TimeSpan.FromSeconds(5));
        sent.Count.ShouldBe(1);
    }

    [Fact]
    public void StopWhileAChunksQuestionIsOpenEndsTheRunWithTheChunkNotConfirmed()
    {
        for (var attempt = 0; attempt < BulkAttempts; attempt++)
        {
            Failures.Enqueue(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }

        var app = Load();
        Run(app, Publish(60));
        app.WaitForAssertion(() => Alert(app, "Entries 1 to 50 could not be sent"));

        app.Settle();
        FooterButton(app).Click();
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Stop the run?"]));
        app.Settle();
        AlertButton(app, "Stop the run?", "Stop").Click();

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 0 of 60 done, 0 failed."));
        ShowAll(app);
        ResultRow(app, "Entry 1").TextContent.ShouldContain("Not confirmed");
        ResultRow(app, "Entry 51").TextContent.ShouldContain("Not run");
        keys.Count.ShouldBe(BulkAttempts);
    }

    [Fact]
    public void AnUnansweredRoundKeepsItsChunkNotConfirmedWhenTheNextRoundIsRefusedForTheRate()
    {
        for (var attempt = 0; attempt < BulkAttempts; attempt++)
        {
            Failures.Enqueue(() => throw new HttpRequestException("The connection was reset."));
        }

        // Enough refusals for the next round, whether or not the pipeline waits out one of them itself.
        for (var attempt = 0; attempt < 2 * BulkAttempts; attempt++)
        {
            Failures.Enqueue(() => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        }

        var app = Load();
        Run(app, Publish(60));
        app.WaitForAssertion(() => Alert(app, "Entries 1 to 50 could not be sent"));
        app.Settle();
        AlertButton(app, "Entries 1 to 50 could not be sent", "Try again").Click();
        app.WaitForAssertion(() =>
        {
            keys.Count.ShouldBeGreaterThanOrEqualTo(2 * BulkAttempts);
            Alert(app, "Entries 1 to 50 could not be sent");
        });

        app.Settle();
        AlertButton(app, "Entries 1 to 50 could not be sent", "Stop").Click();

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 0 of 60 done, 0 failed."));
        ShowAll(app);
        ResultRow(app, "Entry 1").TextContent.ShouldContain("Not confirmed");
        ResultRow(app, "Entry 51").TextContent.ShouldContain("Not run");
        keys.Distinct().Count().ShouldBe(1);
    }

    [Fact]
    public void AReasonThatEndsNoSentenceGetsAFullStopBeforeTheQuestion()
    {
        for (var attempt = 0; attempt < BulkAttempts; attempt++)
        {
            Failures.Enqueue(() => ServerProblem(HttpStatusCode.ServiceUnavailable, "FCMS9001", "Problem", "Unavailable"));
        }

        var app = Load();
        Run(app, Publish(10));

        app.WaitForAssertion(() => Alert(app, "Entries 1 to 10 could not be sent").QuerySelector(".fl-alert__text")!.TextContent
            .ShouldBe("Unavailable. Try again, or stop here?"));
    }

    [Fact]
    public void AChunkWhoseKeyIsStillHeldIsSentAgainWithTheSameKey()
    {
        Failures.Enqueue(() => ServerProblem(HttpStatusCode.Conflict, "FCMS3142", "Problem", "The key is still in use."));
        var app = Load();

        Run(app, Publish(10));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 10 succeeded, 0 failed."));
        keys.Count.ShouldBe(2);
        keys.Distinct().Count().ShouldBe(1);
    }

    [Fact]
    public void AHalfsActionGetsTheSelectionAndTheContentLocaleOfALocalizedTypeOnly()
    {
        var app = Load();
        var localized = new RecordingBulkAction();
        var plain = new RecordingBulkAction();

        Run(app, Half(localized, "record") with { Type = Article with { Localized = true } });
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 0 failed."));
        Run(app, Half(plain, "record"));
        app.WaitForAssertion(() => plain.Context.ShouldNotBeNull());

        var locale = Services.GetRequiredService<AdminContext>().ContentLocale;
        locale.ShouldNotBeNull();
        localized.Context.ShouldNotBeNull().ContentLocale.ShouldBe(locale);
        localized.Context.Ids.ShouldBe([Id(1), Id(2)]);
        plain.Context.ShouldNotBeNull().ContentLocale.ShouldBeNull();
    }

    [Fact]
    public void AHalfsOwnOperationShowsInTheSameDialog()
    {
        var app = Load();
        IBulkProgress progress = null!;

        app.InvokeAsync(() => progress = Services.GetRequiredService<IBulkProgressService>().Start("Reindex", 2));
        app.InvokeAsync(() =>
        {
            progress.Report(new BulkItemResult { Id = Id(1), Status = "indexed" });
            progress.Report(new BulkItemResult { Id = Id(2), Problem = new ApiProblem { Detail = "Too large." } });
            progress.Dispose();
        });

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 1 succeeded, 1 failed."));
        Dialog(app).QuerySelector(".fl-dialog__title")!.TextContent.ShouldBe("Reindex");
        ShowAll(app);
        ResultRow(app, Id(1)).TextContent.ShouldContain("indexed");
        ResultRow(app, Id(2)).TextContent.ShouldContain("Too large.");
    }

    [Fact]
    public async Task AHalfsActionThatThrowsEndsWithItsProblem()
    {
        var app = Load();

        var run = Run(app, Half(new ThrowingBulkAction(), "throw"));

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 1 of 2 done, 0 failed."));
        Alert(app, "The action failed. The browser's console has the cause.").GetAttribute("role").ShouldBe("alert");
        Dialog(app).QuerySelector(".fl-dialog__title")!.TextContent.ShouldBe("Throw: Article");
        Close(app);
        (await Ended(run)).ShouldNotBeNull().Left.ShouldBe([(Id(2), "Entry 2")]);
    }

    [Fact]
    public async Task AHalfsActionThatIgnoresTheCancelIsEndedAfterTheGraceAndTheDialogCanBeClosed()
    {
        var app = Load();
        var run = Run(app, Half(new HangingBulkAction(), "hang"));
        app.WaitForAssertion(() => ResultRow(app, "Entry 1"));

        app.Settle();
        FooterButton(app).Click();
        AlertButton(app, "Stop the run?", "Stop").Click();
        app.WaitForAssertion(() => time.GraceWaiting.ShouldBeTrue());
        Dialog(app).QuerySelector(".fl-dialog__close").ShouldBeNull();
        time.EndGrace();

        app.WaitForAssertion(() => Titles(app).ShouldContain(title => title.StartsWith("The action did not stop within 10 seconds", StringComparison.Ordinal)));
        Close(app);
        (await Ended(run)).ShouldNotBeNull().Left.ShouldBe([(Id(2), "Entry 2")]);
    }

    // What a half's action reports after its grace ended it, or after the dialog closed, is dropped.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AHalfsActionThatReportsAfterTheGraceIsNotHeard(bool succeeds, bool closedFirst)
    {
        LateBulkAction.Outcome = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = Load();
        var run = Run(app, Half(new LateBulkAction(), "late"));
        var progress = Service.Current!.Progress!;
        app.WaitForAssertion(() => ResultRow(app, "Entry 1"));
        app.Settle();
        FooterButton(app).Click();
        AlertButton(app, "Stop the run?", "Stop").Click();
        app.WaitForAssertion(() => time.GraceWaiting.ShouldBeTrue());
        time.EndGrace();
        app.WaitForAssertion(() => Titles(app).ShouldContain(title => title.StartsWith("The action did not stop within 10 seconds", StringComparison.Ordinal)));
        if (closedFirst)
        {
            Close(app);
        }

        LateBulkAction.Outcome.SetResult(succeeds);
        // The late report happens inside the action; the late throw is seen once the service has logged it.
        await Task.WhenAny(LateBulkAction.Running).WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        if (!succeeds)
        {
            await failures.Logged.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        }

        app.Settle();
        progress.Results.Select(result => result.Id).ShouldBe([Id(1)]);
        progress.Problem.ShouldNotBeNull().ShouldStartWith("The action did not stop within 10 seconds");

        if (!closedFirst)
        {
            Dialog(app).QuerySelectorAll("tbody th").Select(cell => cell.TextContent).ShouldBe(["Entry 1"]);
            Titles(app).ShouldNotContain("The action failed. The browser's console has the cause.");
            Close(app);
        }

        (await Ended(run)).ShouldNotBeNull().Left.ShouldBe([(Id(2), "Entry 2")]);
        Service.Current.ShouldBeNull();
    }

    private List<string> FocusCalls() => OnRenderer(() => Document.Invocations
        .Where(call => call.Identifier == "focusInDialog")
        .Select(call => $"{call.Arguments[0]} {call.Arguments[1]}")
        .ToList());

    private IRenderedComponent<AdminApp> Load()
    {
        Start(ready: false);
        Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(time));
        Services.Replace(ServiceDescriptor.Singleton<IAnnouncer>(announcer));
        Services.Replace(ServiceDescriptor.Singleton<ILogger<BulkProgressService>>(failures));
        Ready();
        Services.GetRequiredService<NavigationManager>().NavigateTo("no-such-page");
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
        return app;
    }

    private SchemaTypeDescription Article => Services.GetRequiredService<AdminContext>().Schema!.Types.Single(type => type.Name == "article");

    private BulkRunRequest Publish(int count, BulkOperation operation = BulkOperation.Publish, string label = "Publish") => new()
    {
        Type = Article,
        Label = label,
        Operation = operation,
        Selected = [.. Enumerable.Range(1, count).Select(Row)],
    };

    private BulkRunRequest Half(BulkActionBase action, string name) => new()
    {
        Type = Article,
        Label = action.Label,
        Action = action,
        Declared = new PluginBulkAction(
            new AdminPluginManifest { Name = "reviews", Assembly = typeof(ReviewsAdminPlugin).Assembly.GetName().Name! },
            new AdminManifestAction { Type = action.GetType().FullName!, Name = name, ContentTypes = ["article"] }),
        Selected = [Row(1), Row(2)],
    };

    private static Task<BulkRunResult?> Ended(Task<BulkRunResult?> run) => run.WaitAsync(TimeSpan.FromSeconds(5));

    private Task<BulkRunResult?> Run(IRenderedComponent<AdminApp> app, BulkRunRequest request)
    {
        Task<BulkRunResult?> run = null!;
        // A statement body, so that the dispatcher does not wait for the run, which ends when the dialog closes.
        app.InvokeAsync(() => { run = Service.RunAsync(request); }).GetAwaiter().GetResult();
        return run;
    }

    private HttpResponseMessage Answer(HttpRequestMessage request, string body)
    {
        var key = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.Single() : "";
        lock (keys)
        {
            keys.Add(key);
        }

        if (Failures.TryDequeue(out var failure))
        {
            return failure();
        }

        var json = JsonNode.Parse(body)!.AsObject();
        sent.Add((key, json));
        var answered = Ids(json).Select((id, index) =>
        {
            var n = int.Parse(id[^12..], System.Globalization.CultureInfo.InvariantCulture);
            var item = n >= cancelFrom ? new JsonObject { ["status"] = "notRun" }
                : TakeBusy(n) ? Failed(503, "FCMS2411", "Another write held what this write needed.")
                : Outcomes.TryGetValue(n, out var outcome) ? (JsonObject)outcome.DeepClone()
                : new JsonObject { ["status"] = "succeeded", ["version"] = 2 };
            item["index"] = index;
            item["id"] = id;
            if (n == 1 && item["status"]!.GetValue<string>() == "succeeded")
            {
                item["warnings"] = new JsonArray(new JsonObject { ["path"] = "author", ["code"] = "FCMS1450", ["message"] = "Check the related entries." });
            }

            return (JsonNode)item;
        });
        return Json(new JsonObject { ["items"] = new JsonArray([.. answered]), ["cancelled"] = cancelFrom is not null });
    }

    private bool TakeBusy(int n)
    {
        if (!Busy.TryGetValue(n, out var times) || times == 0)
        {
            return false;
        }

        Busy[n] = times - 1;
        return true;
    }

    private static JsonObject Failed(int status, string code, string detail) => new()
    {
        ["status"] = "failed",
        ["problem"] = new JsonObject { ["status"] = status, ["code"] = code, ["title"] = "Problem", ["detail"] = detail },
    };

    private static Guid Id(int n) => Guid.Parse($"0193a1b2-0000-7000-8000-{n:D12}");

    private static string Key(int n) => Id(n).ToString("D");

    private static (Guid Id, string Label) Row(int n) => (Id(n), $"Entry {n}");

    private static List<string> Ids(JsonObject body) => [.. body["items"]!.AsArray().Select(item => item!["id"]!.GetValue<string>())];

    private static IElement Dialog(IRenderedComponent<AdminApp> app) => app.Find("dialog#bulk-run");

    // Whether the browser asks before the tab closes, as last set.
    private object? GuardUnload() => OnRenderer(() => Document.Invocations.Last(call => call.Identifier == "guardUnload").Arguments[0]);

    private static List<string> Titles(IRenderedComponent<AdminApp> app) =>
        [.. Dialog(app).QuerySelectorAll(".fl-alert__title").Select(title => title.TextContent)];

    private static IElement Alert(IRenderedComponent<AdminApp> app, string title) =>
        Dialog(app).QuerySelectorAll(".fl-alert").Single(alert => alert.QuerySelector(".fl-alert__title")?.TextContent == title);

    // The click that asks may not have been handled yet when the test goes on.
    private static IElement AlertButton(IRenderedComponent<AdminApp> app, string title, string text)
    {
        app.WaitForAssertion(() => Alert(app, title));
        app.Settle();
        return Alert(app, title).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == text);
    }

    // The summary at the end: the alert that says how many were done and failed.
    private static string Outcome(IRenderedComponent<AdminApp> app) =>
        Titles(app).Single(title => title.StartsWith("Done:", StringComparison.Ordinal) || title.StartsWith("Stopped:", StringComparison.Ordinal));

    private static bool FailuresOnly(IRenderedComponent<AdminApp> app) => app.Find("#bulk-run input[type=checkbox]").HasAttribute("checked");

    private static void ShowAll(IRenderedComponent<AdminApp> app)
    {
        app.Find("#bulk-run input[type=checkbox]").Change(false);
        app.WaitForAssertion(() => FailuresOnly(app).ShouldBeFalse());
    }

    private static IElement FooterButton(IRenderedComponent<AdminApp> app) => Dialog(app).QuerySelector(".fl-dialog__footer button")!;

    // Escape on the footer's button, where the focus is during a run, which the dialog hears as the key bubbles up.
    private static void Escape(IRenderedComponent<AdminApp> app) => FooterButton(app).KeyDown(new KeyboardEventArgs { Key = "Escape" });

    private static IElement ResultRow(IRenderedComponent<AdminApp> app, string entry) =>
        Dialog(app).QuerySelectorAll("tbody tr").Single(row => row.QuerySelector("th")!.TextContent == entry);

    private static IElement ResultRow(IRenderedComponent<AdminApp> app, Guid id) => ResultRow(app, id.ToString("D"));

    // The page closes the dialog, by its close button, Close or Escape, which the library's script reports.
    private void Close(IRenderedComponent<AdminApp> app)
    {
        var toggle = new ChangeEventArgs { Value = JsonSerializer.SerializeToElement(new { sequence = ++toggles, open = false }) };
        Dialog(app).TriggerEventAsync("onfloverlaytoggle", toggle).GetAwaiter().GetResult();
    }

    private sealed class RecordingBulkAction : BulkActionBase
    {
        public BulkActionContext? Context { get; private set; }

        public override string Label => "Record";

        public override Task RunAsync(BulkActionContext context, IBulkProgress progress, CancellationToken cancellationToken)
        {
            Context = context;
            foreach (var id in context.Ids)
            {
                progress.Report(new BulkItemResult { Id = id, Status = "recorded" });
            }

            return Task.CompletedTask;
        }
    }

    private sealed class RecordingAnnouncer : IAnnouncer
    {
        public List<string> Messages { get; } = [];

        public void Announce(string message, AnnouncementPoliteness politeness = AnnouncementPoliteness.Polite) => Messages.Add(message);
    }

    // Logged ends once the service has logged the failure of a half's action.
    private sealed class FailureLog : ILogger<BulkProgressService>
    {
        private readonly TaskCompletionSource _logged = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Logged => _logged.Task;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Name == "PluginBulkActionFailed")
            {
                _logged.TrySetResult();
            }
        }
    }

    // Lets every wait pass at once and records it, except the grace after a cancel, which passes only when the test ends it,
    // and the shell's limit for the reads of a new content locale, which never passes.
    private sealed class StepTime : TimeProvider
    {
        private (TimerCallback Callback, object? State)? _grace;

        public List<TimeSpan> Waits { get; } = [];

        public bool GraceWaiting => _grace is not null;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == AdminContext.LocaleReadLimit)
            {
                return new Timer();
            }

            if (dueTime == BulkProgress.StopGrace)
            {
                _grace = (callback, state);
                return new Timer();
            }

            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                lock (Waits)
                {
                    Waits.Add(dueTime);
                }

                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }

            return new Timer();
        }

        public void EndGrace()
        {
            var (callback, state) = _grace.ShouldNotBeNull();
            callback(state);
        }

        private sealed class Timer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
