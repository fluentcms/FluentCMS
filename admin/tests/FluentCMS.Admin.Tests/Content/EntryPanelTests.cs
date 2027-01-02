using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The form of an entry in the side panel of the list (admin/design/entry-panel.html): titled with the entry, Save and Publish
// at its foot, a question before unsaved changes are closed, and the list read again after a save.
public sealed class EntryPanelTests : ContentFormTestContext
{
    public EntryPanelTests() => Management.SetTypes(MainSite, Type("article", fields: Field("title")));

    [Fact]
    public void TheFormSavesFromTheFootOfThePanelAndTheListIsReadAgainOnClose()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Open("Hello");
        app.Find("dialog#entry-panel .fl-drawer__title").TextContent.ShouldBe("Hello");
        app.FindAll("dialog#entry-panel .fl-page-header").ShouldBeEmpty();
        FootButtons(app).ShouldBe(["Save", "Publish"]);
        Input(app, "title").Input("Changed");
        FootButton(app, "Save").Click();

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Path.ShouldBe($"content/article/{id:D}"));
        app.WaitForAssertion(() => app.Find("dialog#entry-panel .fl-drawer__title").TextContent.ShouldBe("Changed"));
        Navigation.Uri.ShouldBe("http://localhost/content/article");
        var lists = ListReads();
        Close(app);

        app.WaitForAssertion(() => OnRenderer(() => Drawer(app).Instance.Open).ShouldBeFalse());
        app.WaitForAssertion(() => ListReads().ShouldBeGreaterThan(lists));
    }

    // The fields stand in the groups of the page in one stack, the status card under them, without the page's columns.
    [Fact]
    public void ThePanelsFieldsStandInTheGroupsOfThePageInOneStack()
    {
        Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Open("Hello");

        var panel = app.Find("dialog#entry-panel");
        panel.QuerySelectorAll(".fl-columns, aside").ShouldBeEmpty();
        panel.QuerySelector(".fl-card .admin-fields [id$='title']").ShouldNotBeNull();
        panel.QuerySelector("[id$='card-status']").ShouldNotBeNull();
        panel.QuerySelector("p.fl-cluster")!.TextContent.ShouldNotContain(" by ");
    }

    // A press that begins before a change of a field is rendered ends on the same button, so its click is not lost.
    [Fact]
    public void TheButtonsAtTheFootStayTheSameAcrossTheFormsRenders()
    {
        Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Open("Hello");
        var before = FootSave(app);

        Input(app, "title").Input("Changed");
        Input(app, "title").Blur();

        app.WaitForAssertion(() => app.Find("dialog#entry-panel").TextContent.ShouldContain("Unsaved changes"));
        FootSave(app).ShouldBeSameAs(before);
    }

    // The gate's notice is in the panel, whose foot has a disabled Publish it describes, and the way past it asks there too.
    [Fact]
    public void AClosedGateDisablesPublishAtTheFootAndIsPassedFromThePanel()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.Gate(id, "Two reviews are missing.", canBypass: true);
        var app = Open("Hello");

        FootButtons(app).ShouldBe(["Save", "Publish"]);
        var publish = FootButton(app, "Publish");
        publish.HasAttribute("disabled").ShouldBeTrue();
        app.Find($"dialog#entry-panel [id='{publish.GetAttribute("aria-describedby")}']").TextContent.ShouldContain("Two reviews are missing.");

        app.FindAll("dialog#entry-panel .fl-alert__actions button").Single(button => button.TextContent.Trim() == "Publish without review").Click();
        Answer(app, "Publish without review?", "Publish without review");

        app.WaitForAssertion(() => Content.Status(id).ShouldBe("published"));
        Content.Writes.ShouldHaveSingleItem().Query.ShouldBe("?bypassGate=true");
    }

    [Fact]
    public void ClosingWithUnsavedChangesAsksFirst()
    {
        Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Open("Hello");
        Input(app, "title").Input("Changed");

        Close(app);
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Close with unsaved changes?").Instance.Open).ShouldBeTrue());
        Answer(app, "Close with unsaved changes?", "Keep editing");
        app.WaitForAssertion(() => OnRenderer(() => Drawer(app).Instance.Open).ShouldBeTrue());
        Input(app, "title").GetAttribute("value").ShouldBe("Changed");

        Close(app);
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Close with unsaved changes?").Instance.Open).ShouldBeTrue());
        Answer(app, "Close with unsaved changes?", "Close without saving");

        app.WaitForAssertion(() => OnRenderer(() => Drawer(app).Instance.Open).ShouldBeFalse());
        Content.Writes.ShouldBeEmpty();
    }

    // A press on another row's panel button while the last panel closes opens that row's panel, which stays open. The close waits
    // for the script that gives the focus back, so it cannot end before the press.
    [Fact]
    public async Task APanelOpenedWhileTheLastOneClosesStaysOpen()
    {
        Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.Add("article", new JsonObject { ["title"] = "Other" });
        var app = Open("Hello");
        app.Settle();
        var returning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var focus = Document.SetupVoid("returnFocus", _ => returning.TrySetResult() || true);
        var drawer = Drawer(app);
        var closing = drawer.InvokeAsync(() => drawer.Instance.OpenChanged.InvokeAsync(false));
        await returning.Task.WaitAsync(ComponentTestSetup.WaitTimeout, Xunit.TestContext.Current.CancellationToken);
        app.Settle();
        OnRenderer(() => drawer.Instance.Open).ShouldBeFalse();
        closing.IsCompleted.ShouldBeFalse();

        app.Find("button[aria-label='Open Other in a side panel']").Click();

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Other"));
        focus.SetVoidResult();
        await closing.WaitAsync(ComponentTestSetup.WaitTimeout, Xunit.TestContext.Current.CancellationToken);
        app.Settle();
        OnRenderer(() => Drawer(app).Instance.Open).ShouldBeTrue();
        app.Find("dialog#entry-panel .fl-drawer__title").TextContent.ShouldBe("Other");
    }

    // A save still running when the panel is closed without saving ends on the server, and the list shows it.
    [Fact]
    public void ASaveThatEndsAfterThePanelClosedReadsTheListAgain()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Open("Hello");
        Input(app, "title").Input("Changed");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith($"content/article/{id:D}?fallback=none", StringComparison.Ordinal) ? held.Task : null;
        FootButton(app, "Save").Click();
        Close(app);
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Close with unsaved changes?").Instance.Open).ShouldBeTrue());
        Answer(app, "Close with unsaved changes?", "Close without saving");
        app.WaitForAssertion(() => OnRenderer(() => Drawer(app).Instance.Open).ShouldBeFalse());
        var lists = ListReads();

        held.SetResult();

        app.WaitForAssertion(() => Content.Version(id).ShouldBe(2));
        app.WaitForAssertion(() => ListReads().ShouldBeGreaterThan(lists));
    }

    // Leaving the list while its panel holds unsaved changes asks first: Keep editing stays on the list with the change, and
    // Leave goes without a write.
    [Fact]
    public async Task LeavingTheListWithAnUnsavedPanelAsksFirst()
    {
        Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Open("Hello");
        Input(app, "title").Input("Changed");

        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Leave.Title")).Instance.Open).ShouldBeTrue());
        Answer(app, Text("Content.Form.Leave.Title"), Text("Content.Form.Leave.Cancel"));

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Leave.Title")).Instance.Open).ShouldBeFalse());
        Navigation.Uri.ShouldBe("http://localhost/content/article");
        OnRenderer(() => Drawer(app).Instance.Open).ShouldBeTrue();
        Input(app, "title").GetAttribute("value").ShouldBe("Changed");

        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Leave.Title")).Instance.Open).ShouldBeTrue());
        await EndUnseenAsync(() => Answer(app, Text("Content.Form.Leave.Title"), Text("Content.Form.Leave.Confirm")));

        Navigation.Uri.ShouldBe("http://localhost/not-found");
        Content.Writes.ShouldBeEmpty();
        Services.GetRequiredService<FluentCMS.Admin.Forms.IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
    }

    private IRenderedComponent<AdminApp> Open(string title)
    {
        var app = Load("content/article");
        app.WaitForAssertion(() => app.Find($"button[aria-label='Open {title} in a side panel']"));
        app.Settle();
        app.Find($"button[aria-label='Open {title} in a side panel']").Click();
        app.WaitForAssertion(() => Input(app, "title"));
        return app;
    }

    private static IRenderedComponent<FlDrawer> Drawer(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<FlDrawer>().Single(drawer => drawer.Find("dialog").Id == "entry-panel");

    // Escape, the backdrop or the close button, as the browser reports them.
    private static void Close(IRenderedComponent<AdminApp> app)
    {
        var drawer = Drawer(app);
        drawer.InvokeAsync(() => drawer.Instance.OpenChanged.InvokeAsync(false)).GetAwaiter().GetResult();
    }

    private static string[] FootButtons(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("dialog#entry-panel .fl-drawer__footer button.fl-button:not(.fl-button--icon)").Select(button => button.TextContent.Trim())];

    private static IElement FootButton(IRenderedComponent<AdminApp> app, string text) =>
        app.FindAll("dialog#entry-panel .fl-drawer__footer button").First(button => button.TextContent.Trim() == text);

    private static FlButton FootSave(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<FlButton>().Single(button => button.FindAll("button") is [var element, ..] && element.TextContent.Trim() == "Save").Instance;

    private int ListReads() => Content.Reads.Count(read => read.StartsWith("/api/management/v1/content/article?", StringComparison.Ordinal));
}

// The relation field's side panel (admin/design/entry-relation.html): "New {type}" at the field and in the empty picker for a
// user who may create, the entry chosen once the panel saved it, and an entry the relation holds opened in the panel.
public sealed class RelationPanelTests : RelationTesting
{
    [Fact]
    public async Task NewAtTheFieldIsSavedInThePanelAndChosen()
    {
        StartShell();
        var editor = Editor(Relation("author", "author"));

        editor.WaitForAssertion(() => Button(editor.Find(".fl-cluster"), "New Author"));
        editor.Settle();
        Button(editor.Find(".fl-cluster"), "New Author").Click();
        WaitForPanel(editor);
        editor.Find("dialog.fl-drawer .fl-drawer__title").TextContent.ShouldBe("Author: new entry");
        Management.Requests.ShouldNotContain(request => request.Path.EndsWith("/autosave", StringComparison.Ordinal));
        editor.Find("dialog.fl-drawer input").Input("Marco Rossi");
        await SaveInPanel(editor);

        editor.WaitForAssertion(() => Written.ShouldNotBeNull());
        var created = Content.Writes.ShouldHaveSingleItem();
        (created.Method, created.Path).ShouldBe((HttpMethod.Post, "content/author"));
        Content.Fields(Guid.Parse(Written!.GetValue<string>()))["name"]!.GetValue<string>().ShouldBe("Marco Rossi");
        App.WaitForAssertion(() => App.FindAll(".fl-toast").Select(toast => toast.TextContent.Trim()).ShouldContain("Marco Rossi created and chosen."));
    }

    [Fact]
    public async Task NewInTheEmptyPickerClosesItAndOpensThePanel()
    {
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true));

        // The press of "Choose entries" lasts until the panel opens, after the render tree changed, so it is not awaited.
        var choose = editor.FindComponents<FlButton>().Single(button => button.Find("button").TextContent.Trim() == "Choose entries");
        _ = editor.InvokeAsync(() => choose.Instance.OnClick.InvokeAsync());
        App.WaitForAssertion(() => Picker.TextContent.ShouldContain("No entries yet."));
        var create = App.FindComponents<FlButton>().Single(button => button.Find("button").TextContent.Trim() == "New Tag");
        await App.InvokeAsync(() => create.Instance.OnClick.InvokeAsync());

        App.WaitForAssertion(() => OnRenderer(() => App.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == "relation-picker").Instance.Open).ShouldBeFalse());
        WaitForPanel(editor);
        editor.Find("dialog.fl-drawer input").Input("news");
        await SaveInPanel(editor);

        editor.WaitForAssertion(() => Strings(Written).ShouldHaveSingleItem());
    }

    [Fact]
    public void AUserWhoMayNotCreateGetsNoNew()
    {
        Management.Access[MainSite]["types"]!["author"]!["create"] = false;
        StartShell();
        var editor = Editor(Relation("author", "author"));

        editor.WaitForAssertion(() => Button(editor.Find(".fl-cluster"), "Choose an entry"));
        editor.Settle();
        Button(editor.Find(".fl-cluster"), "Choose an entry").Click();
        App.WaitForAssertion(() => Picker.TextContent.ShouldContain("No entries yet."));

        editor.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "New Author");
        Picker.QuerySelectorAll("button").ShouldNotContain(button => button.TextContent.Trim() == "New Author");
    }

    [Fact]
    public void AChosenEntryOpensInThePanel()
    {
        var id = Content.Add("author", new JsonObject { ["name"] = "Jonas Weber" });
        StartShell();
        var editor = Editor(Relation("author", "author"), JsonValue.Create(id.ToString("D")));

        editor.WaitForAssertion(() => editor.FindAll("button").First(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel").ShouldNotBeNull());
        editor.Settle();
        editor.FindAll("button").First(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel").Click();
        WaitForPanel(editor);

        editor.Find("dialog.fl-drawer .fl-drawer__title").TextContent.ShouldBe("Jonas Weber");
        editor.WaitForAssertion(() => editor.Find("dialog.fl-drawer input").GetAttribute("value").ShouldBe("Jonas Weber"));
    }

    // The status card of the panel has no side by side, no link away from its locale and no foot; what its foot offered is
    // at the panel's foot, and the Info card is left out (admin/design/entry-panel.html).
    [Fact]
    public async Task ThePanelsStatusCardLeavesItsActionsToTheFootOfThePanel()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var author = Type("author", fields: Field("name", required: true));
        author["localized"] = true;
        Management.SetTypes(MainSite, Type("article", fields: Field("title")), author);
        var id = Content.Add("author", new JsonObject { ["name"] = "Jonas Weber" }, status: "published");
        StartShell();
        var editor = Editor(Relation("author", "author"), JsonValue.Create(id.ToString("D")));

        editor.WaitForAssertion(() => editor.FindAll("button").First(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel").ShouldNotBeNull());
        editor.Settle();
        editor.FindAll("button").First(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel").Click();
        WaitForPanel(editor);

        var panel = editor.Find("dialog.fl-drawer").Id;
        editor.WaitForAssertion(() => editor.FindAll($"dialog.fl-drawer #{panel}-card-status dt").Count.ShouldBe(2));
        editor.FindAll($"dialog.fl-drawer #{panel}-card-status a").ShouldBeEmpty();
        editor.FindAll("dialog.fl-drawer [id$='side-by-side']").ShouldBeEmpty();
        editor.FindAll($"dialog.fl-drawer #{panel}-card-status .fl-card__footer").ShouldBeEmpty();
        editor.FindAll("dialog.fl-drawer [id$='card-info']").ShouldBeEmpty();
        editor.FindAll("dialog.fl-drawer .fl-drawer__footer button.fl-button:not(.fl-button--icon)").Select(button => button.TextContent.Trim()).ShouldBe(["Save", "Unpublish"]);

        await editor.InvokeAsync(() =>
            editor.FindComponents<FlButton>().Last(button => button.FindAll("button") is [var element, ..] && element.TextContent.Trim() == "Unpublish").Instance.OnClick.InvokeAsync());
        editor.WaitForAssertion(() => OnRenderer(() => editor.FindComponents<FlDialog>().Single(dialog => dialog.Instance.Title == "Unpublish this entry?").Instance.Open).ShouldBeTrue());
    }

    // A field action that answers a value for another locale would move the page under the panel there, so the panel
    // refuses it: nothing navigates and the panel's value stays.
    [Fact]
    public async Task AValueForAnotherLocaleIsRefusedInThePanel()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var name = Field("name", required: true);
        name["localizable"] = true;
        var author = Type("author", fields: name);
        author["localized"] = true;
        Management.SetTypes(MainSite, Type("article", fields: Field("title")), author);
        var manifest = AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));
        Services.AddSingleton(new AdminPluginCatalog([manifest with
        {
            FieldActions = [new AdminManifestFieldAction { Type = typeof(ElsewhereFieldAction).FullName!, Name = "elsewhere", FieldTypes = ["text"] }],
        }], []));
        Services.AddScoped<IAdminAssemblyLoader, SampleLoader>();
        Management.Plugins[MainSite] = [Plugin("reviews", enabled: true)];
        ElsewhereFieldAction.Locale = "fr";
        var id = Content.Add("author", new JsonObject { ["name"] = "Jonas Weber" });
        StartShell();
        var navigation = Services.GetRequiredService<NavigationManager>();
        var address = navigation.Uri;
        var editor = Editor(Relation("author", "author"), JsonValue.Create(id.ToString("D")));
        editor.WaitForAssertion(() => editor.FindAll("button").First(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel").ShouldNotBeNull());
        editor.Settle();
        editor.FindAll("button").First(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel").Click();
        WaitForPanel(editor);

        var menu = editor.FindComponent<FieldActionMenu>();
        await menu.InvokeAsync(() => menu.FindComponents<FlButton>()[0].Instance.OnClick.InvokeAsync());
        menu.WaitForAssertion(() => menu.FindComponents<FlMenuItem>().ShouldContain(item => item.Markup.Contains("Elsewhere")));
        await menu.InvokeAsync(() => menu.FindComponents<FlMenuItem>().First(item => item.Markup.Contains("Elsewhere")).Instance.OnClick.InvokeAsync());

        App.WaitForAssertion(() => App.FindAll(".fl-toast").Select(toast => toast.TextContent).ShouldContain(text => text.Contains(Text("Content.FieldActions.LocaleRefused", "fr"))));
        // The action was told it ran in a side panel, so a half can leave such an action out there.
        ElsewhereFieldAction.InSidePanel[id].ShouldBeTrue();
        navigation.Uri.ShouldBe(address);
        editor.Find("dialog.fl-drawer input").GetAttribute("value").ShouldBe("Jonas Weber");
    }

    private sealed class SampleLoader : IAdminAssemblyLoader
    {
        public Task<System.Reflection.Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken) =>
            Task.FromResult(assemblyName == EditorAssembly.AssemblyName ? typeof(ContentForm).Assembly : typeof(ReviewsAdminPlugin).Assembly);
    }

    // Save at the foot of the panel; its press is not dispatched up through the panel, which the save renders again.
    private static Task SaveInPanel(IRenderedComponent<FluentCMS.Admin.Fields.RelationFieldEditor> editor) => editor.InvokeAsync(() =>
        editor.FindComponents<FlButton>().Single(button => button.FindAll("button") is [var element, ..] && element.TextContent.Trim() == "Save").Instance.OnClick.InvokeAsync());

    private static void WaitForPanel(IRenderedComponent<FluentCMS.Admin.Fields.RelationFieldEditor> editor) =>
        editor.WaitForAssertion(() => editor.Find("dialog.fl-drawer input"), TimeSpan.FromSeconds(3));
}

// The panel of a related entry over the page of an entry (admin/design/entry-relation.html): its ids are its own, one
// question before both are left, one toast for an entry created and chosen, and an entry in the trash named as it is there.
public sealed class RelatedPanelTests : ContentFormTestContext
{
    private const string Leave = "Leave with unsaved changes?";

    public RelatedPanelTests()
    {
        var author = Field("author", "relation");
        author["relation"] = new JsonObject { ["target"] = "author" };
        Management.SetTypes(MainSite, Type("article", fields: [Field("title"), author]), Type("author", fields: Field("name", required: true)));
    }

    [Fact]
    public void TheFormInThePanelRepeatsNoIdOfThePage()
    {
        var app = OpenRelated(out _);

        var ids = app.FindAll("[id]").Select(element => element.Id).ToList();

        ids.GroupBy(id => id).Where(group => group.Count() > 1).Select(group => group.Key).ShouldBeEmpty();
        ids.ShouldContain("field-title");
        ids.ShouldContain(id => id!.EndsWith("-field-name", StringComparison.Ordinal));
    }

    // Back with both the page and the panel changed takes one "Leave".
    [Fact]
    public async Task LeavingAPageAndAPanelWithUnsavedChangesAsksOnce()
    {
        var app = OpenRelated(out _);
        PanelInput(app).Input("Changed in the panel");
        Input(app, "title").Input("Changed on the page");

        Navigation.NavigateTo("not-found");

        app.WaitForAssertion(() => OnRenderer(() => app.FindComponents<FlDialog>().Count(dialog => dialog.Instance.Title == Leave && dialog.Instance.Open)).ShouldBe(1));
        app.Settle();
        await EndUnseenAsync(() => Answer(app, Leave, "Leave"));

        Navigation.Uri.ShouldBe("http://localhost/not-found");
        Services.GetRequiredService<FluentCMS.Admin.Forms.IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
    }

    // Keep editing on that one question keeps the page, its panel and both changes.
    [Fact]
    public void KeepEditingWithAPageAndAPanelChangedKeepsBoth()
    {
        var app = OpenRelated(out _);
        var address = Navigation.Uri;
        PanelInput(app).Input("Changed in the panel");
        Input(app, "title").Input("Changed on the page");

        Navigation.NavigateTo("not-found");

        app.WaitForAssertion(() => OnRenderer(() => app.FindComponents<FlDialog>().Count(dialog => dialog.Instance.Title == Leave && dialog.Instance.Open)).ShouldBe(1));
        app.Settle();
        OnRenderer(() => app.FindComponents<FlDialog>().Single(dialog => dialog.Instance.Title == Leave && dialog.Instance.Open)).FindAll("button").Single(button => button.TextContent.Trim() == "Keep editing").Click();

        app.WaitForAssertion(() => OnRenderer(() => app.FindComponents<FlDialog>().Count(dialog => dialog.Instance.Title == Leave && dialog.Instance.Open)).ShouldBe(0));
        Navigation.Uri.ShouldBe(address);
        PanelInput(app).GetAttribute("value").ShouldBe("Changed in the panel");
        Input(app, "title").GetAttribute("value").ShouldBe("Changed on the page");
        Services.GetRequiredService<FluentCMS.Admin.Forms.IFormDraftStore>().HasUnsavedForms.ShouldBeTrue();
        Content.Writes.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEntryCreatedFromTheRelationHasOneToast()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        app.WaitForAssertion(() => app.FindAll("button").Single(button => button.TextContent.Trim() == "New Author").ShouldNotBeNull());
        app.Settle();
        app.FindAll("button").Single(button => button.TextContent.Trim() == "New Author").Click();
        app.WaitForAssertion(() => PanelInput(app));
        PanelInput(app).Input("Marco Rossi");

        await PanelSave(app);

        app.WaitForAssertion(() => Toasts(app).ShouldContain("Marco Rossi created and chosen."));
        Toasts(app).ShouldNotContain("Saved.");
    }

    // A save that ends after the panel was closed without saving made the entry, which the relation then chooses.
    [Fact]
    public async Task AnEntryWhoseSaveEndsAfterThePanelClosedIsChosen()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        app.WaitForAssertion(() => app.FindAll("button").Single(button => button.TextContent.Trim() == "New Author").ShouldNotBeNull());
        app.Settle();
        app.FindAll("button").Single(button => button.TextContent.Trim() == "New Author").Click();
        app.WaitForAssertion(() => PanelInput(app));
        PanelInput(app).Input("Marco Rossi");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith("content/author", StringComparison.Ordinal) ? held.Task : null;
        _ = PanelSave(app);
        var drawer = app.FindComponents<FlDrawer>().Single(found => found.Find("dialog").Id?.StartsWith("related-panel", StringComparison.Ordinal) == true);
        await drawer.InvokeAsync(() => drawer.Instance.OpenChanged.InvokeAsync(false));
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Close with unsaved changes?").Instance.Open).ShouldBeTrue());
        Answer(app, "Close with unsaved changes?", "Close without saving");
        app.WaitForAssertion(() => app.FindAll("dialog[id^='related-panel']").ShouldBeEmpty());

        held.SetResult();

        app.WaitForAssertion(() => app.FindAll("button").ShouldContain(button => button.TextContent.Trim() == "Marco Rossi, open in a side panel"));
        app.WaitForAssertion(() => Toasts(app).ShouldContain("Marco Rossi created and chosen."));
    }

    // The form of the next entry is the same component, which a save of the last entry's panel that ends late must not change.
    [Fact]
    public async Task AnEntryWhoseSaveEndsAfterTheFormMovedToAnotherEntryIsNotChosenThere()
    {
        var first = Content.Add("article", new JsonObject { ["title"] = "First" });
        var second = Content.Add("article", new JsonObject { ["title"] = "Second" });
        var app = Load($"content/article/{first:D}");
        app.WaitForAssertion(() => app.FindAll("button").Single(button => button.TextContent.Trim() == "New Author").ShouldNotBeNull());
        app.Settle();
        app.FindAll("button").Single(button => button.TextContent.Trim() == "New Author").Click();
        app.WaitForAssertion(() => PanelInput(app));
        PanelInput(app).Input("Marco Rossi");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith("content/author", StringComparison.Ordinal) ? held.Task : null;
        _ = PanelSave(app);

        Navigation.NavigateTo($"content/article/{second:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Second"));
        held.SetResult();

        // The relation's toast is the last step of the late save, after the value it raised.
        app.WaitForAssertion(() => Toasts(app).ShouldContain("Marco Rossi created and chosen."));
        Content.Writes.ShouldHaveSingleItem().Path.ShouldBe("content/author");
        app.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "Marco Rossi, open in a side panel");
        app.FindAll("button").ShouldContain(button => button.TextContent.Trim() == "New Author");
        Services.GetRequiredService<FluentCMS.Admin.Forms.IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
    }

    // A read of a related entry in the trash finds nothing, so the field shows its id until the panel finds it in the trash.
    [Fact]
    public void ARelatedEntryInTheTrashIsNamedOnceThePanelFindsIt()
    {
        var app = OpenRelated(out var author, trashed: true);

        app.WaitForAssertion(() => app.Find("dialog[id^='related-panel'] .fl-drawer__title").TextContent.ShouldBe("Jonas Weber"));
        app.WaitForAssertion(() => app.FindAll("button").ShouldContain(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel"));
        app.Markup.ShouldNotContain($">{author:D}<");
    }

    private IRenderedComponent<AdminApp> OpenRelated(out Guid author, bool trashed = false)
    {
        author = Content.Add("author", new JsonObject { ["name"] = "Jonas Weber" });
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello", ["author"] = author.ToString("D") });
        if (trashed)
        {
            Content.MoveToTrash(author, new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero));
        }

        var app = Load($"content/article/{id:D}");
        var label = trashed ? author.ToString("D") : "Jonas Weber";
        app.WaitForAssertion(() => app.FindAll("button").First(button => button.TextContent.Trim() == $"{label}, open in a side panel").ShouldNotBeNull());
        app.Settle();
        app.FindAll("button").First(button => button.TextContent.Trim() == $"{label}, open in a side panel").Click();
        app.WaitForAssertion(() => app.Find(trashed ? "dialog[id^='related-panel'] .fl-empty-state" : "dialog[id^='related-panel'] input"), TimeSpan.FromSeconds(3));
        return app;
    }

    private static AngleSharp.Dom.IElement PanelInput(IRenderedComponent<AdminApp> app) => app.Find("dialog[id^='related-panel'] input");

    // Save at the foot of the panel; its press is not dispatched up through the panel, which the save renders again.
    private static Task PanelSave(IRenderedComponent<AdminApp> app) => app.InvokeAsync(() =>
        app.FindComponent<EntryPanel>().FindComponents<FlButton>().Single(button => button.FindAll("button") is [var element, ..] && element.TextContent.Trim() == "Save")
            .Instance.OnClick.InvokeAsync());
}
