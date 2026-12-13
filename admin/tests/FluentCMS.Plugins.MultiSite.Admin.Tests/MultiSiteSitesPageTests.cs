using System.Reflection;
using Bunit;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.MultiSite.Admin.Tests;

// The sites of the instance: the list, a create in its dialog, and a delete after the question, with their refusals.
public sealed class MultiSiteSitesPageTests : MultiSiteTestContext
{
    [Theory]
    [InlineData(typeof(MultiSiteSitesPage))]
    [InlineData(typeof(MultiSiteHostsPage))]
    public void EveryPageNeedsSitesManageForTheInstance(Type page)
    {
        var declared = page.GetCustomAttribute<AdminPageAttribute>()!;

        declared.Permission.ShouldBe("sites.manage");
        declared.InstanceOnly.ShouldBeTrue();
    }

    // As the shell's check of a half's page does, before the page is drawn.
    [Theory]
    [InlineData(typeof(MultiSiteSitesPage))]
    [InlineData(typeof(MultiSiteHostsPage))]
    public void EveryPageIsDisposedWithoutItsServices(Type page)
    {
        Should.NotThrow(() => ((IDisposable)Activator.CreateInstance(page)!).Dispose());
    }

    [Fact]
    public void TheSitesAreListedWithTheirMarksAndTheDefaultSiteHasNoDelete()
    {
        var cut = Rendered();

        var rows = cut.FindAll("tbody tr");
        rows[0].QuerySelector("th")!.TextContent.ShouldContain("Default");
        rows[0].QuerySelector("th")!.TextContent.ShouldContain("You are here");
        rows[0].TextContent.ShouldNotContain("Delete…");
        rows[0].TextContent.ShouldContain("English (en)");
        rows[1].QuerySelector("code")!.TextContent.ShouldBe("shop");
        rows[1].QuerySelector("th a")!.GetAttribute("href").ShouldBe($"multi-site/sites/{Shop:D}/hosts");
        rows[1].TextContent.ShouldContain("Delete… the site Shop");
        rows[1].TextContent.ShouldNotContain("You are here");
    }

    [Fact]
    public void ASiteIsCreatedInTheDialogAndTheToastLeadsToItsHostNames()
    {
        var cut = Rendered();

        Button(cut, "Create a site").Click();
        cut.Find("#multisite-create-name").Input("Blog");
        cut.Find("#multisite-create-slug").Input("blog");
        cut.Find("#multisite-create-locale").Input("fr");
        cut.Find("#multisite-create-form").Submit();

        cut.WaitForAssertion(() => cut.FindAll("tbody tr").Count.ShouldBe(3));
        Server.Requests.Single(request => request.Method == HttpMethod.Post).Body!.ToJsonString().ShouldBe("""{"name":"Blog","slug":"blog","defaultLocale":"fr"}""");
        Server.Requests.ShouldAllBe(request => request.NoLocale);
        Admin.SiteReads.ShouldBe(1);
        var toast = Toasts.Shown.ShouldHaveSingleItem();
        toast.Title.ShouldBe("The site Blog is created.");
        toast.ActionLabel.ShouldBe("Host names");

        cut.InvokeAsync(() => toast.OnAction.InvokeAsync());
        var created = (Guid)Server.Sites[2]["id"]!;
        Services.GetRequiredService<NavigationManager>().Uri.ShouldEndWith($"multi-site/sites/{created:D}/hosts");
    }

    [Fact]
    public void ACreateWithoutItsValuesIsNotSent()
    {
        var cut = Rendered();

        Button(cut, "Create a site").Click();
        cut.Find("#multisite-create-form").Submit();

        cut.Markup.ShouldContain("A site needs a name.");
        cut.Markup.ShouldContain("A site needs a slug.");
        cut.Markup.ShouldContain("A site needs a default locale.");
        Server.Requests.ShouldNotContain(request => request.Method == HttpMethod.Post);
    }

    [Fact]
    public void ACreateTheServerRefusesShowsTheReasonByItsFieldAndInTheSummary()
    {
        Server.Refuse = request => request.Method == HttpMethod.Post ? Problem(422, "FCMS2304", "slug") : null;
        var cut = Rendered();

        Button(cut, "Create a site").Click();
        cut.Find("#multisite-create-name").Input("Second shop");
        cut.Find("#multisite-create-slug").Input("shop");
        cut.Find("#multisite-create-locale").Input("en");
        cut.Find("#multisite-create-form").Submit();

        cut.WaitForAssertion(() => cut.Find("#multisite-create-summary").TextContent.ShouldContain("The site was not created."));
        // The library's summary takes focus, and its links move focus to their fields.
        cut.Find("#multisite-create-summary a.fl-problem-summary__link").GetAttribute("href").ShouldEndWith("#multisite-create-slug");
        cut.WaitForAssertion(() => LastFocused().ShouldBeElementReferenceTo(cut.Find("#multisite-create-summary")));
        cut.Find("#multisite-create-slug").GetAttribute("aria-invalid").ShouldBe("true");
        cut.Find("#multisite-create-form").TextContent.ShouldContain("A slug is lower case letters and digits joined by hyphens, up to 64 characters, that no other site has.");
        Admin.SiteReads.ShouldBe(0);
        Toasts.Shown.ShouldBeEmpty();
    }

