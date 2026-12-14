using System.Net;
using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Jobs;

// The tabs "Dead-lettered" and "Failed deliveries" of the jobs: a retry acts at once and answers with a toast, a remove and a
// purge ask first; a refusal says why in the alert of the list, or of the purge's dialog, which stays open (decided in slice
// S4).
public sealed class JobsPageTests : JobsTestContext
{
    [Theory]
    [InlineData("jobs", "Jobs")]
    [InlineData("jobs?tab=dead-letters", "Dead-lettered 1")]
    [InlineData("jobs?tab=deliveries", "Failed deliveries")]
    public void EachTabHasTheHeaderAndTheTabsInTheStickyBand(string route, string current)
    {
        var app = Load(route);

        app.WaitForAssertion(() => app.Find("main .fl-app-shell__band--sticky .fl-tabs__tab[aria-current=page]").TextContent.ShouldBe(current));
        var band = app.Find("main .fl-app-shell__band--sticky");
        band.QuerySelector("h1")!.TextContent.ShouldBe("Jobs");
        band.QuerySelectorAll(".fl-tabs__tab").Select(tab => tab.GetAttribute("href")).ShouldBe(["jobs", "jobs?tab=dead-letters", "jobs?tab=deliveries"]);
        app.FindAll("main .fl-app-shell__page .fl-tabs").ShouldBeEmpty();
        app.FindAll("main .fl-app-shell__page .fl-card").ShouldNotBeEmpty();
    }

    [Fact]
    public void TheListOfJobsKeepsItsCountInTheHeaderOfTheBand()
    {
        var app = Load("jobs");

        app.WaitForAssertion(() => app.Find("main .fl-app-shell__band--sticky .fl-page-header__count").TextContent.ShouldStartWith("4"));
        app.FindAll("main .fl-toolbar__group > .fl-toolbar__field input").Select(input => input.GetAttribute("aria-label")).ShouldBe(["Type", "Queue"]);
    }

    [Fact]
    public void ARetriedDeadLetterLeavesTheListWithAToastAndTheCountOfTheTabIsReadAgain()
    {
        var app = Load("jobs?tab=dead-letters");
        app.WaitForAssertion(() => RowHeads(app).ShouldBe(["search.rebuild"]));
        app.Find("main .fl-tabs__tab[aria-current=page]").TextContent.ShouldBe("Dead-lettered 1");

        app.Settle();
        Button(app, Retry("search.rebuild")).Click();

        app.WaitForAssertion(() => Toasts(app).ShouldBe(["Retried search.rebuild: the job is pending again."]));
        Management.Calls.ShouldContain(call => call.Method == HttpMethod.Post && call.Path == $"jobs/{Rebuild:D}/retry");
        app.WaitForAssertion(() => app.Find("main .fl-tabs__tab[aria-current=page]").TextContent.ShouldBe("Dead-lettered 0"));
        RowHeads(app).ShouldBeEmpty();
        app.Find("main .fl-empty-state__title").TextContent.ShouldBe("No job is dead-lettered.");
        Alerts(app).ShouldBeEmpty();
    }

    public static TheoryData<HttpStatusCode, string, string, bool> RetryRefusals => new()
    {
        { HttpStatusCode.NotFound, "FCMS3132", "search.rebuild no longer exists: jobs are removed 30 days after they end.", true },
        { HttpStatusCode.Conflict, "FCMS3133", "search.rebuild is no longer dead-lettered: it was retried meanwhile.", true },
        { HttpStatusCode.ServiceUnavailable, "FCMS9999", "search.rebuild was not retried: the server did not answer. Try again.", false },
    };

