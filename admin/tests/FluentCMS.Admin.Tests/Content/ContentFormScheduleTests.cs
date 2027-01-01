using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Dashboard;
using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using FluentCMS.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The schedules of the status card (A-27; admin/design/entry.html, entry-inspector.html): a publish or an unpublish at a
// wall-clock time of the user's time zone, which the popover names and sends; each pending moment as a notice with Move and
// Cancel, in the header and beside its locale's status; the server's refusals in its own words; and no control for a caller
// who may not publish or unpublish.
public sealed class ContentFormScheduleTests : ContentFormTestContext
{
    private const string Berlin = "Europe/Berlin";

    // UTC+14, the zone farthest ahead of UTC.
    private const string Kiritimati = "Pacific/Kiritimati";

    private const string NewTitle = "Schedule a publish or an unpublish";

    // The clock of the popover and of the server, the same instant: a schedule in 2030 stays in the future.
    private readonly MovableTime _time = new() { Now = new DateTimeOffset(2026, 11, 19, 12, 20, 0, TimeSpan.Zero) };

    public ContentFormScheduleTests()
    {
        Content.Now = _time.Now;
        Services.AddSingleton<TimeProvider>(_time);
        Management.SetTypes(MainSite, Post());
    }

    private FormatService Formats => Services.GetRequiredService<FormatService>();

    private string Full(DateTimeOffset at) => DashboardTime.FullDayAndTime(Formats, Services.GetRequiredService<IStringLocalizer<AdminResources>>(), at);

    [Fact]
    public void AnEditorSchedulesAPublishAtAWallClockTimeOfTheirZoneAndSeesIt()
    {
        Management.Preferences["timeZone"] = Berlin;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        Notices(app).ShouldBe(["No schedule for EN Publish or unpublish at a set time."]);

        var popover = Open(app, NewTitle);
        popover.Find(".fl-field__help").TextContent.ShouldBe("Time zone: Europe/Berlin");
        popover.Markup.ShouldContain("In the locale EN.");
        Enter(popover, new DateTime(2030, 7, 1, 9, 0, 0));
        Submit(popover, "Schedule");

        // 09:00 in Berlin's summer is 07:00 UTC, which the server works out from the zone.
        var at = new DateTimeOffset(2030, 7, 1, 7, 0, 0, TimeSpan.Zero);
        app.WaitForAssertion(() => Content.Scheduled(id, "publish").ShouldBe(at));
        var write = Content.Writes.ShouldHaveSingleItem();
        (write.Method, write.Path).ShouldBe((HttpMethod.Post, $"content/post/{id:D}/schedule"));
        write.Body.ToJsonString().ShouldBe("""{"action":"publish","at":"2030-07-01T09:00:00","timeZone":"Europe/Berlin"}""");
        app.WaitForAssertion(() => OnRenderer(() => popover.Instance.Open).ShouldBeFalse());
        Formats.Local(at).ShouldBe(new DateTime(2030, 7, 1, 9, 0, 0));
        Notices(app).ShouldBe([$"Publishes {Full(at)} Europe/Berlin · In the locale EN.", "An unpublish can be scheduled too."]);
        NoticeButtons(app).ShouldBe(["Move the publish", "Cancel the publish", "Schedule"]);
        Toasts(app).ShouldContain($"Publish scheduled for {Full(at)}, Europe/Berlin.");
        app.Find(".fl-page-header__meta").TextContent.ShouldContain("Publishes");
        app.Find("#card-status .fl-badge--pending").TextContent.ShouldStartWith("Publishes");
    }

