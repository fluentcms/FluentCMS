using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The version history of A-28 (admin/design/entry.html, entry-inspector.html): the last four versions beside the form and who
// saved the newest in the header; the panel's versions newest first, twenty at a time, with author, time and origin; two
// versions compared as a card per field with a badge for each kind of change, focus on its summary and its count announced;
// and a restore by access, which asks first and shows a conflict when the draft changed elsewhere.
public sealed class VersionHistoryTests : ContentFormTestContext
{
    private readonly RecordingAnnouncer _announcer = new();

    public VersionHistoryTests()
    {
        Management.SetTypes(MainSite,
            Type("post", fields: [Field("title"), Field("subtitle"), Field("summary"), Blocks("sections", "hero", "quote"), Field("body", "richText"), Field("intro", "richText"), Relation("author", "author")]),
            Type("author", fields: [Field("name")]));
        Management.Schemas[MainSite]["blocks"] = new JsonArray(
            Type("hero", "block", fields: [Field("heading")]),
            Type("quote", "block", fields: [Field("text")]));
    }

    [Fact]
    public void TheLastFourVersionsAreBesideTheFormAndTheNewestNamesWhoSaved()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" }, version: 6);
        for (var number = 1; number <= 6; number++)
        {
            Content.AddVersion(id, number, new JsonObject { ["title"] = $"Title {number}" }, authorName: number == 3 ? "" : "Ada Lovelace", authorKind: number == 3 ? "system" : "adminUser", origin: number == 5 ? "mcp" : "admin");
        }

        Content.Versions[(id, "en")][4].Item["status"] = "published";

        var app = Load($"content/post/{id:D}");

        app.WaitForAssertion(() => Timeline(app).Count.ShouldBe(4));
        Content.Reads.Where(read => read.Contains("/versions", StringComparison.Ordinal)).ShouldBe([$"/api/management/v1/content/post/{id:D}/versions?limit=4"]);
        Timeline(app).Select(item => item.QuerySelector(".fl-timeline__text")!.TextContent.Trim()).ShouldBe(
            ["Ada Lovelace saved version 6", "Ada Lovelace saved version 5Published", "Ada Lovelace saved version 4", "System saved version 3"]);
        Timeline(app)[0].QuerySelector(".fl-timeline__text strong")!.TextContent.ShouldBe("Ada Lovelace");
        Timeline(app)[0].QuerySelector("time")!.GetAttribute("datetime").ShouldBe("2026-11-01T09:06:00.0000000+00:00");
        Timeline(app).Select(item => item.QuerySelector(".fl-timeline__time .fl-badge")!.TextContent.Trim()).ShouldBe(["Admin", "MCP", "Admin", "Admin"]);
        app.Find("#card-versions").Closest("aside")!.GetAttribute("aria-label").ShouldBe("Entry details");
        app.Find(".fl-page-header__meta").TextContent.ShouldContain("by Ada Lovelace");
        app.Find("#card-versions button.fl-link").TextContent.ShouldBe("View all");

        app.Settle();
        app.Find("#card-versions button.fl-link").Click();

