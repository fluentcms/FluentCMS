using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Interop;
using FluentCMS.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The page of an entry (admin/design/entry*.html): its layout, what a save and a publish send, the actions the status and
// the access give, the summary of a refused save and the states of the page.
public sealed class ContentFormTests : ContentFormTestContext
{
    public ContentFormTests() => Management.SetTypes(MainSite, Article(), Type("settings", "singleton", fields: Field("siteName")));

    [Fact]
    public void TheFieldsAreCardsOfTheirGroupsInTabsAsWideAsTheirDisplaySays()
    {
        var app = Load("content/article/new");

        app.Find("main h1").TextContent.ShouldBe("Article: new entry");
        app.Find(".fl-columns__main > .fl-card").GetAttribute("aria-label").ShouldBe("Headline, Summary and Views");
        Frame(app, "slug").Closest(".fl-card")!.QuerySelector("h2")!.TextContent.ShouldBe("Address");
        Editor(app, "secret").ShouldBeNull();
        app.FindComponents<FlTab>().Select(tab => tab.Instance.Text).Distinct().ShouldBe(["Content", "SEO"]);
        Frame(app, "title").ClassList.ShouldContain("admin-span-8");
        Frame(app, "slug").ClassList.ShouldContain("admin-span-4");
        Frame(app, "summary").ClassList.ShouldBe(["fl-field"]);
        Frame(app, "title").QuerySelector(".fl-input--l").ShouldNotBeNull();
        Frame(app, "summary").QuerySelector(".fl-input--l").ShouldBeNull();
        Frame(app, "title").ParentElement!.ClassList.ShouldContain("admin-fields");
    }

    [Fact]
    public void AFieldWithoutAnEditorShowsItsJsonReadOnlyAndIsSavedUnchanged()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello", ["seo"] = new JsonObject { ["metaTitle"] = "Meta" } });
        var app = Load($"content/article/{id:D}");