    // A schedule set from Berlin is shown to a user in Kiritimati in their own time, and moved there in it.
    [Fact]
    public void APendingScheduleIsShownAndMovedInTheZoneOfTheUserWhoSeesIt()
    {
        Management.Preferences["timeZone"] = Kiritimati;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" }, status: "published");
        var at = new DateTimeOffset(2030, 1, 15, 20, 0, 0, TimeSpan.Zero);
        Content.Schedule(id, "unpublish", at);
        var app = Load($"content/post/{id:D}");

        Notices(app)[0].ShouldBe($"Unpublishes {Full(at)} Pacific/Kiritimati · In the locale EN.");
        Formats.Local(at).ShouldBe(new DateTime(2030, 1, 16, 10, 0, 0));

        var popover = Open(app, "Move the scheduled unpublish");
        OnRenderer(() => popover.FindComponent<FlDateInput<DateTime?>>().Instance.Value).ShouldBe(new DateTime(2030, 1, 16, 10, 0, 0));
        popover.FindComponents<FlRadioGroup>().ShouldBeEmpty();
        Enter(popover, new DateTime(2030, 1, 16, 11, 0, 0));
        Submit(popover, "Move");

        app.WaitForAssertion(() => Content.Scheduled(id, "unpublish").ShouldBe(at.AddHours(1)));
        Content.Writes.ShouldHaveSingleItem().Body.ToJsonString().ShouldBe("""{"action":"unpublish","at":"2030-01-16T11:00:00","timeZone":"Pacific/Kiritimati"}""");
        app.WaitForAssertion(() => Notices(app)[0].ShouldBe($"Unpublishes {Full(at.AddHours(1))} Pacific/Kiritimati · In the locale EN."));
    }

    // The minimum of the date control does not stop a time that has passed, so the form refuses it before it sends anything.
    [Theory]
    [InlineData(2000, 1, 1, 9)]
    [InlineData(2026, 11, 19, 13)]
    public void ATimeThatHasPassedIsRefusedOnTheControlAndNothingIsSent(int year, int month, int day, int hour)
    {
        Management.Preferences["timeZone"] = Berlin;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        var popover = Open(app, NewTitle);

        Enter(popover, new DateTime(year, month, day, hour, 0, 0));
        Submit(popover, "Schedule");

        app.WaitForAssertion(() => popover.Find(".fl-field__error").TextContent.Trim().ShouldBe(Text("Content.Schedule.Past")));
        Content.Writes.ShouldBeEmpty();
        OnRenderer(() => popover.Instance.Open).ShouldBeTrue();
    }

    [Theory]
    [InlineData(2030, 3, 31, 2, "That time does not exist in Europe/Berlin: the clocks skip it.")]
    public void ATimeTheClocksSkipIsRefusedOnTheControlInTheServersWords(int year, int month, int day, int hour, string message)
    {
        Management.Preferences["timeZone"] = Berlin;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        var popover = Open(app, NewTitle);

        Enter(popover, new DateTime(year, month, day, hour, 30, 0));
        Submit(popover, "Schedule");

        app.WaitForAssertion(() => popover.Find(".fl-field__error").TextContent.Trim().ShouldBe(message));
        popover.FindAll(".fl-alert--danger").ShouldBeEmpty();
        OnRenderer(() => popover.Instance.Open).ShouldBeTrue();
        Content.Scheduled(id, "publish").ShouldBeNull();
    }

    // 12:20 UTC is 13:20 in Berlin's winter, so a new schedule starts at 14:00 there.
    [Fact]
    public void ANewScheduleStartsAtTheNextFullHourOfTheUsersZone()
    {
        Management.Preferences["timeZone"] = Berlin;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");

        var popover = Open(app, NewTitle);

        OnRenderer(() => popover.FindComponent<FlDateInput<DateTime?>>().Instance.Value).ShouldBe(new DateTime(2026, 11, 19, 14, 0, 0));
    }

    // At 01:30 on the night Berlin goes to summer time, the next hour, 02:00, does not exist; 03:00 is the next that does.
    [Fact]
    public void TheStartingTimeStepsPastAnHourTheClocksSkip()
    {
        Management.Preferences["timeZone"] = Berlin;
        _time.Now = new DateTimeOffset(2030, 3, 31, 0, 30, 0, TimeSpan.Zero);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");

        var popover = Open(app, NewTitle);

        OnRenderer(() => popover.FindComponent<FlDateInput<DateTime?>>().Instance.Value).ShouldBe(new DateTime(2030, 3, 31, 3, 0, 0));
    }