        app.WaitForAssertion(() => OnRenderer(() => Panel(app).Instance.Open).ShouldBeTrue());
    }

    [Fact]
    public void AnEntryWithNoVersionsSaysSoBesideTheFormAndInThePanel()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");

        app.WaitForAssertion(() => app.Find("#card-versions p").TextContent.ShouldBe("This entry has no versions yet."));
        var panel = OpenHistory(app);

        panel.WaitForAssertion(() => panel.Find(".fl-empty-state").TextContent.ShouldContain("This entry has no versions yet."));
        panel.FindAll("table").ShouldBeEmpty();
    }

    [Fact]
    public void TheVersionsAreListedNewestFirstTwentyAtATimeWithAuthorTimeAndOrigin()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" }, version: 25);
        for (var number = 1; number <= 25; number++)
        {
            Content.AddVersion(id, number, new JsonObject { ["title"] = $"Title {number}" }, authorName: number == 1 ? "" : "Ada", authorKind: number == 1 ? "system" : "adminUser", origin: number == 1 ? "seed" : "admin");
        }

        var app = Load($"content/post/{id:D}");
        var panel = OpenHistory(app);

        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(20));
        Content.Reads.ShouldContain($"/api/management/v1/content/post/{id:D}/versions");
        panel.Find("table caption").TextContent.ShouldBe("Versions, newest first");
        var newest = Cells(Rows(panel)[0]);
        (newest[0], newest[1], newest[3], newest[4]).ShouldBe(("Version 25", "Ada (user)", "Admin", ""));
        Rows(panel)[0].QuerySelector("th")!.TextContent.Trim().ShouldBe("Version 25");
        Rows(panel)[0].QuerySelector("time")!.GetAttribute("datetime").ShouldBe("2026-11-01T09:25:00.0000000+00:00");
        Rows(panel)[1].QuerySelector("button")!.TextContent.Trim().ShouldBe("Restore");
        Rows(panel)[1].QuerySelector("button")!.GetAttribute("aria-label").ShouldBe("Restore Version 24");

        panel.Settle();
        Button(panel, "Show 5 more").Click();

        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(25));
        Cells(Rows(panel)[24])[..2].ShouldBe(["Version 1", "system"]);
        Cells(Rows(panel)[24])[3].ShouldBe("Seed");
        panel.FindAll("button").Select(button => button.TextContent.Trim()).ShouldNotContain("Show 5 more");
        panel.Find("p.fl-help").TextContent.ShouldBe("All 25 versions are shown.");
        panel.WaitForAssertion(() => Focused().ShouldBe(Reference(app.FindComponent<EntryVersionsPanel>().Instance, "end").ShouldNotBeNull()));
        // The browser scrolls to what takes the focus unless it is told not to.
        OnRenderer(() => JSInterop.Invocations.Last(call => call.Identifier == "Blazor._internal.domWrapper.focus").Arguments[1]).ShouldBe(false);
    }

    [Fact]
    public void TwoVersionsAreComparedAsACardPerFieldWithABadgeForEachKindOfChange()
    {
        var ada = Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        var hidden = Guid.CreateVersion7();
        var id = Content.Add("post", new JsonObject { ["title"] = "After" }, version: 2);
        JsonObject Hero(string heading) => new() { ["type"] = "hero", ["id"] = "h1", ["heading"] = heading };
        JsonObject Quote() => new() { ["type"] = "quote", ["id"] = "q1", ["text"] = "Be brief" };
        JsonObject Doc(string text) => new() { ["type"] = "doc", ["content"] = new JsonArray(new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) }) };
        var aligned = Doc("Same");
        aligned["content"]![0]!["attrs"] = new JsonObject { ["textAlign"] = "center" };
        Content.AddVersion(id, 1, new JsonObject { ["title"] = "Before", ["summary"] = "Short", ["sections"] = new JsonArray(Hero("Welcome"), Quote()), ["body"] = Doc("The quick fox"), ["intro"] = Doc("Same") });
        Content.AddVersion(id, 2, new JsonObject { ["title"] = "After", ["subtitle"] = "New", ["sections"] = new JsonArray(Quote(), Hero("Welcome")), ["body"] = Doc("The slow fox"), ["intro"] = aligned });
        Content.Diffs[("en", 1, 2)] = new JsonArray(
            Change("title", "changed", "Before", "After"),
            Change("subtitle", "added", null, "New"),
            Change("summary", "removed", "Short", null),
            Change("sections[1]", "added", null, Hero("Welcome")),
            Change("sections[0]", "removed", Hero("Welcome"), null),
            Change("body.content[0].content[0].text", "changed", "The quick fox", "The slow fox"),
            Change("intro.content[0].attrs", "added", null, new JsonObject()),
            Change("author", "changed", ada.ToString("D"), hidden.ToString("D")),
            Change("secret", "changed", "hidden before", "hidden after"));

        var app = Load($"content/post/{id:D}");
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
        panel.Settle();
        Button(panel, "Compare").Click();

        panel.WaitForAssertion(() => panel.Find(".fl-alert").TextContent.ShouldContain("Changes from version 1 to version 2"));
        panel.Find(".fl-alert").TextContent.ShouldContain("Fields changed: 7.");
        panel.FindAll("table").ShouldBeEmpty();
        panel.FindAll(".fl-card").Select(card => card.QuerySelector("h2, h3")!.TextContent.Trim()).ShouldBe(["Title", "Subtitle", "Summary", "Sections", "Body", "Intro", "Author"]);
        DiffRows(panel, "title").ShouldBe([["", "Changed", "Before", "After"]]);
        DiffRows(panel, "subtitle").ShouldBe([["", "Added", "No value", "New"]]);
        DiffRows(panel, "summary").ShouldBe([["", "Removed", "Short", "No value"]]);
        DiffRows(panel, "sections").ShouldBe([["Hero 2", "Moved from position 1 to 2"]]);
        DiffRows(panel, "body").ShouldBe([["Paragraph 1", "Changed", "The removed: quick fox", "The added: slow fox"]]);
        DiffRows(panel, "intro").ShouldBe([["", "Formatting changed"]]);
        DiffRows(panel, "author").ShouldBe([["", "Changed", "Ada Lovelace", $"an entry you may not read ({hidden:D})"]]);
        Badge(panel, "title").ClassList.ShouldContain("fl-badge--warning");
        Badge(panel, "subtitle").ClassList.ShouldContain("fl-badge--success");
        Badge(panel, "summary").ClassList.ShouldContain("fl-badge--danger");
        Badge(panel, "sections").ClassList.ShouldContain("fl-badge--info");
        panel.Find("[data-field='body'] del").TextContent.ShouldBe("removed: quick ");
        panel.Find("[data-field='body'] ins").TextContent.ShouldBe("added: slow ");
        panel.Find("[data-field='title'] dt").TextContent.ShouldBe("Version 1");
        panel.Find("[data-field='title'] dd").GetAttribute("lang").ShouldBe("en");
        panel.Markup.ShouldNotContain("hidden after");
    }

    [Fact]
    public void RestoreAsksNamingTheVersionAndMakesANewDraftOnTheTagOfTheRead()
    {
        var id = TwoVersions();
        var app = Load($"content/post/{id:D}");
        Input(app, "title").Input("Unsaved");
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
        Rows(panel)[0].QuerySelector("button").ShouldBeNull();

        panel.Settle();
        Rows(panel)[1].QuerySelector("button")!.Click();

        var ask = Dialog(app, "Restore Version 1?");
        app.WaitForAssertion(() => OnRenderer(() => ask.Instance.Open).ShouldBeTrue());
        ask.Find("#restore-dialog-text").TextContent.ShouldStartWith("A new draft is made from Version 1, saved by Ada (user) on ");
        ask.FindAll("p strong").ShouldHaveSingleItem().TextContent.ShouldBe("Your unsaved changes in the form are replaced.");
        Content.Writes.ShouldBeEmpty();
        Answer(app, "Restore Version 1?", "Restore Version 1");

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        var restore = Content.Writes[0];
        (restore.Method, restore.Path, restore.IfMatch).ShouldBe((HttpMethod.Post, $"content/post/{id:D}/versions/1/restore", "\"2\""));
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("First"));
        Toasts(app).ShouldContain("Restored version 1 as the draft.");
        Content.Version(id).ShouldBe(3);
        OnRenderer(() => Panel(app).Instance.Open).ShouldBeFalse();
    }

    [Fact]
    public void ARestoreOverADraftChangedElsewhereShowsTheConflict()
    {
        var id = TwoVersions();
        var app = Load($"content/post/{id:D}");
        Content.ChangeElsewhere(id, "title", "Theirs");
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
        panel.Settle();
        Rows(panel)[1].QuerySelector("button")!.Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Restore Version 1?").Instance.Open).ShouldBeTrue());

        Answer(app, "Restore Version 1?", "Restore Version 1");

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--warning .fl-alert__title").TextContent.ShouldBe(Text("Content.Form.Conflict.Title")));
        app.FindAll(".fl-app-shell__page .fl-alert--warning button").Select(button => button.TextContent.Trim()).ShouldContain("Reload the entry");
        Content.Writes.ShouldHaveSingleItem().IfMatch.ShouldBe("\"2\"");
        Content.Version(id).ShouldBe(3);
        Input(app, "title").GetAttribute("value").ShouldBe("Now");
        Toasts(app).ShouldNotContain("Restored version 1 as the draft.");
    }

    [Fact]
    public void KeepingTheDraftClosesTheQuestionAndLeavesTheFormAsItWas()
    {
        var id = TwoVersions();
        var app = Load($"content/post/{id:D}");
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
        panel.Settle();
        Rows(panel)[1].QuerySelector("button")!.Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Restore Version 1?").Instance.Open).ShouldBeTrue());
        Dialog(app, "Restore Version 1?").FindAll("p strong").ShouldBeEmpty();

        Answer(app, "Restore Version 1?", "Keep the draft");

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Restore Version 1?").Instance.Open).ShouldBeFalse());
        OnRenderer(() => Panel(app).Instance.Open).ShouldBeTrue();
        Content.Writes.ShouldBeEmpty();
    }

    [Fact]
    public void ACallerWhoMayNotUpdateTheEntryReadsTheVersionsWithoutRestore()
    {
        Management.Access[MainSite]["types"]!["post"]!["update"] = false;
        var id = TwoVersions();
        var app = Load($"content/post/{id:D}");

        var panel = OpenHistory(app);

        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
        panel.FindAll("th[scope='col']").Select(cell => cell.TextContent.Trim()).ShouldNotContain("Actions");
        panel.FindAll("tbody button").ShouldBeEmpty();
    }

    [Fact]
    public void ACallerWhoMayNotReadDraftsHasNoVersionHistory()
    {
        Management.Access[MainSite]["types"]!["post"]!["drafts"] = false;
        var id = TwoVersions();

        var app = Load($"content/post/{id:D}");

        Controls(app).ShouldNotContain("Version history");
        app.FindAll("#card-versions").ShouldBeEmpty();
        Content.Reads.ShouldNotContain(read => read.Contains("/versions", StringComparison.Ordinal));
    }

    [Fact]
    public void AFailedReadOfTheVersionsIsShownAndTriedAgain()
    {
        var id = TwoVersions();
        Management.Answer = (_, path) => path.EndsWith("/versions", StringComparison.Ordinal) ? Problem(System.Net.HttpStatusCode.InternalServerError, "FCMS1000") : null;
        var app = Load($"content/post/{id:D}");
        app.WaitForAssertion(() => app.Find("#card-versions p").TextContent.ShouldBe("The versions could not be read."));
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => panel.Find("[role='alert'] .fl-empty-state").TextContent.ShouldContain("The versions could not be read."));

        Management.Answer = null;
        panel.Settle();
        Button(panel, "Try again").Click();

        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
    }

    // The comparison replaces the list, so focus goes to its summary and its count is announced.
    [Fact]
    public void AComparisonTakesFocusAndAnnouncesItsCount()
    {
        var id = TwoVersions();
        Content.Diffs[("en", 1, 2)] = new JsonArray(Change("title", "changed", "First", "Now"));
        var app = Load($"content/post/{id:D}");
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));

        panel.Settle();
        Button(panel, "Compare").Click();

        panel.WaitForAssertion(() => DiffRows(panel, "title").ShouldHaveSingleItem());
        var comparison = app.FindComponent<VersionComparison>();
        app.WaitForAssertion(() => Focused().ShouldBe(OnRenderer(() => Reference(comparison.Instance, "summary"))));
        comparison.Find("div[tabindex='-1'] > .fl-alert").HasAttribute("role").ShouldBeFalse();
        _announcer.Messages.ShouldBe(["Fields changed: 1."]);
    }

    [Fact]
    public void BackToVersionsLeavesAComparisonForTheList()
    {
        var id = TwoVersions();
        Content.Diffs[("en", 1, 2)] = new JsonArray(Change("title", "changed", "First", "Now"));
        var app = Load($"content/post/{id:D}");
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
        panel.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "Back to versions");

        panel.Settle();
        Button(panel, "Compare").Click();
        panel.WaitForAssertion(() => DiffRows(panel, "title").ShouldHaveSingleItem());
        panel.Settle();
        Button(panel, "Back to versions").Click();

        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
        app.FindComponents<VersionComparison>().ShouldBeEmpty();
        var compare = panel.FindComponents<FlButton>().Single(button => button.Find("button").TextContent.Trim() == "Compare").Instance;
        var compareElement = OnRenderer(() => compare.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Where(field => field.FieldType == typeof(Microsoft.AspNetCore.Components.ElementReference))
            .Select(field => ((Microsoft.AspNetCore.Components.ElementReference)field.GetValue(compare)!).Id).First());
        app.WaitForAssertion(() => Focused().ShouldBe(compareElement));
        panel.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "Back to versions");
    }

    // Each Compare draws a new comparison, which drops the answer of the one before it.
    [Fact]
    public async Task ASlowCompareIsOvertakenByTheNextOne()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Three" }, version: 3);
        for (var number = 1; number <= 3; number++)
        {
            Content.AddVersion(id, number, new JsonObject { ["title"] = $"Title {number}" });
        }

        Content.Diffs[("en", 2, 3)] = new JsonArray(Change("title", "changed", "Title 2", "Title 3"));
        Content.Diffs[("en", 1, 3)] = new JsonArray(Change("title", "changed", "Title 1", "Title 3"));
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.Contains("/versions/2/diff/3", StringComparison.Ordinal) ? held.Task : null;
        var app = Load($"content/post/{id:D}");
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(3));
        panel.Settle();
        Button(panel, "Compare").Click();
        panel.WaitForAssertion(() => panel.Find(".fl-empty-state[role='status']").TextContent.ShouldContain("Comparing"));

        panel.FindAll("select")[0].Change("1");
        panel.Settle();
        Button(panel, "Compare").Click();

        panel.WaitForAssertion(() => DiffRows(panel, "title").ShouldBe([["", "Changed", "Title 1", "Title 3"]]));
        await app.InvokeAsync(held.SetResult);
        panel.Find(".fl-alert__title").TextContent.ShouldBe("Changes from version 1 to version 3");
        DiffRows(panel, "title").ShouldBe([["", "Changed", "Title 1", "Title 3"]]);
        _announcer.Messages.ShouldBe(["Fields changed: 1."]);
    }

    // The entries of the relations are read once per type for the ids of the diff; a block is named by the labels of its fields.
    [Fact]
    public void RelationsAreNamedByTheirEntriesAndABlockByTheLabelsOfItsFields()
    {
        var ada = Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        var grace = Content.Add("author", new JsonObject { ["name"] = "Grace Hopper" });
        var id = TwoVersions();
        Content.Diffs[("en", 1, 2)] = new JsonArray(
            Change("sections[0]", "added", null, new JsonObject { ["type"] = "hero", ["id"] = "h1", ["heading"] = "Welcome" }),
            Change("author", "changed", ada.ToString("D"), grace.ToString("D")));
        var app = Load($"content/post/{id:D}");
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
        var reads = AuthorReads();

        panel.Settle();
        Button(panel, "Compare").Click();

        panel.WaitForAssertion(() => DiffRows(panel, "author").ShouldBe([["", "Changed", "Ada Lovelace", "Grace Hopper"]]));
        DiffRows(panel, "sections").ShouldBe([["Hero 1", "Added", "No value", "Heading: Welcome"]]);
        AuthorReads().ShouldBe(reads + 1);
    }

    [Fact]
    public void ALocalizedTypeReadsItsVersionsAndItsDiffInTheLocaleOfTheForm()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.Schemas[MainSite]["types"]![0]!["localized"] = true;
        var id = Content.Add("post", new JsonObject { ["title"] = "Bonjour" }, version: 2);
        Content.Add("post", new JsonObject { ["title"] = "Salut" }, version: 2, id: id, locale: "fr");
        Content.AddVersion(id, 1, new JsonObject { ["title"] = "Allo" }, locale: "fr");
        Content.AddVersion(id, 2, new JsonObject { ["title"] = "Salut" }, locale: "fr");
        Content.Diffs[("en", 1, 2)] = new JsonArray(Change("title", "changed", "Hi", "Hello"));
        Content.Diffs[("fr", 1, 2)] = new JsonArray(Change("title", "changed", "Allo", "Salut"));
        var app = Load($"content/post/{id:D}?locale=fr");
        var panel = OpenHistory(app);
        panel.WaitForAssertion(() => Rows(panel).Count.ShouldBe(2));
        panel.Find("table caption").TextContent.ShouldBe("Versions in fr, newest first");

        panel.Settle();
        Button(panel, "Compare").Click();

        panel.WaitForAssertion(() => DiffRows(panel, "title").ShouldBe([["", "Changed", "Allo", "Salut"]]));
        Content.ReadLocales.Where(read => read.Read.Contains("/versions", StringComparison.Ordinal)).Select(read => read.Locale).Distinct().ShouldBe(["fr"]);
        panel.Find("[data-field='title'] dd").GetAttribute("lang").ShouldBe("fr");
    }

    private new IRenderedComponent<AdminApp> Load(string route)
    {
        Start(ready: false);
        Services.Replace(ServiceDescriptor.Singleton<IAnnouncer>(_announcer));
        Ready();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => app.Find("main h1"));
        app.Settle();
        return app;
    }

    private int AuthorReads() => Content.Reads.Count(read => read.StartsWith("/api/management/v1/content/author?", StringComparison.Ordinal));

    private Guid TwoVersions()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Now" }, version: 2);
        Content.AddVersion(id, 1, new JsonObject { ["title"] = "First" });
        Content.AddVersion(id, 2, new JsonObject { ["title"] = "Now" });
        return id;
    }

    private static JsonObject Change(string path, string kind, JsonNode? before, JsonNode? after) =>
        new() { ["path"] = path, ["kind"] = kind, ["before"] = before, ["after"] = after };

    private static JsonObject Relation(string name, string target)
    {
        var field = Field(name, "relation");
        field["relation"] = new JsonObject { ["target"] = target };
        return field;
    }

    private static JsonObject Blocks(string name, params string[] types) =>
        Field(name, "blocks", settings: new JsonObject { ["blocks"] = new JsonArray([.. types.Select(type => (JsonNode)type)]) });

    private static List<IElement> Timeline(IRenderedComponent<AdminApp> app) => [.. app.FindAll("#card-versions .fl-timeline__item")];

    private IRenderedComponent<FlDrawer> OpenHistory(IRenderedComponent<AdminApp> app)
    {
        app.WaitForAssertion(() => MenuItem(app, "Version history"));
        app.Settle();
        MenuItem(app, "Version history").Click();
        app.WaitForAssertion(() => OnRenderer(() => Panel(app).Instance.Open).ShouldBeTrue());
        return Panel(app);
    }

    private static IRenderedComponent<FlDrawer> Panel(IRenderedComponent<AdminApp> app) =>
        app.InvokeAsync(() => app.FindComponents<FlDrawer>().Single(drawer => drawer.Instance.Title == "Version history")).GetAwaiter().GetResult();

    private static List<IElement> Rows(IRenderedComponent<FlDrawer> panel) => [.. panel.FindAll("tbody tr")];

    private static string[] Cells(IElement row) => [.. row.Children.Select(cell => cell.TextContent.Trim())];

    private static IElement Button(IRenderedComponent<FlDrawer> panel, string text) =>
        panel.FindAll("button").Single(button => button.TextContent.Trim() == text);

    private static IElement Badge(IRenderedComponent<FlDrawer> panel, string field) => panel.Find($"[data-field='{field}'] .fl-badge");

    private sealed class RecordingAnnouncer : IAnnouncer
    {
        public List<string> Messages { get; } = [];

        public void Announce(string message, AnnouncementPoliteness politeness = AnnouncementPoliteness.Polite) => Messages.Add(message);
    }

    // Each change of a field: its place, its badge and the values of both versions, if it has any.
    private static string[][] DiffRows(IRenderedComponent<FlDrawer> panel, string field) =>
    [
        .. panel.FindAll($"[data-field='{field}'] .fl-stack--gap-3 > .fl-stack--gap-2").Select(row => (string[])
        [
            row.QuerySelector("p strong")?.TextContent.Trim() ?? "",
            row.QuerySelector(".fl-badge")!.TextContent.Trim(),
            .. row.QuerySelectorAll("dd").Select(value => value.TextContent.Trim()),
        ]),
    ];
}
