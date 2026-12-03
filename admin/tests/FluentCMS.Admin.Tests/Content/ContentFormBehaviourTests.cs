using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Shell;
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
        app.FindAll("[data-field='url']").ShouldBeEmpty();
        Input(app, "summary").HasAttribute("aria-required").ShouldBeFalse();

        Input(app, "kind").Input("external");

        app.WaitForAssertion(() => Input(app, "url"));
        Input(app, "summary").GetAttribute("aria-required").ShouldBe("true");
        Input(app, "url").Input("https://example.com");
        Input(app, "kind").Input("internal");

        app.WaitForAssertion(() => app.FindAll("[data-field='url']").ShouldBeEmpty());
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

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("data-error").ShouldBe("Enter at most 10 characters. This has 28."));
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

        app.WaitForAssertion(() => Dialog(app, Leave).Instance.Open.ShouldBeTrue());
        Answer(app, Leave, "Keep editing");
        app.WaitForAssertion(() => Dialog(app, Leave).Instance.Open.ShouldBeFalse());
        Navigation.Uri.ShouldBe(entry);
        Input(app, "title").GetAttribute("value").ShouldBe("Mine");

        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => Dialog(app, Leave).Instance.Open.ShouldBeTrue());
        Answer(app, Leave, "Leave");

        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/not-found"));
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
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
        again.WaitForAssertion(() => Dialog(again, Leave).Instance.Open.ShouldBeTrue());
        Answer(again, Leave, "Leave");

        again.WaitForAssertion(() => Storage[FormDrafts.StorageKey].ShouldBeNull());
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
        app.WaitForAssertion(() => Dialog(app, "Keyboard shortcuts").Instance.Open.ShouldBeTrue());
        Dialog(app, "Keyboard shortcuts").FindAll("dd").Select(item => item.TextContent).ShouldContain(Text("Content.Form.Shortcuts.Publish"));
    }

    [Fact]
    public void A412ShowsTheUsersValuesBesideTheSavedOnesAndKeepMineSavesThemOnTheNewerVersion()
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello", ["summary"] = "Before" });
        var app = Load($"content/link/{id:D}");
        Content.ChangeElsewhere(id, "summary", "Theirs");
        Input(app, "title").Input("Mine");

        Save(app);

        app.WaitForAssertion(() => Dialog(app, Conflict).Instance.Open.ShouldBeTrue());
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
        app.WaitForAssertion(() => Dialog(app, Conflict).Instance.Open.ShouldBeTrue());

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
        app.WaitForAssertion(() => Dialog(app, Conflict).Instance.Open.ShouldBeTrue());

        Answer(app, Conflict, "Compare field by field");

        var compare = app.FindComponents<FlDialog>().Single(dialog => dialog.Instance.Title == Conflict && dialog.Instance.Open);
        var title = app.FindComponents<FlRadioGroup>().Single(group => group.Instance.Options.Any(option => option.Description == "Theirs"));
        title.Instance.Value.ShouldBe("mine");
        await app.InvokeAsync(() => title.Instance.ValueChanged.InvokeAsync("theirs"));
        compare.FindAll("button").Single(button => button.TextContent.Trim() == "Save the chosen values").Click();

        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        Content.Writes[1].IfMatch.ShouldBe("\"3\"");
        (Content.Writes[1].Body["title"]!.GetValue<string>(), Content.Writes[1].Body["summary"]!.GetValue<string>()).ShouldBe(("Theirs", "My summary"));
    }

    private static (string Field, string Mine, string Theirs)[] Rows(IRenderedComponent<AdminApp> app) =>
    [
        .. Dialog(app, Conflict).FindAll("dl").Select(list => (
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
