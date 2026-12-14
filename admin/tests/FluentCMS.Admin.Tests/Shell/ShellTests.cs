using System.Net;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Shell;

public sealed class ShellTests : AdminTestContext
{
    private static readonly Guid Shop = new("0193a1b2-0000-7000-8000-00000000a002");

    public ShellTests() => UseNeutralResources();

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private AdminContext Context => Services.GetRequiredService<AdminContext>();

    [Fact]
    public void AfterSignInTheShellReadsTheUserItsSitesItsPreferencesAndForTheSiteTheAccessTheSchemaAndThePlugins()
    {
        Load();

        Management.Requests.ShouldBe(
            [("me", null), ("me/sites", null), ("me/preferences", null), ("me/access", Main), ("schema", Main), ("plugins", Main)],
            ignoreOrder: true);
        Context.Site!.Id.ShouldBe(MainSite);
        Context.User!.Name.ShouldBe("ada");
    }

    [Fact]
    public void TheFormatsOfThePreferencesApplyOnceTheShellHasReadThem()
    {
        Management.Preferences = new JsonObject { ["culture"] = null, ["timeZone"] = "Asia/Tokyo", ["dateFormat"] = "de-DE", ["numberFormat"] = "fr-FR" };

        Load();

        var formats = Services.GetRequiredService<FormatService>();
        formats.Culture.Name.ShouldBe("de-DE");
        formats.NumberCulture.Name.ShouldBe("fr-FR");
        formats.Date(new DateTimeOffset(2026, 11, 15, 20, 0, 0, TimeSpan.Zero)).ShouldBe("16.11.2026");
    }

    [Fact]
    public void WithoutPreferencesTheShellStartsWithTheBrowsersFormats()
    {
        Management.Answer = (method, path) => path == "me/preferences" ? new HttpResponseMessage(HttpStatusCode.Forbidden) : null;

        Load();

        Context.Status.ShouldBe(ShellStatus.Ready);
        Services.GetRequiredService<FormatService>().TimeZone.ShouldBe(TimeZoneInfo.Utc);
    }

    // A new device, or a language saved elsewhere: the start had no copy of it, so the browser keeps the saved one and the
    // app reloads once in it, the shell loading until then.
    [Fact]
    public void ASavedLanguageTheAppDidNotStartInIsKeptInTheBrowserAndReloadsTheAppOnce()
    {
        OfferCultures();
        Management.Preferences["culture"] = "fr";
        Start();
        Navigation.NavigateTo("content/article?locale=en");
        var app = Render<AdminApp>();

        app.WaitForAssertion(() => Reloads().ShouldHaveSingleItem().ShouldEndWith("content/article?locale=en"));
        Context.Status.ShouldBe(ShellStatus.Loading);
        CopyWrites().ShouldBe(["fr"]);
        Storage.Items[TabStorageKeys.CultureReload].ShouldBe("fr");
        Management.Count("me/access").ShouldBe(0);
    }

    // The start read the browser's copy, so the first paint was in the saved language already.
    [Fact]
    public void ASavedLanguageTheAppStartedInNeedsNoReload()
    {
        OfferCultures();
        UseCultureCopy("fr");
        Management.Preferences["culture"] = "fr";

        Load();

        Context.Status.ShouldBe(ShellStatus.Ready);
        Reloads().ShouldBeEmpty();
        CopyWrites().ShouldBeEmpty();
    }

    // A language no longer chosen takes the copy out, and the app goes back to the browser's.
    [Fact]
    public void ACopyOfALanguageNoLongerChosenIsTakenOutAndTheAppReloads()
    {
        OfferCultures();
        UseCultureCopy("fr");
        Start();
        Navigation.NavigateTo("");
        var app = Render<AdminApp>();

        app.WaitForAssertion(() => Reloads().ShouldHaveSingleItem());
        OnRenderer(() => JSInterop.Invocations.Where(call => call.Identifier == "localStorage.removeItem").Select(call => call.Arguments.Single()).ToList()).ShouldBe([CultureStorageInterop.Key]);
    }

    // A browser that gives back no copy would start in the browser's language each time: the tab reloads for a language once.
    [Fact]
    public async Task TheStartReloadsTheTabForALanguageOnce()
    {
        OfferCultures();
        Management.Preferences["culture"] = "fr";
        await Storage.SetAsync(TabStorageKeys.CultureReload, "fr");

        Load();

        Context.Status.ShouldBe(ShellStatus.Ready);
        Reloads().ShouldBeEmpty();
    }

    // The reload ran in the language, so a later change of it may reload the tab again.
    [Fact]
    public async Task AStartInTheLanguageOfTheReloadTakesTheGuardOfTheReloadOut()
    {
        OfferCultures();
        UseCultureCopy("fr");
        Management.Preferences["culture"] = "fr";
        await Storage.SetAsync(TabStorageKeys.CultureReload, "fr");

        Load();

        Context.Status.ShouldBe(ShellStatus.Ready);
        Storage.Items.ShouldNotContainKey(TabStorageKeys.CultureReload);
    }

    // A key or a service account has no preferences, so nothing is kept in the browser for it.
    [Fact]
    public void WithoutPreferencesTheLanguageIsTheOneTheAppStartedIn()
    {
        OfferCultures();
        UseCultureCopy("fr");
        Management.Answer = (method, path) => path == "me/preferences" ? Problem(HttpStatusCode.Forbidden, "FCMS2001") : null;

        Load();

        Context.Status.ShouldBe(ShellStatus.Ready);
        Reloads().ShouldBeEmpty();
        CopyWrites().ShouldBeEmpty();
    }