    // 02:30 happens twice in Berlin as summer time ends; the popover says the first, at +02:00, is used, as the server does.
    [Fact]
    public void AWallTimeThatHappensTwiceSaysWhichOneRuns()
    {
        Management.Preferences["timeZone"] = Berlin;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        var popover = Open(app, NewTitle);

        Enter(popover, new DateTime(2030, 10, 27, 2, 30, 0));

        app.WaitForAssertion(() => popover.FindAll(".fl-field__help").Select(note => note.TextContent).ShouldContain(Text("Content.Schedule.Twice", Berlin, "+02:00")));
        Submit(popover, "Schedule");
        app.WaitForAssertion(() => Content.Scheduled(id, "publish").ShouldBe(new DateTimeOffset(2030, 10, 27, 0, 30, 0, TimeSpan.Zero)));
    }

    // The action is read once, when the schedule is sent: a switch while the request runs changes nothing it reports.
    [Fact]
    public void ASwitchOfTheActionWhileTheRequestRunsDoesNotChangeWhatIsReported()
    {
        Management.Preferences["timeZone"] = Berlin;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        var popover = Open(app, NewTitle);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Management.HoldPath = path => path.EndsWith($"content/post/{id:D}/schedule", StringComparison.Ordinal) ? held.Task : null;
        Enter(popover, new DateTime(2030, 7, 1, 9, 0, 0));

        Submit(popover, "Schedule");
        var actions = popover.FindComponent<FlRadioGroup>();
        actions.InvokeAsync(() => actions.Instance.ValueChanged.InvokeAsync("unpublish"));
        held.SetResult();

        var at = new DateTimeOffset(2030, 7, 1, 7, 0, 0, TimeSpan.Zero);
        app.WaitForAssertion(() => Toasts(app).ShouldContain($"Publish scheduled for {Full(at)}, Europe/Berlin."));
        Content.Scheduled(id, "publish").ShouldBe(at);
        app.WaitForAssertion(() => Notices(app)[0].ShouldBe($"Publishes {Full(at)} Europe/Berlin · In the locale EN."));
        NoticeButtons(app).ShouldContain("Cancel the publish");
    }

    [Fact]
    public void AnEmptyTimeIsNamedOnItsControlAndNothingIsSent()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        var popover = Open(app, NewTitle);

        var input = popover.FindComponent<FlDateInput<DateTime?>>();
        input.InvokeAsync(() => input.Instance.ValueChanged.InvokeAsync(null));
        Submit(popover, "Schedule");