    [Theory]
    [MemberData(nameof(RetryRefusals))]
    public void ARefusedRetrySaysWhyInTheAlertOfTheListAndARowThatChangedMeanwhileLeavesIt(HttpStatusCode status, string code, string text, bool leaves)
    {
        Management.Answer = (method, path) => method == HttpMethod.Post && path.EndsWith("/retry", StringComparison.Ordinal) ? Problem(status, code, "id") : null;
        var app = Load("jobs?tab=dead-letters");
        app.WaitForAssertion(() => RowHeads(app).ShouldBe(["search.rebuild"]));

        app.Settle();
        Button(app, Retry("search.rebuild")).Click();

        app.WaitForAssertion(() => Alerts(app).ShouldBe([text]));
        RowHeads(app).ShouldBe(leaves ? [] : ["search.rebuild"]);
        Toasts(app).ShouldBeEmpty();
    }

    [Fact]
    public void ARetriedDeliveryLeavesTheListAtOnceAndARemoveAsksFirst()
    {
        var app = Load("jobs?tab=deliveries");
        app.WaitForAssertion(() => RowHeads(app).ShouldBe(["EntryPublishedEvent", "EntryTrashedEvent", "EntryPurgedEvent"]));

        app.Settle();
        Button(app, $"Retry{Which("EntryPublishedEvent", "search.content.published")}").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldBe(["EntryPublishedEvent is delivered to search.content.published again."]));
        RowHeads(app).ShouldBe(["EntryTrashedEvent", "EntryPurgedEvent"]);
        OnRenderer(() => Dialog(app, "remove-delivery-dialog").Instance.Open).ShouldBeFalse();

        app.Settle();
        Button(app, $"Remove…{Which("EntryTrashedEvent", "search.content.trashed")}").Click();

        OnRenderer(() => Dialog(app, "remove-delivery-dialog").Instance.Open).ShouldBeTrue();
        app.Find("#remove-delivery-dialog-text").TextContent.ShouldBe("The failed delivery of EntryTrashedEvent to search.content.trashed is removed, and never delivered.");
        Management.Calls.ShouldNotContain(call => call.Method == HttpMethod.Delete);

        DialogButton(app, "remove-delivery-dialog", "Remove").Click();