        var json = Control(app, "seo");
        json.HasAttribute("readonly").ShouldBeTrue();
        JsonNode.Parse(json.GetAttribute("value") ?? json.TextContent)!["metaTitle"]!.GetValue<string>().ShouldBe("Meta");
        json.GetAttribute("aria-describedby")!.Split(' ').Select(described => app.Find($"#{described}").TextContent)
            .ShouldContain(Text("Content.Form.NoEditor"));
        Input(app, "title").Input("Changed");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Content.Writes[0].Body["seo"]!["metaTitle"]!.GetValue<string>().ShouldBe("Meta");
    }

    [Fact]
    public void TheFirstSaveCreatesTheEntryAndMovesToItsRoute()
    {
        var app = Load("content/article/new");
        app.Find(".fl-page-header__meta").TextContent.ShouldContain("Not saved yet");

        Input(app, "title").Input("Hello");
        app.Find(".fl-page-header__meta").TextContent.ShouldContain("Unsaved changes");
        Save(app);

        app.WaitForAssertion(() => Navigation.Uri.ShouldNotEndWith("/new"));
        var create = Content.Writes.ShouldHaveSingleItem();
        (create.Method, create.Path, create.Body["title"]!.GetValue<string>()).ShouldBe((HttpMethod.Post, "content/article", "Hello"));
        create.IdempotencyKey.ShouldNotBeNullOrEmpty();
        var id = Guid.Parse(Navigation.Uri.Split('/')[^1]);
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Hello"));
        Toasts(app).ShouldContain("Saved.");
        app.Find(".fl-page-header__meta").TextContent.ShouldContain("Saved");
        app.Find(".fl-page-header__meta").TextContent.ShouldContain("Version 1");

        Input(app, "title").Input("Hello again");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        (Content.Writes[1].Method, Content.Writes[1].Path, Content.Writes[1].IfMatch).ShouldBe((HttpMethod.Put, $"content/article/{id:D}", "\"1\""));
    }

    [Theory]
    [InlineData("draft", "Draft", new[] { "Save", "Publish", "Version history", "Keyboard shortcuts", "Move to trash" })]
    [InlineData("published", "Published", new[] { "Save", "Version history", "Keyboard shortcuts", "Move to trash" })]
    [InlineData("modified", "Modified", new[] { "Save", "Publish", "Unpublish", "Discard changes", "Version history", "Keyboard shortcuts", "Move to trash" })]
    public void TheActionsAndTheBadgeFollowTheStatusOfTheLocale(string status, string badge, string[] controls)
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" }, status: status, published: new JsonObject { ["title"] = "Before" });

        var app = Load($"content/article/{id:D}");

        app.Find(".fl-page-header__state").TextContent.ShouldBe(badge);
        Controls(app).ShouldBe(controls);
    }

    [Theory]
    [InlineData("publish", new[] { "Save", "Version history", "Keyboard shortcuts", "Move to trash" })]
    [InlineData("unpublish", new[] { "Save", "Publish", "Discard changes", "Version history", "Keyboard shortcuts", "Move to trash" })]
    [InlineData("update", new[] { "Publish", "Unpublish", "Version history", "Keyboard shortcuts", "Move to trash" })]
    public void AnActionIsAbsentWhenTheCallerMayNotDoIt(string denied, string[] controls)
    {
        Management.Access[MainSite]["types"]!["article"]![denied] = false;
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" }, status: "modified", published: new JsonObject { ["title"] = "Before" });

        var app = Load($"content/article/{id:D}");

        Controls(app).ShouldBe(controls);
    }

    [Fact]
    public void ACallerWhoMayNotChangeTheEntryReadsIt()
    {
        Management.Access[MainSite]["types"]!["article"]!["update"] = false;
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });

        var app = Load($"content/article/{id:D}");

        app.FindAll(".fl-page-header__actions button").Where(button => button.TextContent.Trim() == "Save").ShouldBeEmpty();
        app.FindAll(".fl-app-shell__bar").ShouldBeEmpty();
        app.Find(".fl-app-shell__page .fl-alert").TextContent.ShouldContain(Text("Content.Form.MayNotChange"));
        Input(app, "title").HasAttribute("readonly").ShouldBeTrue();
    }

    [Fact]
    public void PublishSavesUnsavedChangesFirstAndPublishesOnTheTagOfThatSave()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" }, status: "published");
        var app = Load($"content/article/{id:D}");
        Input(app, "title").Input("Changed");

        HeaderButton(app, "Publish").Click();

        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        var (save, publish) = (Content.Writes[0], Content.Writes[1]);
        (save.Method, save.IfMatch, save.Body["title"]!.GetValue<string>()).ShouldBe((HttpMethod.Put, "\"1\"", "Changed"));
        (publish.Method, publish.Path, publish.IfMatch).ShouldBe((HttpMethod.Post, $"content/article/{id:D}/publish", "\"2\""));
        app.WaitForAssertion(() => app.Find(".fl-page-header__state").TextContent.ShouldBe("Published"));
        Toasts(app).ShouldContain("Published.");
        HeadingFocuses().ShouldBeGreaterThan(0);
    }

    [Fact]
    public void DiscardAsksFirstAndThenShowsThePublishedVersion()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Draft title" }, status: "modified", published: new JsonObject { ["title"] = "Before" });
        var app = Load($"content/article/{id:D}");

        MenuItem(app, "Discard changes").Click();

        Dialog(app, "Discard the changes?").Instance.Open.ShouldBeTrue();
        Content.Writes.ShouldBeEmpty();
        Answer(app, "Discard the changes?", "Discard changes");

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Path.ShouldBe($"content/article/{id:D}/discard"));
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Before"));
        Dialog(app, "Discard the changes?").Instance.Open.ShouldBeFalse();
        Toasts(app).ShouldContain(Text("Content.Form.Discarded"));
    }

    [Fact]
    public void UnpublishAsksFirstAndCancelChangesNothing()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" }, status: "published");
        var app = Load($"content/article/{id:D}");

        CardButton(app, "Unpublish").Click();
        Answer(app, "Unpublish this entry?", "Keep it published");

        Dialog(app, "Unpublish this entry?").Instance.Open.ShouldBeFalse();
        Content.Writes.ShouldBeEmpty();

        CardButton(app, "Unpublish").Click();
        Answer(app, "Unpublish this entry?", "Unpublish");

        app.WaitForAssertion(() => app.Find(".fl-page-header__state").TextContent.ShouldBe("Unpublished"));
        Content.Writes.ShouldHaveSingleItem().Path.ShouldBe($"content/article/{id:D}/unpublish");
    }

    [Fact]
    public void ARefusedSaveListsEveryProblemAsALinkToItsFieldAndMarksItsTab()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Content.NextWrite = _ => FakeContent.Invalid(("seo.metaTitle", "Too long."), ("title", "Too short."), ("", "The entry is not valid."));

        Save(app);

        app.WaitForAssertion(() => Problems(app).ShouldBe(["Headline: Too short.", "Seo: Too long.", "The entry is not valid."]));
        app.Find(".fl-app-shell__page .fl-alert--danger .fl-alert__title").TextContent.ShouldBe(Text("Content.Form.NotSavedErrors"));
        app.WaitForAssertion(() => Focused().ShouldBe(Reference(app.FindComponent<ContentForm>().Instance, "problemRegion")));
        Input(app, "title").GetAttribute("aria-invalid").ShouldBe("true");

        // The link names the field's control on this page, so a Ctrl or middle click opens it in a new tab and not /admin/#.
        app.FindAll(".fl-alert--danger li a").Single(link => link.TextContent == "Headline").GetAttribute("href")
            .ShouldBe($"http://localhost/content/article/{id:D}#{Input(app, "title").Id}");
        var tabs = app.FindComponents<FlTab>().DistinctBy(tab => tab.Instance.Text).ToDictionary(tab => tab.Instance.Text, tab => tab.Instance);
        (tabs["SEO"].Status, tabs["SEO"].StatusText).ShouldBe((FlTabStatus.Danger, ", 1 problem"));
        tabs["Content"].Status.ShouldBeNull();

        // The first problem is above the tabs, so the first tab stays open until the link to the other is followed.
        app.FindComponent<FlTabs>().Instance.Value.ShouldBe("tab-0");
        app.FindAll(".fl-alert--danger li a").Single(link => link.TextContent == "Seo").Click();

        app.WaitForAssertion(() => app.FindComponent<FlTabs>().Instance.Value.ShouldBe("tab-1"));
        app.WaitForAssertion(() => Focused().ShouldNotBe(Reference(app.FindComponent<ContentForm>().Instance, "problemRegion")));
    }

    [Fact]
    public void ASaveTheServerCouldNotReachIsRetriedWithTheSameKeyAndBody()
    {
        var app = Load("content/article/new");
        Input(app, "title").Input("First");
        Content.NextWrite = _ => throw new HttpRequestException("The connection closed.");
        Save(app);
        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--danger").TextContent.ShouldBe(Text("Content.Form.NotSavedUnreachable")));

        Input(app, "title").Input("Second");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        Content.Writes[1].IdempotencyKey.ShouldBe(Content.Writes[0].IdempotencyKey);
        Content.Writes[1].Body["title"]!.GetValue<string>().ShouldBe("First");
        app.WaitForAssertion(() => Navigation.Uri.ShouldNotEndWith("/new"));
        Input(app, "title").GetAttribute("value").ShouldBe("Second");
    }

    [Fact]
    public void ASingletonIsEditedAtTheRouteOfItsType()
    {
        var id = Content.Add("settings", new JsonObject { ["siteName"] = "Blog" });
        var app = Load("content/settings");

        app.WaitForAssertion(() => Input(app, "siteName").GetAttribute("value").ShouldBe("Blog"));
        app.Find("main h1").TextContent.ShouldBe("Settings");
        app.FindAll(".fl-page-header__back").ShouldBeEmpty();
        Input(app, "siteName").Input("My blog");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Path.ShouldBe($"content/settings/{id:D}"));
        Navigation.Uri.ShouldBe("http://localhost/content/settings");
    }

    [Theory]
    [InlineData("content/nothing/new", "Content type not found")]
    [InlineData("content/article/0193a1b2-0000-7000-8000-00000000ffff", "Entry not found")]
    public void AnUnknownTypeOrEntryIsSaid(string route, string heading)
    {
        var app = Load(route);

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe(heading));
        app.FindAll(".fl-page-header__actions").ShouldBeEmpty();
    }

    // A failure takes away the toast of the save before it, which would say the opposite beside it.
    [Fact]
    public void TheToastOfASaveIsClosedWhenTheNextSaveFails()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Input(app, "title").Input("First");
        Save(app);
        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.Form.Saved")));
        Content.NextWrite = _ => FakeContent.Invalid(("title", "Too short."));

        Input(app, "title").Input("Second");
        Save(app);

        app.WaitForAssertion(() => Problems(app).ShouldBe(["Headline: Too short."]));
        Toasts(app).ShouldNotContain(Text("Content.Form.Saved"));
    }

    // The trail names the entry once it is read, and reads "Entry" while it loads and when it is not found
    // (admin/design/entry-states.html), not the end of its id.
    [Fact]
    public void TheTrailReadsEntryWhileTheEntryLoadsAndWhenItIsNotFound()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.Contains(id.ToString("D"), StringComparison.Ordinal) ? held.Task : null;
        Start();
        Navigation.NavigateTo($"content/article/{id:D}");
        var app = Render<AdminApp>();

        app.WaitForAssertion(() => Crumb(app).ShouldBe(Text("Content.Form.Heading")));
        held.SetResult();
        app.WaitForAssertion(() => Crumb(app).ShouldBe("Hello"));

        Navigation.NavigateTo($"content/article/{Guid.CreateVersion7():D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Entry not found"));
        Crumb(app).ShouldBe(Text("Content.Form.Heading"));
    }

    [Fact]
    public void ACreateThatEndsAfterTheUserLeftTheFormDoesNotTakeThemBack()
    {
        var app = Load("content/article/new");
        Input(app, "title").Input("Hello");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path == "/api/management/v1/content/article" ? held.Task : null;
        Save(app);
        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/not-found"));

        held.SetResult();

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Method.ShouldBe(HttpMethod.Post));
        app.WaitForAssertion(() => Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeFalse());
        Navigation.Uri.ShouldBe("http://localhost/not-found");
    }

    [Fact]
    public async Task ACallerWhoMayNotPublishHasNoPublishShortcut()
    {
        Management.Access[MainSite]["types"]!["article"]!["publish"] = false;
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");

        await Shortcut(FormShortcut.Publish);
        await Shortcut(FormShortcut.Help);

        app.WaitForAssertion(() => Dialog(app, Text("Content.Form.Shortcuts.Title")).Instance.Open.ShouldBeTrue());
        Dialog(app, Text("Content.Form.Shortcuts.Title")).FindAll("dd").Select(item => item.TextContent).ShouldNotContain(Text("Content.Form.Shortcuts.Publish"));
        Content.Writes.ShouldBeEmpty();
    }

    // A form the caller may only read sends nothing on Ctrl+S or Ctrl+Shift+Enter.
    [Fact]
    public async Task AReadOnlyFormSendsNothingOnItsShortcuts()
    {
        Management.Access[MainSite]["types"]!["article"]!["update"] = false;
        Management.Access[MainSite]["types"]!["article"]!["publish"] = false;
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Input(app, "title").HasAttribute("readonly").ShouldBeTrue();

        await Shortcut(FormShortcut.Save);
        await Shortcut(FormShortcut.Publish);

        await app.InvokeAsync(() => { });
        Content.Writes.ShouldBeEmpty();
        Content.Status(id).ShouldBe("draft");
    }

    [Fact]
    public void TheWarningsOfAPublishAreListedWithLinksToTheEntries()
    {
        var author = Guid.CreateVersion7();
        Content.Warnings =
        [
            new JsonObject { ["path"] = "author", ["code"] = "FCMS2403", ["message"] = "The author Ada is not published.", ["targetType"] = "author", ["targetId"] = author },
            new JsonObject { ["path"] = "related", ["code"] = "FCMS2404", ["message"] = "A related entry cannot be reached." },
        ];
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");

        HeaderButton(app, "Publish").Click();

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--warning"));
        var items = app.FindAll(".fl-app-shell__page .fl-alert--warning li");
        items.Select(item => item.TextContent.Trim()).ShouldBe(["The author Ada is not published.", "A related entry cannot be reached."]);
        items[0].QuerySelector("a")!.GetAttribute("href").ShouldBe($"content/author/{author:D}");
        items[1].QuerySelector("a").ShouldBeNull();
        Toasts(app).ShouldContain(Text("Content.Form.PublishedWithWarnings"));
        Content.Status(id).ShouldBe("published");
    }

    [Fact]
    public void APublishOnAStaleTagOpensTheConflictAndSaysItDidNotPublish()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Content.ChangeElsewhere(id, "title", "Theirs");
        var title = Text("Content.Form.Conflict.Title");

        HeaderButton(app, "Publish").Click();

        app.WaitForAssertion(() => Dialog(app, title).Instance.Open.ShouldBeTrue());
        Content.Writes.ShouldHaveSingleItem().IfMatch.ShouldBe("\"1\"");
        Answer(app, title, Text("Content.Form.Conflict.KeepMine"));

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Theirs"));
        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.Form.Conflict.NotPublished")));
        Content.Status(id).ShouldBe("draft");

        HeaderButton(app, "Publish").Click();
        app.WaitForAssertion(() => Content.Status(id).ShouldBe("published"));
        Content.Writes[^1].IfMatch.ShouldBe("\"2\"");
    }

    // The save a publish waits on may end after the form read another entry, which is not published in its place.
    [Fact]
    public async Task APublishWaitingOnItsSaveDoesNotPublishTheEntryTheFormMovedTo()
    {
        var first = Content.Add("article", new JsonObject { ["title"] = "First" });
        var second = Content.Add("article", new JsonObject { ["title"] = "Second" });
        var app = Load($"content/article/{first:D}");
        Input(app, "title").Input("Changed");
        var save = new TaskCompletionSource();
        Management.Hold = save;

        HeaderButton(app, "Publish").Click();
        app.WaitForAssertion(() => Management.Calls.ShouldContain(call => call.Method == HttpMethod.Put));
        Management.Hold = null;
        Navigation.NavigateTo($"content/article/{second:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Second"));
        save.SetResult();

        app.WaitForAssertion(() => Content.Version(first).ShouldBe(2));
        await Task.Delay(200, Xunit.TestContext.Current.CancellationToken);
        Content.Writes.ShouldHaveSingleItem().Method.ShouldBe(HttpMethod.Put);
        (Content.Status(first), Content.Status(second)).ShouldBe(("draft", "draft"));
    }

    private static string Crumb(IRenderedComponent<AdminApp> app) => app.Find("header .fl-breadcrumb [aria-current=page]").TextContent.Trim();

    private static JsonObject Article() => Type(
        "article",
        fields:
        [
            Described("title", "text", new JsonObject { ["label"] = "Headline", ["width"] = 8 }, required: true, defaultValue: "Untitled"),
            Described("summary", "text"),
            Described("secret", "text", hidden: true, defaultValue: "kept out"),
            Described("views", "integer", readOnly: true, defaultValue: 0),
            Described("body", "richText", new JsonObject { ["tab"] = "Content" }),
            Described("slug", "text", new JsonObject { ["group"] = "Address", ["width"] = 4 }),
            Described("seo", "location", new JsonObject { ["tab"] = "SEO" }),
            Described("rating", "integer", new JsonObject { ["tab"] = "SEO" }, defaultValue: 3),
        ]);

    private static JsonObject Described(string name, string type, JsonObject? display = null, bool required = false, bool hidden = false, bool readOnly = false, JsonNode? defaultValue = null)
    {
        var field = Field(name, type, required);
        field["display"] = display;
        field["hidden"] = hidden;
        field["readOnly"] = readOnly;
        field["defaultValue"] = defaultValue;
        return field;
    }
}
