using System.Net;
using Bunit;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Shell;

// AdminContext.ReadSitesAsync, which a page calls after a change of a site or its locales (spec 4.16), so that the site
// switcher and the locale switcher follow without a reload.
public sealed class ReadSitesTests : AdminTestContext
{
    private static readonly Guid Shop = new("0193a1b2-0000-7000-8000-00000000a002");

    public ReadSitesTests() => UseNeutralResources();

    private AdminContext Context => Services.GetRequiredService<AdminContext>();

    [Fact]
    public async Task TheSiteShownTakesItsNewNameAndLocales()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        var changes = 0;
        Context.Changed += () => changes++;
        Management.Sites[0]!["name"] = "Main street";
        Management.AddLocale(MainSite, "fr", 1);
        Management.Requests.Clear();

        await app.InvokeAsync(() => Context.ReadSitesAsync());

        Context.Site!.Name.ShouldBe("Main street");
        Context.ContentLocales.ShouldBe(["en", "fr"]);
        changes.ShouldBe(1);
        // The site is not read again.
        Management.Requests[0].ShouldBe(("me/sites", null));
        Management.Requests.ShouldNotContain(request => request.Path == "schema" || request.Path == "plugins");
    }

    [Fact]
    public async Task AContentLocaleTheSiteNoLongerHasEnabledGoesBackToTheDefaultAndItsAccessIsReadAgain()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var app = Load();
        await app.InvokeAsync(() => Context.UseLocaleAsync("fr"));
        Context.ContentLocale.ShouldBe("fr");
        Management.Sites[0]!["locales"]!.AsArray()[1]!["enabled"] = false;
        Management.MetadataLocales.Clear();

        await app.InvokeAsync(() => Context.ReadSitesAsync());

        Context.ContentLocale.ShouldBe("en");
        Context.NamedLocale.ShouldBeNull();
        Context.AccessCurrent.ShouldBeTrue();
        Management.MetadataLocales.ShouldContain(("me/access", null));
    }

    [Fact]
    public async Task ANewDefaultLocaleReadsTheAccessOfTheSiteAgain()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var app = Load();
        Management.Sites[0]!["defaultLocale"] = "fr";
        Management.Requests.Clear();

        await app.InvokeAsync(() => Context.ReadSitesAsync());

        Context.ContentLocale.ShouldBe("fr");
        Management.Requests.ShouldContain(("me/access", MainSite.ToString("D")));
        Context.Status.ShouldBe(ShellStatus.Ready);
    }

    // A full storage of the tab took the switch's exception up to the page and left the shell loading (#3610).
    [Fact]
    public async Task ASwitchGoesOnWhenTheTabsStorageCannotKeepTheSite()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        Storage.Full.Add(TabStorageKeys.Site);

        await app.InvokeAsync(() => Context.SwitchSiteAsync(Shop));

        Context.Site!.Id.ShouldBe(Shop);
        Context.Status.ShouldBe(ShellStatus.Ready);
        Storage[TabStorageKeys.Site].ShouldBeNull();
    }

    // A deleted site, as the multi-site half deletes the one the shell shows.
    [Fact]
    public async Task WhenTheSiteShownIsGoneTheShellMovesToTheDefaultSite()
    {
        Management.AddSite(Shop, "Shop", "shop");
        await Storage.SetAsync(TabStorageKeys.Site, Shop.ToString("D"));
        var app = Load();
        Context.Site!.Id.ShouldBe(Shop);
        Management.Sites.RemoveAt(1);
        Management.Requests.Clear();

        await app.InvokeAsync(() => Context.ReadSitesAsync());

        Context.Site!.Id.ShouldBe(MainSite);
        Context.Status.ShouldBe(ShellStatus.Ready);
        Context.Sites.ShouldHaveSingleItem();
        Storage[TabStorageKeys.Site].ShouldBe(MainSite.ToString("D"));
        Management.Requests.ShouldContain(("me/access", MainSite.ToString("D")));
        Management.Requests.ShouldNotContain(request => request.Site == Shop.ToString("D"));
    }

    // A site the caller deleted is the one the shell shows, and the read of the sites fails: every read of that site would be
    // refused, so the shell fails without it in the switcher, and Try again takes the default site.
    [Fact]
    public async Task WhenTheSiteShownIsGoneAndTheReadFailsTheShellFailsAndItsRetryMovesToTheDefaultSite()
    {
        var third = new Guid("0193a1b2-0000-7000-8000-00000000a003");
        Management.AddSite(Shop, "Shop", "shop");
        Management.AddSite(third, "Third", "third");
        await Storage.SetAsync(TabStorageKeys.Site, Shop.ToString("D"));
        var app = Load();
        Management.Sites.RemoveAt(1);
        Management.Answer = (method, path) => path == "me/sites" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;

        await app.InvokeAsync(() => Context.ReadSitesAsync(Shop));

        Context.Status.ShouldBe(ShellStatus.Failed);
        Context.Sites.Select(site => site.Id).ShouldBe([MainSite, third]);
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("The admin could not load"));

        Management.Answer = null;
        Management.Requests.Clear();
        app.Settle();
        app.Find("main button").Click();

        app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Ready));
        Context.Site!.Id.ShouldBe(MainSite);
        Management.Requests.ShouldContain(("me/sites", null));
        Management.Requests.ShouldNotContain(request => request.Site == Shop.ToString("D"));
    }

    [Fact]
    public async Task AFailedReadAboutAnotherSiteThanTheOneShownChangesNothing()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        Management.Answer = (method, path) => path == "me/sites" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;

        await app.InvokeAsync(() => Context.ReadSitesAsync(Shop));

        Context.Status.ShouldBe(ShellStatus.Ready);
        Context.Site!.Id.ShouldBe(MainSite);
        Context.Sites.Select(site => site.Id).ShouldBe([MainSite]);
    }

    // The schema of the default locale is read without a locale, so the read before would otherwise be kept.
    [Fact]
    public async Task ANewDefaultLocaleReadsTheSchemaOfTheSiteAgain()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var app = Load();
        Management.Sites[0]!["defaultLocale"] = "fr";
        Management.MetadataLocales.Clear();

        await app.InvokeAsync(() => Context.ReadSitesAsync());

        Management.MetadataLocales.ShouldContain(("schema", null));
    }

    // The access of each enabled locale is read once per site; a locale enabled since is read too.
    [Fact]
    public async Task ALocaleEnabledSinceIsAmongTheLocalesWithContent()
    {
        Management.SetTypes(MainSite, Type("article"));
        Management.AddLocale(MainSite, "fr", 1);
        var app = Load();
        (await app.InvokeAsync(Context.LocalesWithContentAsync)).ShouldBe(["fr"]);
        Management.AddLocale(MainSite, "de", 2);

        await app.InvokeAsync(() => Context.ReadSitesAsync());

        (await app.InvokeAsync(Context.LocalesWithContentAsync)).ShouldBe(["fr", "de"]);
    }

    [Fact]
    public async Task AReadThatASwitchOvertookChangesNothing()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Management.HoldPath = path => path.EndsWith("/me/sites", StringComparison.Ordinal) ? hold.Task : null;
        Management.Sites[0]!["name"] = "Main street";
        Management.Sites.RemoveAt(1);

        var reading = app.InvokeAsync(() => Context.ReadSitesAsync());
        await app.InvokeAsync(() => Context.SwitchSiteAsync(Shop));
        hold.SetResult();
        await reading;

        Context.Site!.Id.ShouldBe(Shop);
        Context.Status.ShouldBe(ShellStatus.Ready);
        Context.Sites.Select(site => site.Name).ShouldBe(["Main", "Shop"]);
    }

    [Fact]
    public async Task AReadThatAChangeOfLocaleOvertookChangesNothing()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var app = Load();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Management.HoldPath = path => path.EndsWith("/me/sites", StringComparison.Ordinal) ? hold.Task : null;
        Management.Sites[0]!["locales"]!.AsArray()[1]!["enabled"] = false;

        var reading = app.InvokeAsync(() => Context.ReadSitesAsync());
        await app.InvokeAsync(() => Context.UseLocaleAsync("fr"));
        hold.SetResult();
        await reading;

        Context.ContentLocale.ShouldBe("fr");
        Context.ContentLocales.ShouldBe(["en", "fr"]);
    }

    [Fact]
    public async Task AReadThatFailsChangesNothing()
    {
        var app = Load();
        Management.Sites[0]!["name"] = "Main street";
        Management.Answer = (method, path) => path == "me/sites" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;

        await app.InvokeAsync(() => Context.ReadSitesAsync());

        Context.Site!.Name.ShouldBe("Main");
        Context.Status.ShouldBe(ShellStatus.Ready);
    }

    private IRenderedComponent<AdminApp> Load(string route = "")
    {
        Start();
        Services.GetRequiredService<NavigationManager>().NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Ready));
        app.Settle();
        return app;
    }
}
