using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Dashboard;

// The widgets of the home page, with the sample half as the app's admin half under manifests of the test's own: those the
// user may see, by their order, then by plugin name and then in the order of the manifest, each placed by its size and loading its half when it
// shows, and each failing on its own. The site has no content type, so the widgets are the page's only cards.
public sealed class DashboardWidgetTests : AdminTestContext
{
    private const string Permission = "reviews.notes.manage";
    private const string Sample = "FluentCMS.Admin.Plugins.Sample.";

    private static readonly Guid Shop = new("0193a1b2-0000-7000-8000-00000000a002");

    private readonly CountingLoader loader = new();

    private static AdminPluginManifest Reviews => AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    [Fact]
    public void TheWidgetsShowByPluginNameThenInTheOrderOfTheManifestEachInThePlaceOfItsSize()
    {
        var reviews = Reviews with
        {
            Widgets =
            [
                Widget("LatestReviewsWidget", WidgetSize.Small, Permission, "editor"),
                Widget("ReviewsSettingsPage", WidgetSize.Wide),
                Widget("ReviewPage", WidgetSize.Medium),
            ],
        };
        var alpha = Half("alpha", Widget("ReviewsSettingsPage", WidgetSize.Medium));
        HoldRole("editor", siteId: null);

        var app = Load([reviews, alpha], enabled: ["reviews", "alpha"]);

        app.WaitForAssertion(() => Headings(app, "main").ShouldBe(["Moderation", "Widget of alpha unavailable", "Review", "Latest reviews"]));
        Headings(app, "main .fl-columns__main").ShouldBe(["Widget of alpha unavailable", "Review"]);
        Headings(app, "main .fl-columns__side").ShouldBe(["Latest reviews"]);
        app.FindAll("main .fl-columns ~ .fl-card, main .fl-columns .fl-card").Count.ShouldBe(3);
        loader.Loads.ShouldBe(["FluentCMS.Admin.Plugins.Sample", "FluentCMS.Admin.Plugins.Sample"], ignoreOrder: true);
        app.FindAll("main .fl-empty-state").ShouldBeEmpty();
    }

    [Fact]
    public void AWidgetWithAnOrderStandsByItAndThoseWithNoneByPluginName()
    {
        var reviews = Half(
            "reviews",
            Widget("LatestReviewsWidget", WidgetSize.Small) with { Order = 10 },
            Widget("ReviewsSettingsPage", WidgetSize.Small),
            Widget("ReviewPage", WidgetSize.Small) with { Order = -100 });

        var app = Load([reviews, Half("alpha", Widget("ReviewsSettingsPage", WidgetSize.Small))], enabled: ["reviews", "alpha"]);

        app.WaitForAssertion(() => Headings(app, "main").ShouldBe(["Review", "Widget of alpha unavailable", "Moderation", "Latest reviews"]));
    }

    [Fact]
    public void AWidgetOfADisabledPluginIsAbsentAndItsHalfIsNotLoaded()
    {
        var app = Load([Half("reviews", Widget("ReviewsSettingsPage", WidgetSize.Small))], enabled: []);

        app.Find("main .fl-empty-state__title").TextContent.ShouldBe("There is nothing to show you in this site yet.");
        Headings(app, "main").ShouldBeEmpty();
        loader.Loads.ShouldBeEmpty();
    }

    [Fact]
    public void AWidgetIsAbsentWithoutItsPermissionOrWithItsRoleInAnotherSiteOnly()
    {
        Management.Roles.Add(Role("editor", Shop));
        var widgets = new[] { Widget("ReviewsSettingsPage", WidgetSize.Small, Permission), Widget("ReviewPage", WidgetSize.Small, role: "Editor") };

        var app = Load([Half("reviews", widgets)], enabled: ["reviews"], permitted: false);

        Headings(app, "main").ShouldBeEmpty();
        loader.Loads.ShouldBeEmpty();
    }

    [Fact]
    public void APermissionHeldForSomeResourcesOnlyShowsTheWidgetThatAsksForIt()
    {
        var app = Load([Half("reviews", Widget("ReviewsSettingsPage", WidgetSize.Small, Permission))], enabled: ["reviews"], permitted: false, limited: [Permission]);

        app.WaitForAssertion(() => Headings(app, "main").ShouldBe(["Moderation"]));
    }

