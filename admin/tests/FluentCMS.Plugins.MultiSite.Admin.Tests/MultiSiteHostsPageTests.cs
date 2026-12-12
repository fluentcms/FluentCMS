using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.MultiSite.Admin.Tests;

// The host names of a site: added in a dialog, made primary, removed after the question, with the server's refusals.
public sealed class MultiSiteHostsPageTests : MultiSiteTestContext
{
    [Fact]
    public void TheHostsAreListedPrimaryFirstAndThePrimaryIsRemovedLast()
    {
        Server.AddHost(Shop, "shop.example.com");
        Server.AddHost(Shop, "www.shop.example.com");
        var cut = Rendered(2);

        cut.Find("h1").TextContent.ShouldBe("Host names of Shop");
        cut.Find(".fl-page-header__meta").TextContent.ShouldContain("Default locale English (en)");
        var items = cut.FindAll("li.fl-sortable-list__item");
        items[0].TextContent.ShouldContain("shop.example.com");
        items[0].QuerySelector(".fl-badge")!.TextContent.ShouldBe("Primary");
        items[0].QuerySelectorAll("button").ShouldBeEmpty();
        items[1].TextContent.ShouldContain("Make primary www.shop.example.com");
        items[1].TextContent.ShouldContain("Remove… www.shop.example.com");
    }

    [Fact]
    public void TheOnlyHostOfASiteCanBeRemoved()
    {
        Server.AddHost(Shop, "shop.example.com");
        var cut = Rendered(1);

        HasButton(cut, "Remove… shop.example.com").ShouldBeTrue();
        HasButton(cut, "Make primary shop.example.com").ShouldBeFalse();
    }

    [Fact]
    public void ASiteWithoutHostsSaysSoAndItsFirstHostIsThePrimary()
    {
        var cut = Render<MultiSiteHostsPage>(parameters => parameters.Add(page => page.Id, Shop));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("The site has no host name, so it is read only where a request names it."));
        cut.Settle();

        cut.Find(".fl-empty-state button").Click();

