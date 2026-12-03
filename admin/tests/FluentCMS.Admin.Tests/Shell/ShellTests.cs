using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Shell;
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
        JSInterop.Invocations.Where(call => call.Identifier == "localStorage.removeItem").Select(call => call.Arguments.Single()).ShouldBe([CultureStorageInterop.Key]);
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
        Management.Count("me/access").ShouldBe(0);
        Management.Count("schema").ShouldBe(0);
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

        app.Find("main progress").GetAttribute("aria-label").ShouldBe("Loading the admin…");
        app.FindAll("main h1").ShouldBeEmpty();
        Management.Hold.SetResult();
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("FluentCMS admin"));
    }

    [Fact]
    public void AStartThatFailsOffersToTryAgain()
    {
        Management.Unavailable = true;
        var app = Load();
        app.Find("main h1").TextContent.ShouldBe("The admin could not load");

        Management.Unavailable = false;
        app.Find("main button").Click();

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("FluentCMS admin"));
    }

    [Fact]
    public void WithNobodySignedInTheLayoutShowsNoUserMenuAndCallsNoApi()
    {
        UseSignInFlow();
        Start();
        Navigation.NavigateTo("authentication/login-callback?code=x&state=y");

        var app = Render<AdminApp>();

        app.WaitForAssertion(() => app.Find("main#shell-main h1").TextContent.ShouldBe("The sign-in did not complete"));
        app.FindAll("#user-menu-button, #user-menu, nav").ShouldBeEmpty();
        Management.Requests.ShouldBeEmpty();
    }

    [Fact]
    public void TheThemeChosenBeforeIsTakenAtStart()
    {
        JSInterop.Setup<string?>("localStorage.getItem", ThemeStorageInterop.Key).SetResult("light");

        Load();

        Document.Invocations["setTheme"].ShouldAllBe(call => (string?)call.Arguments[0] == "light");
        Document.Invocations["setTheme"].ShouldNotBeEmpty();
    }

    [Fact]
    public async Task TheThemeFollowsTheSystemUntilOneIsChosenAndTheChoiceIsKeptInTheBrowser()
    {
        var app = Load();
        var theme = Services.GetRequiredService<ShellTheme>();
        Document.Invocations["setTheme"].ShouldHaveSingleItem().Arguments.ShouldBe([null]);

        await app.InvokeAsync(() => theme.ChooseAsync(FlTheme.Dark));

        app.WaitForAssertion(() => Document.Invocations["setTheme"][^1].Arguments.ShouldBe(["dark"]));
        JSInterop.VerifyInvoke("localStorage.setItem").Arguments.ShouldBe([ThemeStorageInterop.Key, "dark"]);

        await app.InvokeAsync(() => theme.ChooseAsync(null));

        app.WaitForAssertion(() => Document.Invocations["setTheme"][^1].Arguments.ShouldBe([null]));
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

        Document.Invocations["setTheme"].ShouldHaveSingleItem().Arguments.ShouldBe([null]);
    }

    // As in a private window that refuses storage: the choice applies to the page and is not kept.
    [Fact]
    public async Task AStorageThatThrowsLeavesTheThemeToThePage()
    {
        JSInterop.Setup<string?>("localStorage.getItem", ThemeStorageInterop.Key).SetException(new JSException("The storage is blocked."));
        JSInterop.SetupVoid("localStorage.setItem", _ => true).SetException(new JSException("The storage is blocked."));
        var app = Load();
        Document.Invocations["setTheme"].ShouldHaveSingleItem().Arguments.ShouldBe([null]);

        await app.InvokeAsync(() => Services.GetRequiredService<ShellTheme>().ChooseAsync(FlTheme.Dark));

        app.WaitForAssertion(() => Document.Invocations["setTheme"][^1].Arguments.ShouldBe(["dark"]));
    }

    [Fact]
    public void TheUserMenuNamesTheUserAndSignsOut()
    {
        var app = Load();
        app.Find("#user-menu-button").TextContent.Trim().ShouldBe("ada");
        var signOut = app.Find("#user-menu [role=menuitem]");
        signOut.TextContent.Trim().ShouldBe("Sign out");

        signOut.Click();

        ((SignedInTestSession)Services.GetRequiredService<FluentCMS.Admin.Authentication.IAdminSession>()).SignOuts.ShouldBe(1);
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

    // A second culture, as config.json may offer once one ships.
    private void OfferCultures() => Services.AddSingleton(new InterfaceCultureOptions { Offered = ["en", "fr"], Default = "en" });

    // The addresses the whole page was loaded again at.
    private List<string> Reloads() => [.. Services.GetRequiredService<Bunit.TestDoubles.BunitNavigationManager>().History.Where(entry => entry.Options.ForceLoad).Select(entry => entry.Uri)];

    // The cultures written to the browser's copy.
    private List<string?> CopyWrites() =>
        [.. JSInterop.Invocations.Where(call => call.Identifier == "localStorage.setItem" && Equals(call.Arguments[0], CultureStorageInterop.Key)).Select(call => call.Arguments[1] as string)];

    private IRenderedComponent<AdminApp> Load(string route = "")
    {
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Context.Status.ShouldNotBe(ShellStatus.Loading));
        return app;
    }
}
