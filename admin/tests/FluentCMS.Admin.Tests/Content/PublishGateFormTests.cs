using System.Net;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The publish gate in the form (ADR 0014, section 10): a closed one disables publish and the schedule of one with its message,
// a caller who may go past it is asked first, and the form reads the gate again after what it writes, since no write tells it.
public sealed class PublishGateFormTests : ContentFormTestContext
{
    private const string Missing = "Two reviews are missing.";
    private const string Bypass = "Publish without review";
    private const string NoticeTitle = "This draft cannot be published yet";

    public PublishGateFormTests() => Management.SetTypes(MainSite, Type("article", fields: Field("title")));

    [Fact]
    public async Task AClosedGateDisablesPublishWithItsMessageAndTheShortcutPublishesNothing()
    {
        var id = Add();
        Content.Gate(id, Missing);
        var app = Load($"content/article/{id:D}");

        var notice = Notice(app);
        notice.QuerySelector(".fl-alert__title")!.TextContent.ShouldBe(NoticeTitle);
        notice.TextContent.ShouldContain(Missing);
        notice.QuerySelectorAll("button").ShouldBeEmpty();
        var publish = HeaderButton(app, "Publish");
        publish.HasAttribute("disabled").ShouldBeTrue();
        app.Find($"[id='{publish.GetAttribute("aria-describedby")}']").TextContent.ShouldBe(Missing);

        await Shortcut(FormShortcut.Publish);

        app.WaitForAssertion(() => Toasts(app).ShouldContain(NoticeTitle));
        Content.Writes.ShouldBeEmpty();
    }

    [Fact]
    public void AnOpenGateAndAServerThatTellsNoneLeavePublishAsItIs()
    {
        var open = Add();
        Content.Gate(open);
        var app = Load($"content/article/{open:D}");

        Notices(app).ShouldBeEmpty();
        HeaderButton(app, "Publish").Click();
        app.WaitForAssertion(() => Content.Status(open).ShouldBe("published"));
        Content.Writes.ShouldHaveSingleItem().Query.ShouldBeEmpty();

        var untold = Add();
        Navigation.NavigateTo($"content/article/{untold:D}");
        app.WaitForAssertion(() => Content.Reads.ShouldContain(read => read.Contains($"{untold:D}", StringComparison.Ordinal)));
        app.WaitForAssertion(() => HeaderButton(app, "Publish").HasAttribute("disabled").ShouldBeFalse());
    }