        cut.Find("#multisite-add-form").TextContent.ShouldContain("The first host name of a site is its primary host.");
        cut.FindAll("#multisite-add-primary").ShouldBeEmpty();
    }

    [Fact]
    public void AHostIsAddedInTheDialogAsThePrimaryWhenAsked()
    {
        Server.AddHost(Shop, "shop.example.com");
        var cut = Rendered(1);

        Button(cut, "Add a host name").Click();
        cut.Find("#multisite-add-host").Input("www.shop.example.com");
        cut.Find("#multisite-add-primary").Change(true);
        cut.Find("#multisite-add-form").Submit();

        cut.WaitForAssertion(() => cut.FindAll("li.fl-sortable-list__item").Count.ShouldBe(2));
        Server.Requests.Single(request => request.Method == HttpMethod.Post).Body!.ToJsonString().ShouldBe("""{"hostname":"www.shop.example.com","isPrimary":true}""");
        cut.FindAll("li.fl-sortable-list__item")[0].TextContent.ShouldContain("www.shop.example.com");
        Toasts.Titles.ShouldBe(["www.shop.example.com is added."]);
    }

    [Fact]
    public void AHostTheServerRefusesShowsTheReasonByItsField()
    {
        Server.AddHost(Shop, "shop.example.com");
        Server.Refuse = request => request.Method == HttpMethod.Post ? Problem(422, "FCMS1661", "hostname") : null;
        var cut = Rendered(1);

        Button(cut, "Add a host name").Click();
        cut.Find("#multisite-add-form").Submit();
        cut.Markup.ShouldContain("A host name is needed.");
        Server.Requests.ShouldNotContain(request => request.Method == HttpMethod.Post);

        cut.Find("#multisite-add-host").Input("*.shop.example.com");
        cut.Find("#multisite-add-form").Submit();

        cut.WaitForAssertion(() => cut.Find("#multisite-add-form [role=alert]").TextContent.ShouldContain("The host name was not added."));
        cut.Find("#multisite-add-form").TextContent.ShouldContain("A host name has no wildcard; add each name the site answers to.");
        Toasts.Shown.ShouldBeEmpty();
    }

    [Fact]
    public void AHostIsMadePrimary()
    {
        Server.AddHost(Shop, "shop.example.com");
        Server.AddHost(Shop, "www.shop.example.com");
        var cut = Rendered(2);

        Button(cut, "Make primary www.shop.example.com").Click();

        cut.WaitForAssertion(() => cut.FindAll("li.fl-sortable-list__item")[0].TextContent.ShouldContain("www.shop.example.com"));
        Server.Requests.Single(request => request.Method == HttpMethod.Patch).Path.ShouldBe($"sites/{Shop:D}/hosts/www.shop.example.com");
        Toasts.Titles.ShouldBe(["www.shop.example.com is now the primary host."]);
        // The button pressed is gone, so focus goes to the list.
        cut.WaitForAssertion(() => FocusedId().ShouldBe(ReferenceOf(cut, "list")));
    }

    [Fact]
    public void RemovingAHostAsksFirstAndACancelSendsNothing()
    {
        Server.AddHost(Shop, "shop.example.com");
        Server.AddHost(Shop, "www.shop.example.com");
        var cut = Rendered(2);

        Button(cut, "Remove… www.shop.example.com").Click();
        cut.Find("#multisite-remove-dialog").TextContent.ShouldContain("Shop no longer answers at www.shop.example.com.");
        cut.FindAll("#multisite-remove-dialog button").Single(button => button.TextContent.Trim() == "Cancel").Click();
        cut.FindAll("#multisite-remove-dialog").ShouldBeEmpty();
        Server.Requests.ShouldNotContain(request => request.Method == HttpMethod.Delete);

        Button(cut, "Remove… www.shop.example.com").Click();
        Button(cut, "Remove the host name").Click();

        cut.WaitForAssertion(() => cut.FindAll("li.fl-sortable-list__item").Count.ShouldBe(1));
        cut.FindAll("#multisite-remove-dialog").ShouldBeEmpty();
        Toasts.Titles.ShouldBe(["www.shop.example.com is removed."]);
        cut.WaitForAssertion(() => FocusedId().ShouldBe(ReferenceOf(cut, "list")));
    }

    [Fact]
    public void RemovingTheLastHostMovesFocusToTheHeading()
    {
        Server.AddHost(Shop, "shop.example.com");
        var cut = Rendered(1);

        Button(cut, "Remove… shop.example.com").Click();
        Button(cut, "Remove the host name").Click();

        cut.WaitForAssertion(() => cut.FindAll("li.fl-sortable-list__item").ShouldBeEmpty());
        cut.WaitForAssertion(() => FocusedId().ShouldBe(ReferenceOf(cut, "heading")));
    }

    [Fact]
    public void APrimaryRemovedTooEarlyIsAnAlertInTheCard()
    {
        Server.AddHost(Shop, "shop.example.com");
        var cut = Rendered(1);
        Server.AddHost(Shop, "www.shop.example.com");

        Button(cut, "Remove… shop.example.com").Click();
        Button(cut, "Remove the host name").Click();

        cut.WaitForAssertion(() => cut.Find(".fl-card [role=alert]").TextContent.ShouldContain("shop.example.com is the primary host, which is removed last. Make another host primary first."));
        cut.FindAll("li.fl-sortable-list__item").Count.ShouldBe(2);
        Toasts.Shown.ShouldBeEmpty();
    }

    [Fact]
    public void AHostGoneMeanwhileIsAWarningAndIsReadAway()
    {
        Server.AddHost(Shop, "shop.example.com");
        Server.AddHost(Shop, "www.shop.example.com");
        var cut = Rendered(2);
        Server.Hosts[Shop].RemoveAt(1);

        Button(cut, "Make primary www.shop.example.com").Click();

        cut.WaitForAssertion(() => cut.FindAll("li.fl-sortable-list__item").Count.ShouldBe(1));
        cut.Find(".fl-card .fl-alert").ClassList.ShouldContain("fl-alert--warning");
        cut.Find(".fl-card .fl-alert").TextContent.ShouldContain("The site no longer has the host name www.shop.example.com.");
    }

    [Fact]
    public void ASiteThatDoesNotExistIsNotFound()
    {
        var cut = Render<MultiSiteHostsPage>(parameters => parameters.Add(page => page.Id, Guid.NewGuid()));

        cut.WaitForAssertion(() => cut.Find("h1").TextContent.ShouldBe("The site was not found"));
        Button(cut, "All sites").GetAttribute("href").ShouldBe("multi-site/sites");
    }

    private IRenderedComponent<MultiSiteHostsPage> Rendered(int hosts)
    {
        var cut = Render<MultiSiteHostsPage>(parameters => parameters.Add(page => page.Id, Shop));
        cut.WaitForAssertion(() => cut.FindAll("li.fl-sortable-list__item").Count.ShouldBe(hosts));
        return cut;
    }
}
