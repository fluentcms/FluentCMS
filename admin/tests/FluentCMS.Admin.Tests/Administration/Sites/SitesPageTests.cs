using System.Net;
using Bunit;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Sites;

// The sites page (spec 4.16; admin/design/sites.html, sites-states.html): what each change of a locale and of the site sends,
// which ones act at once and which ask first, and each refusal where the mockup says it. After a change the shell reads the
// user's sites again for the switchers.
public sealed class SitesPageTests : SitesTestContext
{
    [Fact]
    public void TheLocalesShowInTheirOrderWithTheirFallbacksAndTheSiteAsFacts()
    {
        AddLocale("fr-CA", 1, ["fr"]);
        AddLocale("fr", 2, []);
        AddLocale("de", 3, enabled: false);

        var app = Show();

        Rows(app).ShouldBe(
        [
            ["en", "Implicit fallbacks", "Default"],
            ["fr-CA", "Falls back to fr", "on"],
            ["fr", "No fallback", "on"],
            ["de", "Disabled · Implicit fallbacks", "off"],
        ]);
        Card(app, "Locales").QuerySelector(".fl-card__header .fl-badge")!.TextContent.ShouldBe("4, 3 enabled");
        Card(app, "Site").QuerySelectorAll("dd").Select(fact => fact.TextContent.Trim()).ShouldBe(["MainRename…", "main", "English (en)"]);

        // The default locale is neither disabled, made the default nor removed; a disabled locale cannot be the default.
        MenuItems(app, "English (en)").ShouldBe(["Move up", "Move down", "Change the fallbacks…"]);
        MenuItems(app, "Français (fr)").ShouldContain("Make it the default locale");
        MenuItems(app, "Deutsch (de)").ShouldBe(["Move up", "Move down", "Change the fallbacks…", "Remove…"]);
        Management.Calls.Where(call => call.Path.StartsWith("sites/", StringComparison.Ordinal)).Select(call => call.Path)
            .ShouldBe([$"sites/{MainSite:D}", $"sites/{MainSite:D}/locales"], ignoreOrder: true);
    }

    [Fact]
    public void ALocaleIsAddedInItsDialogWithItsFallbacksAndTheShellFollows()
    {
        var app = Show();

        Button(app.Find(".fl-page-header__actions"), "Add a locale").Click();
        app.Find("#add-dialog-tag").Change(" fr ");
        Choose(app, "add-dialog-fallbacks", "en");
        app.Find("#add-form").Submit();

        app.WaitForAssertion(() => Context.ContentLocales.ShouldBe(["en", "fr"]));
        Bodies(HttpMethod.Post, $"sites/{MainSite:D}/locales").ShouldBe(["""{"code":"fr","enabled":true,"fallbacks":["en"]}"""]);
        Rows(app)[1].ShouldBe(["fr", "Falls back to en", "on"]);
        OnRenderer(() => Dialog(app, "add-dialog").Instance.Open).ShouldBeFalse();
        Toasts(app).ShouldContain("fr is added.");
    }

    [Fact]
    public void AnAddedLocaleTheServerRefusesIsSaidByItsFieldInTheDialog()
    {
        AddLocale("fr", 1);
        var app = Show();
        Button(app.Find(".fl-page-header__actions"), "Add a locale").Click();

        app.Find("#add-form").Submit();
        app.WaitForAssertion(() => FieldError(app, "#add-dialog-tag").ShouldBe("A locale needs a language tag."));
        Bodies(HttpMethod.Post, $"sites/{MainSite:D}/locales").ShouldBeEmpty();

        app.Find("#add-dialog-tag").Change("fr");
        app.Find("#add-form").Submit();
        app.WaitForAssertion(() => FieldError(app, "#add-dialog-tag").ShouldBe("The site has the locale fr already."));
        Alert(Dialog(app, "add-dialog").Find("dialog")).ShouldBe("The locale was not added.");

        app.Find("#add-dialog-tag").Change("de");
        Choose(app, "add-dialog-fallbacks", "it");
        app.Find("#add-form").Submit();
        app.WaitForAssertion(() => FieldError(app, "#add-dialog-fallbacks").ShouldBe("Each fallback is another locale of the site, named once."));
        OnRenderer(() => Dialog(app, "add-dialog").Instance.Open).ShouldBeTrue();
        Context.ContentLocales.ShouldBe(["en", "fr"]);
    }

