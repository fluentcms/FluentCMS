using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Administration.Common;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Settings;

// The settings areas and the generated settings pages (spec 4.16, A-34; admin/design/settings*.html): the areas the caller
// may manage, the area and the scope of the route, what a save and a reset send in each scope and how their refusals show,
// Save off until a change, secrets that are sent only when typed, and an area the caller may not manage.
public sealed class SettingsPageTests : AdminTestContext
{
    private const string Typed = "typed-secret-0c1d";

    private readonly FakeSettings settings = new();

    public SettingsPageTests()
    {
        UseNeutralResources();
        Management.Respond = settings.Respond;
    }

    private IFormDraftStore Drafts => Services.GetRequiredService<IFormDraftStore>();

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    internal static JsonObject BlogSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["siteName"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 100 },
            ["articlesPerPage"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 100 },
            ["apiKey"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["maxLength"] = 512, ["writeOnly"] = true },
        },
        ["required"] = new JsonArray("siteName"),
    };

    internal static JsonObject BlogValue(string name = "My blog", int perPage = 10) => new() { ["siteName"] = name, ["articlesPerPage"] = perPage };

    [Fact]
    public void EachKindOfSchemaPropertyIsReadIntoTheFieldOfItsEditor()
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 100, ["pattern"] = "^[a-z]+$", ["description"] = "The name." },
                ["count"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 9223372036854775807 },
                ["optional"] = new JsonObject { ["type"] = new JsonArray("integer", "null") },
                ["ratio"] = new JsonObject { ["type"] = "number" },
                ["on"] = new JsonObject { ["type"] = "boolean" },
                ["provider"] = new JsonObject { ["enum"] = new JsonArray("none", "openAi", null) },
                ["kinds"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["enum"] = new JsonArray("a", "b") } },
                ["when"] = new JsonObject { ["type"] = "string", ["format"] = "date-time" },
                ["day"] = new JsonObject { ["type"] = "string", ["format"] = "date" },
                ["mail"] = new JsonObject { ["type"] = "string", ["format"] = "email" },
                ["site"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["format"] = "uri" },
                ["types"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                ["fields"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "array" } },
                ["mixed"] = new JsonObject { ["type"] = new JsonArray("string", "integer") },
                ["token"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["writeOnly"] = true },
            },
            ["required"] = new JsonArray("name"),
        };

        var fields = FluentCMS.Admin.Administration.Settings.SettingsFields.Of(schema);

        fields.Select(field => (field.Field.Name, field.Field.Type, field.Field.Multiple, field.Secret)).ShouldBe(
        [
            ("name", "text", false, false), ("count", "integer", false, false), ("optional", "integer", false, false), ("ratio", "decimal", false, false),
            ("on", "boolean", false, false), ("provider", "select", false, false), ("kinds", "select", true, false), ("when", "dateTime", false, false),
            ("day", "date", false, false), ("mail", "email", false, false), ("site", "url", false, false), ("types", "json", false, false),
            ("fields", "json", false, false), ("mixed", "json", false, false), ("token", "text", false, true),
        ]);
        var name = fields[0].Field;
        (name.Validation.Required, name.Validation.MinLength, name.Validation.MaxLength, name.Validation.Pattern, name.Display?.Help).ShouldBe((true, 1, 100, "^[a-z]+$", "The name."));
        (fields[1].Field.Validation.Minimum, fields[1].Field.Validation.Maximum, fields[1].Field.Validation.Required).ShouldBe((1m, 9223372036854775807m, false));
        fields[5].Field.Settings["options"]!.AsArray().Select(option => option!.GetValue<string>()).ShouldBe(["none", "openAi"]);
        fields[6].Field.Settings["options"]!.AsArray().Select(option => option!.GetValue<string>()).ShouldBe(["a", "b"]);
    }

    // mcp is read from the defaults, which this caller may not manage, so it has no tile.
    [Fact]
    public void TheAreasAreTilesUnderCoreAndPluginsEachLinkedToTheScopeTheCallerManages()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        settings.Areas.Add(FakeSettings.Area("branding", site: true, defaults: true));
        settings.Areas.Add(FakeSettings.Area("media", "media", site: false, defaults: true));
        settings.Areas.Add(FakeSettings.Area("ai", "ai", site: true, defaults: true));
        settings.Areas.Add(FakeSettings.Area("mcp", "mcp", site: true, defaults: false));

        var app = Open("settings");

        app.WaitForAssertion(() => app.FindAll("main .fl-card__title").Select(heading => heading.TextContent).ShouldBe(["Core", "Plugins"]));
        app.FindAll("main .fl-tile-grid__action").Select(link => (link.TextContent, link.GetAttribute("href")))
            .ShouldBe([("Blog", "settings/blog"), ("Branding", "settings/branding/defaults"), ("AI assist", "settings/ai"), ("Media", "settings/media/defaults")]);
        app.FindAll("main .fl-tile-grid__tile").Select(tile => string.Join("|", tile.QuerySelectorAll(".fl-tile-grid__meta").Select(meta => meta.TextContent))).ShouldBe(
        [
            "This site", "The defaults of the instance, which every site reads", "This site and the defaults of the instance|Plugin ai", "The defaults of the instance|Plugin media",
        ]);
    }

    // Swedish sorts É with E and Ö after Z; German formats, the invariant culture and an ordinal order would each differ.
    [Fact]
    public void TheAreasAreInTheOrderOfTheInterfaceCulture()
    {
        var (ui, formats) = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
        (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (CultureInfo.GetCultureInfo("sv-SE"), CultureInfo.GetCultureInfo("de-DE"));
        try
        {
            settings.Areas.Add(FakeSettings.Area("zon"));
            settings.Areas.Add(FakeSettings.Area("öl"));
            settings.Areas.Add(FakeSettings.Area("éte"));

            var app = Open("settings");

            app.WaitForAssertion(() => app.FindAll("main .fl-tile-grid__action").Select(link => link.TextContent).ShouldBe(["Éte", "Zon", "Öl"]));
        }
        finally
        {
            (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (ui, formats);
        }
    }

    [Fact]
    public void ASaveOfTheSiteSendsTheDocumentOverItsVersionAndTheResetAsksFirstAndSendsTheNewVersion()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        settings.Add("blog", BlogSchema(), BlogValue(), source: "default").ResetTo = BlogValue();

        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("default"));
        Badge(app).ShouldBe("Follows the defaults");
        SaveButtons(app).ShouldAllBe(button => button.HasAttribute("disabled"));
        app.FindAll("main [aria-label='More actions']").ShouldBeEmpty();

        Input(app, "Site name").Input("Shop news");
        SaveButtons(app).ShouldAllBe(button => !button.HasAttribute("disabled"));
        app.Find("main .fl-page-header__meta").TextContent.ShouldContain("Unsaved changes");
        app.Settle();
        SaveButtons(app)[0].Click();

        app.WaitForAssertion(() => Source(app).ShouldBe("site"));
        Badge(app).ShouldBe("Own values");
        Toasts(app).ShouldContain("The settings are saved.");
        SaveButtons(app).ShouldAllBe(button => button.HasAttribute("disabled"));
        var (method, path, ifMatch, body) = settings.Writes.ShouldHaveSingleItem();
        (method, path, ifMatch).ShouldBe((HttpMethod.Put, "settings/blog", "\"0\""));
        JsonNode.DeepEquals(body, BlogValue("Shop news")).ShouldBeTrue(body!.ToJsonString());

        app.Settle();
        Item(app, "Reset to the defaults…").Click();
        var dialog = app.Find("dialog#settings-reset-dialog");
        dialog.QuerySelector(".fl-dialog__title")!.TextContent.ShouldBe("Reset the settings of Blog in this site?");
        dialog.TextContent.ShouldContain("follows the defaults of the instance again");
        Button(app, "Reset").Click();

        app.WaitForAssertion(() => Source(app).ShouldBe("default"));
        settings.Writes[^1].ShouldBe((HttpMethod.Delete, "settings/blog", "\"1\"", null));
        Input(app, "Site name").GetAttribute("value").ShouldBe("My blog");
        Toasts(app).ShouldContain("The settings are reset.");
    }

    [Fact]
    public async Task CtrlSSavesAChangeAndDoesNothingWithoutOne()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        settings.Add("blog", BlogSchema(), BlogValue());
        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("default"));
        SaveButtons(app).ShouldAllBe(button => button.GetAttribute("aria-keyshortcuts") == "Control+S");

        await app.InvokeAsync(() => SaveShortcut());
        settings.Writes.ShouldBeEmpty();
        Input(app, "Site name").Input("Shop news");
        await app.InvokeAsync(() => SaveShortcut());

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The settings are saved."));
        settings.Writes.ShouldHaveSingleItem().Path.ShouldBe("settings/blog");
    }

    [Fact]
    public void TheDefaultsAreSavedAndResetAtTheirRouteAndTheScopesAreTabsForACallerWhoManagesBoth()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: true));
        settings.Add("blog", BlogSchema(), BlogValue(), source: "code");
        settings.Add("blog/defaults", BlogSchema(), BlogValue(), source: "code").ResetTo = BlogValue();

        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("code"));
        ScopeTabs(app).ShouldBe([("This site", "settings/blog", "page"), ("Instance defaults", "settings/blog/defaults", null)]);

        Navigation.NavigateTo("settings/blog/defaults");
        app.WaitForAssertion(() => ScopeTabs(app).Single(tab => tab.Current == "page").Text.ShouldBe("Instance defaults"));
        app.WaitForAssertion(() => app.Find("main [data-source]").TextContent.ShouldBe("The instance follows the code's defaults. Saving makes them the instance's own."));
        Badge(app).ShouldBe("The code's defaults");
        AreaTabs(app).ShouldBe([("Blog", "settings/blog/defaults", "page")]);
        Input(app, "Site name").Input("Everywhere");
        app.Settle();
        SaveButtons(app)[0].Click();

        app.WaitForAssertion(() => Source(app).ShouldBe("default"));
        Badge(app).ShouldBe("Set for the instance");
        settings.Writes.ShouldHaveSingleItem().Path.ShouldBe("settings/blog/defaults");

        app.Settle();
        Item(app, "Reset to the code's defaults…").Click();
        app.Find("dialog#settings-reset-dialog .fl-dialog__title").TextContent.ShouldBe("Reset the defaults of the instance of Blog?");
        Button(app, "Reset").Click();

        app.WaitForAssertion(() => Source(app).ShouldBe("code"));
        settings.Writes[^1].ShouldBe((HttpMethod.Delete, "settings/blog/defaults", "\"1\"", null));
    }

    // A read never holds a secret; one that held it anyway would not show it nor send it back.
    [Fact]
    public void ASecretIsSentOnlyWhenTypedAndForgottenOnceSaved()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        var value = BlogValue();
        value["apiKey"] = "stored-value";
        settings.Add("blog", BlogSchema(), value, source: "site", version: 4).SecretsSet = ["apiKey"];

        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("site"));
        (Input(app, "Api key").GetAttribute("value") ?? "").ShouldBeEmpty();
        Help(app, "Api key").ShouldBe("Set. A value typed here replaces it.");

        Input(app, "Site name").Input("Shop news");
        app.Settle();
        SaveButtons(app)[0].Click();
        app.WaitForAssertion(() => settings.Writes.Count.ShouldBe(1));
        settings.Writes[0].Body!.Select(property => property.Key).ShouldBe(["siteName", "articlesPerPage"]);

        Input(app, "Api key").Input(Typed);
        SaveButtons(app)[0].HasAttribute("disabled").ShouldBeFalse();
        app.Settle();
        SaveButtons(app)[0].Click();
        app.WaitForAssertion(() => settings.Writes.Count.ShouldBe(2));
        settings.Writes[1].Body!["apiKey"]!.GetValue<string>().ShouldBe(Typed);
        app.WaitForAssertion(() => SaveButtons(app)[0].HasAttribute("disabled").ShouldBeTrue());
        (Input(app, "Api key").GetAttribute("value") ?? "").ShouldBeEmpty();
        app.Markup.ShouldNotContain(Typed);
        app.Markup.ShouldNotContain("stored-value");
    }

    // A refusal is the summary of its problems and a failure an alert, in the card until the next action; a refused field is
    // a link to it.
    [Fact]
    public void ARefusedSaveNamesEachFieldWithALinkAndAFailedSaveOrAResetOverANewerVersionIsAnAlert()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        var blog = settings.Add("blog", BlogSchema(), BlogValue(), source: "site", version: 2);

        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("site"));

        settings.NextWrite = Problem(HttpStatusCode.UnprocessableEntity, "FCMS2805", "siteName");
        Input(app, "Site name").Input("Shop news");
        app.Settle();
        SaveButtons(app)[0].Click();

        app.WaitForAssertion(() => app.Find("main .fl-card .fl-problem-summary").TextContent.Trim().ShouldStartWith("The settings are not saved: some values are not valid."));
        var link = app.Find("main .fl-problem-summary a");
        link.TextContent.ShouldStartWith("Site name: ");
        link.GetAttribute("href").ShouldBe("/settings/blog#settings-field-siteName");
        Input(app, "Site name").Id.ShouldBe("settings-field-siteName");
        Input(app, "Site name").GetAttribute("aria-invalid").ShouldBe("true");

        settings.NextWrite = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        app.Settle();
        SaveButtons(app)[0].Click();
        app.WaitForAssertion(() => Alert(app).ShouldBe("The settings could not be saved."));

        settings.BeforeWrite = () => (blog.Value, blog.Version) = (BlogValue("Theirs"), 3);
        app.Settle();
        Item(app, "Reset to the defaults…").Click();
        Button(app, "Reset").Click();

        app.WaitForAssertion(() => app.Find("main .fl-alert").TextContent.Trim().ShouldBe("The settings changed since you opened them, so nothing was reset. They are shown as they are now."));
        Input(app, "Site name").GetAttribute("value").ShouldBe("Theirs");
        blog.Source.ShouldBe("site");
        settings.Writes.Select(write => write.Method).ShouldBe([HttpMethod.Put, HttpMethod.Put, HttpMethod.Delete]);
    }

    [Fact]
    public void ASaveOverAChangeMadeElsewhereShowsBothValuesAndKeepMineSavesOverTheNewerVersion()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        var blog = settings.Add("blog", BlogSchema(), BlogValue(), source: "site", version: 3);
        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("site"));

        settings.BeforeWrite = () => (blog.Value, blog.Version) = (BlogValue("Their name", 30), 4);
        Input(app, "Site name").Input("My name");
        Input(app, "Api key").Input(Typed);
        app.Settle();
        SaveButtons(app)[0].Click();

        app.WaitForAssertion(() => app.Find("dialog#settings-conflict-dialog [data-conflict='siteName']").QuerySelectorAll("dt, dd").Select(cell => cell.TextContent).ShouldBe(["Yours", "My name", "Theirs", "Their name"]));
        app.FindAll("dialog#settings-conflict-dialog [data-conflict]").Count.ShouldBe(1);
        app.Find("dialog#settings-conflict-dialog").TextContent.ShouldNotContain(Typed);

        app.Settle();
        Button(app, "Keep mine").Click();

        app.WaitForAssertion(() => settings.Writes.Count.ShouldBe(2));
        var (_, _, ifMatch, body) = settings.Writes[1];
        ifMatch.ShouldBe("\"4\"");
        JsonNode.DeepEquals(body, new JsonObject { ["siteName"] = "My name", ["articlesPerPage"] = 30, ["apiKey"] = Typed }).ShouldBeTrue(body!.ToJsonString());
        app.WaitForAssertion(() => Toasts(app).ShouldContain("The settings are saved."));
    }

    // A value typed and not yet left counts, as when Back is pressed straight from the field.
    [Fact]
    public void AValueTypedAndNotLeftAsksBeforeTheFormIsLeft()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        settings.Add("blog", BlogSchema(), BlogValue());
        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("default"));
        Input(app, "Site name").Input("Shop news");

        Navigation.NavigateTo("users");

        app.WaitForAssertion(() => OnRenderer(() => LeaveDialog(app).Instance.Open).ShouldBeTrue());
        Navigation.Uri.ShouldEndWith("/settings/blog");
    }

    [Fact]
    public void ASavedFormIsLeftWithoutAQuestion()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        settings.Add("blog", BlogSchema(), BlogValue());
        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("default"));
        Input(app, "Site name").Input("Shop news");
        app.Settle();
        Drafts.HasUnsavedForms.ShouldBeTrue();

        SaveButtons(app)[0].Click();
        app.WaitForAssertion(() => Toasts(app).ShouldContain("The settings are saved."));
        app.WaitForAssertion(() => Drafts.HasUnsavedForms.ShouldBeFalse());
        Navigation.NavigateTo("");

        app.WaitForAssertion(() => Navigation.Uri.ShouldBe(Navigation.BaseUri));
        OnRenderer(() => LeaveDialog(app).Instance.Open).ShouldBeFalse();
    }

    // The form goes with its page, as when the shell shows something else in its place.
    [Fact]
    public async Task AFormThatIsGoneIsNotTrackedAnyMore()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        settings.Add("blog", BlogSchema(), BlogValue());
        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("default"));
        Input(app, "Site name").Input("Shop news");
        app.Settle();
        Drafts.HasUnsavedForms.ShouldBeTrue();

        var form = app.FindComponent<FluentCMS.Admin.Administration.Settings.SettingsForm>().Instance;
        await app.InvokeAsync(async () => await form.DisposeAsync());

        Drafts.HasUnsavedForms.ShouldBeFalse();
    }

    // The tabs are the areas the caller manages, each to its scope; the route chooses the area, and an area read from the
    // defaults only opens them without a read of the site's values.
    [Fact]
    public void TheAreaAndTheScopeAreTheRoutesAndAnAreaReadFromTheDefaultsOnlyOpensThem()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        settings.Areas.Add(FakeSettings.Area("mcp", "mcp", site: true, defaults: true));
        settings.Add("blog", BlogSchema(), BlogValue());
        settings.Add("mcp/defaults", new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["maxClients"] = new JsonObject { ["type"] = "integer" } } }, new JsonObject { ["maxClients"] = 1000 }, source: "code");

        var app = Open("settings/blog");
        app.WaitForAssertion(() => Source(app).ShouldBe("default"));
        Heading(app).ShouldBe("Blog");
        app.Find("main .fl-page-header__meta").TextContent.ShouldBe("Core");
        AreaTabs(app).ShouldBe([("Blog", "settings/blog", "page"), ("MCP", "settings/mcp/defaults", null)]);
        app.Find("main .fl-app-shell__band--sticky > .fl-page-header + .fl-tabs:last-child [aria-label='Settings areas']").ShouldNotBeNull();
        app.FindAll("main nav[aria-label='Whose settings']").ShouldBeEmpty();

        Navigation.NavigateTo("settings/mcp");

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("settings/mcp/defaults"));
        app.WaitForAssertion(() => Source(app).ShouldBe("code"));
        Heading(app).ShouldBe("MCP");
        app.Find("main .fl-page-header__meta").TextContent.ShouldBe("Plugin mcp");
        AreaTabs(app).ShouldBe([("Blog", "settings/blog", null), ("MCP", "settings/mcp/defaults", "page")]);
        app.Find("main [data-source]").TextContent.ShouldStartWith("These are the defaults of the instance.");
        Management.Count("settings/mcp").ShouldBe(0);
    }

    // The heading that takes focus on a route change is the element that stays, while the area is read and once its form is.
    [Fact]
    public void TheHeadingOfAnAreaIsTheSameElementFromItsLoadingStateToItsForm()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        settings.Add("blog", BlogSchema(), BlogValue());
        var areas = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var values = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Management.HoldPath = path => path.EndsWith("/settings", StringComparison.Ordinal) ? areas.Task : path.EndsWith("/settings/blog", StringComparison.Ordinal) ? values.Task : null;
        var app = Open("");

        Navigation.NavigateTo("settings/blog");

        app.WaitForAssertion(() => HeadingFocuses().ShouldBe(1));
        app.FindAll("main h1").Count.ShouldBe(1);
        var header = app.FindComponent<FluentCMS.Admin.Administration.Settings.SettingsHeader>().Instance;
        areas.SetResult();
        app.WaitForAssertion(() => AreaTabs(app).Length.ShouldBe(1));
        app.FindComponent<FluentCMS.Admin.Administration.Settings.SettingsHeader>().Instance.ShouldBeSameAs(header);
        values.SetResult();
        app.WaitForAssertion(() => Source(app).ShouldBe("default"));
        app.FindComponent<FluentCMS.Admin.Administration.Settings.SettingsHeader>().Instance.ShouldBeSameAs(header);
        HeadingFocuses().ShouldBe(1);
    }

    [Fact]
    public void AScopeOrAnAreaTheCallerMayNotManageIsNotAvailableAndIsNotRead()
    {
        settings.Areas.Add(FakeSettings.Area("blog", site: true, defaults: false));
        settings.Add("blog", BlogSchema(), BlogValue());
        settings.Add("blog/defaults", BlogSchema(), BlogValue());

        var app = Open("settings/blog/defaults");

        app.WaitForAssertion(() => Heading(app).ShouldBe("Settings area not available"));
        app.Find("main").TextContent.ShouldContain("There is no such settings area, or your roles do not let you manage it here.");
        app.Find("main a.fl-button").GetAttribute("href").ShouldBe("settings");
        Management.Count("settings/blog/defaults").ShouldBe(0);

        Navigation.NavigateTo("settings/unknown");
        app.WaitForAssertion(() => Management.Count("settings").ShouldBe(2));
        app.WaitForAssertion(() => Heading(app).ShouldBe("Settings area not available"));
        Management.Count("settings/unknown").ShouldBe(0);
    }

    // The caller manages the settings of every area in the main site.
    private IRenderedComponent<AdminApp> Open(string route)
    {
        Management.Grant(MainSite, ["schema.read", "settings.blog.manage"]);
        Services.AddScoped<IAdminAssemblyLoader>(_ => new Loader());
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
        app.Settle();
        return app;
    }

    private static string? Source(IRenderedComponent<AdminApp> app) => app.FindAll("main [data-source]").SingleOrDefault()?.GetAttribute("data-source");

    private static string Heading(IRenderedComponent<AdminApp> app) => app.Find("main h1").TextContent.Trim();

    private static string Badge(IRenderedComponent<AdminApp> app) => app.Find("main .fl-page-header__heading .fl-badge").TextContent.Trim();

    private static string Alert(IRenderedComponent<AdminApp> app) => app.Find("main .fl-card [role=alert]").TextContent.Trim();

    // Save in the page header and in the bar at the foot.
    private static IReadOnlyList<IElement> SaveButtons(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("main button, .fl-app-shell__bar button").Where(button => button.TextContent.Trim() == "Save")];

    private static IElement Button(IRenderedComponent<AdminApp> app, string text) =>
        app.FindAll("button").Single(button => button.TextContent.Trim() == text);

    private static IElement Item(IRenderedComponent<AdminApp> app, string text) =>
        app.FindAll("main .fl-menu button").Single(item => item.TextContent.Trim() == text);

    private static IRenderedComponent<FlDialog> LeaveDialog(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == "unsaved-changes-dialog");

    private static IElement Input(IRenderedComponent<AdminApp> app, string label)
    {
        var found = app.FindAll("main label").Single(element => element.TextContent.Replace("*", "", StringComparison.Ordinal).Trim() == label);
        return app.Find($"#{found.GetAttribute("for")}");
    }

    private static string Help(IRenderedComponent<AdminApp> app, string label) =>
        app.Find($"#{Input(app, label).GetAttribute("aria-describedby")!.Split(' ')[0]}").TextContent.Trim();

    private Task SaveShortcut() =>
        Document.Invocations.Last(call => call.Identifier == "listenForShortcuts").Arguments[0]
            .ShouldBeOfType<DotNetObjectReference<DocumentInterop.ShortcutTarget>>().Value.RunAsync("save");

    private static (string Text, string? Href, string? Current)[] AreaTabs(IRenderedComponent<AdminApp> app) => TabsOf(app, "Settings areas");

    private static (string Text, string? Href, string? Current)[] ScopeTabs(IRenderedComponent<AdminApp> app) => TabsOf(app, "Whose settings");

    private static (string Text, string? Href, string? Current)[] TabsOf(IRenderedComponent<AdminApp> app, string label) =>
        [.. app.Find($"main [aria-label='{label}']").QuerySelectorAll("a.fl-tabs__tab").Select(tab => (tab.TextContent.Trim(), tab.GetAttribute("href"), tab.GetAttribute("aria-current")))];

    private static string[] Toasts(IRenderedComponent<AdminApp> app) => [.. app.FindAll(".fl-toast__title").Select(toast => toast.TextContent.Trim())];

    // The administration assembly is in the test's process already.
    private sealed class Loader : IAdminAssemblyLoader
    {
        public Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken) => Task.FromResult(typeof(CommonResources).Assembly);
    }
}