    [Fact]
    public void AUserWithNoSiteGetsThePageThatSaysSo()
    {
        Management.Sites.Clear();

        var app = Load();

        app.Find("main#shell-main h1").TextContent.ShouldBe("You have no site");
        app.FindAll("#user-menu-button").ShouldHaveSingleItem();
        app.Find(".fl-app-shell__header .fl-app-shell__brand").TextContent.Trim().ShouldBe("FluentCMS");
        app.FindAll("#admin-nav, .fl-app-shell__menu, #site-menu-button, #palette-button, .fl-breadcrumb").ShouldBeEmpty();
        Management.Count("me/access").ShouldBe(0);
        Management.Count("schema").ShouldBe(0);
    }

    [Fact]
    public void TheNavigationListsTheCollectionsAndThenTheSingletonsInSchemaOrderWithGlobalTypesMarked()
    {
        Management.SetTypes(MainSite, Type("article"), Type("site-settings", "singleton"), Type("tag", scope: "global"), Type("author", displayName: "Writers"));
        Management.Grant(MainSite, ["schema.read"]);

        var app = Load();

        Sections(app).ShouldBe(["Collections", "Singletons"]);
        Links(app).ShouldBe(["", "content/article", "content/tag", "content/author", "content/site-settings"]);
        Labels(app).ShouldBe(["Home", "Article", "Tag", "Writers", "Site settings"]);
        app.FindAll("#admin-nav .fl-navigation__badge").Select(badge => badge.TextContent).ShouldBe(["Global shared by all sites"]);
    }

    // AddFluentCmsAdmin<TResources> gives the app's resources, which name a type before the admin's resources and the schema.
    [Fact]
    public async Task TheAppsOwnResourcesNameAContentType()
    {
        Services.AddSingleton(new AdminAppResources(typeof(TeamResources)));
        Management.SetTypes(MainSite, Type("article", displayName: "Articles"), Type("author", displayName: "Writers"));
        Management.Grant(MainSite, ["schema.read"]);

        var app = Load();

        Labels(app).ShouldBe(["Home", "Stories", "Writers"]);

        // A half reads the same names through IAdminSchema, since its own resources do not hold the app's texts.
        var schema = Services.GetRequiredService<IAdminSchema>();
        var types = (await schema.GetSchemaAsync(Xunit.TestContext.Current.CancellationToken)).Types;
        types.Select(schema.TypeLabel).ShouldBe(["Stories", "Writers"]);
    }

    [Fact]
    public void ATypeTheAccessDoesNotListIsLeftOut()
    {
        Management.SetTypes(MainSite, Type("article"), Type("secret"));
        Management.Grant(MainSite, ["schema.read"]);
        Management.Access[MainSite]["types"]!.AsObject().Remove("secret");

        var app = Load();

        Links(app).ShouldBe(["", "content/article"]);
    }

    [Fact]
    public void APageOfTheMenuShowsOnlyWithItsPermissionAndWhileItsPluginIsEnabled()
    {
        Services.AddSingleton(new AdminMenu
        {
            Entries =
            [
                new("users", "Shell.Sidebar.Administration", AdminMenuSection.Administration, Permission: "users.manage"),
                new("roles", "Shell.Sidebar.Administration", AdminMenuSection.Administration, Permission: "roles.manage"),
                new("media", "Shell.Sidebar.Media", AdminMenuSection.Media, Plugin: "media"),
                new("webhooks", "Shell.Sidebar.Settings", AdminMenuSection.Settings, Plugin: "webhooks"),
                new("mcp/clients", "Shell.Sidebar.Settings", AdminMenuSection.Settings, Permission: "mcp.manage", Plugin: "mcp"),
            ],
        });
        Management.Grant(MainSite, ["schema.read", "users.manage"]);
        Management.Plugins[MainSite] = [Plugin("media", enabled: true), Plugin("webhooks", enabled: false), Plugin("mcp", enabled: true)];

        var app = Load();

        Links(app).ShouldBe(["", "media", "users"]);
        Sections(app).ShouldBe(["Media", "Manage"]);
        app.FindAll("#admin-nav summary.fl-navigation__link .fl-navigation__label").Select(group => group.TextContent).ShouldBe(["Administration"]);
    }

    // The items of a section are in the order they declare, then by their labels as the interface culture sorts them, so that
    // "Éclair" is between "alpha" and "Zeta" and not after both.
    [Fact]
    public void TheItemsOfASectionAreInTheirOrderThenByTheirLabels()
    {
        static AdminMenuEntry Item(string route, string label, int order) =>
            new(route, label, AdminMenuSection.Settings, Plugin: "notes", Item: new AdminManifestMenuItem { Type = "Notes.Page", Label = label, Route = "/" + route, Order = order });
        Services.AddSingleton(new AdminMenu { Entries = [Item("zeta", "Zeta", 0), Item("eclair", "Éclair", 0), Item("alpha", "alpha", 0), Item("first", "Yonder", -1)] });
        Management.Grant(MainSite, ["schema.read"]);
        Management.Plugins[MainSite] = [Plugin("notes", enabled: true)];

        var app = Load();

        Links(app).ShouldBe(["", "first", "alpha", "eclair", "zeta"]);
    }

    // Without the schema the navigation has no type; the start page says why.
    [Fact]
    public void AUserWithoutSchemaReadGetsANavigationWithoutTypes()
    {
        Management.SetTypes(MainSite, Type("article"));
        Management.Grant(MainSite, []);

        var app = Load();

        Links(app).ShouldBe([""]);
        Management.Count("schema").ShouldBe(0);
    }