    // Publish is closed; what withdraws or discards is not, and stays in the menu beside it.
    [Fact]
    public void UnpublishAndDiscardStayInTheMenuBesideTheClosedPublish()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "New" }, status: "modified", published: new JsonObject { ["title"] = "Old" });
        Content.Gate(id, Missing);
        var app = Load($"content/article/{id:D}");

        Controls(app).Take(4).ShouldBe(["Save", "Publish", "Unpublish", "Discard changes"]);
        MenuItem(app, "Unpublish").Click();
        Answer(app, "Unpublish this entry?", "Unpublish");

        app.WaitForAssertion(() => Content.Status(id).ShouldBe("unpublished"));
    }

    // Unsaved changes are saved first, as with every publish, and what is asked names the gate.
    [Fact]
    public void ACallerWhoMayBypassIsAskedAndThenPublishesPastTheGate()
    {
        var id = Add();
        Content.Gate(id, Missing, canBypass: true);
        var app = Load($"content/article/{id:D}");
        Input(app, "title").Input("Changed");

        HeaderButton(app, "Publish").HasAttribute("disabled").ShouldBeTrue();
        BypassButton(app).Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, $"{Bypass}?").Instance.Open).ShouldBeTrue());
        Dialog(app, $"{Bypass}?").Markup.ShouldContain(Missing);
        Answer(app, $"{Bypass}?", "Do not publish");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, $"{Bypass}?").Instance.Open).ShouldBeFalse());
        Content.Writes.ShouldBeEmpty();

        BypassButton(app).Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, $"{Bypass}?").Instance.Open).ShouldBeTrue());
        Answer(app, $"{Bypass}?", Bypass);

        app.WaitForAssertion(() => Content.Status(id).ShouldBe("published"));
        Content.Writes.Select(write => (write.Method, write.Path, write.Query)).ShouldBe(
        [
            (HttpMethod.Put, $"content/article/{id:D}", "?fallback=none"),
            (HttpMethod.Post, $"content/article/{id:D}/publish", "?bypassGate=true"),
        ]);
        app.WaitForAssertion(() => Notices(app).ShouldBeEmpty());
    }

    // The gate closes on the version a save makes: the form learns of it from a read of its own, and sends no gate back.
    [Fact]
    public void ASaveReadsTheGateAgain()
    {
        var id = Add();
        Content.Gate(id);
        var app = Load($"content/article/{id:D}");
        Content.Gate(id, Missing);

        Input(app, "title").Input("Changed");
        Save(app);

        app.WaitForAssertion(() => Notice(app).TextContent.ShouldContain(Missing));
        HeaderButton(app, "Publish").HasAttribute("disabled").ShouldBeTrue();
        Content.Writes.ShouldHaveSingleItem().Body.Select(member => member.Key).ShouldBe(["title"]);
        Input(app, "title").GetAttribute("value").ShouldBe("Changed");
    }

    // The gate closed since the form read the entry: the refusal is shown as the server words it, with the way past it, and
    // its notice does not repeat it.
    [Fact]
    public void ARefusedPublishShowsTheGateAndItsWayPast()
    {
        var id = Add();
        Content.Gate(id);
        var app = Load($"content/article/{id:D}");
        Content.Gate(id, Missing, canBypass: true);

        HeaderButton(app, "Publish").Click();

        app.WaitForAssertion(() => BypassButton(app));
        var refusal = app.Find(".fl-app-shell__page .fl-alert--danger");
        refusal.QuerySelector(".fl-alert__title")!.TextContent.ShouldBe("Publishing needs a review");
        refusal.TextContent.ShouldContain(Missing);
        Notices(app).ShouldHaveSingleItem().Id.ShouldBe(refusal.Id);
        app.Find($"[id='{HeaderButton(app, "Publish").GetAttribute("aria-describedby")}']").TextContent.ShouldBe(Missing);
        Content.Status(id).ShouldBe("draft");
    }

    // A gate the server could not ask is said in the admin's words, with another try.
    [Fact]
    public void AGateThatCouldNotBeAskedOffersAnotherTry()
    {
        var id = Add();
        Content.Gate(id, "Whether this draft may be published could not be checked. Try again later.", code: "FCMS2414");
        var app = Load($"content/article/{id:D}");
        Notice(app).TextContent.ShouldContain(Text("Content.Form.Gate.NotAsked"));

        Content.Gate(id);
        Notice(app).QuerySelectorAll("button").Single().Click();

        app.WaitForAssertion(() => Notices(app).ShouldBeEmpty());
        HeaderButton(app, "Publish").HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public void AClosedGateOffersTheScheduleOfAnUnpublishOnly()
    {
        var draft = Add();
        Content.Gate(draft, Missing);
        var app = Load($"content/article/{draft:D}");

        app.Find("#card-status").TextContent.ShouldContain($"A publish cannot be scheduled yet. {Missing}");
        OnRenderer(() => app.FindComponents<FluentCMS.Admin.Editor.SchedulePopover>().SelectMany(popover => popover.Instance.Actions).ToList()).ShouldBe(["unpublish"]);
    }

    [Fact]
    public void AClosedGateDisablesTheScheduleOfACallerWhoMayOnlyPublish()
    {
        Management.Access[MainSite]["types"]!["article"]!["unpublish"] = false;
        var id = Add();
        Content.Gate(id, Missing);
        var app = Load($"content/article/{id:D}");

        var schedule = app.FindAll("#card-status .fl-alert__actions button").ShouldHaveSingleItem();
        (schedule.TextContent.Trim(), schedule.HasAttribute("disabled")).ShouldBe(("Schedule", true));
        app.Find($"[id='{schedule.GetAttribute("aria-describedby")}']").TextContent.ShouldContain(Missing);
    }

    // The gate is asked again as the schedule runs, so one pending cannot be moved meanwhile, only cancelled.
    [Fact]
    public void AScheduledPublishBehindAClosedGateCanBeCancelledAndNotMoved()
    {
        var id = Add();
        Content.Gate(id, Missing);
        Content.Schedule(id, "publish", new DateTimeOffset(2030, 5, 1, 8, 0, 0, TimeSpan.Zero));
        var app = Load($"content/article/{id:D}");

        var pending = app.Find("#card-status .fl-alert--pending");
        pending.TextContent.ShouldContain($"It cannot be moved yet. {Missing}");
        pending.QuerySelectorAll("button").Select(button => button.TextContent.Trim()).ShouldBe(["Cancel the publish"]);
        pending.QuerySelector("button")!.Click();

        app.WaitForAssertion(() => Content.Scheduled(id, "publish").ShouldBeNull());
    }

    [Fact]
    public void ACallerWhoMayNotPublishSeesNoGate()
    {
        Management.Access[MainSite]["types"]!["article"]!["publish"] = false;
        var id = Add();
        Content.Gate(id, Missing);

        var app = Load($"content/article/{id:D}");

        Controls(app).ShouldNotContain("Publish");
        Notices(app).ShouldBeEmpty();
        app.Find("#card-status").TextContent.ShouldNotContain(Missing);
    }

    // A read behind the form that fails leaves the gate as it was last told, and says nothing.
    [Fact]
    public void AFailedReadOfTheGateKeepsTheLastOne()
    {
        var id = Add();
        Content.Gate(id, Missing);
        var app = Load($"content/article/{id:D}");
        var answer = Management.Respond;
        var reads = 0;
        Management.Respond = (request, path, body) =>
            request.Method == HttpMethod.Get && path == $"content/article/{id:D}" && Content.Writes.Count > 0 && ++reads > 0
                ? Problem(HttpStatusCode.InternalServerError, "FCMS1000")
                : answer!(request, path, body);

        Input(app, "title").Input("Changed");
        Save(app);

        app.WaitForAssertion(() => reads.ShouldBeGreaterThan(0));
        app.WaitForAssertion(() => Toasts(app).ShouldBe(["Saved."]));
        Notice(app).TextContent.ShouldContain(Missing);
    }

    private Guid Add() => Content.Add("article", new JsonObject { ["title"] = "Hello" });

    // The gate's notice, or the refusal that takes its place.
    private static IElement Notice(IRenderedComponent<AdminApp> app) => Notices(app).ShouldHaveSingleItem();

    private static IReadOnlyList<IElement> Notices(IRenderedComponent<AdminApp> app) => [.. app.FindAll("[id='publish-gate']")];

    private static IElement BypassButton(IRenderedComponent<AdminApp> app) =>
        Notice(app).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == Bypass);
}
