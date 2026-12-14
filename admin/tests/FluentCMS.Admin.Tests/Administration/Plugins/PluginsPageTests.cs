using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Plugins;

// The switch of a plugin in a site: it acts at once and answers with a toast; a refusal turns it back and says why in the
// alert of the plugin's card (decided in slice S4).
public sealed class PluginsPageTests : PluginsTestContext
{
    [Fact]
    public void ASwitchActsAtOnceAndAnswersWithAToast()
    {
        var app = Load("plugins");
        app.WaitForAssertion(() => Switch(app, "reviews", "Enabled in Shop").HasAttribute("checked").ShouldBeTrue());
        var reads = PluginReads;

        Switch(app, "reviews", "Enabled in Shop").Change(false);

        app.WaitForAssertion(() => Toasts(app).ShouldBe(["reviews is disabled in Shop."]));
        Management.Calls.ShouldContain(call => call.Method == HttpMethod.Put && call.Path == $"plugins/reviews/sites/{Shop:D}" && call.Body == """{"enabled":false}""");
        Disabled.ShouldBe([("reviews", Shop)]);
        Switch(app, "reviews", "Enabled in Shop").HasAttribute("checked").ShouldBeFalse();
        Card(app, "reviews").QuerySelector(".fl-alert").ShouldBeNull();
        PluginReads.ShouldBe(reads);
    }

    // The shell shows the half of a plugin only where it is enabled, so a switch in the shell's site reads its plugins again.
    [Fact]
    public void ASwitchInTheShellsSiteReadsTheShellsPluginsAgainAndTurnsTheBadge()
    {
        var app = Load("plugins");
        app.WaitForAssertion(() => Card(app, "reviews").QuerySelector(".fl-card__actions")!.TextContent.Trim().ShouldBe("Enabled in this site"));
        var reads = PluginReads;

        Switch(app, "reviews", "Enabled in Main").Change(false);

        app.WaitForAssertion(() => Card(app, "reviews").QuerySelector(".fl-card__actions")!.TextContent.Trim().ShouldBe("Disabled in this site"));
        PluginReads.ShouldBe(reads + 1);
        Card(app, "reviews").TextContent.ShouldContain("Its admin pages show in a site where it is enabled.");
    }

    public static TheoryData<HttpStatusCode, string, string> Refusals => new()
    {
        { HttpStatusCode.Forbidden, "FCMS2001", "Not changed: you may no longer enable or disable plugins in Shop." },
        { HttpStatusCode.NotFound, "FCMS1551", "Not changed: the host no longer runs reviews." },
        { HttpStatusCode.NotFound, "FCMS2301", "Not changed: the site Shop no longer exists." },
        { HttpStatusCode.ServiceUnavailable, "FCMS9999", "Not changed in Shop: the server did not answer. Try again." },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void ARefusedSwitchTurnsBackAndTheAlertOfTheCardSaysWhy(HttpStatusCode status, string code, string text)
    {
        Management.Answer = (method, _) => method == HttpMethod.Put ? Problem(status, code) : null;
        var app = Load("plugins");
        app.WaitForAssertion(() => Switch(app, "reviews", "Enabled in Shop").HasAttribute("checked").ShouldBeTrue());

        Switch(app, "reviews", "Enabled in Shop").Change(false);

        app.WaitForAssertion(() => Card(app, "reviews").QuerySelector(".fl-alert").ShouldNotBeNull().TextContent.Trim().ShouldBe(text));
        Card(app, "reviews").QuerySelector(".fl-alert")!.GetAttribute("role").ShouldBe("alert");
        Switch(app, "reviews", "Enabled in Shop").HasAttribute("checked").ShouldBeTrue();
        Switch(app, "reviews", "Enabled in Shop").HasAttribute("disabled").ShouldBeFalse();
        Card(app, "search").QuerySelector(".fl-alert").ShouldBeNull();
        Toasts(app).ShouldBeEmpty();
        Disabled.ShouldBeEmpty();
    }

    [Fact]
    public void TheNextSwitchOfThePluginTakesTheAlertAway()
    {
        var refuse = true;
        Management.Answer = (method, _) => method == HttpMethod.Put && refuse ? Problem(HttpStatusCode.Forbidden, "FCMS2001") : null;
        var app = Load("plugins");
        app.WaitForAssertion(() => Switch(app, "reviews", "Enabled in Shop").HasAttribute("checked").ShouldBeTrue());
        Switch(app, "reviews", "Enabled in Shop").Change(false);
        app.WaitForAssertion(() => Card(app, "reviews").QuerySelector(".fl-alert").ShouldNotBeNull());
        refuse = false;

        Switch(app, "reviews", "Enabled in Shop").Change(false);

        app.WaitForAssertion(() => Toasts(app).ShouldBe(["reviews is disabled in Shop."]));
        Card(app, "reviews").QuerySelector(".fl-alert").ShouldBeNull();
    }

    // A page with a route parameter has no link; the others are named by their menu item, else by their address.
    [Fact]
    public void TheCardLinksThePagesOfTheHalfTheCallerMayOpen()
    {
        var app = Load("plugins");

        app.WaitForAssertion(() => Links(app).ShouldBe([("reviews", "Reviews"), ("reviews/misinjected", "The page /reviews/misinjected")]));
    }

    [Fact]
    public void AGrantLimitedToResourcesLinksNoPageThatAsksForAllOfThem()
    {
        var sample = AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));
        Services.AddSingleton(new AdminPluginCatalog(
            [sample with { Pages = [.. sample.Pages.Select(page => page.Route == "/reviews/misinjected" ? page with { AllResources = true } : page)] }], []));
        Management.Grant(MainSite, ["schema.read", "plugins.manage"]);
        Management.Access[MainSite]["limitedPermissions"] = new JsonArray("reviews.notes.manage");

        var app = Load("plugins");

        app.WaitForAssertion(() => Links(app).ShouldBe([("reviews", "Reviews")]));
    }

    private static (string?, string)[] Links(IRenderedComponent<AdminApp> app) =>
        [.. Card(app, "reviews").QuerySelectorAll("a.fl-link").Select(link => (link.GetAttribute("href"), link.TextContent.Trim()))];
}
