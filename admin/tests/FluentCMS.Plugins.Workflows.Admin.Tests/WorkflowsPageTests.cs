using Bunit;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Workflows.Admin.Tests;

public sealed class WorkflowsPageTests : WorkflowsTestContext
{
    private const string Queue = "GET workflows/queue";
    private const string Notifications = "GET workflows/notifications";

    public WorkflowsPageTests()
    {
        Server.Answers[Queue] = _ => Page(null, QueueItem(1, Assignee(Elena, "Elena Marsh") + "," + Assignee(Ada, "Ada Lindqvist")), QueueItem(2));
        Server.Answers[Notifications] = _ => Page(null, Note(1, "assigned"), Note(2, "rejected", read: true));
        Server.Answers["GET workflows/me/preferences"] = _ => """{ "email": null }""";
        Server.Answers["POST workflows/notifications/read"] = _ => "";
    }

    [Fact]
    public void ThePageHoldsTheQueueAndTheCountOfTheUnread()
    {
        var page = Show();

        page.FindAll(".admin-queue tbody a.fl-link").Select(link => link.GetAttribute("href"))
            .ShouldBe(["content/article/0193a1b2-0000-7000-8000-000000000001?locale=en", "content/article/0193a1b2-0000-7000-8000-000000000002?locale=en"]);
        page.FindAll(".admin-queue tbody td:nth-child(2)").Select(cell => cell.TextContent.Trim()).ShouldBe(["You and Ada Lindqvist", "Nobody"]);
        page.Find(".admin-queue tbody time").TextContent.ShouldBe("3 days");
        page.Find("[aria-label='Notifications, 1 unread']");
        page.Markup.ShouldContain("All 2 entries that wait are shown");
    }

    [Fact]
    public void AFilterIsReadFromTheStartWithItsParameter()
    {
        var page = Show();

        page.FindAll("#workflow-queue-assignee [role=menuitemradio]").Single(item => item.TextContent.Trim() == "Ada Lindqvist").Click();

        page.WaitForAssertion(() => Server.Calls(Queue).Last().ShouldBe($"workflows/queue?assignee={Ada}"));
        page.WaitForAssertion(() => page.Markup.ShouldContain("All 2 entries that match are shown"));
    }

    [Fact]
    public void AFilterThatFindsNothingIsAnnounced()
    {
        var page = Show();
        Server.Answers[Queue] = _ => Page(null);

        page.FindAll("#workflow-queue-assignee [role=menuitemradio]").Single(item => item.TextContent.Trim() == "Me").Click();

        page.WaitForAssertion(() => page.FindAll("[role=status]").Select(status => status.TextContent).ShouldContain("No entry matches these filters"));
    }

    [Fact]
    public void AWorkflowThatATypeGotSinceIsInThePageOpenedAgain()
    {
        Show();

        Render<WorkflowsPage>().WaitForAssertion(() => Server.Calls("GET workflows").Count().ShouldBe(2));
    }

    // W31: a page without a row is not the end while there is a cursor.
    [Fact]
    public void EmptyPagesAreFollowedAndThenSaidToHaveMore()
    {
        var pages = 0;
        Server.Answers[Queue] = _ => ++pages < 6 ? Page($"c{pages}") : Page(null, QueueItem(1));

        var page = Show();
        page.WaitForAssertion(() => page.Markup.ShouldContain("Nothing for you so far"));
        pages.ShouldBe(4);
        page.Settle();
        Button(page, "Keep looking").Click();
        page.WaitForAssertion(() => pages.ShouldBe(5));
        page.Settle();
        Button(page, "Keep looking").Click();

        page.WaitForAssertion(() => page.FindAll(".admin-queue tbody a.fl-link").Count.ShouldBe(1));
        Server.Calls(Queue).Last().ShouldBe("workflows/queue?cursor=c5");
    }