    [Fact]
    public void TheSwitchEnablesAndDisablesALocaleAtOnce()
    {
        AddLocale("fr", 1);
        var app = Show();

        Switch(app, "Français (fr)").Change(false);

        app.WaitForAssertion(() => Context.ContentLocales.ShouldBe(["en"]));
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}/locales/fr").ShouldBe(["""{"enabled":false}"""]);
        Rows(app)[1].ShouldBe(["fr", "Disabled · Implicit fallbacks", "off"]);
        Toasts(app).ShouldContain("fr is disabled.");

        Switch(app, "Français (fr)").Change(true);

        app.WaitForAssertion(() => Context.ContentLocales.ShouldBe(["en", "fr"]));
        Toasts(app).ShouldContain("fr is enabled.");
        app.FindAll("dialog[open]").ShouldBeEmpty();
    }

    [Fact]
    public void ALocaleIsMovedFromItsMenuAndByTheListAndEachLocaleIsGivenItsPlace()
    {
        AddLocale("fr", 1);
        AddLocale("de", 2);
        var app = Show();

        MenuItem(app, "Deutsch (de)", "Move up").Click();

        app.WaitForAssertion(() => Rows(app).Select(row => row[0]).ShouldBe(["en", "de", "fr"]));
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}/locales/de").ShouldBe(["""{"position":1}"""]);
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}/locales/fr").ShouldBe(["""{"position":2}"""]);
        app.WaitForAssertion(() => Context.Site!.Locales.Select(locale => locale.Code).ShouldBe(["en", "de", "fr"]));
        Toasts(app).ShouldContain("de moved up.");
        MenuItem(app, "English (en)", "Move up").HasAttribute("aria-disabled").ShouldBeTrue();

        // The list's own move, as a drop ends.
        app.Settle();
        Button(Card(app, "Locales"), "Move English (en) down").Click();

        app.WaitForAssertion(() => Rows(app).Select(row => row[0]).ShouldBe(["de", "en", "fr"]));
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}/locales/en").ShouldBe(["""{"position":1}"""]);
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}/locales/de")[^1].ShouldBe("""{"position":0}""");
        Toasts(app).ShouldContain("en moved down.");
    }

    [Fact]
    public async Task ASiteSwitchDuringAMoveStopsItAndSendsNothingToTheOtherSite()
    {
        var shop = new Guid("0193a1b2-0000-7000-8000-00000000a002");
        Management.AddSite(shop, "Shop", "shop");
        Management.Grant(shop, ["schema.read", "sites.manage"]);
        AddLocale("fr", 1);
        AddLocale("de", 2);
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith($"sites/{MainSite:D}/locales/de", StringComparison.Ordinal) ? held.Task : null;
        var app = Show();

        MenuItem(app, "Deutsch (de)", "Move up").Click();
        app.WaitForAssertion(() => Management.Calls.ShouldContain(call => call.Path == $"sites/{MainSite:D}/locales/de"));
        await app.InvokeAsync(() => Context.SwitchSiteAsync(shop));

        app.WaitForAssertion(() => Management.Cancelled.ShouldHaveSingleItem());
        app.WaitForAssertion(() => Context.Site!.Id.ShouldBe(shop));
        Management.Calls.ShouldNotContain(call => call.Method == HttpMethod.Patch && call.Path.StartsWith($"sites/{shop:D}", StringComparison.Ordinal));
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}/locales/fr").ShouldBeEmpty();
        Toasts(app).ShouldNotContain("de moved up.");
        app.Find("main h1").TextContent.ShouldBe("Sites and locales");
    }

    [Fact]
    public void ALocaleWithNoFallbackGoesBackToTheImplicitChain()
    {
        AddLocale("fr", 1, []);
        var app = Show();

        MenuItem(app, "Français (fr)", "Change the fallbacks…").Click();
        Button(Dialog(app, "fallbacks-dialog").Find("dialog"), "Save the fallbacks").HasAttribute("disabled").ShouldBeFalse();
        app.Find("#fallbacks-form").Submit();

        app.WaitForAssertion(() => Rows(app)[1][1].ShouldBe("Implicit fallbacks"));
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}/locales/fr").ShouldBe(["""{"fallbacks":null}"""]);
    }

    [Fact]
    public void ALocaleIsMadeTheDefaultFromItsMenuAtOnce()
    {
        AddLocale("fr", 1);
        var app = Show();

        MenuItem(app, "Français (fr)", "Make it the default locale").Click();

        app.WaitForAssertion(() => Context.Site!.DefaultLocale.ShouldBe("fr"));
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}").ShouldBe(["""{"defaultLocale":"fr"}"""]);
        Toasts(app).ShouldContain("The site is saved.Français (fr) is the default locale.");
        Rows(app).Select(row => row[2]).ShouldBe(["on", "Default"]);
        Card(app, "Site").QuerySelectorAll("dd")[2].TextContent.ShouldBe("Français (fr)");
    }

    [Fact]
    public void ADefaultTheServerRefusesIsAnAlertInTheLocalesCard()
    {
        AddLocale("fr", 1);
        Management.Answer = (method, path) => method == HttpMethod.Patch && path == $"sites/{MainSite:D}" ? Problem(HttpStatusCode.UnprocessableEntity, "FCMS2312", "defaultLocale") : null;
        var app = Show();

        MenuItem(app, "Français (fr)", "Make it the default locale").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Locales")).ShouldBe("The site was not saved.The default locale must be one the site has enabled."));
        Context.Site!.DefaultLocale.ShouldBe("en");
    }

    [Fact]
    public void TheFallbacksAreChosenInTheirDialogAndNoneIsTheImplicitChain()
    {
        AddLocale("fr", 1);
        AddLocale("fr-CA", 2);
        var app = Show();

        MenuItem(app, "Français (Canada) (fr-CA)", "Change the fallbacks…").Click();
        Button(Dialog(app, "fallbacks-dialog").Find("dialog"), "Save the fallbacks").HasAttribute("disabled").ShouldBeTrue();
        Choose(app, "fallbacks-dialog-chain", "fr", "en");
        app.Find("#fallbacks-form").Submit();

        app.WaitForAssertion(() => Rows(app)[2][1].ShouldBe("Falls back to fr, en"));
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}/locales/fr-CA").ShouldBe(["""{"fallbacks":["fr","en"]}"""]);
        Toasts(app).ShouldContain("The fallbacks of fr-CA are saved.");
        OnRenderer(() => Dialog(app, "fallbacks-dialog").Instance.Open).ShouldBeFalse();

        app.Settle();
        MenuItem(app, "Français (Canada) (fr-CA)", "Change the fallbacks…").Click();
        Choose(app, "fallbacks-dialog-chain");
        app.Find("#fallbacks-form").Submit();

        app.WaitForAssertion(() => Rows(app)[2][1].ShouldBe("Implicit fallbacks"));
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}/locales/fr-CA")[^1].ShouldBe("""{"fallbacks":null}""");
    }

    [Fact]
    public void AFallbackTheServerRefusesStaysInTheDialog()
    {
        AddLocale("fr", 1);
        Management.Answer = (method, path) => method == HttpMethod.Patch && path == $"sites/{MainSite:D}/locales/fr" ? Problem(HttpStatusCode.UnprocessableEntity, "FCMS2312", "fallbacks") : null;
        var app = Show();

        MenuItem(app, "Français (fr)", "Change the fallbacks…").Click();
        Choose(app, "fallbacks-dialog-chain", "en");
        app.Find("#fallbacks-form").Submit();

        app.WaitForAssertion(() => FieldError(app, "#fallbacks-dialog-chain").ShouldBe("Each fallback is another locale of the site, named once."));
        Alert(Dialog(app, "fallbacks-dialog").Find("dialog")).ShouldBe("The locale was not changed.");
        OnRenderer(() => Dialog(app, "fallbacks-dialog").Instance.Open).ShouldBeTrue();
    }

    [Fact]
    public void ALocaleIsRemovedOnlyAfterTheQuestion()
    {
        AddLocale("fr", 1);
        var app = Show();

        MenuItem(app, "Français (fr)", "Remove…").Click();

        OnRenderer(() => Dialog(app, "remove-dialog").Instance.Title).ShouldBe("Remove the locale Français (fr)?");
        Bodies(HttpMethod.Delete, $"sites/{MainSite:D}/locales/fr").ShouldBeEmpty();
        Button(Dialog(app, "remove-dialog").Find("dialog"), "Remove").Click();

        app.WaitForAssertion(() => Rows(app).Select(row => row[0]).ShouldBe(["en"]));
        Bodies(HttpMethod.Delete, $"sites/{MainSite:D}/locales/fr").ShouldHaveSingleItem();
        Toasts(app).ShouldContain("fr is removed.");
        app.WaitForAssertion(() => Context.Site!.Locales.Select(locale => locale.Code).ShouldBe(["en"]));
    }

    [Fact]
    public void ARemovalTheServerRefusesSaysWhyAndMarksTheLocalesThatKeepIt()
    {
        AddLocale("fr", 1, []);
        AddLocale("fr-CA", 2, ["fr"]);
        AddLocale("de", 3);
        WithEntries.Add("de");
        var app = Show();
        var reads = Management.Count("me/sites");

        MenuItem(app, "Deutsch (de)", "Remove…").Click();
        Button(Dialog(app, "remove-dialog").Find("dialog"), "Remove").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Locales")).ShouldBe("The locale was not changed.The site has entries in de, so it stays. Disable it instead, or delete its entries first."));
        app.FindAll("dialog[open]").ShouldBeEmpty();

        app.Settle();
        MenuItem(app, "Français (fr)", "Remove…").Click();
        Button(Dialog(app, "remove-dialog").Find("dialog"), "Remove").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Locales")).ShouldBe("The locale was not changed.fr stays, since fr-CA names it as a fallback. Take fr out of the fallbacks of fr-CA first."));
        Rows(app)[2][1].ShouldBe("Falls back to fr · Keeps fr from being removed");
        Rows(app).Length.ShouldBe(4);
        Management.Count("me/sites").ShouldBe(reads);
    }

    [Fact]
    public void TheSiteIsRenamedInItsDialogAndTheSwitcherFollows()
    {
        var app = Show();

        Button(Card(app, "Site"), "Rename…").Click();
        Button(Dialog(app, "rename-dialog").Find("dialog"), "Save").HasAttribute("disabled").ShouldBeTrue();
        app.Find("#rename-dialog-name").Input(" ");
        Button(Dialog(app, "rename-dialog").Find("dialog"), "Save").HasAttribute("disabled").ShouldBeFalse();
        app.Find("#rename-form").Submit();
        FieldError(app, "#rename-dialog-name").ShouldBe("A site needs a name.");

        app.Find("#rename-dialog-name").Input("Main street ");
        app.Find("#rename-form").Submit();

        app.WaitForAssertion(() => Context.Site!.Name.ShouldBe("Main street"));
        Bodies(HttpMethod.Patch, $"sites/{MainSite:D}").ShouldBe(["""{"name":"Main street"}"""]);
        Toasts(app).ShouldContain("The site is saved.");
        OnRenderer(() => Dialog(app, "rename-dialog").Instance.Open).ShouldBeFalse();
        Card(app, "Site").QuerySelectorAll("dd")[0].TextContent.ShouldStartWith("Main street");
    }

    [Fact]
    public void ANameTheServerRefusesIsSaidInTheDialog()
    {
        Management.Answer = (method, path) => method == HttpMethod.Patch && path == $"sites/{MainSite:D}" ? Problem(HttpStatusCode.UnprocessableEntity, "FCMS2304", "name") : null;
        var app = Show();

        Button(Card(app, "Site"), "Rename…").Click();
        app.Find("#rename-dialog-name").Input("Main street");
        app.Find("#rename-form").Submit();

        app.WaitForAssertion(() => FieldError(app, "#rename-dialog-name").ShouldBe("A name has 1 to 128 characters."));
        Alert(Dialog(app, "rename-dialog").Find("dialog")).ShouldBe("The site was not saved.");
        OnRenderer(() => Dialog(app, "rename-dialog").Instance.Open).ShouldBeTrue();
    }

    [Fact]
    public void AFailedReadIsTriedAgain()
    {
        Management.Answer = (method, path) => path == $"sites/{MainSite:D}/locales" ? Problem(HttpStatusCode.InternalServerError, "FCMS0001") : null;
        var app = Load();
        app.WaitForAssertion(() => app.Find("[role=alert] .fl-empty-state__title").TextContent.ShouldBe("The site could not be read."));

        Management.Answer = null;
        app.Settle();
        Button(app.Find("main"), "Try again").Click();

        app.WaitForAssertion(() => Rows(app).Length.ShouldBe(1));
    }

    [Fact]
    public void WithoutSitesManageThePageIsNoAccessAndReadsNothing()
    {
        Management.Grant(MainSite, ["schema.read"]);

        var app = Load();

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("No access"));
        Management.Calls.ShouldNotContain(call => call.Path.StartsWith("sites/", StringComparison.Ordinal));
    }
}