        app.WaitForAssertion(() => popover.Find(".fl-field__error").TextContent.Trim().ShouldBe(Text("Content.Schedule.MissingDate")));
        Content.Writes.ShouldBeEmpty();
    }

    // A refusal on no control, such as the caller's access, is the popover's alert, in the server's words.
    [Fact]
    public void ARefusalWithoutAPathIsThePopoversAlert()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        var popover = Open(app, NewTitle);
        Content.NextWrite = _ => ServerProblem(System.Net.HttpStatusCode.Forbidden, "FCMS3103", "Forbidden", "The caller may not schedule this entry.");

        Submit(popover, "Schedule");

        app.WaitForAssertion(() => popover.Find(".fl-alert--danger[role=alert]").TextContent.ShouldContain("The caller may not schedule this entry."));
        popover.FindAll(".fl-field__error").ShouldBeEmpty();
        OnRenderer(() => popover.Instance.Open).ShouldBeTrue();
    }

    // A refusal that names nothing more than its status still says the schedule was not set.
    [Fact]
    public void A403WithoutADetailIsThePopoversAlert()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        var popover = Open(app, NewTitle);
        Content.NextWrite = _ => Problem(System.Net.HttpStatusCode.Forbidden, "FCMS1403");

        Submit(popover, "Schedule");

        app.WaitForAssertion(() => popover.Find(".fl-alert--danger[role=alert]").TextContent.ShouldNotBeNullOrWhiteSpace());
        popover.FindAll(".fl-field__error").ShouldBeEmpty();
        Content.Scheduled(id, "publish").ShouldBeNull();
    }

    [Fact]
    public void CancelRemovesThePendingScheduleOfTheFormsLocale()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        Content.Schedule(id, "publish", new DateTimeOffset(2030, 5, 1, 8, 0, 0, TimeSpan.Zero));
        var app = Load($"content/post/{id:D}");

        NoticeButton(app, "Cancel the publish").Click();

        app.WaitForAssertion(() => NoticeButtons(app).ShouldBe(["Schedule"]));
        var cancel = Content.Writes.ShouldHaveSingleItem();
        (cancel.Method, cancel.Path).ShouldBe((HttpMethod.Delete, $"content/post/{id:D}/schedule/publish"));
        Content.Scheduled(id, "publish").ShouldBeNull();
        app.FindAll("#card-status .fl-alert--pending").ShouldBeEmpty();
        app.Find(".fl-page-header__meta").TextContent.ShouldNotContain("Publishes");
        Toasts(app).ShouldContain(Text("Content.Schedule.Cancelled.publish"));
    }

    [Fact]
    public void ACallerWhoMayNotPublishOrUnpublishSeesTheScheduleAndCannotChangeIt()
    {
        Management.Access[MainSite]["types"]!["post"]!["publish"] = false;
        Management.Access[MainSite]["types"]!["post"]!["unpublish"] = false;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var at = new DateTimeOffset(2030, 5, 1, 8, 0, 0, TimeSpan.Zero);
        Content.Schedule(id, "publish", at);

        var app = Load($"content/post/{id:D}");

        Notices(app).ShouldBe([$"Publishes {Full(at)} {Formats.ZoneId} · In the locale EN."]);
        NoticeButtons(app).ShouldBeEmpty();
        app.FindAll("#card-status .fl-popover").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("publish", new[] { "FCMS2413", "ACME_REVIEW" }, "Not published, since the publish gate was closed. Reason: ACME_REVIEW")]
    [InlineData("publish", new[] { "FCMS2413" }, "Not published, since the publish gate was closed.")]
    [InlineData("publish", new[] { "FCMS2101", "ACME_X" }, "Not published. Reason: FCMS2101, ACME_X")]
    [InlineData("unpublish", new[] { "FCMS3103" }, "Not unpublished. Reason: FCMS3103")]
    [InlineData("unpublish", new[] { "FCMS2413", "ACME_REVIEW" }, "Not unpublished, since a publish gate was closed. Reason: ACME_REVIEW")]
    public void AScheduleThatWasRefusedIsToldFirstWithWhatDidNotHappenAndItsCodes(string action, string[] codes, string text)
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        Content.Refuse(id, action, _time.Now.AddHours(-1), codes);

        var app = Load($"content/post/{id:D}");

        Notices(app)[0].ShouldBe($"Schedule refused {Full(_time.Now.AddHours(-1))} {Formats.ZoneId} · In the locale EN. {text}");
    }

    // One who may only edit has no other notice in the card. The answer of a save says nothing of the refusal, so the form reads
    // the entry again: here somebody scheduled it anew before the second save.
    [Fact]
    public void ARefusedScheduleStaysAfterASaveOfACallerWhoMayOnlyEditUntilTheServerSaysItNoMore()
    {
        Management.Access[MainSite]["types"]!["post"]!["publish"] = false;
        Management.Access[MainSite]["types"]!["post"]!["unpublish"] = false;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        Content.Refuse(id, "publish", _time.Now.AddHours(-1), ["FCMS2101"]);
        var app = Load($"content/post/{id:D}");

        Input(app, "title").Input("Changed");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Body.Select(member => member.Key).ShouldBe(["title"]));
        Notices(app).ShouldHaveSingleItem().ShouldContain("Not published. Reason: FCMS2101");

        Content.EndRefusal(id);
        app.Settle();
        Input(app, "title").Input("Changed again");
        Save(app);

        app.WaitForAssertion(() => Notices(app).ShouldBeEmpty());
    }

    [Fact]
    public void ANewScheduleTakesTheRefusedOneAway()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        Content.Refuse(id, "publish", _time.Now.AddHours(-1), ["FCMS2101"]);
        var app = Load($"content/post/{id:D}");

        var popover = Open(app, NewTitle);
        Enter(popover, new DateTime(2030, 7, 1, 9, 0, 0));
        Submit(popover, "Schedule");

        app.WaitForAssertion(() => Notices(app)[0].ShouldStartWith("Publishes"));
    }

    // Unpublish alone: the popover offers no choice of action, and a pending publish has no controls.
    [Fact]
    public void ACallerWhoMayOnlyUnpublishSchedulesAnUnpublishAndLeavesAPendingPublishAlone()
    {
        Management.Access[MainSite]["types"]!["post"]!["publish"] = false;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        Content.Schedule(id, "publish", new DateTimeOffset(2030, 5, 1, 8, 0, 0, TimeSpan.Zero));
        var app = Load($"content/post/{id:D}");

        NoticeButtons(app).ShouldBe(["Schedule"]);
        var popover = Open(app, NewTitle);
        popover.FindComponents<FlRadioGroup>().ShouldBeEmpty();
        Enter(popover, new DateTime(2030, 6, 1, 8, 0, 0));
        Submit(popover, "Schedule");

        app.WaitForAssertion(() => Content.Scheduled(id, "unpublish").ShouldNotBeNull());
        Content.Writes.ShouldHaveSingleItem().Body["action"]!.GetValue<string>().ShouldBe("unpublish");
    }

    [Fact]
    public void ANewEntryCanBeScheduledOnceSaved()
    {
        var app = Load("content/post/new");

        app.Find("#card-status").TextContent.ShouldContain(Text("Content.Details.NotSavedYetOneLocale"));
        app.FindAll("#card-status .fl-popover").ShouldBeEmpty();
        app.FindAll("#card-info").ShouldBeEmpty();
    }

    // The server takes an IANA id only; a zone a desktop found by its Windows id goes by its IANA one.
    [Fact]
    public void AZoneIsSentByItsIanaId()
    {
        FormatService.IanaId(TimeZoneInfo.FindSystemTimeZoneById(Berlin)).ShouldBe(Berlin);
        FormatService.IanaId(TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time")).ShouldBe(Berlin);
    }

    // The popover opens as its button's popovertarget opens it in the browser.
    private IRenderedComponent<FlPopover> Open(IRenderedComponent<AdminApp> app, string title)
    {
        var popover = app.InvokeAsync(() => app.FindComponents<FlPopover>().Single(found => found.Instance.Title == title)).GetAwaiter().GetResult();
        popover.InvokeAsync(() => popover.Instance.OpenChanged.InvokeAsync(true));
        app.WaitForAssertion(() => OnRenderer(() => popover.Instance.Open).ShouldBeTrue());
        app.Settle();
        return popover;
    }

    private static void Enter(IRenderedComponent<FlPopover> popover, DateTime at)
    {
        var input = popover.FindComponent<FlDateInput<DateTime?>>();
        input.InvokeAsync(() => input.Instance.ValueChanged.InvokeAsync(at));
    }

    private static void Submit(IRenderedComponent<FlPopover> popover, string text)
    {
        popover.Settle();
        popover.FindAll(".fl-popover__footer button").Single(button => button.TextContent.Trim() == text).Click();
    }

    private static string[] Notices(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("#card-status .fl-alert").Select(alert => Normalize(string.Join(' ', alert.QuerySelectorAll(".fl-alert__title, .fl-alert__text").Select(part => part.TextContent))))];

    private static string[] NoticeButtons(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("#card-status .fl-alert__actions button").Select(button => button.TextContent.Trim())];

    private static IElement NoticeButton(IRenderedComponent<AdminApp> app, string text) =>
        app.FindAll("#card-status .fl-alert__actions button").Single(button => button.TextContent.Trim() == text);

    private static string Normalize(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static JsonObject Post()
    {
        var type = Type("post", fields: [Field("title", required: true)]);
        type["localized"] = true;
        return type;
    }
}
