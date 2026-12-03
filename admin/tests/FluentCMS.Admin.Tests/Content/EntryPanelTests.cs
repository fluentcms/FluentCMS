using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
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

        // The cards and the status card stand in one column, without the page's columns (admin/design/entry-panel.html).
        app.FindAll("dialog#entry-panel .fl-columns").ShouldBeEmpty();
        app.Find("dialog#entry-panel #entry-panel-form-card-status").ParentElement!.ClassList.ShouldContain("fl-stack");
        FootButtons(app).ShouldBe(["Save", "Publish"]);
        Input(app, "title").Input("Changed");
        FootButton(app, "Save").Click();

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Path.ShouldBe($"content/article/{id:D}"));
        app.WaitForAssertion(() => app.Find("dialog#entry-panel .fl-drawer__title").TextContent.ShouldBe("Changed"));
        Navigation.Uri.ShouldBe("http://localhost/content/article");
        var lists = ListReads();
        Close(app);

        app.WaitForAssertion(() => PanelShown(app).ShouldBeFalse());
        app.WaitForAssertion(() => ListReads().ShouldBeGreaterThan(lists));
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

    [Fact]
    public void ClosingWithUnsavedChangesAsksFirst()
    {
        Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Open("Hello");
        Input(app, "title").Input("Changed");

        Close(app);
        app.WaitForAssertion(() => Dialog(app, "Close with unsaved changes?").Instance.Open.ShouldBeTrue());
        Answer(app, "Close with unsaved changes?", "Keep editing");
        app.WaitForAssertion(() => Drawer(app).Instance.Open.ShouldBeTrue());
        Input(app, "title").GetAttribute("value").ShouldBe("Changed");

        Close(app);
        app.WaitForAssertion(() => Dialog(app, "Close with unsaved changes?").Instance.Open.ShouldBeTrue());
        Answer(app, "Close with unsaved changes?", "Close without saving");

        app.WaitForAssertion(() => PanelShown(app).ShouldBeFalse());
        Content.Writes.ShouldBeEmpty();
    }

    // Back, or any navigation, with unsaved changes in the panel asks first, as the page's form does.
    [Fact]
    public void LeavingThePageWithAnUnsavedPanelAsksFirst()
    {
        Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Open("Hello");
        var list = Navigation.Uri;
        var leave = Text("Content.Form.Leave.Title");
        Input(app, "title").Input("Changed");

        Navigation.NavigateTo("not-found");

        app.WaitForAssertion(() => Dialog(app, leave).Instance.Open.ShouldBeTrue());
        Answer(app, leave, Text("Content.Form.Leave.Cancel"));
        app.WaitForAssertion(() => Dialog(app, leave).Instance.Open.ShouldBeFalse());
        Navigation.Uri.ShouldBe(list);
        Input(app, "title").GetAttribute("value").ShouldBe("Changed");
        Content.Writes.ShouldBeEmpty();
    }

    // A panel still closing, as its close ends after another row's panel button was pressed, closes only itself; a save in
    // it still reads the list again.
    [Fact]
    public async Task APanelThatEndsClosingAfterTheNextOpenedLeavesTheNextOpen()
    {
        Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.Add("article", new JsonObject { ["title"] = "World" });
        var app = Open("Hello");
        Input(app, "title").Input("Changed");
        FootButton(app, "Save").Click();
        app.WaitForAssertion(() => app.Find("dialog#entry-panel .fl-drawer__title").TextContent.ShouldBe("Changed"));
        var close = app.FindComponent<EntryPanel>().Instance.OnClose;
        var lists = ListReads();

        app.Find("button[aria-label='Open World in a side panel']").Click();
        app.WaitForAssertion(() => app.Find("dialog#entry-panel .fl-drawer__title").TextContent.ShouldBe("World"));
        await app.InvokeAsync(() => close.InvokeAsync());

        app.WaitForAssertion(() => ListReads().ShouldBeGreaterThan(lists));
        PanelShown(app).ShouldBeTrue();
        app.Find("dialog#entry-panel .fl-drawer__title").TextContent.ShouldBe("World");
    }

    // A save still running when the panel is closed without saving reads the list again once it ends.
    [Fact]
    public void ASaveThatEndsAfterThePanelClosedReadsTheListAgain()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Open("Hello");
        Input(app, "title").Input("Changed");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path == $"/api/management/v1/content/article/{id:D}" ? held.Task : null;
        FootButton(app, "Save").Click();
        Close(app);
        app.WaitForAssertion(() => Dialog(app, "Close with unsaved changes?").Instance.Open.ShouldBeTrue());
        Answer(app, "Close with unsaved changes?", "Close without saving");
        app.WaitForAssertion(() => PanelShown(app).ShouldBeFalse());
        var lists = ListReads();

        held.SetResult();

        app.WaitForAssertion(() => Content.Version(id).ShouldBe(2));
        app.WaitForAssertion(() => ListReads().ShouldBeGreaterThan(lists));
    }

    private IRenderedComponent<AdminApp> Open(string title)
    {
        var app = Load("content/article");
        app.WaitForAssertion(() => app.Find($"button[aria-label='Open {title} in a side panel']").Click());
        app.WaitForAssertion(() => Input(app, "title"));
        return app;
    }

    private static IRenderedComponent<FlDrawer> Drawer(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<FlDrawer>().Single(drawer => drawer.Find("dialog").Id == "entry-panel");

    // The list draws its panel only while it is open.
    private static bool PanelShown(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<FlDrawer>().SingleOrDefault(drawer => drawer.Find("dialog").Id == "entry-panel")?.Instance.Open == true;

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

        editor.WaitForAssertion(() => Button(editor.Find(".fl-cluster"), "New Author").Click());
        WaitForPanel(editor);
        editor.Find("dialog.fl-drawer .fl-drawer__title").TextContent.ShouldBe("Author: new entry");
        editor.Find("dialog.fl-drawer input").Input("Marco Rossi");
        await SaveInPanel(editor);

        editor.WaitForAssertion(() => Written.ShouldNotBeNull());
        var created = Content.Writes.ShouldHaveSingleItem();
        (created.Method, created.Path).ShouldBe((HttpMethod.Post, "content/author"));
        Content.Fields(Guid.Parse(Written!.GetValue<string>()))["name"]!.GetValue<string>().ShouldBe("Marco Rossi");
        App.WaitForAssertion(() => App.FindAll(".fl-toast").Select(toast => toast.TextContent.Trim()).ShouldContain("Marco Rossi created and chosen."));

        // One toast tells of the create, as admin/design/entry-relation.html has it; the form's own "Saved." is left out.
        App.FindAll(".fl-toast").ShouldHaveSingleItem();
    }

    // A create still running when its panel is closed without saving chooses the entry once it ends.
    [Fact]
    public async Task ACreateThatEndsAfterThePanelClosedIsStillChosen()
    {
        StartShell();
        var editor = Editor(Relation("author", "author"));
        editor.WaitForAssertion(() => Button(editor.Find(".fl-cluster"), "New Author").Click());
        WaitForPanel(editor);
        editor.Find("dialog.fl-drawer input").Input("Marco Rossi");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path == "/api/management/v1/content/author" ? held.Task : null;
        _ = SaveInPanel(editor);
        var drawer = editor.FindComponent<FlDrawer>();
        await drawer.InvokeAsync(() => drawer.Instance.OpenChanged.InvokeAsync(false));
        editor.WaitForAssertion(() => editor.FindComponents<FlDialog>().Single(dialog => dialog.Instance.Title == "Close with unsaved changes?").Instance.Open.ShouldBeTrue());
        editor.FindComponents<FlDialog>().Single(dialog => dialog.Instance.Title == "Close with unsaved changes?").FindAll("button").Single(button => button.TextContent.Trim() == "Close without saving").Click();
        editor.WaitForAssertion(() => editor.FindAll("dialog.fl-drawer").ShouldBeEmpty());

        held.SetResult();

        editor.WaitForAssertion(() => Written.ShouldNotBeNull());
        Content.Fields(Guid.Parse(Written!.GetValue<string>()))["name"]!.GetValue<string>().ShouldBe("Marco Rossi");
    }

    // An entry the relation holds that is in the trash is named by the panel that found it there, not by its id.
    [Fact]
    public void AnEntryInTheTrashIsNamedOnceItsPanelFoundIt()
    {
        var id = Content.Add("author", new JsonObject { ["name"] = "Jonas Weber" });
        Content.MoveToTrash(id, new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero));
        StartShell();
        var editor = Editor(Relation("author", "author"), JsonValue.Create(id.ToString("D")));
        editor.WaitForAssertion(() => editor.FindAll("button").ShouldContain(button => button.TextContent.Contains(id.ToString("D"), StringComparison.Ordinal)));

        editor.FindAll("button").First(button => button.TextContent.Contains(id.ToString("D"), StringComparison.Ordinal)).Click();

        editor.WaitForAssertion(() => editor.Find("dialog.fl-drawer .fl-drawer__title").TextContent.ShouldBe("Jonas Weber"));
        editor.WaitForAssertion(() => editor.Find(".fl-sortable-list__content span[lang]").TextContent.ShouldBe("Jonas Weber"));
        editor.Markup.ShouldNotContain($">{id:D}<");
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

        App.WaitForAssertion(() => App.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == "relation-picker").Instance.Open.ShouldBeFalse());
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

        editor.WaitForAssertion(() => Button(editor.Find(".fl-cluster"), "Choose an entry").Click());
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

        editor.WaitForAssertion(() => editor.FindAll("button").First(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel").Click());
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

        editor.WaitForAssertion(() => editor.FindAll("button").First(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel").Click());
        WaitForPanel(editor);

        editor.WaitForAssertion(() => editor.FindAll("dialog.fl-drawer [id$='-card-status'] dt").Count.ShouldBe(2));
        editor.FindAll("dialog.fl-drawer [id$='-card-status'] a").ShouldBeEmpty();
        editor.FindAll("dialog.fl-drawer #side-by-side").ShouldBeEmpty();
        editor.FindAll("dialog.fl-drawer [id$='-card-status'] .fl-card__footer").ShouldBeEmpty();
        editor.FindAll("dialog.fl-drawer #card-info").ShouldBeEmpty();
        editor.FindAll("dialog.fl-drawer .fl-drawer__footer button.fl-button:not(.fl-button--icon)").Select(button => button.TextContent.Trim()).ShouldBe(["Save", "Unpublish"]);

        await editor.InvokeAsync(() =>
            editor.FindComponents<FlButton>().Last(button => button.FindAll("button") is [var element, ..] && element.TextContent.Trim() == "Unpublish").Instance.OnClick.InvokeAsync());
        editor.WaitForAssertion(() => editor.FindComponents<FlDialog>().Single(dialog => dialog.Instance.Title == "Unpublish this entry?").Instance.Open.ShouldBeTrue());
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
        editor.WaitForAssertion(() => editor.FindAll("button").First(button => button.TextContent.Trim() == "Jonas Weber, open in a side panel").Click());
        WaitForPanel(editor);

        var menu = editor.FindComponent<FieldActionMenu>();
        await menu.InvokeAsync(() => menu.FindComponents<FlButton>()[0].Instance.OnClick.InvokeAsync());
        menu.WaitForAssertion(() => menu.FindComponents<FlMenuItem>().ShouldContain(item => item.Markup.Contains("Elsewhere")));
        await menu.InvokeAsync(() => menu.FindComponents<FlMenuItem>().First(item => item.Markup.Contains("Elsewhere")).Instance.OnClick.InvokeAsync());

        App.WaitForAssertion(() => App.FindAll(".fl-toast").Select(toast => toast.TextContent).ShouldContain(text => text.Contains(Text("Content.FieldActions.LocaleRefused", "fr"))));
        navigation.Uri.ShouldBe(address);
        editor.Find("dialog.fl-drawer input").GetAttribute("value").ShouldBe("Jonas Weber");
    }

    private sealed class SampleLoader : IAdminAssemblyLoader
    {
        public Task<System.Reflection.Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken) => Task.FromResult(typeof(ReviewsAdminPlugin).Assembly);
    }

    // Save at the foot of the panel; its press is not dispatched up through the panel, which the save renders again.
    private static Task SaveInPanel(IRenderedComponent<FluentCMS.Admin.Fields.RelationFieldEditor> editor) => editor.InvokeAsync(() =>
        editor.FindComponents<FlButton>().Single(button => button.FindAll("button") is [var element, ..] && element.TextContent.Trim() == "Save").Instance.OnClick.InvokeAsync());

    private static void WaitForPanel(IRenderedComponent<FluentCMS.Admin.Fields.RelationFieldEditor> editor) =>
        editor.WaitForAssertion(() => editor.Find("dialog.fl-drawer input"), TimeSpan.FromSeconds(3));
}

// The panel of a relation on the page of an entry: its form shares the page's question before leaving, and its ids do not
// repeat the page's.
public sealed class RelationPanelOnThePageTests : ContentFormTestContext
{
    private static readonly string[] Referring = ["for", "aria-labelledby", "aria-describedby", "aria-controls", "popovertarget"];

    public RelationPanelOnThePageTests()
    {
        var author = Field("author", "relation");
        author["relation"] = new JsonObject { ["target"] = "author" };
        Management.SetTypes(MainSite, Type("article", fields: [Field("title"), author]), Type("author", fields: Field("name", required: true)));
    }

    // Back with the page and its panel both changed asks once, and the answer is both forms'.
    [Fact]
    public void LeavingWithThePageAndItsPanelChangedAsksOnce()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = OpenNewAuthor(id);
        var entry = Navigation.Uri;
        var leave = Text("Content.Form.Leave.Title");
        Input(app, "title").Input("Mine");
        app.Find("dialog.fl-drawer[id^='related-panel'] input").Input("Marco Rossi");

        Navigation.NavigateTo("not-found");

        app.WaitForAssertion(() => OpenQuestions(app, leave).ShouldBe(1));
        Answer(app, leave, Text("Content.Form.Leave.Cancel"));
        app.WaitForAssertion(() => OpenQuestions(app, leave).ShouldBe(0));
        Navigation.Uri.ShouldBe(entry);
        app.Find("dialog.fl-drawer[id^='related-panel'] input").GetAttribute("value").ShouldBe("Marco Rossi");

        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => OpenQuestions(app, leave).ShouldBe(1));
        Answer(app, leave, Text("Content.Form.Leave.Confirm"));

        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/not-found"));
        Services.GetRequiredService<FluentCMS.Admin.Forms.IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
        Content.Writes.ShouldBeEmpty();
    }

    // The ids of the panel's form take the panel's id first, and what refers to them still finds them.
    [Fact]
    public void TheIdsOfThePanelsFormDoNotRepeatThePagesAndItsReferencesResolve()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = OpenNewAuthor(id);

        app.FindAll("[id]").GroupBy(element => element.Id).Where(group => group.Count() > 1).Select(group => group.Key).ShouldBeEmpty();
        var panel = app.Find("dialog.fl-drawer[id^='related-panel']");
        panel.QuerySelector("[id$='-card-status']").ShouldNotBeNull();
        var references = panel.QuerySelectorAll("[for], [aria-labelledby], [aria-describedby], [aria-controls], [popovertarget]")
            .SelectMany(element => Referring.Select(element.GetAttribute).OfType<string>().SelectMany(value => value.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .ToList();
        references.ShouldNotBeEmpty();
        references.Where(reference => app.FindAll($"[id='{reference}']").Count == 0).ShouldBeEmpty();
    }

    private IRenderedComponent<AdminApp> OpenNewAuthor(Guid id)
    {
        var app = Load($"content/article/{id:D}");
        app.WaitForAssertion(() => app.FindAll("button").First(button => button.TextContent.Trim() == "New Author").Click());
        app.WaitForAssertion(() => app.Find("dialog.fl-drawer[id^='related-panel'] input"), TimeSpan.FromSeconds(3));
        return app;
    }

    private static int OpenQuestions(IRenderedComponent<AdminApp> app, string title) =>
        app.FindComponents<FlDialog>().Count(dialog => dialog.Instance.Title == title && dialog.Instance.Open);
}