    // A grant limited to locales: the user reads content in en and fr and stands in de, which shows none. In the place of the
    // types the navigation offers the other two, each a link to the page in it; the palette does not.
    [Fact]
    public void ALocaleWithNoContentOffersTheLocalesThatHaveSomeInTheNavigationOnly()
    {
        LimitContentToEnglishAndFrench();

        var app = Load("?locale=de");

        app.WaitForAssertion(() => Sections(app).ShouldBe(["No content in DE"]));
        app.FindAll("#admin-nav-elsewhere a.fl-navigation__link").Select(link => (
            link.QuerySelector(".fl-navigation__label")!.TextContent,
            link.QuerySelector(".fl-navigation__badge")!.TextContent,
            link.GetAttribute("hreflang"))).ShouldBe([("Switch to English", "EN", "en"), ("Switch to Français", "FR", "fr")]);
        Links(app).ShouldBe(["", "?locale=en", "?locale=fr"]);
        OnRenderer(() => app.FindComponent<FlCommandPalette>().Instance.Items.Select(item => item.Label).ToList()).ShouldBe(["Home", "Account"]);

        Navigation.NavigateTo(app.FindAll("#admin-nav-elsewhere a")[1].GetAttribute("href")!);

        app.WaitForAssertion(() => Links(app).ShouldBe(["", "content/article"]));
        Context.ContentLocale.ShouldBe("fr");
        app.FindAll("#admin-nav-elsewhere").ShouldBeEmpty();
    }

    [Fact]
    public void ALocaleWithContentOffersNoOtherAndReadsNoOtherLocalesAccess()
    {
        LimitContentToEnglishAndFrench();

        var app = Load();

        Links(app).ShouldBe(["", "content/article"]);
        app.FindAll("#admin-nav-elsewhere").ShouldBeEmpty();
        Management.Count("me/access").ShouldBe(1);
    }

    [Fact]
    public void ASiteWhoseLocalesHaveNoContentOffersNoOtherLocale()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.AddLocale(MainSite, "de", 2);
        Management.Grant(MainSite, ["schema.read"]);

        var app = Load("?locale=de");