    [Fact]
    public void DeletingASiteAsksFirstAndACancelSaysNothing()
    {
        var cut = Rendered();

        Button(cut, "Delete… the site Shop").Click();
        cut.Find("#multisite-delete-dialog").TextContent.ShouldContain("The site Shop (shop) is deleted");
        cut.Markup.ShouldNotContain("You are working in this site.");
        cut.FindAll("#multisite-delete-dialog button").Single(button => button.TextContent.Trim() == "Cancel").Click();
        cut.FindAll("#multisite-delete-dialog").ShouldBeEmpty();
        Server.Requests.ShouldNotContain(request => request.Method == HttpMethod.Delete);

        Button(cut, "Delete… the site Shop").Click();
        Button(cut, "Delete the site").Click();

        cut.WaitForAssertion(() => cut.FindAll("tbody tr").Count.ShouldBe(1));
        Server.Requests.ShouldContain(request => request.Method == HttpMethod.Delete && request.Path == $"sites/{Shop:D}");
        Admin.Gone.ShouldBe([Shop]);
        Toasts.Titles.ShouldBe(["The site Shop is deleted."]);
        Toasts.Shown[0].Text.ShouldBeNull();
        // The row and its button are gone, so focus goes to the heading.
        cut.WaitForAssertion(() => FocusedId().ShouldBe(ReferenceOf(cut, "heading")));
    }

    // The server's not-found of the site the path names is told from its refusal of the site the shell sends.
    [Fact]
    public void ADeleteOfASiteThatIsGoneAlreadySaysSoAndTheShellReadsItsSites()
    {
        Server.Refuse = request => request.Method == HttpMethod.Delete ? Problem(422, "FCMS2301", "site") : null;
        var cut = Rendered();

        Button(cut, "Delete… the site Shop").Click();
        Button(cut, "Delete the site").Click();

        cut.WaitForAssertion(() => Admin.Gone.ShouldBe([Shop]));
        cut.WaitForAssertion(() => cut.Find(".fl-app-shell__page > [role=alert]").TextContent.ShouldContain("The site Shop no longer exists."));
        cut.FindAll("#multisite-delete-dialog").ShouldBeEmpty();
        Toasts.Shown.ShouldBeEmpty();
    }

    [Fact]
    public void ARefusalOfTheSiteTheShellShowsIsAWarningToastAndTheShellLeavesIt()
    {
        Server.Refuse = request => request.Method == HttpMethod.Delete ? Problem(422, "FCMS2301", "X-Cms-Site") : null;
        var cut = Rendered();

        Button(cut, "Delete… the site Shop").Click();
        Button(cut, "Delete the site").Click();

        cut.WaitForAssertion(() => Admin.Gone.ShouldBe([Main]));
        var toast = Toasts.Shown.ShouldHaveSingleItem();
        toast.Title.ShouldBe("The site the admin shows no longer exists, so nothing was changed.");
        toast.Tone.ShouldBe(FlTone.Warning);
        cut.Markup.ShouldNotContain("The site Shop no longer exists.");
    }

    [Fact]
    public void ACreateRefusedForTheSiteTheShellShowsKeepsTheValues()
    {
        Server.Refuse = request => request.Method == HttpMethod.Post ? Problem(422, "FCMS2301", "X-Cms-Site") : null;
        var cut = Rendered();

        Button(cut, "Create a site").Click();
        cut.Find("#multisite-create-name").Input("Blog");
        cut.Find("#multisite-create-slug").Input("blog");
        cut.Find("#multisite-create-locale").Input("fr");
        cut.Find("#multisite-create-form").Submit();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The site the admin shows no longer exists, so nothing was changed."]));
        cut.Settle();
        cut.FindComponent<FlDialog>().Instance.Open.ShouldBeTrue();
        cut.Find("#multisite-create-name").GetAttribute("value").ShouldBe("Blog");
        cut.Find("#multisite-create-slug").GetAttribute("value").ShouldBe("blog");
    }

    // The question says that the shell moves, and the shell reads its sites before the list is read again.
    [Fact]
    public void DeletingTheSiteTheShellShowsWarnsFirstAndTheShellMovesToTheDefaultSite()
    {
        Admin.Site = FakeAdminContext.SiteOf(Shop);
        Admin.Moves = () => FakeAdminContext.SiteOf(Main);
        var cut = Rendered();

        Button(cut, "Delete… the site Shop").Click();
        cut.Find("#multisite-delete-dialog").TextContent.ShouldContain("You are working in this site. Once it is deleted, the admin moves to the default site.");
        Button(cut, "Delete the site").Click();

        cut.WaitForAssertion(() => Toasts.Shown.ShouldHaveSingleItem().Text.ShouldBe("The admin now shows the site Main."));
        Admin.Site!.Id.ShouldBe(Main);
        var delete = Server.Requests.FindIndex(request => request.Method == HttpMethod.Delete);
        Server.Requests.FindLastIndex(request => request.Method == HttpMethod.Get && request.Path == "sites").ShouldBeGreaterThan(delete);
    }

    [Fact]
    public void ADeleteTheServerRefusesForContentKeepsTheQuestionOpenWithTheReason()
    {
        Server.Refuse = request => request.Method == HttpMethod.Delete ? Problem(422, "FCMS2303", "site") : null;
        var cut = Rendered();

        Button(cut, "Delete… the site Shop").Click();
        Button(cut, "Delete the site").Click();

        cut.WaitForAssertion(() => cut.Find("#multisite-delete-dialog [role=alert]").TextContent.ShouldContain("The site Shop still has content, so it is kept. Delete its entries first."));
        cut.FindAll("tbody tr").Count.ShouldBe(2);
        Admin.SiteReads.ShouldBe(0);
        Toasts.Shown.ShouldBeEmpty();
    }

    private IRenderedComponent<MultiSiteSitesPage> Rendered()
    {
        var cut = Render<MultiSiteSitesPage>();
        cut.WaitForAssertion(() => cut.FindAll("tbody tr").Count.ShouldBe(2));
        return cut;
    }
}