    // The text of a live region that stays the same is not read again.
    [Fact]
    public async Task KeepLookingThatFindsNothingIsAnnounced()
    {
        Server.Answers[Queue] = _ => Page("c1");
        var page = Show();
        Told().ShouldBe("Nothing for you so far");
        var looking = new TaskCompletionSource();
        Server.Holds[Queue] = looking.Task;

        Button(page, "Keep looking").Click();

        page.WaitForAssertion(() => Told().ShouldBe("Loading the queue…"));
        await page.InvokeAsync(looking.SetResult);
        page.WaitForAssertion(() => Told().ShouldBe("Nothing for you so far"));

        string Told() => page.Find("section > .fl-card__body > [role=status]").TextContent;
    }

    // The button goes with the last page, and the focus goes to what took its place.
    [Fact]
    public void TheLastPageOfTheQueueTakesTheFocusToItsFirstEntry()
    {
        Server.Answers[Queue] = request => request.Path.Contains("cursor=", StringComparison.Ordinal) ? Page(null, QueueItem(2), QueueItem(3)) : Page("c1", QueueItem(1));
        var page = Show();

        Button(page, "Load more").Click();

        page.WaitForAssertion(() => page.FindAll(".admin-queue tbody a.fl-link").Count.ShouldBe(3));
        page.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBe(page.FindComponent<ReviewQueue>().Instance.Links[(Number(2), "en")]));
    }

    [Fact]
    public void TheLastOfTheOlderNotificationsTakeTheFocusToTheFirstOfThem()
    {
        Server.Answers[Notifications] = request => request.Path.Contains("cursor=", StringComparison.Ordinal) ? Page(null, Note(2, "assigned"), Note(3, "assigned")) : Page("c1", Note(1, "assigned"));
        var page = Show();

        Button(page, "Load older").Click();

        page.WaitForAssertion(() => page.FindAll(".admin-notes a.fl-link").Count.ShouldBe(3));
        page.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBe(page.FindComponent<ReviewNotifications>().Instance.Links[Number(102)]));
    }

    [Fact]
    public void AUserWithoutAStepIsToldWhyThePageIsEmpty()
    {
        Admin.Held.Clear();

        var page = Render<WorkflowsPage>();

        page.WaitForAssertion(() => page.Markup.ShouldContain("No step of a review is yours"));
        page.FindAll("table").ShouldBeEmpty();
    }

    // The reference host before an administrator turns its workflow on.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhileNoTypeUsesAWorkflowThePageSaysSoAndLeadsWhoMayToTheSettings(bool manages)
    {
        Server.Answers["GET workflows"] = _ => """{ "items": [] }""";
        if (!manages)
        {
            Admin.Held.Remove("settings.workflows.manage");
        }

        var page = Render<WorkflowsPage>();

        page.WaitForAssertion(() => page.Find("h2").TextContent.ShouldBe("There is nothing to review"));
        page.FindAll("a[href='settings/workflows']").Count.ShouldBe(manages ? 1 : 0);
        page.FindAll("table").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATypeThatNamesAWorkflowTheHostDoesNotHaveIsToldWhereNoOtherUsesOne(bool manages)
    {
        Server.Answers["GET workflows"] = _ => """{ "items": [], "unknown": [{ "type": "article", "workflow": "press" }, { "type": "gone", "workflow": "press" }] }""";
        if (!manages)
        {
            Admin.Held.Remove("settings.workflows.manage");
        }

        var page = Render<WorkflowsPage>();

        page.WaitForAssertion(() => page.Find("h2").TextContent.ShouldBe("A workflow is missing"));
        page.Markup.ShouldContain("entries of Article and gone cannot be published");
        page.FindAll("a[href='settings/workflows']").Count.ShouldBe(manages ? 1 : 0);
    }

    [Fact]
    public async Task AnEmptyQueueIsNotDoneBeforeTheWorkflowsAreRead()
    {
        var reading = new TaskCompletionSource();
        Server.Holds["GET workflows"] = reading.Task;
        Server.Answers["GET workflows"] = _ => """{ "items": [] }""";
        Server.Answers[Queue] = _ => Page(null);

        var page = Render<WorkflowsPage>();
        page.WaitForAssertion(() => Server.Calls(Queue).ShouldHaveSingleItem());
        page.Settle();
        page.Markup.ShouldNotContain("Nothing waits for you");
        page.Find(".admin-queue .fl-skeleton");

        await page.InvokeAsync(reading.SetResult);
        page.WaitForAssertion(() => page.Find("h2").TextContent.ShouldBe("There is nothing to review"));
    }

    [Fact]
    public void ANotificationIsMarkedAsReadAlone()
    {
        var page = Show();
        page.Find(".admin-notes .fl-timeline__text").TextContent.ShouldContain("Jonas Weber moved Entry 1 to In review and assigned it to you");
        page.FindAll(".admin-notes .fl-timeline__detail")[1].TextContent.ShouldBe("Article · EN · the reason is at the top of its review");

        page.Find("button[aria-label='Mark as read: Entry 1']").Click();

        page.WaitForAssertion(() => page.FindAll("[aria-label$=unread]").ShouldBeEmpty());
        Server.Body("POST workflows/notifications/read")!["ids"]!.AsArray().Count.ShouldBe(1);
        page.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBe(page.FindComponent<ReviewNotifications>().Instance.Links[Number(101)]));
    }

    // The older page does not hold the one that was marked, but may hold others that were marked with it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMarkKeepsTheOlderNotificationsThatAreOnTheirWay(bool all)
    {
        Server.Answers[Notifications] = _ => Page("c1", Note(1, "assigned"));
        var page = Show();
        var reading = new TaskCompletionSource();
        Server.Holds[Notifications] = reading.Task;
        Button(page, "Load older").Click();
        page.WaitForState(() => Server.Calls(Notifications).Count() == 2);
        var early = Server.Requests.Last();
        Server.Answers[Notifications] = request => Page(null, Note(2, "assigned", read: all && request != early));

        (all ? Button(page, "Mark all as read") : page.Find("button[aria-label='Mark as read: Entry 1']")).Click();
        page.WaitForState(() => Server.Calls(Notifications).Count() == (all ? 3 : 2) && page.FindAll("button[aria-label='Mark as read: Entry 1']").Count == 0);
        await page.InvokeAsync(reading.SetResult);

        page.WaitForAssertion(() => page.FindAll(".admin-notes a.fl-link").Select(link => link.TextContent).ShouldBe(["Entry 1", "Entry 2"]));
        page.Settle();
        page.FindAll(".admin-notes .fl-badge").Count.ShouldBe(all ? 0 : 1);
        Server.Calls(Notifications).Skip(1).ShouldAllBe(path => path == "workflows/notifications?cursor=c1");
    }

    // The read was answered before the mark, and arrives after it.
    [Fact]
    public async Task AReadOnItsWayDoesNotUndoTheMarks()
    {
        var page = Show();
        var reading = new TaskCompletionSource();
        Server.Holds[Notifications] = reading.Task;
        var refreshed = page.InvokeAsync(page.FindComponent<ReviewNotifications>().Instance.RefreshAsync);
        page.WaitForState(() => Server.Calls(Notifications).Count() == 2);
        var (early, answers) = (Server.Requests.Last(), 0);
        Server.Answers[Notifications] = request =>
        {
            answers++;
            return Page(null, Note(1, "assigned", read: request != early), Note(2, "rejected", read: true));
        };

        Button(page, "Mark all as read").Click();
        page.WaitForAssertion(() => page.FindAll("[aria-label$=unread]").ShouldBeEmpty());
        page.WaitForState(() => Server.Calls(Notifications).Count() == 3);
        reading.SetResult();
        await refreshed;

        page.WaitForAssertion(() => answers.ShouldBe(2));
        page.Settle();
        page.FindAll("[aria-label$=unread]").ShouldBeEmpty();
        page.FindAll(".admin-notes .fl-badge").ShouldBeEmpty();
    }

    [Fact]
    public void TheSwitchStaysInUseWhileItIsSavedAndTheLastChoiceIsStored()
    {
        var saving = new TaskCompletionSource();
        var stored = true;
        Server.Holds["PUT workflows/me/preferences"] = saving.Task;
        Server.Answers["PUT workflows/me/preferences"] = request =>
        {
            stored = request.Body!["email"]!.GetValue<bool>();
            return request.Body.ToJsonString();
        };
        var page = Show();

        page.Find("input[role=switch]").Change(false);
        page.Find("input[role=switch]").HasAttribute("disabled").ShouldBeFalse();
        page.Find("input[role=switch]").Change(true);
        saving.SetResult();

        page.WaitForAssertion(() => Server.Calls("PUT workflows/me/preferences").Count().ShouldBe(2));
        page.WaitForAssertion(() => stored.ShouldBeTrue());
        page.Find("input[role=switch]").HasAttribute("checked").ShouldBeTrue();
    }

    [Fact]
    public void AChoiceOfEmailThatIsNotSavedIsTakenBack()
    {
        var page = Show();
        page.Find("input[role=switch]").HasAttribute("checked").ShouldBeTrue();

        page.Find("input[role=switch]").Change(false);

        page.WaitForAssertion(() => page.Markup.ShouldContain("The choice was not saved"));
        page.Find("input[role=switch]").HasAttribute("checked").ShouldBeTrue();
    }

    [Fact]
    public void TheWidgetShowsWhatIsAssignedToTheCaller()
    {
        Server.Answers[Queue] = request => request.Path.EndsWith("assignee=me", StringComparison.Ordinal) ? Page(null, QueueItem(1)) : Page(null, QueueItem(2), QueueItem(3));

        var widget = Render<MyReviewsWidget>();

        widget.WaitForAssertion(() => widget.Markup.ShouldContain("2 more wait with nobody assigned."));
        widget.Find(".fl-timeline__time").TextContent.ShouldBe("Waiting 3 days");
        widget.Find(".fl-badge").TextContent.ShouldBe("1 assigned to you");

        Admin.Held.Clear();
        Render<MyReviewsWidget>().Markup.ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepLookingInTheWidgetIsAnnounced()
    {
        Server.Answers[Queue] = _ => Page("c1");
        var widget = Render<MyReviewsWidget>();
        widget.WaitForAssertion(() => Told().ShouldBe("Nothing of yours so far"));
        var looking = new TaskCompletionSource();
        Server.Holds[Queue] = looking.Task;

        widget.FindAll("button").Single(button => button.TextContent.Trim() == "Keep looking").Click();

        widget.WaitForAssertion(() => Told().ShouldNotBe("Nothing of yours so far"));
        await widget.InvokeAsync(looking.SetResult);
        widget.WaitForAssertion(() => Told().ShouldBe("Nothing of yours so far"));

        string Told() => widget.Find("[role=status]").TextContent;
    }

    private IRenderedComponent<WorkflowsPage> Show()
    {
        var page = Render<WorkflowsPage>();
        page.WaitForState(() => page.FindAll(".fl-skeleton").Count == 0 && page.FindAll("input[role=switch]").Count == 1);
        page.Settle();
        return page;
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<WorkflowsPage> page, string text) =>
        page.FindAll("button").First(button => button.TextContent.Trim() == text);

    // The id of an entry, and of a notification from 101 on.
    private static Guid Number(int number) => new($"0193a1b2-0000-7000-8000-{number:D12}");

    private static string Note(int number, string kind, bool read = false) => $$"""
        {
          "id": "0193a1b2-0000-7000-8000-{{number + 100:D12}}", "kind": "{{kind}}", "type": "article", "entryId": "0193a1b2-0000-7000-8000-{{number:D12}}", "locale": "en", "readLocale": "en",
          "label": "Entry {{number}}", "transition": "{{(kind == "rejected" ? "reject" : "submit")}}", "from": "draft", "to": "review",
          "actor": { "kind": "adminUser", "id": "{{Jonas}}", "name": "Jonas Weber" }, "createdAt": "2026-12-02T08:50:00Z", "readAt": {{(read ? "\"2026-12-02T08:55:00Z\"" : "null")}}
        }
        """;
}
