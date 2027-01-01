using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using Bunit.TestDoubles;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using FluentCMS.Admin.Tests.Shell;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The behaviours of the form (A-49): conditions on every change, the rules checked as a field is left and required before a
// publish, the question before unsaved changes are left, the draft of an ended session, the shortcuts and the dialogs of a
// conflicting save.
public sealed class ContentFormBehaviourTests : ContentFormTestContext
{
    private const string SignedInUser = "0193a1b2-0000-7000-8000-000000000001";
    private const string Conflict = "Someone saved this entry first";
    private const string Leave = "Leave with unsaved changes?";

    public ContentFormBehaviourTests() => Management.SetTypes(MainSite, Link());

    [Fact]
    public void AConditionShowsAndHidesAFieldAndMakesAnotherRequiredAsItsSourceChanges()
    {
        var app = Load("content/link/new");
        Editor(app, "url").ShouldBeNull();
        Input(app, "summary").HasAttribute("required").ShouldBeFalse();

        Input(app, "kind").Input("external");

        app.WaitForAssertion(() => Input(app, "url"));
        Input(app, "summary").HasAttribute("required").ShouldBeTrue();
        Input(app, "url").Input("https://example.com");
        Input(app, "kind").Input("internal");

        app.WaitForAssertion(() => Editor(app, "url").ShouldBeNull());
        Save(app);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Body["url"]!.GetValue<string>().ShouldBe("https://example.com"));
    }

    [Fact]
    public void AMistakeShowsOnLeavingTheFieldAndASaveWithItSendsNothing()
    {
        var app = Load("content/link/new");
        var requests = Management.Calls.Count;

        Input(app, "title").Input("A title that is far too long");
        Input(app, "title").HasAttribute("aria-invalid").ShouldBeFalse();
        Input(app, "title").Blur();

        app.WaitForAssertion(() => Message(app, "title").ShouldBe("Enter at most 10 characters. This has 28."));
        Management.Calls.Count.ShouldBe(requests);
        Save(app);

        app.WaitForAssertion(() => Problems(app).ShouldBe(["Title: Enter at most 10 characters. This has 28."]));
        Content.Writes.ShouldBeEmpty();
        Input(app, "title").Input("Short");
        app.WaitForAssertion(() => Input(app, "title").HasAttribute("aria-invalid").ShouldBeFalse());
    }

    [Fact]
    public async Task RequiredIsCheckedBeforeAPublishOnly()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/link/{id:D}");
        Input(app, "title").Input("");

        await Shortcut(FormShortcut.Save);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());

        await Shortcut(FormShortcut.Publish);

        app.WaitForAssertion(() => Problems(app).ShouldBe(["Title: A value is required to publish."]));
        Content.Writes.Count.ShouldBe(1);
        app.Find(".fl-app-shell__page .fl-alert--danger .fl-alert__title").TextContent.ShouldBe(Text("Content.Form.NotPublishedErrors"));

        // Once the value is there the summary has nothing left to say.
        Input(app, "title").Input("Again");
        app.WaitForAssertion(() => app.FindAll(".fl-app-shell__page .fl-alert--danger").ShouldBeEmpty());
    }

    [Fact]
    public void AFieldTheCallerMayNotChangeIsReadOnlyAndSavedUnchanged()
    {
        Management.Access[MainSite]["types"]!["link"]!["updatableFields"] = new JsonArray("title", "kind");
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello", ["summary"] = "Kept as it is" });
        var app = Load($"content/link/{id:D}");

        Input(app, "summary").HasAttribute("readonly").ShouldBeTrue();
        Input(app, "title").Input("Changed");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Content.Writes[0].Body["summary"]!.GetValue<string>().ShouldBe("Kept as it is");
    }

    [Fact]
    public void LeavingWithUnsavedChangesAsksFirst()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/link/{id:D}");
        var entry = Navigation.Uri;

        Input(app, "title").Input("Mine");
        Navigation.NavigateTo("not-found");

        app.WaitForAssertion(() => IsOpen(app, Leave).ShouldBeTrue());
        Answer(app, Leave, "Keep editing");
        app.WaitForAssertion(() => IsOpen(app, Leave).ShouldBeFalse());
        Navigation.Uri.ShouldBe(entry);
        Input(app, "title").GetAttribute("value").ShouldBe("Mine");

        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => IsOpen(app, Leave).ShouldBeTrue());
        Answer(app, Leave, "Leave");

        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/not-found"));
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
    }

    // The browser saves the file and the form stays, so its changes are asked about again.
    [Fact]
    public async Task ALeaveThatStartsADownloadKeepsTheFormUnsaved()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/link/{id:D}");
        Input(app, "title").Input("Mine");

        Navigation.NavigateTo("https://files.example.com/signed", forceLoad: true);
        app.WaitForAssertion(() => IsOpen(app, Leave).ShouldBeTrue());
        var pages = Services.GetRequiredService<BunitNavigationManager>();
        var ended = pages.Records().Length;
        Answer(app, Leave, "Leave");
        await pages.EndedAsync(ended, NavigationState.Succeeded);

        OnRenderer(this, () => Document.Invocations.Count(call => call.Identifier == "passUnload")).ShouldBe(1);
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeTrue();
        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => IsOpen(app, Leave).ShouldBeTrue());
    }

    [Fact]
    public void LeavingWithoutUnsavedChangesDoesNotAsk()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/link/{id:D}");
        Input(app, "title").Input("Mine");
        Save(app);
        app.WaitForAssertion(() => Content.Version(id).ShouldBe(2));

        Navigation.NavigateTo("not-found");

        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/not-found"));
    }

    // The guard is registered only while something is unsaved: a save, and a confirmed leave for another entry, which the page
    // shows with the same form, give it up, so a clean form takes no Back (#3395).
    [Fact]
    public async Task TheLeaveGuardIsRegisteredOnlyWhileSomethingIsUnsaved()
    {
        var first = Content.Add("link", new JsonObject { ["title"] = "Hello" });
        var second = Content.Add("link", new JsonObject { ["title"] = "Other" });
        var app = Load($"content/link/{first:D}");
        var clean = Guards();

        Input(app, "title").Input("Mine");
        Guards().ShouldBe(clean + 1);
        Save(app);
        app.WaitForAssertion(() => Content.Version(first).ShouldBe(2));
        app.WaitForAssertion(() => Guards().ShouldBe(clean));

        Input(app, "title").Input("Again");
        var pages = Services.GetRequiredService<BunitNavigationManager>();
        var ended = pages.Records().Length;
        Navigation.NavigateTo($"content/link/{second:D}");
        app.WaitForAssertion(() => IsOpen(app, Leave).ShouldBeTrue());
        Answer(app, Leave, "Leave");
        await pages.EndedAsync(ended, NavigationState.Succeeded);
        app.WaitForAssertion(() => Guards().ShouldBe(clean));

        // bUnit ends the navigation the question held off the renderer's thread, so the router does not draw it (NavigationEnd);
        // the same address again, which nothing holds now, draws the next entry in the same form.
        Navigation.NavigateTo($"content/link/{second:D}");
        app.WaitForAssertion(() => OnRenderer(this, () => app.FindComponent<ContentForm>().Instance.Id).ShouldBe(second));
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Other"));
        Guards().ShouldBe(clean);
    }

    [Fact]
    public async Task TheDraftOfAnEndedSessionIsRestoredAndGivenUpByLeaving()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/link/{id:D}");
        Input(app, "title").Input("Mine");

        // What the session does when it ends, before the redirect to sign in.
        await Services.GetRequiredService<FormDrafts>().SaveTrackedAsync(SignedInUser);

        await using var tab = new Tab(Storage, Management);
        var again = tab.Load($"content/link/{id:D}");
        again.WaitForAssertion(() => Input(again, "title").GetAttribute("value").ShouldBe("Mine"));
        again.Find(".fl-app-shell__page .fl-alert--info").TextContent.ShouldContain(Text("Content.Form.Restored"));
        Storage[FormDrafts.StorageKey].ShouldNotBeNull();

        tab.Pages.NavigateTo("not-found");
        again.WaitForAssertion(() => OnRenderer(tab, () => Dialog(again, Leave).Instance.Open).ShouldBeTrue());
        Answer(again, Leave, "Leave");

        again.WaitForAssertion(() => Storage[FormDrafts.StorageKey].ShouldBeNull());
    }

    [Fact]
    public async Task KeepMineAfterARestoredDraftKeepsAnotherEditorsChangeToAFieldTheUserDidNotTouch()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello", ["summary"] = "Before" });
        var app = Load($"content/link/{id:D}");
        Input(app, "title").Input("Mine");
        await Services.GetRequiredService<FormDrafts>().SaveTrackedAsync(SignedInUser);
        Content.ChangeElsewhere(id, "summary", "Theirs");

        await using var tab = new Tab(Storage, Management);
        var again = tab.Load($"content/link/{id:D}");
        again.WaitForAssertion(() => Input(again, "title").GetAttribute("value").ShouldBe("Mine"));
        Input(again, "summary").GetAttribute("value").ShouldBe("Theirs");
        Save(again);
        again.WaitForAssertion(() => OnRenderer(tab, () => Dialog(again, Conflict).Instance.Open).ShouldBeTrue());

        Answer(again, Conflict, "Keep mine");

        again.WaitForAssertion(() => Content.Version(id).ShouldBe(3));
        (Content.Fields(id)["title"]!.GetValue<string>(), Content.Fields(id)["summary"]!.GetValue<string>()).ShouldBe(("Mine", "Theirs"));
    }

    [Fact]
    public async Task CtrlSSavesAndQuestionMarkListsTheShortcuts()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/link/{id:D}");
        Input(app, "title").Input("Mine");

        await Shortcut(FormShortcut.Save);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Body["title"]!.GetValue<string>().ShouldBe("Mine"));

        await Shortcut(FormShortcut.Help);
        app.WaitForAssertion(() => IsOpen(app, "Keyboard shortcuts").ShouldBeTrue());
        OnRenderer(this, () => Dialog(app, "Keyboard shortcuts")).FindAll("dd").Select(item => item.TextContent).ShouldContain(Text("Content.Form.Shortcuts.Publish"));
    }

    [Fact]
    public void A412ShowsTheUsersValuesBesideTheSavedOnesAndKeepMineSavesThemOnTheNewerVersion()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello", ["summary"] = "Before" });
        var app = Load($"content/link/{id:D}");
        Content.ChangeElsewhere(id, "summary", "Theirs");
        Input(app, "title").Input("Mine");

        Save(app);

        app.WaitForAssertion(() => IsOpen(app, Conflict).ShouldBeTrue());
        Rows(app).ShouldBe([("Title", "Mine", "Hello"), ("Summary", "Before", "Theirs")]);
        app.Find(".fl-app-shell__page .fl-alert--warning .fl-alert__title").TextContent.ShouldBe(Conflict);

        Answer(app, Conflict, "Keep mine");

        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        Content.Writes[1].IfMatch.ShouldBe("\"2\"");
        app.WaitForAssertion(() => Content.Version(id).ShouldBe(3));
        (Content.Fields(id)["title"]!.GetValue<string>(), Content.Fields(id)["summary"]!.GetValue<string>()).ShouldBe(("Mine", "Theirs"));
        Input(app, "summary").GetAttribute("value").ShouldBe("Theirs");
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
    }

    [Fact]
    public void TakeTheirsDropsTheUsersChangesAndShowsTheSavedVersion()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/link/{id:D}");
        Content.ChangeElsewhere(id, "title", "Theirs");
        Input(app, "title").Input("Mine");
        Save(app);
        app.WaitForAssertion(() => IsOpen(app, Conflict).ShouldBeTrue());

        Answer(app, Conflict, "Take theirs");

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Theirs"));
        Content.Writes.Count.ShouldBe(1);
        app.FindAll(".fl-app-shell__page .fl-alert--warning").ShouldBeEmpty();
        Toasts(app).ShouldContain(Text("Content.Form.Conflict.TookTheirs"));
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
    }

    [Fact]
    public async Task CompareFieldByFieldSavesTheChosenValues()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello", ["summary"] = "Before" });
        var app = Load($"content/link/{id:D}");
        Content.ChangeElsewhere(id, "summary", "Their summary");
        Content.ChangeElsewhere(id, "title", "Theirs");
        Input(app, "title").Input("My title");
        Input(app, "summary").Input("My summary");
        Save(app);
        app.WaitForAssertion(() => IsOpen(app, Conflict).ShouldBeTrue());

        Answer(app, Conflict, "Compare field by field");

        var (compare, title) = OnRenderer(this, () => (ComparisonOf(app), TitleChoice(app)));
        OnRenderer(this, () => title.Instance.Value).ShouldBe("mine");
        await app.InvokeAsync(() => title.Instance.ValueChanged.InvokeAsync("theirs"));
        app.Settle();
        compare.FindAll("button").Single(button => button.TextContent.Trim() == "Save the chosen values").Click();

        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        Content.Writes[1].IfMatch.ShouldBe("\"3\"");
        (Content.Writes[1].Body["title"]!.GetValue<string>(), Content.Writes[1].Body["summary"]!.GetValue<string>()).ShouldBe(("Theirs", "My summary"));
    }

    // A refused publish of a clean form, then the user's value kept field by field and a save of it that fails: the kept value
    // is unsaved, and leaving asks.
    [Fact]
    public async Task AValueKeptFromAConflictStaysUnsavedWhenItsSaveFails()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/link/{id:D}");
        Content.ChangeElsewhere(id, "title", "Theirs");
        await Shortcut(FormShortcut.Publish);
        app.WaitForAssertion(() => IsOpen(app, Conflict).ShouldBeTrue());
        Answer(app, Conflict, "Compare field by field");

        var (compare, title) = OnRenderer(this, () => (ComparisonOf(app), TitleChoice(app)));
        await app.InvokeAsync(() => title.Instance.ValueChanged.InvokeAsync("mine"));
        Content.NextWrite = _ => FakeContent.Invalid(("title", "Refused."));
        app.Settle();
        compare.FindAll("button").Single(button => button.TextContent.Trim() == "Save the chosen values").Click();

        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Hello"));
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeTrue();
        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => IsOpen(app, Leave).ShouldBeTrue());
    }

    // The problem waits for the closed dialog before it takes focus, and is gone once the form shows another entry.
    [Fact]
    public async Task AProblemAfterADialogThatTheFormMovedOnFromTakesNoFocus()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" }, status: "published", published: new JsonObject { ["title"] = "Hello" });
        var other = Content.Add("link", new JsonObject { ["title"] = "Other" });
        var app = Load($"content/link/{id:D}");
        Content.NextWrite = _ => ServerProblem(HttpStatusCode.Forbidden, "FCMS1403", "Not allowed", "The server says no.");
        CardButton(app, "Unpublish").Click();
        Answer(app, "Unpublish this entry?", "Unpublish");
        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--danger").TextContent.ShouldContain("The server says no."));

        Navigation.NavigateTo($"content/link/{other:D}");
        await Task.Delay(DocumentInterop.DialogFocusDelay * 3, Xunit.TestContext.Current.CancellationToken);

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Other"));
        app.FindAll(".fl-app-shell__page .fl-alert--danger").ShouldBeEmpty();
        Renderer.UnhandledException.IsCompleted.ShouldBeFalse();
    }

    // A component's state is read on its renderer's thread, which renders while a test runs.
    private static T OnRenderer<T>(BunitContext context, Func<T> read) => context.Renderer.Dispatcher.InvokeAsync(read).GetAwaiter().GetResult();

    private bool IsOpen(IRenderedComponent<AdminApp> app, string title) => OnRenderer(this, () => Dialog(app, title).Instance.Open);

    private static IRenderedComponent<FlDialog> ComparisonOf(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<FlDialog>().Single(dialog => dialog.Instance.Title == Conflict && dialog.Instance.Open);

    // The choice of the title in the comparison, whose newer value is "Theirs".
    private static IRenderedComponent<FlRadioGroup> TitleChoice(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<FlRadioGroup>().Single(group => group.Instance.Options.Any(option => option.Description == "Theirs"));

    // The location-changing handlers registered with the navigation, which Blazor has no public count of: its private list,
    // whose absence after an update of Blazor fails the test rather than counting nothing.
    private int Guards()
    {
        var handlers = typeof(NavigationManager).GetField("_locationChangingHandlers", BindingFlags.Instance | BindingFlags.NonPublic)
            .ShouldNotBeNull("NavigationManager no longer has _locationChangingHandlers; count the handlers another way.");
        return OnRenderer(this, () => handlers.GetValue(Navigation).ShouldBeAssignableTo<System.Collections.ICollection>().ShouldNotBeNull().Count);
    }

    private (string Field, string Mine, string Theirs)[] Rows(IRenderedComponent<AdminApp> app) =>
    [
        .. OnRenderer(this, () => Dialog(app, Conflict)).FindAll("dl").Select(list => (
            list.PreviousElementSibling!.TextContent,
            list.QuerySelectorAll("dd")[0].TextContent,
            list.QuerySelectorAll("dd")[1].TextContent)),
    ];

    // A link: url shows for an external kind, which also requires a summary; a title with a length.
    private static JsonObject Link()
    {
        var external = new JsonObject { ["operator"] = "equal", ["field"] = "kind", ["values"] = new JsonArray("external") };
        var title = Field("title", required: true);
        title["validation"]!["maxLength"] = 10;
        title["defaultValue"] = "New link";
        var url = Field("url");
        url["visibleWhen"] = external.DeepClone();
        var summary = Field("summary");
        summary["requiredWhen"] = external.DeepClone();
        return Type("link", fields: [title, Field("kind"), url, summary]);
    }

    // A new page load of the same tab after a new sign-in: its sessionStorage and server, its own services and renderer.
    private sealed class Tab : ContentFormTestContext
    {
        public Tab(MemorySessionStorage storage, FakeManagementServer management)
        {
            Storage = storage;
            Management = management;
        }

        public NavigationManager Pages => Navigation;

        public new IRenderedComponent<AdminApp> Load(string route) => base.Load(route);
    }
}