    [Fact]
    public void TheHalfLoadsOnlyWhenTheHomePageShowsItsWidget()
    {
        var app = Load([Half("reviews", Widget("ReviewsSettingsPage", WidgetSize.Small))], enabled: ["reviews"], route: "system/plugins");
        loader.Loads.ShouldBeEmpty();

        Navigation.NavigateTo("");

        app.WaitForAssertion(() => Headings(app, "main").ShouldBe(["Moderation"]));
        loader.Loads.Count.ShouldBe(1);
    }

    [Fact]
    public void AWidgetThatFailsShowsItsFailedCardAndTheOthersRender()
    {
        var reviews = Half(
            "reviews",
            Widget("ThrowingWidget", WidgetSize.Small),
            Widget("NoSuchWidget", WidgetSize.Small),
            Widget("MisinjectedWidget", WidgetSize.Small),
            Widget("ThrowingConstructorWidget", WidgetSize.Small),
            Widget("SetterlessWidget", WidgetSize.Small),
            Widget("ConstructedWidget", WidgetSize.Small),
            Widget("ReviewsSettingsPage", WidgetSize.Small));

        var app = Load([reviews, Half("broken", Widget("ReviewsSettingsPage", WidgetSize.Small))], enabled: ["reviews", "broken"]);

        var unavailable = "Widget of reviews unavailable";
        app.WaitForAssertion(() => Headings(app, "main").ShouldBe(
            ["Widget of broken unavailable", unavailable, unavailable, unavailable, unavailable, unavailable, "Constructed", "Moderation"]));
        app.FindAll("main .fl-alert--danger").Select(alert => alert.TextContent.Trim()).ShouldContain("A widget of the plugin broken could not be shown.");
    }

    [Fact]
    public async Task ASiteSwitchShowsTheWidgetsOfTheNewSite()
    {
        Management.AddSite(Shop, "Shop", "shop");
        Management.Grant(Shop, ["schema.read", Permission]);
        Management.Plugins[Shop] = [Plugin("reviews", enabled: false)];
        var app = Load([Half("reviews", Widget("ReviewsSettingsPage", WidgetSize.Small))], enabled: ["reviews"]);
        app.WaitForAssertion(() => Headings(app, "main").ShouldBe(["Moderation"]));

        await app.InvokeAsync(() => Services.GetRequiredService<AdminContext>().SwitchSiteAsync(Shop));

        app.WaitForAssertion(() => app.Find("main .fl-empty-state__title").TextContent.ShouldBe("There is nothing to show you in this site yet."));
        app.Find("main .fl-page-header__subtitle").TextContent.ShouldEndWith(" · Shop");
    }

    private static string[] Headings(IRenderedComponent<AdminApp> app, string scope) =>
        [.. app.FindAll($"{scope} h2").Select(heading => heading.TextContent)];

    private static AdminManifestWidget Widget(string type, WidgetSize size, string? permission = null, string? role = null) =>
        new() { Type = Sample + type, Title = "Reviews.Widget.Title", Size = size, Permission = permission, Role = role };

    // A half of the sample's assembly; one of a name other than reviews fails to load, since the assembly names that plugin.
    private static AdminPluginManifest Half(string name, params AdminManifestWidget[] widgets) =>
        Reviews with { Name = name, Pages = [], MenuItems = [], Widgets = widgets };

    private static JsonObject Role(string name, Guid? site) => new() { ["id"] = Guid.NewGuid(), ["name"] = name, ["siteId"] = site };

    private void HoldRole(string name, Guid? siteId) => Management.Roles.Add(Role(name, siteId));

    private IRenderedComponent<AdminApp> Load(AdminPluginManifest[] halves, string[] enabled, string route = "", bool permitted = true, string[]? limited = null)
    {
        UseNeutralResources();
        Services.AddSingleton(new AdminPluginCatalog(halves, []));
        Services.AddScoped<IAdminAssemblyLoader>(_ => loader);
        Management.Grant(MainSite, permitted ? ["schema.read", Permission] : ["schema.read"]);
        Management.Access[MainSite]["limitedPermissions"] = new JsonArray([.. (limited ?? []).Select(name => (JsonNode)name)]);
        Management.Plugins[MainSite] = [.. halves.Select(half => (JsonNode)Plugin(half.Name, enabled.Contains(half.Name)))];
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
        app.Settle();
        return app;
    }

    // Every half here is of the sample's assembly, already in the process, so a load only counts.
    private sealed class CountingLoader : IAdminAssemblyLoader
    {
        public List<string> Loads { get; } = [];

        public async Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken)
        {
            Loads.Add(assemblyName);
            await Task.Yield();
            return typeof(ReviewsAdminPlugin).Assembly;
        }
    }
}