        app.WaitForAssertion(() => Context.ContentLocale.ShouldBe("de"));
        Links(app).ShouldBe([""]);
        app.FindAll("#admin-nav-elsewhere, #admin-nav .fl-navigation__heading").ShouldBeEmpty();
    }

    [Fact]
    public void ASiteWithOneLocaleOffersNoOtherLocale()
    {
        Management.SetTypes(MainSite, Type("article"));
        Management.Grant(MainSite, ["schema.read"]);
        Management.Access[MainSite]["types"]!.AsObject().Clear();

        var app = Load();

        Links(app).ShouldBe([""]);
        app.FindAll("#admin-nav-elsewhere").ShouldBeEmpty();
        Management.Count("me/access").ShouldBe(1);
    }

    // The access lists the role's types, but without the schema the user reads none in any locale: the page says why.
    [Fact]
    public void AUserWithoutSchemaReadIsOfferedNoOtherLocale()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.AddLocale(MainSite, "de", 2);
        Management.SetTypes(MainSite, Type("article"));
        Management.Grant(MainSite, []);

        var app = Load();

        Links(app).ShouldBe([""]);
        app.FindAll("#admin-nav-elsewhere").ShouldBeEmpty();
        Management.Count("me/access").ShouldBe(1);
    }

    // The first site's read of its locales, which finds content in fr, ends after a switch to a site that stands in the same
    // locale and has fr without content: it is not shown there.
    [Fact]
    public async Task AnOfferReadForTheSiteBeforeASwitchIsNotShownInTheNext()
    {
        Management.AddSite(Shop, "Shop", "shop");
        Management.AddLocale(MainSite, "fr", 1);
        Management.AddLocale(Shop, "fr", 1);
        Management.SetTypes(MainSite, Type("article"));
        Management.SetTypes(Shop, Type("product"));
        Management.Grant(MainSite, ["schema.read"]);
        Management.Grant(Shop, ["schema.read"]);
        Management.LocaleAccess[(MainSite, "fr")] = Management.Access[MainSite].DeepClone().AsObject();
        Management.Access[MainSite]["types"]!.AsObject().Clear();
        Management.Access[Shop]["types"]!.AsObject().Clear();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = true;
        var accessReads = 0;
        Management.HoldPath = path => holding && path.EndsWith("/me/access", StringComparison.Ordinal) && Interlocked.Increment(ref accessReads) > 1 ? held.Task : null;
        var app = Load();
        app.WaitForAssertion(() => Management.Count("me/access").ShouldBe(3));
        var firstSite = app.InvokeAsync(Context.LocalesWithContentAsync);

        holding = false;
        ChooseSite(app, "Shop");
        app.WaitForAssertion(() => (Context.Site!.Id, Context.Status, Management.Count("me/access")).ShouldBe((Shop, ShellStatus.Ready, 6)));
        held.SetResult();

        (await firstSite).ShouldBe(["fr"]);
        app.Settle();
        app.FindAll("#admin-nav-elsewhere").ShouldBeEmpty();
    }

    // A change raised while the access of a new locale is read does not judge that locale by the access of the one before.
    [Fact]
    public async Task WhileTheAccessOfANewLocaleIsReadNoOtherLocaleIsOffered()
    {
        LimitContentToEnglishAndFrench();
        var app = Load("?locale=de");
        app.WaitForAssertion(() => Sections(app).ShouldBe(["No content in DE"]));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Management.HoldPath = path => path.EndsWith("/me/access", StringComparison.Ordinal) ? held.Task : null;

        Navigation.NavigateTo(app.FindAll("#admin-nav-elsewhere a")[1].GetAttribute("href")!);
        app.WaitForAssertion(() => Context.ContentLocale.ShouldBe("fr"));
        var navigation = app.FindComponent<AdminNavigation>();
        var renders = navigation.RenderCount;
        await app.InvokeAsync(Context.ReadPluginsAsync);

        navigation.WaitForState(() => navigation.RenderCount > renders);
        app.FindAll("#admin-nav-elsewhere").ShouldBeEmpty();

        held.SetResult();
        app.WaitForAssertion(() => Links(app).ShouldBe(["", "content/article"]));
    }

    // The header's menu holds every enabled locale of the site in its order, the content locale checked, and each item is the
    // page in view in that locale: a link, so that a form's unsaved guard asks, which keeps the page's path and query.
    [Fact]
    public void TheHeadersContentLocaleMenuLinksToThePageInViewInEachLocale()
    {
        LimitContentToEnglishAndFrench();

        var app = Load("account?tab=sessions");

        app.Find("#locale-menu-button").GetAttribute("aria-label").ShouldBe("Content locale: EN, English");
        app.FindAll("#locale-menu [role=menuitemradio]").Select(item => (
            item.QuerySelector(".fl-menu__text")!.ChildNodes[0].TextContent.Trim(),
            item.GetAttribute("aria-checked"),
            item.GetAttribute("hreflang"),
            Navigation.ToBaseRelativePath(Navigation.ToAbsoluteUri(item.GetAttribute("href")).ToString()))).ShouldBe(
        [
            ("English", "true", "en", "account?tab=sessions&locale=en"),
            ("Français", "false", "fr", "account?tab=sessions&locale=fr"),
            ("Deutsch", "false", "de", "account?tab=sessions&locale=de"),
        ]);

        Navigation.NavigateTo("account?tab=sessions&locale=fr");

        app.WaitForAssertion(() => app.Find("#locale-menu-button").GetAttribute("aria-label").ShouldBe("Content locale: FR, Français"));
        app.FindAll("#locale-menu [role=menuitemradio]").Select(item => item.GetAttribute("aria-checked")).ShouldBe(["false", "true", "false"]);
    }

    [Fact]
    public void ASiteWithOneLocaleHasNoContentLocaleMenu()
    {
        var app = Load();

        app.FindAll("#locale-menu-button, #locale-menu").ShouldBeEmpty();
    }

    [Fact]
    public void TheLinksToTheLocalesWithContentKeepThePathAndTheQueryOfThePage()
    {
        LimitContentToEnglishAndFrench();

        var app = Load("account?tab=sessions&locale=de");

        app.WaitForAssertion(() => Sections(app).ShouldBe(["No content in DE"]));
        Links(app).ShouldBe(["", "account?tab=sessions&locale=en", "account?tab=sessions&locale=fr"]);
    }

    // A read of the locales' access in which one locale failed is not kept: the next change reads again, and the locale
    // left out the first time is offered.
    [Fact]
    public async Task ALocaleWhoseAccessFailedToBeReadIsReadAgainAndThenOffered()
    {
        LimitContentToEnglishAndFrench();
        var failures = 1;
        Management.Respond = (request, path, body) =>
            path == "me/access" && request.Headers.TryGetValues("X-Cms-Locale", out var locales) && locales.Single() == "fr" && Interlocked.Decrement(ref failures) >= 0
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : null;

        var app = Load("?locale=de");
        app.WaitForAssertion(() => Links(app).ShouldBe(["", "?locale=en"]));

        await app.InvokeAsync(Context.ReadPluginsAsync);

        app.WaitForAssertion(() => Links(app).ShouldBe(["", "?locale=en", "?locale=fr"]));
    }

    [Fact]
    public void SwitchingSiteReadsItsAccessSchemaAndPluginsAndKeepsTheRouteWhenTheTypeIsThere()
    {
        Management.AddSite(Shop, "Shop", "shop");
        Management.SetTypes(MainSite, Type("article"), Type("author"));
        Management.SetTypes(Shop, Type("article"), Type("product"));
        Management.Grant(MainSite, ["schema.read"]);
        Management.Grant(Shop, ["schema.read"]);
        var app = Load("content/article");
        Management.Requests.Clear();

        ChooseSite(app, "Shop");

        app.WaitForAssertion(() => Links(app).ShouldBe(["", "content/article", "content/product"]));
        Management.Requests.Where(request => !request.Path.StartsWith("content/", StringComparison.Ordinal))
            .ShouldBe([("me/access", Shop.ToString("D")), ("schema", Shop.ToString("D")), ("plugins", Shop.ToString("D"))], ignoreOrder: true);
        Navigation.Uri.ShouldEndWith("/content/article");
        Storage.Items[TabStorageKeys.Site].ShouldBe(Shop.ToString("D"));
        app.FindAll("[aria-live=polite] > .fl-toast-region__announcement").Select(message => message.TextContent).ShouldContain("Showing the site Shop");
    }

    [Fact]
    public void SwitchingToASiteWithoutTheTypeOfTheRouteGoesToTheStartPage()
    {
        Management.AddSite(Shop, "Shop", "shop");
        Management.SetTypes(MainSite, Type("article"), Type("author"));
        Management.SetTypes(Shop, Type("article"));
        var app = Load("content/author/0193a1b2-0000-7000-8000-000000000009");

        ChooseSite(app, "Shop");

        app.WaitForAssertion(() => Navigation.Uri.ShouldBe(Navigation.BaseUri));
    }

    // The switch drops the page, so a switch with an unsaved form asks first, and a confirmed one gives the form up.
    [Fact]
    public void SwitchingSiteWithAnUnsavedFormAsksFirst()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        using var tracking = Services.GetRequiredService<IFormDraftStore>().Track(new UnsavedForm());

        ChooseSite(app, "Shop");

        var dialog = Dialog(app, "switch-site-dialog");
        OnRenderer(() => dialog.Instance.Open).ShouldBeTrue();
        Context.Site!.Id.ShouldBe(MainSite);

        dialog.FindAll("button").Single(button => button.TextContent.Trim() == "Switch site").Click();

        app.WaitForAssertion(() => Context.Site!.Id.ShouldBe(Shop));
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
        OnRenderer(() => Document.Invocations["closeDialog"].ToList()).Single().Arguments.ShouldBe(["shell-drawer"]);
    }

    // "Keep working" closes the question in the browser (command="close"), as Escape does; the dialog then reports it closed.
    [Fact]
    public async Task KeepingWorkingOnTheSiteQuestionLeavesTheSiteAndTheFormsAndASecondSwitchAsksAgain()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        using var tracking = Services.GetRequiredService<IFormDraftStore>().Track(new UnsavedForm());
        ChooseSite(app, "Shop");
        var dialog = Dialog(app, "switch-site-dialog");
        var keep = dialog.FindAll("footer button").Single(button => button.TextContent.Trim() == "Keep working");
        (keep.GetAttribute("command"), keep.GetAttribute("commandfor")).ShouldBe(("close", "switch-site-dialog"));

        await app.InvokeAsync(() => dialog.Instance.OpenChanged.InvokeAsync(false));

        OnRenderer(() => dialog.Instance.Open).ShouldBeFalse();
        Context.Site!.Id.ShouldBe(MainSite);
        Storage.Items.GetValueOrDefault(TabStorageKeys.Site).ShouldNotBe(Shop.ToString("D"));
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeTrue();
        OnRenderer(() => Document.Invocations.Count(call => call.Identifier == "closeDialog")).ShouldBe(0);

        ChooseSite(app, "Shop");

        OnRenderer(() => dialog.Instance.Open).ShouldBeTrue();
        Context.Site!.Id.ShouldBe(MainSite);
    }

    [Fact]
    public void SwitchingSiteWithoutUnsavedFormsClosesTheDrawer()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();

        ChooseSite(app, "Shop");

        app.WaitForAssertion(() => Context.Site!.Id.ShouldBe(Shop));
        OnRenderer(() => Document.Invocations["closeDialog"].ToList()).Single().Arguments.ShouldBe(["shell-drawer"]);
    }

    [Fact]
    public void AUserWithOneSiteSeesItNamedWithNothingToSwitch()
    {
        var app = Load();

        app.FindAll("#site-menu-button, #site-menu").ShouldBeEmpty();
        app.Find("#admin-nav .fl-navigation__switcher .fl-visually-hidden").TextContent.ShouldBe("Site: Main, 1 locale");
    }

    [Theory]
    [InlineData("", new[] { "Home" })]
    [InlineData("content/article", new[] { "Content", "Article" })]
    [InlineData("content/article/new", new[] { "Content", "Article", "New entry" })]
    [InlineData("content/article/0193a1b2-0000-7000-8000-000000000009", new[] { "Content", "Article", "Entry" })]
    [InlineData("content/site-settings", new[] { "Content", "Site settings" })]
    [InlineData("account", new[] { "Account" })]
    [InlineData("system/plugins", new[] { "System", "Plugin admin parts" })]
    [InlineData("system/plugins/more", new string[0])]
    [InlineData("content/secret", new string[0])]
    [InlineData("no/such/page", new string[0])]
    public void TheBreadcrumbsFollowTheRoute(string route, string[] expected)
    {
        Management.SetTypes(MainSite, Type("article", displayName: "Article"), Type("site-settings", "singleton"));
        Management.Grant(MainSite, ["schema.read"]);

        var app = Load(route);

        app.FindAll("header .fl-breadcrumb li").Select(item => item.TextContent.Trim()).ShouldBe(expected);
    }

    // The palette goes where the navigation goes, and starts an entry in each collection the user may create in.
    [Fact]
    public void ThePaletteHoldsTheNavigationsDestinationsAndANewEntryInEachCollectionTheUserMayCreateIn()
    {
        Management.SetTypes(MainSite, Type("article"), Type("tag"), Type("site-settings", "singleton"));
        Management.Grant(MainSite, ["schema.read"]);
        Management.Access[MainSite]["types"]!["tag"]!["create"] = false;

        var app = Load();

        var items = OnRenderer(() => app.FindComponent<FlCommandPalette>().Instance.Items.ToList());
        items.Select(item => (item.Label, item.Group)).ShouldBe(
        [
            ("Home", "Go to"), ("Article", "Go to"), ("Tag", "Go to"), ("Site settings", "Go to"), ("Account", "Go to"),
            ("New entry in Article", "New entry"),
        ]);
        items.Single(item => item.Label == "New entry in Article").Href.ShouldBe("content/article/new");
    }

    [Theory]
    [InlineData(false, "Ctrl K")]
    [InlineData(true, "⌘ K")]
    public void TheKeyCapsOfThePalettesButtonFollowThePlatform(bool apple, string caps)
    {
        Document.Setup<bool>("isApplePlatform").SetResult(apple);

        var app = Load();

        app.WaitForAssertion(() => string.Join(' ', app.FindAll("#palette-button kbd").Select(key => key.TextContent)).ShouldBe(caps));
        app.Find("#palette-button").GetAttribute("aria-keyshortcuts").ShouldBe("Control+K Meta+K");
    }

    // The theme is a group of choices in the user menu, checked as the shell's theme is.
    [Fact]
    public void TheThemeIsChosenInTheUserMenu()
    {
        var app = Load();
        Themes(app).ShouldBe([("System theme", "true"), ("Light theme", "false"), ("Dark theme", "false")]);

        MenuItem(app, "Dark theme").Click();

        app.WaitForAssertion(() => OnRenderer(() => Document.Invocations["setTheme"].ToList())[^1].Arguments.ShouldBe(["dark"]));
        Themes(app).ShouldBe([("System theme", "false"), ("Light theme", "false"), ("Dark theme", "true")]);
    }

    // With more than one interface language the user menu offers each, in itself and checked as the app is; a choice is
    // saved to the preferences and the app reloads in it.
    [Fact]
    public void AnInterfaceLanguageChosenInTheUserMenuIsSavedAndTheAppReloadsInIt()
    {
        OfferCultures();
        var app = Load("content/article?locale=en");
        Languages(app).ShouldBe([("English", "true"), ("Français", "false")]);

        MenuItem(app, "Français").Click();

        app.WaitForAssertion(() => Reloads().ShouldHaveSingleItem().ShouldEndWith("content/article?locale=en"));
        Management.Calls.ShouldContain(call => call.Method == HttpMethod.Patch && call.Path == "me/preferences" && call.Body == """{"culture":"fr"}""");
        CopyWrites().ShouldBe(["fr"]);
    }

    [Fact]
    public void AnInterfaceLanguageThatCouldNotBeSavedSaysSoInAToastAndTheAppStaysInItsLanguage()
    {
        OfferCultures();
        Management.Answer = (method, path) => method == HttpMethod.Patch && path == "me/preferences" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null;
        var app = Load();

        MenuItem(app, "Français").Click();

        app.WaitForAssertion(() => app.Find(".fl-toast--danger .fl-toast__title").TextContent.ShouldBe("The interface language could not be saved, so the admin stays in this one."));
        Reloads().ShouldBeEmpty();
        CopyWrites().ShouldBeEmpty();
    }

    [Fact]
    public void WithOneInterfaceLanguageTheUserMenuOffersNone()
    {
        var app = Load();

        Languages(app).ShouldBeEmpty();
        app.FindAll("#user-menu .fl-menu__label").Select(label => label.TextContent).ShouldNotContain("Interface language");
    }

    [Fact]
    public async Task AReloadStaysInTheSiteChosenLast()
    {
        Management.AddSite(Shop, "Shop", "shop");
        await Storage.SetAsync(TabStorageKeys.Site, Shop.ToString("D"));

        Load();

        Context.Site!.Id.ShouldBe(Shop);
        Management.Requests.ShouldContain(("me/access", Shop.ToString("D")));
    }

    [Fact]
    public async Task TheLastSwitchWinsWhenTheReadsOfAnEarlierOneAnswerLater()
    {
        var third = new Guid("0193a1b2-0000-7000-8000-00000000a003");
        Management.AddSite(Shop, "Shop", "shop");
        Management.AddSite(third, "Third", "third");
        Management.SetTypes(Shop, Type("product"));
        Management.SetTypes(third, Type("event"));
        Management.Grant(Shop, ["schema.read", "shop.manage"]);
        var app = Load();
        Management.HoldSite[Shop] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = app.InvokeAsync(() => Context.SwitchSiteAsync(Shop));
        await app.InvokeAsync(() => Context.SwitchSiteAsync(third));
        Management.HoldSite[Shop].SetResult();
        await first;

        Context.Site!.Id.ShouldBe(third);
        Context.Status.ShouldBe(ShellStatus.Ready);
        Context.Allows("shop.manage").ShouldBeFalse();
        app.WaitForAssertion(() => Links(app).ShouldBe(["", "content/event"]));
    }

    // While a switch reads the new site, the switcher stays drawn, the same component with its button and its menu, in place of
    // the skeleton of a first start: removing the control that has focus let the library's script move focus to the sidebar's
    // dialog (#3986).
    [Fact]
    public void ASwitchKeepsTheSwitcherDrawnSoItKeepsFocus()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        var switcher = app.FindComponent<SiteSwitcher>().Instance;
        Management.HoldSite[Shop] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        ChooseSite(app, "Shop");

        app.WaitForAssertion(() => (Context.Site!.Id, Context.Status).ShouldBe((Shop, ShellStatus.Loading)));
        app.FindComponent<SiteSwitcher>().Instance.ShouldBeSameAs(switcher);
        app.Find("#site-menu-button").TextContent.ShouldContain("Shop");
        app.FindAll("#site-menu [role=menuitemradio]").ShouldNotBeEmpty();
        app.FindAll(".fl-navigation__switcher .fl-skeleton").ShouldBeEmpty();

        Management.HoldSite[Shop].SetResult();
        app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Ready));
        app.FindComponent<SiteSwitcher>().Instance.ShouldBeSameAs(switcher);
        Context.SwitchingSite.ShouldBeFalse();
    }

    [Fact]
    public async Task ASwitchForgetsTheAccessOfTheSiteBeforeAndSaysSoOnceTheNewSiteIsSet()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        Context.Allows("users.manage").ShouldBeTrue();
        List<(ShellStatus Status, Guid? Site, bool Allows)> seen = [];
        Context.Changed += () => seen.Add((Context.Status, Context.Site?.Id, Context.Allows("users.manage")));
        Management.Unavailable = true;

        await app.InvokeAsync(() => Context.SwitchSiteAsync(Shop));

        seen.ShouldBe([(ShellStatus.Loading, Shop, false), (ShellStatus.Failed, Shop, false)]);
        Context.Access.Allows("users.manage").ShouldBeFalse();
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("The admin could not load"));

        Management.Unavailable = false;
        app.Settle();
        app.Find("main button").Click();

        app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Ready));
        Context.Site!.Id.ShouldBe(Shop);
        Context.Allows("users.manage").ShouldBeTrue();
    }

    [Fact]
    public void WhileTheShellReadsItShowsThatItIsLoading()
    {
        Management.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Start();

        var app = Render<AdminApp>();

        app.Find("main [role=status]").TextContent.ShouldBe("Loading the admin…");
        app.FindAll("main h1, #admin-nav a.fl-navigation__link").ShouldBeEmpty();
        Management.Hold.SetResult();
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldEndWith(", ada"));
    }

    [Fact]
    public void AStartThatFailsOffersToTryAgain()
    {
        Management.Unavailable = true;
        var app = Load();
        app.Find("main h1").TextContent.ShouldBe("The admin could not load");

        Management.Unavailable = false;
        app.Find("main button").Click();

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldEndWith(", ada"));
    }

    [Fact]
    public void WithNobodySignedInTheLayoutShowsNoUserMenuAndCallsNoApi()
    {
        UseSignInFlow();
        Start();
        Navigation.NavigateTo("authentication/login-callback?code=x&state=y");

        var app = Render<AdminApp>();

        app.WaitForAssertion(() => app.Find("main#main h1").TextContent.ShouldBe("The sign-in did not complete"));
        app.FindAll("#user-menu-button, #user-menu, nav").ShouldBeEmpty();
        Management.Requests.ShouldBeEmpty();
    }

    [Fact]
    public void ASignedOutAddressUnderAuthenticationHasTheBrandInTheShellsHeaderAndCallsNoApi()
    {
        UseSignInFlow();
        Start();
        Navigation.NavigateTo("authentication/elsewhere");

        var app = Render<AdminApp>();

        app.WaitForAssertion(() => app.Find("main#shell-main h1").TextContent.ShouldBe("Page not found"));
        var brand = app.Find(".fl-app-shell__header .fl-app-shell__brand");
        brand.TextContent.Trim().ShouldBe("FluentCMS");
        brand.GetAttribute("href").ShouldBe("");
        app.FindAll("#user-menu-button, #admin-nav").ShouldBeEmpty();
        Management.Requests.ShouldBeEmpty();
    }

    [Fact]
    public void TheThemeChosenBeforeIsTakenAtStart()
    {
        JSInterop.Setup<string?>("localStorage.getItem", ThemeStorageInterop.Key).SetResult("light");

        Load();

        OnRenderer(() => Document.Invocations["setTheme"].ToList()).ShouldAllBe(call => (string?)call.Arguments[0] == "light");
        OnRenderer(() => Document.Invocations["setTheme"].ToList()).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task TheThemeFollowsTheSystemUntilOneIsChosenAndTheChoiceIsKeptInTheBrowser()
    {
        var app = Load();
        var theme = Services.GetRequiredService<ShellTheme>();
        OnRenderer(() => Document.Invocations["setTheme"].ToList()).ShouldHaveSingleItem().Arguments.ShouldBe([null]);

        await app.InvokeAsync(() => theme.ChooseAsync(FlTheme.Dark));

        app.WaitForAssertion(() => OnRenderer(() => Document.Invocations["setTheme"].ToList())[^1].Arguments.ShouldBe(["dark"]));
        JSInterop.VerifyInvoke("localStorage.setItem").Arguments.ShouldBe([ThemeStorageInterop.Key, "dark"]);

        await app.InvokeAsync(() => theme.ChooseAsync(null));

        app.WaitForAssertion(() => OnRenderer(() => Document.Invocations["setTheme"].ToList())[^1].Arguments.ShouldBe([null]));
        JSInterop.VerifyInvoke("localStorage.removeItem").Arguments.ShouldBe([ThemeStorageInterop.Key]);
    }

    [Theory]
    [InlineData("purple")]
    [InlineData("")]
    [InlineData("Dark")]
    public void AStoredValueOtherThanLightOrDarkFollowsTheSystem(string stored)
    {
        JSInterop.Setup<string?>("localStorage.getItem", ThemeStorageInterop.Key).SetResult(stored);

        Load();

        OnRenderer(() => Document.Invocations["setTheme"].ToList()).ShouldHaveSingleItem().Arguments.ShouldBe([null]);
    }

    // As in a private window that refuses storage: the choice applies to the page and is not kept.
    [Fact]
    public async Task AStorageThatThrowsLeavesTheThemeToThePage()
    {
        JSInterop.Setup<string?>("localStorage.getItem", ThemeStorageInterop.Key).SetException(new JSException("The storage is blocked."));
        JSInterop.SetupVoid("localStorage.setItem", _ => true).SetException(new JSException("The storage is blocked."));
        var app = Load();
        OnRenderer(() => Document.Invocations["setTheme"].ToList()).ShouldHaveSingleItem().Arguments.ShouldBe([null]);

        await app.InvokeAsync(() => Services.GetRequiredService<ShellTheme>().ChooseAsync(FlTheme.Dark));

        app.WaitForAssertion(() => OnRenderer(() => Document.Invocations["setTheme"].ToList())[^1].Arguments.ShouldBe(["dark"]));
    }

    [Fact]
    public void TheUserMenuNamesTheUserAndLinksToTheAccountPage()
    {
        var app = Load();

        app.Find("#user-menu-button .fl-visually-hidden").TextContent.ShouldBe("ada. Open the user menu");
        var account = app.FindAll("#user-menu [role=menuitem]")[0];
        account.GetAttribute("href").ShouldBe("account");
        account.QuerySelector(".fl-menu__description")!.TextContent.ShouldBe("ada@example.com");
    }

    [Fact]
    public void SigningOutWithoutUnsavedFormsSignsOut()
    {
        var app = Load();

        MenuItem(app, "Sign out").Click();

        Session.SignOuts.ShouldBe(1);
    }

    [Fact]
    public void SigningOutWithAnUnsavedFormAsksFirst()
    {
        var app = Load();
        using var tracking = Services.GetRequiredService<IFormDraftStore>().Track(new UnsavedForm());

        MenuItem(app, "Sign out").Click();

        var dialog = Dialog(app, "sign-out-dialog");
        OnRenderer(() => dialog.Instance.Open).ShouldBeTrue();
        OnRenderer(() => dialog.Instance.Title).ShouldBe("Sign out with unsaved changes?");
        Session.SignOuts.ShouldBe(0);

        dialog.FindAll("footer button").Single(button => button.TextContent.Trim() == "Sign out").Click();

        Session.SignOuts.ShouldBe(1);
    }

    [Fact]
    public async Task KeepingWorkingOnTheSignOutQuestionLeavesTheSessionAndTheFormsAndASecondSignOutAsksAgain()
    {
        var app = Load();
        using var tracking = Services.GetRequiredService<IFormDraftStore>().Track(new UnsavedForm());
        MenuItem(app, "Sign out").Click();
        var dialog = Dialog(app, "sign-out-dialog");
        var keep = dialog.FindAll("footer button").Single(button => button.TextContent.Trim() == "Keep working");
        (keep.GetAttribute("command"), keep.GetAttribute("commandfor")).ShouldBe(("close", "sign-out-dialog"));

        await app.InvokeAsync(() => dialog.Instance.OpenChanged.InvokeAsync(false));

        OnRenderer(() => dialog.Instance.Open).ShouldBeFalse();
        Session.SignOuts.ShouldBe(0);
        Session.User.ShouldNotBeNull();
        Context.Site!.Id.ShouldBe(MainSite);
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeTrue();

        MenuItem(app, "Sign out").Click();

        OnRenderer(() => dialog.Instance.Open).ShouldBeTrue();
        Session.SignOuts.ShouldBe(0);
    }

    private static string Main => MainSite.ToString("D");

    [Fact]
    public void AnOverlayIsDrawnAfterThePageUntilItsHandleIsDisposed()
    {
        var app = Load();
        var overlays = Services.GetRequiredService<IAdminOverlays>();

        IDisposable shown = null!;
        app.InvokeAsync(() => shown = overlays.Show(builder => builder.AddMarkupContent(0, "<p id=\"picker\">Picker</p>")));
        app.WaitForAssertion(() => app.Find("#picker").Closest(".fl-app-shell").ShouldBeNull());

        app.InvokeAsync(() => { shown.Dispose(); shown.Dispose(); });
        app.WaitForAssertion(() => app.FindAll("#picker").ShouldBeEmpty());
    }

    [Fact]
    public void AnOverlayWithoutTheShellToDrawItFailsAtOnce() =>
        Should.Throw<InvalidOperationException>(() => new AdminOverlays().Show(builder => builder.AddMarkupContent(0, "<p>Picker</p>")));

    private SignedInTestSession Session => (SignedInTestSession)Services.GetRequiredService<FluentCMS.Admin.Authentication.IAdminSession>();

    // The routes of the navigation's links, Home's as the empty route.
    private string[] Links(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("#admin-nav a.fl-navigation__link").Select(link => Navigation.ToBaseRelativePath(Navigation.ToAbsoluteUri(link.GetAttribute("href")).ToString()))];

    private static string[] Labels(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("#admin-nav a.fl-navigation__link .fl-navigation__label").Select(label => label.TextContent)];

    private static string[] Sections(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("#admin-nav .fl-navigation__heading").Select(heading => heading.TextContent)];

    private static IElement MenuItem(IRenderedComponent<AdminApp> app, string text) =>
        app.FindAll(".fl-menu [role^=menuitem]").Single(item => item.QuerySelector(".fl-menu__text")!.ChildNodes[0].TextContent.Trim() == text);

    // The theme items as assistive technology has them: radio items with their state.
    private static (string, string?)[] Themes(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("#user-menu [role=menuitemradio]").Select(item => (item.TextContent.Trim(), item.GetAttribute("aria-checked")))];

    // The interface languages as assistive technology has them: radio items after the theme's, with their state.
    private static (string, string?)[] Languages(IRenderedComponent<AdminApp> app) => Themes(app)[3..];

    private static void ChooseSite(IRenderedComponent<AdminApp> app, string name)
    {
        app.Settle();
        app.FindAll("#site-menu [role=menuitemradio]").Single(item => item.QuerySelector(".fl-menu__text")!.ChildNodes[0].TextContent.Trim() == name).Click();
    }

    private static IRenderedComponent<FlDialog> Dialog(IRenderedComponent<AdminApp> app, string id) =>
        app.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == id);

    // A site in en, fr and de whose one type the user may read in en and fr only.
    private void LimitContentToEnglishAndFrench()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.AddLocale(MainSite, "de", 2);
        Management.SetTypes(MainSite, Type("article"));
        Management.Grant(MainSite, ["schema.read"]);
        var none = Management.Access[MainSite].DeepClone().AsObject();
        none["types"] = new JsonObject();
        Management.LocaleAccess[(MainSite, "de")] = none;
    }

    // A second culture, as config.json may offer once one ships.
    private void OfferCultures() => Services.AddSingleton(new InterfaceCultureOptions { Offered = ["en", "fr"], Default = "en" });

    // The addresses the whole page was loaded again at.
    private List<string> Reloads() => [.. Services.GetRequiredService<Bunit.TestDoubles.BunitNavigationManager>().History.Where(entry => entry.Options.ForceLoad).Select(entry => entry.Uri)];

    // The cultures written to the browser's copy.
    private List<string?> CopyWrites() =>
        OnRenderer(() => JSInterop.Invocations.Where(call => call.Identifier == "localStorage.setItem" && Equals(call.Arguments[0], CultureStorageInterop.Key)).Select(call => call.Arguments[1] as string).ToList());

    private IRenderedComponent<AdminApp> Load(string route = "")
    {
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Context.Status.ShouldNotBe(ShellStatus.Loading));
        app.Settle();
        return app;
    }

    private sealed class UnsavedForm : IUnsavedForm
    {
        public FormDraft CaptureDraft() => new(new FormDraftKey(null, "article", Guid.Empty, "en"), "\"1\"", new JsonObject());
    }
}
