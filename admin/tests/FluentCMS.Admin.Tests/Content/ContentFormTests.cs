using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using FluentCMS.Admin.Testing;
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
        OnRenderer(() => app.FindComponents<FlTab>().Select(tab => tab.Instance.Text).Distinct().ToList()).ShouldBe(["Content", "SEO"]);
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

        OnRenderer(() => Dialog(app, "Discard the changes?").Instance.Open).ShouldBeTrue();
        Content.Writes.ShouldBeEmpty();
        Answer(app, "Discard the changes?", "Discard changes");

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Path.ShouldBe($"content/article/{id:D}/discard"));
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Before"));
        OnRenderer(() => Dialog(app, "Discard the changes?").Instance.Open).ShouldBeFalse();
        Toasts(app).ShouldContain(Text("Content.Form.Discarded"));
    }

    [Fact]
    public void UnpublishAsksFirstAndCancelChangesNothing()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" }, status: "published");
        var app = Load($"content/article/{id:D}");

        CardButton(app, "Unpublish").Click();
        Answer(app, "Unpublish this entry?", "Keep it published");

        OnRenderer(() => Dialog(app, "Unpublish this entry?").Instance.Open).ShouldBeFalse();
        Content.Writes.ShouldBeEmpty();

        CardButton(app, "Unpublish").Click();
        Answer(app, "Unpublish this entry?", "Unpublish");

        app.WaitForAssertion(() => app.Find(".fl-page-header__state").TextContent.ShouldBe("Unpublished"));
        Content.Writes.ShouldHaveSingleItem().Path.ShouldBe($"content/article/{id:D}/unpublish");
    }

    // An unpublish is not refused for the save, and its answer is on the newer version, which the next save must not name (#4284).
    [Fact]
    public void AnUnpublishWithUnsavedChangesDoesNotHideASaveBySomeoneElse()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" }, status: "published");
        var app = Load($"content/article/{id:D}");
        Input(app, "title").Input("Mine");
        Content.ChangeElsewhere(id, "title", "Theirs");

        CardButton(app, "Unpublish").Click();
        Answer(app, "Unpublish this entry?", "Unpublish");
        app.WaitForAssertion(() => app.Find(".fl-page-header__state").TextContent.ShouldStartWith("Unpublished"));
        app.WaitForAssertion(() => app.Markup.ShouldContain(Text("Content.Form.ChangedElsewhere")));
        Input(app, "title").GetAttribute("value").ShouldBe("Mine");
        Save(app);

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Conflict.Title")).Instance.Open).ShouldBeTrue());
        Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Theirs");
    }

    // What the user changed is told by the values the form started from, not by those the answer of the unpublish holds.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeepMineLeavesAFieldTheUserDidNotTouchAsSomeoneElseSavedIt(bool unpublish)
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello", ["summary"] = "Before" }, status: "published");
        var app = Load($"content/article/{id:D}");
        Input(app, "title").Input("Mine");
        Content.ChangeElsewhere(id, "summary", "Theirs");
        if (unpublish)
        {
            CardButton(app, "Unpublish").Click();
            Answer(app, "Unpublish this entry?", "Unpublish");
            app.WaitForAssertion(() => app.Find(".fl-page-header__state").TextContent.ShouldStartWith("Unpublished"));
        }

        Save(app);
        var conflict = Text("Content.Form.Conflict.Title");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, conflict).Instance.Open).ShouldBeTrue());
        Answer(app, conflict, Text("Content.Form.Conflict.KeepMine"));

        app.WaitForAssertion(() => Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Mine"));
        Content.Fields(id)["summary"]!.GetValue<string>().ShouldBe("Theirs");
    }

    [Fact]
    public void AnUnpublishWithUnsavedChangesAndNoOtherSaveLetsThemBeSaved()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" }, status: "published");
        var app = Load($"content/article/{id:D}");
        Input(app, "title").Input("Mine");

        CardButton(app, "Unpublish").Click();
        Answer(app, "Unpublish this entry?", "Unpublish");
        app.WaitForAssertion(() => app.Find(".fl-page-header__state").TextContent.ShouldStartWith("Unpublished"));
        app.Markup.ShouldNotContain(Text("Content.Form.ChangedElsewhere"));
        Save(app);

        app.WaitForAssertion(() => Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Mine"));
    }

    [Fact]
    public void ARefusalThatNamesNoProblemIsShownToo()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Content.NextWrite = _ => FakeContent.Invalid(("", ""));

        Save(app);

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--danger .fl-alert__title").TextContent.ShouldBe(Text("Content.Form.NotSavedErrors")));
        app.WaitForAssertion(() => Focused().ShouldBe(OnRenderer(() => Reference(app.FindComponent<FlProblemSummary>().Instance, "_element"))));
    }

    [Fact]
    public void ARefusedSaveListsEveryProblemAsALinkToItsFieldAndMarksItsTab()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Content.NextWrite = _ => FakeContent.Invalid(("seo.metaTitle", "Too long."), ("title", "Too short."), ("", "The entry is not valid."));

        Save(app);

        app.WaitForAssertion(() => Problems(app).ShouldBe(["The entry is not valid.", "Headline: Too short.", "Seo: Too long."]));
        app.Find(".fl-app-shell__page .fl-alert--danger .fl-alert__title").TextContent.ShouldBe(Text("Content.Form.NotSavedErrors"));
        app.WaitForAssertion(() => Focused().ShouldBe(OnRenderer(() => Reference(app.FindComponent<FlProblemSummary>().Instance, "_element"))));

        // A link names a target on this page that hands focus on to the field's editor.
        app.FindAll(".fl-problem-summary__link").Single(link => link.TextContent == "Headline: Too short.").GetAttribute("href").ShouldBe($"/content/article/{id:D}#problem-title");
        Input(app, "title").GetAttribute("aria-invalid").ShouldBe("true");
        var tabs = OnRenderer(() => app.FindComponents<FlTab>().DistinctBy(tab => tab.Instance.Text).ToDictionary(tab => tab.Instance.Text, tab => tab.Instance));
        OnRenderer(() => (tabs["SEO"].Status, tabs["SEO"].StatusText)).ShouldBe((FlTabStatus.Danger, "1 problem"));
        app.FindAll(".fl-tabs__tab").Single(tab => tab.TextContent.Trim() == "SEO").GetAttribute("aria-label").ShouldBe("SEO, 1 problem");
        OnRenderer(() => tabs["Content"].Status).ShouldBeNull();

        // The first problem is above the tabs, so the first tab stays open until the link to the other is followed.
        OnRenderer(() => app.FindComponent<FlTabs>().Instance.Value).ShouldBe("tab-0");
        Follow(app, "Seo");

        app.WaitForAssertion(() => OnRenderer(() => app.FindComponent<FlTabs>().Instance.Value).ShouldBe("tab-1"));
        app.WaitForAssertion(() => Focused().ShouldNotBe(OnRenderer(() => Reference(app.FindComponent<FlProblemSummary>().Instance, "_element"))));
    }

    [Fact]
    public void ARefusedSaveThatNamesNoProblemIsStillShownAndFocused()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Content.NextWrite = _ => FakeContent.Invalid(("", " "));

        Save(app);

        app.WaitForAssertion(() => Problems(app).ShouldBe([Text("Content.Form.NotSavedErrors")]));
        app.WaitForAssertion(() => Focused().ShouldBe(OnRenderer(() => Reference(app.FindComponent<FlProblemSummary>().Instance, "_element"))));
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

    // A "Saved." of a moment ago would stand beside the problem of the next save and say the opposite.
    [Fact]
    public void AProblemTakesThePlaceOfTheResultsOfAMomentAgo()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Input(app, "title").Input("Changed");
        Save(app);
        app.WaitForAssertion(() => Toasts(app).ShouldContain("Saved."));

        Content.NextWrite = _ => FakeContent.Invalid(("title", "Too short."));
        Input(app, "title").Input("No");
        Save(app);

        app.WaitForAssertion(() => Problems(app).ShouldBe(["Headline: Too short."]));
        app.WaitForAssertion(() => Toasts(app).ShouldNotContain("Saved."));
    }

    [Fact]
    public void APublishThatMeetsANewerVersionOpensTheConflictAndPublishesNothing()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Content.ChangeElsewhere(id, "title", "Theirs");

        HeaderButton(app, "Publish").Click();

        var conflict = Text("Content.Form.Conflict.Title");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, conflict).Instance.Open).ShouldBeTrue());
        Answer(app, conflict, Text("Content.Form.Conflict.TakeTheirs"));

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Theirs"));
        Toasts(app).ShouldContain(Text("Content.Form.Conflict.NotPublished"));
        Content.Status(id).ShouldBe("draft");
    }

    [Fact]
    public void TheWarningsOfAPublishAreListedWithALinkToTheirEntry()
    {
        var other = Content.Add("article", new JsonObject { ["title"] = "Draft" });
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.Warnings = [new JsonObject { ["path"] = "related", ["code"] = "FCMS2410", ["message"] = "Draft is not published.", ["targetType"] = "article", ["targetId"] = other }];
        var app = Load($"content/article/{id:D}");

        HeaderButton(app, "Publish").Click();

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--warning .fl-alert__title").TextContent.ShouldBe(Text("Content.Form.Warnings")));
        app.Find(".fl-app-shell__page .fl-alert--warning li a").GetAttribute("href").ShouldBe($"content/article/{other:D}");
        Toasts(app).ShouldContain(Text("Content.Form.PublishedWithWarnings"));
        Content.Status(id).ShouldBe("published");
    }

    // A warning that names no entry is its message alone, with no link.
    [Fact]
    public void AWarningWithoutATargetIsListedWithoutALink()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.Warnings = [new JsonObject { ["path"] = "title", ["code"] = "FCMS2410", ["message"] = "Check the title." }];
        var app = Load($"content/article/{id:D}");

        HeaderButton(app, "Publish").Click();

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--warning li").TextContent.Trim().ShouldBe("Check the title."));
        app.FindAll(".fl-app-shell__page .fl-alert--warning li a").ShouldBeEmpty();
        Content.Status(id).ShouldBe("published");
    }

    [Fact]
    public async Task AReadOnlyFormSendsNothingOnTheShortcutsOfSaveAndPublish()
    {
        Management.Access[MainSite]["types"]!["article"]!["update"] = false;
        Management.Access[MainSite]["types"]!["article"]!["publish"] = false;
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");

        await Shortcut(FormShortcut.Save);
        await Shortcut(FormShortcut.Publish);
        await Shortcut(FormShortcut.Help);

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Shortcuts.Title")).Instance.Open).ShouldBeTrue());
        Content.Writes.ShouldBeEmpty();
    }

    [Fact]
    public async Task ACallerWhoMayNotPublishHasNoPublishShortcut()
    {
        Management.Access[MainSite]["types"]!["article"]!["publish"] = false;
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");

        await Shortcut(FormShortcut.Publish);
        await Shortcut(FormShortcut.Help);

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Shortcuts.Title")).Instance.Open).ShouldBeTrue());
        Dialog(app, Text("Content.Form.Shortcuts.Title")).FindAll("dd").Select(item => item.TextContent).ShouldNotContain(Text("Content.Form.Shortcuts.Publish"));
        Content.Writes.ShouldBeEmpty();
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

    // The save is done, but the form shows the entry it moved to, without the answer or a problem of the first.
    [Fact]
    public async Task AnAnswerThatEndsAfterThePageMovedToAnotherEntryLeavesItAlone()
    {
        var first = Content.Add("article", new JsonObject { ["title"] = "First" });
        var second = Content.Add("article", new JsonObject { ["title"] = "Second" });
        var app = Load($"content/article/{first:D}");
        Input(app, "title").Input("Changed");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.Contains($"content/article/{first:D}?", StringComparison.Ordinal) ? held.Task : null;
        Save(app);

        Navigation.NavigateTo($"content/article/{second:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Second"));
        held.SetResult();

        app.WaitForAssertion(() => Content.Version(first).ShouldBe(2));
        app.Settle();
        Navigation.Uri.ShouldBe($"http://localhost/content/article/{second:D}");
        Input(app, "title").GetAttribute("value").ShouldBe("Second");
        app.FindAll(".fl-app-shell__page .fl-alert--danger").ShouldBeEmpty();
    }

    // The page moved on while the read of the entry before was under way: its failure is no one's to show.
    [Fact]
    public async Task AReadThatFailsAfterThePageMovedToAnotherEntryLeavesItAlone()
    {
        var first = Content.Add("article", new JsonObject { ["title"] = "First" });
        var second = Content.Add("article", new JsonObject { ["title"] = "Second" });
        var app = Load($"content/article/{second:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Second"));
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.Contains($"content/article/{first:D}", StringComparison.Ordinal) ? held.Task : null;
        var failed = false;
        Management.Answer = (method, path) => method == HttpMethod.Get && path == $"content/article/{first:D}" && (failed = true)
            ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)
            : null;
        Navigation.NavigateTo($"content/article/{first:D}");
        Navigation.NavigateTo($"content/article/{second:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Second"));

        held.SetResult();

        app.WaitForAssertion(() => failed.ShouldBeTrue());
        app.Settle();
        Renderer.UnhandledException.IsCompleted.ShouldBeFalse();
        Input(app, "title").GetAttribute("value").ShouldBe("Second");
        app.FindAll(".fl-app-shell__page .fl-alert--danger").ShouldBeEmpty();
    }

    [Fact]
    public async Task TheMenuOfFieldActionsChangesTheFieldAndSaysSo()
    {
        var manifest = AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));
        Services.AddSingleton(new AdminPluginCatalog([manifest], []));
        Services.AddScoped<IAdminAssemblyLoader, SampleLoader>();
        Management.Plugins[MainSite] = [Plugin("reviews", enabled: true)];
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");

        var menu = OnRenderer(() => app.FindComponents<FieldActionMenu>().Single(found => found.Instance.FieldLabel == "Headline"));
        await menu.InvokeAsync(() => menu.FindComponents<FlButton>()[0].Instance.OnClick.InvokeAsync());
        menu.WaitForAssertion(() => menu.FindComponents<FlMenuItem>().ShouldContain(item => item.Markup.Contains("Shout")));
        await menu.InvokeAsync(() => menu.FindComponents<FlMenuItem>().First(item => item.Markup.Contains("Shout")).Instance.OnClick.InvokeAsync());

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("HELLO"));
        Toasts(app).ShouldContain(Text("Content.FieldActions.Changed", "Shout", "Headline"));
        Content.Writes.ShouldBeEmpty();
    }

    // The trail says "Entry" until the page names the entry, as the mockups draw it (admin/design/entry-states.html).
    [Fact]
    public void TheTrailOfAnEntryNotFoundSaysEntry()
    {
        var app = Load("content/article/0193a1b2-0000-7000-8000-00000000ffff");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Entry not found"));
        app.FindAll("header .fl-breadcrumb li").Select(item => item.TextContent.Trim()).Last().ShouldBe("Entry");
    }

    // While the entry is read, the trail says "Entry"; once read, it names the entry.
    [Fact]
    public void TheTrailSaysEntryWhileTheEntryLoads()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Management.HoldPath = path => path.StartsWith($"/api/management/v1/content/article/{id:D}", StringComparison.Ordinal) ? held.Task : null;
        Start();
        Navigation.NavigateTo($"content/article/{id:D}");
        var app = Render<AdminApp>();

        app.WaitForAssertion(() => app.FindAll("header .fl-breadcrumb li").Select(item => item.TextContent.Trim()).Last().ShouldBe("Entry"));

        held.SetResult();
        app.WaitForAssertion(() => app.FindAll("header .fl-breadcrumb li").Select(item => item.TextContent.Trim()).Last().ShouldBe("Hello"));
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

    private sealed class SampleLoader : IAdminAssemblyLoader
    {
        public Task<System.Reflection.Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken) =>
            Task.FromResult(assemblyName == EditorAssembly.AssemblyName ? typeof(ContentForm).Assembly : typeof(ReviewsAdminPlugin).Assembly);
    }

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