        app.WaitForAssertion(() => RowHeads(app).ShouldBe(["EntryPurgedEvent"]));
        Management.Calls.ShouldContain(call => call.Method == HttpMethod.Delete && call.Path == $"events/dead-letter/{Trashed:D}");
        Toasts(app).ShouldContain("The failed delivery of EntryTrashedEvent to search.content.trashed is removed.");
        OnRenderer(() => Dialog(app, "remove-delivery-dialog").Instance.Open).ShouldBeFalse();
    }

    // While a retry runs, every row's buttons are off, so a second change waits for the first.
    [Fact]
    public void TheButtonsOfTheRowsAreOffWhileARetryRuns()
    {
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith($"events/dead-letter/{Published:D}/retry", StringComparison.Ordinal) ? held.Task : null;
        var app = Load("jobs?tab=deliveries");
        app.WaitForAssertion(() => RowHeads(app).Length.ShouldBe(3));

        app.Settle();
        Button(app, $"Retry{Which("EntryPublishedEvent", "search.content.published")}").Click();

        app.WaitForAssertion(() => app.FindAll("main tbody button").ShouldAllBe(button => button.HasAttribute("disabled")));
        app.FindAll("main tbody button").Count.ShouldBe(6);
        held.SetResult();
        app.WaitForAssertion(() => RowHeads(app).ShouldBe(["EntryTrashedEvent", "EntryPurgedEvent"]));
        app.FindAll("main tbody button").ShouldAllBe(button => !button.HasAttribute("disabled"));
    }

    [Fact]
    public void TheRetryButtonOfADeadJobIsOffWhileItsRetryRuns()
    {
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith($"jobs/{Rebuild:D}/retry", StringComparison.Ordinal) ? held.Task : null;
        var app = Load("jobs?tab=dead-letters");
        app.WaitForAssertion(() => RowHeads(app).ShouldBe(["search.rebuild"]));

        app.Settle();
        Button(app, Retry("search.rebuild")).Click();

        app.WaitForAssertion(() => Button(app, Retry("search.rebuild")).HasAttribute("disabled").ShouldBeTrue());
        held.SetResult();
        app.WaitForAssertion(() => RowHeads(app).ShouldBeEmpty());
    }

    [Fact]
    public void ARemoveOfADeliveryRetriedMeanwhileTakesTheRowOutAndSaysWhy()
    {
        Management.Answer = (method, path) => method == HttpMethod.Delete && path.StartsWith("events/dead-letter/", StringComparison.Ordinal) ? Problem(HttpStatusCode.Conflict, "FCMS3139", "id") : null;
        var app = Load("jobs?tab=deliveries");
        app.WaitForAssertion(() => RowHeads(app).Length.ShouldBe(3));

        app.Settle();
        Button(app, $"Remove…{Which("EntryTrashedEvent", "search.content.trashed")}").Click();
        DialogButton(app, "remove-delivery-dialog", "Remove").Click();

        app.WaitForAssertion(() => Alerts(app).ShouldBe(["The delivery of EntryTrashedEvent to search.content.trashed is no longer failed: it was retried meanwhile."]));
        RowHeads(app).ShouldBe(["EntryPublishedEvent", "EntryPurgedEvent"]);
        Toasts(app).ShouldBeEmpty();
    }

    [Fact]
    public void APurgeAsksForTheHandlerInItsDialogAndRemovesEveryDeliveryOfIt()
    {
        var app = Load("jobs?tab=deliveries");
        app.WaitForAssertion(() => RowHeads(app).Length.ShouldBe(3));

        app.Settle();
        Button(app, "Purge a handler…").Click();

        OnRenderer(() => Dialog(app, "purge-dialog").Instance.Open).ShouldBeTrue();
        app.FindAll("#purge-dialog-handler option").Select(option => option.TextContent).ShouldBe(["Choose a handler", "search.content.published", "search.content.trashed"]);
        DialogButton(app, "purge-dialog", "Purge").HasAttribute("disabled").ShouldBeTrue();

        app.Find("#purge-dialog-handler").Change("search.content.trashed");
        DialogButton(app, "purge-dialog", "Purge").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldBe(["6 failed deliveries to search.content.trashed are removed."]));
        Management.Calls.ShouldContain(call => call.Method == HttpMethod.Delete && call.Path == "events/dead-letter");
        RowHeads(app).ShouldBe(["EntryPublishedEvent"]);
        OnRenderer(() => Dialog(app, "purge-dialog").Instance.Open).ShouldBeFalse();
    }

    [Fact]
    public void APurgeTheServerDoesNotAnswerKeepsTheDialogOpenWithTheReason()
    {
        Management.Answer = (method, path) => method == HttpMethod.Delete && path == "events/dead-letter" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        var app = Load("jobs?tab=deliveries");
        app.WaitForAssertion(() => RowHeads(app).Length.ShouldBe(3));
        app.Settle();
        Button(app, "Purge a handler…").Click();
        app.Find("#purge-dialog-handler").Change("search.content.trashed");

        DialogButton(app, "purge-dialog", "Purge").Click();

        app.WaitForAssertion(() => app.Find("#purge-dialog .fl-alert").TextContent.Trim().ShouldBe("Not purged: the server did not answer. Try again."));
        OnRenderer(() => Dialog(app, "purge-dialog").Instance.Open).ShouldBeTrue();
        RowHeads(app).Length.ShouldBe(3);
        Toasts(app).ShouldBeEmpty();
    }

    private static string Retry(string type) => $"Retry {type}, {Format(Now.AddMinutes(-5))}";

    private static string Which(string eventType, string handler) => $" {eventType} to {handler}, {Format(Now.AddHours(-2))}";

    // A time as the pages show it, in the formats of the tests' culture and in UTC.
    private static string Format(DateTimeOffset value) => value.ToString("g", System.Globalization.CultureInfo.GetCultureInfo(PseudoCulture.LeftToRight));

    private static IRenderedComponent<FlDialog> Dialog(IRenderedComponent<AdminApp> app, string id) =>
        app.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == id);

    private static AngleSharp.Dom.IElement DialogButton(IRenderedComponent<AdminApp> app, string id, string text) =>
        app.FindAll($"dialog#{id} button").Single(button => button.TextContent.Trim() == text);
}
