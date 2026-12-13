using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Administration.Common;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration;

// Core's administration pages (spec 2.6, 4.15): the route of each area behind one declaration, for the instance where the
// area is instance-only, and their assembly loaded on the first visit of a route the user may open, with the area's entry in
// the navigation. The assembly holds no page while the areas are rebuilt (#3743), so the cases that show one are checked
// again with them.
public sealed class AdministrationGateTests : AdminTestContext
{
    // A permission that opens each area, for the instance, as a Super Admin holds them.
    private static readonly string[] Everything =
        [.. AdministrationAreas.All.Select(area => area.Permission.Replace("*", "media", StringComparison.Ordinal))];

    private static readonly Assembly Administration = typeof(CommonResources).Assembly;

    public AdministrationGateTests() => UseNeutralResources();

    private AdministrationLoader Loader { get; } = new();

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private AdminContext Context => Services.GetRequiredService<AdminContext>();

    // Each area with a permission that opens it, and whether it needs it for the instance.
    public static TheoryData<string, string, bool> Areas => new()
    {
        { "users", "users.manage", true },
        { "roles", "roles.manage", false },
        { "api-keys", "apikeys.manage", false },
        { "members", "members.manage", true },
        { "plugins", "plugins.manage", false },
        { "jobs", "jobs.manage", true },
        { "system/diagnostics", "system.read", true },
        { "settings", "settings.media.manage", false },
        { "sites", "sites.manage", false },
    };

    [Fact]
    public void TheDeclarationHoldsTheAreasOfTheTheory() =>
        AdministrationAreas.All.Select(area => (area.Route, area.InstanceOnly)).ShouldBe(
            [("users", true), ("roles", false), ("api-keys", false), ("members", true), ("plugins", false), ("jobs", true), ("system/diagnostics", true), ("settings", false), ("sites", false)]);

    [Theory]
    [MemberData(nameof(Areas))]
    public void WithoutItsPermissionAnAreaHasNoEntryAndItsRouteAnswersNoAccessWithoutLoadingTheAssembly(string route, string permission, bool instanceOnly)
    {
        // Every permission but the area's, in the site and for the instance.
        var others = Everything.Where(name => name != permission).ToArray();
        Grant(others, others);

        var app = Load(route);

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Links(app).ShouldBe(["", .. AdministrationAreas.All.Select(area => area.Route).Where(other => other != route)]);
        Loader.Loads.ShouldBe(0);
        AdministrationAreas.OfRoute(route)!.InstanceOnly.ShouldBe(instanceOnly);
    }

    [Fact]
    public void ASuperAdminSeesEveryEntryInItsSectionInTheOrderOfTheDeclaration()
    {
        Grant([], Everything);

        var app = Load();

        Links(app).ShouldBe(["", "users", "roles", "api-keys", "members", "plugins", "jobs", "system/diagnostics", "settings", "sites"]);
        app.FindAll("#admin-nav summary.fl-navigation__link .fl-navigation__label").Select(group => group.TextContent).ShouldBe(["Administration", "Settings"]);
        app.FindAll("#admin-nav a.fl-navigation__link .fl-navigation__label").Select(label => label.TextContent)
            .ShouldBe(["Home", "Users", "Roles", "API keys", "Members", "Plugins", "Jobs", "Diagnostics", "Site settings", "Sites and locales"]);
        Loader.Loads.ShouldBe(0);
    }

    [Theory]
    [InlineData("users", new[] { "Administration", "Users" })]
    [InlineData("settings", new[] { "Settings", "Site settings" })]
    [InlineData("sites", new[] { "Settings", "Sites and locales" })]
    public void AnAreaIsNamedUnderItsSectionInTheBreadcrumbs(string route, string[] trail)
    {
        Grant([], Everything);

        var app = Load(route);

        app.WaitForAssertion(() => Trail(app).ShouldBe(trail));
    }

    [Fact]
    public void BelowAnAreasRouteTheBreadcrumbsLinkToTheAreaAndNameThePageByItsSegment()
    {
        Grant([], Everything);

        var app = Load("users/0193a1b2/sessions");

        app.WaitForAssertion(() => Trail(app).ShouldBe(["Administration", "Users", "0193a1b2"]));
        var link = app.Find("header .fl-breadcrumb a");
        link.GetAttribute("href").ShouldBe("users");
        link.TextContent.ShouldBe("Users");
    }

    // A page below an area's route names itself with PageCrumb once it has read what it shows, and the segment shows
    // again once the page is gone.
    [Fact]
    public void APageNamesTheLastItemOfItsBreadcrumbs()
    {
        Grant([], Everything);
        var app = Load("users/0193a1b2?tab=roles");
        app.WaitForAssertion(() => Trail(app).ShouldBe(["Administration", "Users", "0193a1b2"]));

        var crumb = Render<PageCrumb>(parameters => parameters.Add(item => item.Text, "Ada Lovelace"));

        app.WaitForAssertion(() => Trail(app).ShouldBe(["Administration", "Users", "Ada Lovelace"]));
        app.Find("header .fl-breadcrumb [aria-current=page]").TextContent.ShouldBe("Ada Lovelace");

        crumb.Render(parameters => parameters.Add(item => item.Text, "Ada Byron"));
        app.WaitForAssertion(() => Trail(app).ShouldBe(["Administration", "Users", "Ada Byron"]));

        // The name is of the address it was given at, so another page does not show it.
        Navigation.NavigateTo("users/0193a1b3");
        app.WaitForAssertion(() => Trail(app).ShouldBe(["Administration", "Users", "0193a1b3"]));

        Navigation.NavigateTo("users/0193a1b2");
        app.WaitForAssertion(() => Trail(app).ShouldBe(["Administration", "Users", "Ada Byron"]));
        crumb.Render(parameters => parameters.Add(item => item.Text, null));
        app.WaitForAssertion(() => Trail(app).ShouldBe(["Administration", "Users", "0193a1b2"]));
    }

    // The page that answers no access is the whole state, so the header has no trail on it.
    [Fact]
    public void ARouteThatAnswersNoAccessHasNoBreadcrumbs()
    {
        Grant([]);

        var app = Load("roles");

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        app.FindAll("header .fl-breadcrumb").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("users", "users.manage")]
    [InlineData("members", "members.manage")]
    [InlineData("jobs", "jobs.manage")]
    [InlineData("system/diagnostics", "system.read")]
    public void AGrantInASiteOnlyOpensNoInstanceOnlyArea(string route, string permission)
    {
        Grant([permission]);

        var app = Load(route);

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Links(app).ShouldBe([""]);
        Loader.Loads.ShouldBe(0);
        Context.Allows(permission).ShouldBeTrue();
        Context.AllowsForInstance(permission).ShouldBeFalse();
    }

    [Theory]
    [InlineData("settings.manage")]
    [InlineData("settings..manage")]
    [InlineData("media.settings.manage")]
    public void OnlyThePermissionOfASettingsAreaOpensTheSettingsMenu(string permission)
    {
        Grant([permission], permission);

        var app = Load("settings");

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Links(app).ShouldBe([""]);
    }

    // The access of a content locale is read when the address names it; the gate of an area's route waits for it, and the
    // page before stays meanwhile, under the layout's loading state (#3446), so that the page is neither shown nor read with
    // what the locale before allowed.
    [Fact]
    public void AnAreasRouteThatNamesAnotherContentLocaleWaitsForItsAccess()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Grant(["roles.manage"]);
        var french = Management.Access[MainSite].DeepClone().AsObject();
        french["permissions"] = new System.Text.Json.Nodes.JsonArray("schema.read");
        Management.LocaleAccess[(MainSite, "fr")] = french;
        var app = Load();
        var home = Heading(app);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Management.HoldPath = path => path.EndsWith("/me/access", StringComparison.Ordinal) ? held.Task : null;
        var reads = Management.Count("me/access");

        Navigation.NavigateTo("roles?locale=fr");

        app.WaitForAssertion(() => Management.Count("me/access").ShouldBeGreaterThan(reads));
        Heading(app).ShouldBe(home);
        Loader.Loads.ShouldBe(0);

        held.SetResult();

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Loader.Loads.ShouldBe(0);
        Links(app).ShouldBe([""]);
        Context.ContentLocale.ShouldBe("fr");
    }

    // The router cancels a navigation that a later one overtakes. One that waits for the access of its locale does nothing
    // once that wait ends, even when it ends after the later navigation's: the gate the later one recorded, which the
    // not-found page asks to navigate again once the access allows the page, is the one that counts.
    [Fact]
    public async Task ANavigationThatAnotherOvertookDoesNothingWhenItsLocalesAccessIsReadLast()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.AddLocale(MainSite, "de", 2);
        Grant(["roles.manage"]);
        Management.LocaleAccess[(MainSite, "fr")] = Management.Access[MainSite].DeepClone().AsObject();
        var german = Management.Access[MainSite].DeepClone().AsObject();
        german["permissions"] = new System.Text.Json.Nodes.JsonArray("schema.read");
        Management.LocaleAccess[(MainSite, "de")] = german;
        var app = Load();
        var plugins = Services.GetRequiredService<AdminPlugins>();
        var frenchRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var germanRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holds = new System.Collections.Concurrent.ConcurrentQueue<TaskCompletionSource>([frenchRead, germanRead]);
        Management.HoldPath = path => path.EndsWith("/me/access", StringComparison.Ordinal) && holds.TryDequeue(out var hold) ? hold.Task : null;
        var reads = Management.Count("me/access");
        using var overtaken = new CancellationTokenSource();
        Task earlier = null!;
        Task later = null!;

        await app.InvokeAsync(() => { earlier = plugins.NavigateAsync("roles?locale=fr", overtaken.Token); });
        app.WaitForAssertion(() => Management.Count("me/access").ShouldBe(reads + 1));
        await overtaken.CancelAsync();
        await app.InvokeAsync(() => { later = plugins.NavigateAsync("roles?locale=de", CancellationToken.None); });
        app.WaitForAssertion(() => Management.Count("me/access").ShouldBe(reads + 2));

        germanRead.SetResult();
        await later;
        frenchRead.SetResult();
        await earlier;

        plugins.AllowedSinceNavigation("roles?locale=de").ShouldBeFalse();
        await app.InvokeAsync(() => Context.UseLocaleAsync("en"));
        plugins.AllowedSinceNavigation("roles?locale=de").ShouldBeTrue();
        Loader.Loads.ShouldBe(0);
    }

    [Fact]
    public void ARouteBelowAnAreaThatHasNoPageIsNotFound()
    {
        GrantArea("users.manage", instanceOnly: true);

        var app = Load("users/no/such/page");

        app.WaitForAssertion(() => Heading(app).ShouldBe("Page not found"));
        Loader.Loads.ShouldBe(1);
    }

    // A page of the assembly at a route of no area would be shown to everyone, so the shell shows none: here the sample
    // half's assembly stands in for the administration assembly, and its page at /reviews is outside every area.
    [Fact]
    public void APageOfTheAssemblyOutsideEveryAreaIsNotShown()
    {
        GrantArea("users.manage", instanceOnly: true);
        Loader.Administration = typeof(ReviewsAdminPlugin).Assembly;
        var app = Load("users");
        app.WaitForAssertion(() => Loader.Loads.ShouldBe(1));

        Navigation.NavigateTo("reviews");

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/reviews"));
        app.WaitForAssertion(() => Heading(app).ShouldBe("Page not found"));
        app.FindAll("main .fl-card__title").ShouldBeEmpty();
    }

    // The app trims only the assemblies that opt in, so the pages of this one, which nothing references, are kept whole.
    [Fact]
    public void TheAssemblyDoesNotOptInToTrimmingAndTheShellDoesNotReferenceIt()
    {
        var administration = Administration;

        administration.GetName().Name.ShouldBe(AdministrationAreas.AssemblyName);
        administration.GetCustomAttributes<AssemblyMetadataAttribute>().ShouldNotContain(metadata => metadata.Key == "IsTrimmable");
        typeof(AdminApp).Assembly.GetReferencedAssemblies().ShouldNotContain(reference => reference.Name == AdministrationAreas.AssemblyName);
    }

    // A page's area is the one area all its routes are in: a page across two areas, or partly outside every area, has none
    // and is shown nowhere.
    [Fact]
    public void ThePageOfOneAreaHasItsAreaAndAPageAcrossTwoOrOutsideOneHasNone()
    {
        AdministrationAreas.OfPage(typeof(InTwoAreas)).ShouldBeNull();
        AdministrationAreas.OfPage(typeof(OutsideAndInside)).ShouldBeNull();
        AdministrationAreas.OfPage(typeof(WithParameters))!.Route.ShouldBe("users");
        AdministrationAreas.OfPage(typeof(LeadingParameter)).ShouldBeNull();
        AdministrationAreas.OfPage(typeof(AdministrationGateTests)).ShouldBeNull();
        Administration.GetTypes().Where(type => type.IsDefined(typeof(RouteAttribute), inherit: false))
            .Where(type => AdministrationAreas.OfPage(type) is null && !AdministrationAreas.IsOpen(type)).ShouldBeEmpty();
        AdministrationAreas.IsOpen(typeof(OutsideAndInside)).ShouldBeFalse();
        AdministrationAreas.IsOpen(typeof(AdministrationGateTests)).ShouldBeFalse();
    }

    // The routes of a page that the route data the router gives it agrees with, from its route values alone.
    [Theory]
    [InlineData(null, null, new[] { "/users/new" })]
    [InlineData("0193a1b2-0000-7000-8000-00000000a001", null, new string[0])]
    [InlineData("0193a1b2-0000-7000-8000-00000000a001", "editor", new[] { "/users/{Id:guid}/roles/{Role}" })]
    [InlineData(null, "editor", new string[0])]
    public void TheRoutesOfAPageAreThoseItsRouteValuesAgreeWith(string? id, string? role, string[] routes) =>
        PageRoutes.Of(new RouteData(typeof(WithParameters), new Dictionary<string, object?> { ["Id"] = id is null ? null : Guid.Parse(id), ["Role"] = role }))
            .ShouldBe(routes);

    [Theory]
    [InlineData(null, new[] { "/users/files/{*Path}", "/users/files", "/users/{Section?}" })]
    [InlineData("a/b", new[] { "/users/files/{*Path}" })]
    public void AnOptionalOrCatchAllParameterMayBeAbsent(string? path, string[] routes) =>
        PageRoutes.Of(new RouteData(typeof(WithOptionalParameters), new Dictionary<string, object?> { ["Path"] = path, ["Section"] = null }))
            .ShouldBe(routes, ignoreOrder: true);

    [Theory]
    [InlineData("users", "users")]
    [InlineData("Users/0193a1b2-0000-7000-8000-00000000a001?tab=roles", "users")]
    [InlineData("/system/diagnostics/", "system/diagnostics")]
    [InlineData("api-keys#new", "api-keys")]
    [InlineData("%75sers", "users")]
    [InlineData("system", null)]
    [InlineData("system/unknown", null)]
    [InlineData("usersx", null)]
    [InlineData("", null)]
    [InlineData("content/users", null)]
    public void ARouteIsInTheAreaWhoseRouteItIsAtOrBelow(string route, string? area) =>
        AdministrationAreas.OfRoute(route)?.Route.ShouldBe(area);

    // A half's routes begin with its plugin's name, so a plugin named after the first segment of an area could take the
    // area's routes: each is a reserved segment (spec 3.2), and the shell loads no half of such a name.
    [Fact]
    public void NoHalfCanBeNamedAfterTheFirstSegmentOfAnArea()
    {
        foreach (var segment in AdministrationAreas.All.Select(area => area.Route.Split('/')[0]).Distinct())
        {
            var manifest = $$"""[{ "name": "{{segment}}", "assembly": "Some.Admin", "adminRange": "[1.0.0,2.0.0)" }]""";

            var catalog = AdminPluginCatalog.Read(manifest, new Version(1, 0, 0));

            catalog.Halves.ShouldBeEmpty();
            catalog.Problems.ShouldHaveSingleItem().Kind.ShouldBe(PluginProblemKind.ReservedName, segment);
        }
    }

    // The contract of an admin half (spec 5.1): its page declares the same, as the MCP clients page does.
    [Fact]
    public void AHalfsInstanceOnlyPageHasNoMenuItemAndAnswersNoAccessToACallerWhoHoldsItsPermissionInASiteOnly()
    {
        UseTheSampleHalfWithItsPageInstanceOnly();
        Grant(["reviews.notes.manage"]);

        var app = Load("reviews");

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Links(app).ShouldBe([""]);
        Loader.Loads.ShouldBe(0);
    }

    // An instance-only page that names no permission has nothing for the caller to hold for the instance, so it is open to
    // no one, and not to everyone as a page without a permission is.
    [Fact]
    public void AHalfsInstanceOnlyPageWithoutAPermissionIsOpenToNoOne()
    {
        UseTheSampleHalfWithItsPageInstanceOnly(permission: null);
        Grant(["reviews.notes.manage"], "reviews.notes.manage");

        var app = Load("reviews");

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Links(app).ShouldBe([""]);
        Loader.Loads.ShouldBe(0);
        Context.Allows(null, instanceOnly: true).ShouldBeFalse();
        Context.Allows(null, instanceOnly: false).ShouldBeTrue();
    }

    [Fact]
    public void AHalfsInstanceOnlyPageShowsToACallerWhoHoldsItsPermissionForTheInstance()
    {
        UseTheSampleHalfWithItsPageInstanceOnly();
        Grant([], "reviews.notes.manage");

        var app = Load("reviews");

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));
        Links(app).ShouldBe(["", "reviews"]);
        Loader.Loads.ShouldBe(1);
    }

    // A grant limited to resources, as one of media folders: the access does not say which, so the half's page and its menu
    // item show, and the page's own calls answer for each resource.
    [Fact]
    public void AHalfsPageShowsToACallerWhoHoldsItsPermissionForSomeResourcesOnly()
    {
        UseTheSampleHalfWithItsPermission("media.read");
        Grant([]);
        GrantLimited("media.read");

        var app = Load("reviews");

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));
        Links(app).ShouldBe(["", "reviews"]);
        Loader.Loads.ShouldBe(1);
        Context.Allows("media.read").ShouldBeFalse();
        Context.AllowsForSomeResources("media.read").ShouldBeTrue();
    }

    // A page whose calls refuse a grant limited to resources asks for all of them, so such a grant shows neither it nor its item.
    [Fact]
    public void AGrantLimitedToResourcesOpensNoPageOfAHalfThatAsksForAllResources()
    {
        UseTheSampleHalfWithItsPermission("webhooks.manage", allResources: true);
        Grant([]);
        GrantLimited("webhooks.manage");

        var app = Load("reviews");

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Links(app).ShouldBe([""]);
        Loader.Loads.ShouldBe(0);
    }

    [Fact]
    public void AHalfsPageThatAsksForAllResourcesShowsToACallerWhoHoldsItsPermissionWithoutALimit()
    {
        UseTheSampleHalfWithItsPermission("webhooks.manage", allResources: true);
        Grant(["webhooks.manage"]);

        var app = Load("reviews");

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));
        Links(app).ShouldBe(["", "reviews"]);
        Loader.Loads.ShouldBe(1);
    }

    [Fact]
    public void AGrantLimitedToResourcesOpensNoInstanceOnlyPageOfAHalf()
    {
        UseTheSampleHalfWithItsPageInstanceOnly();
        Grant([]);
        GrantLimited("reviews.notes.manage");

        var app = Load("reviews");

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Links(app).ShouldBe([""]);
        Loader.Loads.ShouldBe(0);
    }

    // Core's routes refuse a grant limited to resources, so it opens no area.
    [Theory]
    [InlineData("roles", "roles.manage")]
    [InlineData("api-keys", "apikeys.manage")]
    [InlineData("settings", "settings.media.manage")]
    public void AGrantLimitedToResourcesOpensNoArea(string route, string permission)
    {
        Grant([]);
        GrantLimited(permission);

        var app = Load(route);

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Links(app).ShouldBe([""]);
        Loader.Loads.ShouldBe(0);
    }

    [Fact]
    public void WithoutAnyGrantOfItsPermissionAHalfsPageAnswersNoAccess()
    {
        UseTheSampleHalfWithItsPermission("media.read");
        Grant([]);

        var app = Load("reviews");

        app.WaitForAssertion(() => Heading(app).ShouldBe("No access"));
        Links(app).ShouldBe([""]);
        Context.AllowsForSomeResources("media.read").ShouldBeFalse();
    }

    [Fact]
    public void TheManifestCheckNamesAPageThatIsInstanceOnlyOnOneSideOnly()
    {
        var declared = AdminPluginManifestCheck.FromAssembly(typeof(ReviewsAdminPlugin).Assembly);
        var file = AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));
        var manifest = file with
        {
            Pages = [.. file.Pages.Select(page => page.Route == "/reviews" ? page with { InstanceOnly = true } : page)],
            MenuItems = [.. file.MenuItems.Select(item => item with { InstanceOnly = true })],
        };

        AdminPluginManifestCheck.Compare(manifest, declared).ShouldBe(
        [
            "page '/reviews' of FluentCMS.Admin.Plugins.Sample.ReviewsPage: instanceOnly is not set in the assembly and 'true' in the manifest",
            "menu item 'Reviews.Menu' of FluentCMS.Admin.Plugins.Sample.ReviewsPage: instanceOnly is not set in the assembly and 'true' in the manifest",
        ]);
        AdminPluginManifestJson.Read(AdminPluginManifestJson.Write(manifest)).Pages.Single(page => page.Route == "/reviews").InstanceOnly.ShouldBeTrue();
    }

    [Route("/roles/probe")]
    [Route("/users/probe")]
    private sealed class InTwoAreas : ComponentBase;

    [Route("/elsewhere")]
    [Route("/users/{Id:guid}")]
    private sealed class OutsideAndInside : ComponentBase;

    [Route("/users/{Id:guid}/roles/{Role}")]
    [Route("/users/new")]
    private sealed class WithParameters : ComponentBase;

    [Route("/{Area}/probe")]
    private sealed class LeadingParameter : ComponentBase;

    [Route("/users/files/{*Path}")]
    [Route("/users/files")]
    [Route("/users/{Section?}")]
    private sealed class WithOptionalParameters : ComponentBase;

    // The sample half, enabled in the main site, with its pages and menu item under another permission.
    private void UseTheSampleHalfWithItsPermission(string permission, bool allResources = false)
    {
        var sample = AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));
        Services.AddSingleton(new AdminPluginCatalog(
        [
            sample with
            {
                Pages = [.. sample.Pages.Select(page => page with { Permission = permission, AllResources = allResources })],
                MenuItems = [.. sample.MenuItems.Select(item => item with { Permission = permission, AllResources = allResources })],
                Widgets = [],
            },
        ],
        []));
        Management.Plugins[MainSite] = [Plugin("reviews", enabled: true)];
    }

    // The permissions the user holds in the main site only through grants limited to resources.
    private void GrantLimited(params string[] permissions) =>
        Management.Access[MainSite]["limitedPermissions"] = new System.Text.Json.Nodes.JsonArray([.. permissions.Select(name => (System.Text.Json.Nodes.JsonNode)name)]);

    private void UseTheSampleHalfWithItsPageInstanceOnly(string? permission = "reviews.notes.manage")
    {
        var sample = AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));
        Services.AddSingleton(new AdminPluginCatalog(
        [
            sample with
            {
                Pages = [.. sample.Pages.Select(page => page with { InstanceOnly = true, Permission = permission })],
                MenuItems = [.. sample.MenuItems.Select(item => item with { InstanceOnly = true, Permission = permission })],
                Widgets = [],
            },
        ],
        []));
        Management.Plugins[MainSite] = [Plugin("reviews", enabled: true)];
    }

    [Theory]
    [InlineData("account", true)]
    [InlineData("/Account/", true)]
    [InlineData("account?tab=sessions#top", true)]
    [InlineData("account/more", false)]
    [InlineData("system/unknown", false)]
    [InlineData("system", false)]
    public void TheAccountPageIsTheOpenRoute(string route, bool open) =>
        AdministrationAreas.IsOpen(route).ShouldBe(open);

    // What the user holds in the main site, and what it holds for the instance, which the server lists in the site too.
    private void Grant(string[] inSite, params string[] forInstance)
    {
        Management.Grant(MainSite, ["schema.read", .. inSite, .. forInstance]);
        Management.Access[MainSite]["instancePermissions"] = new JsonArray([.. forInstance.Select(name => (JsonNode)name)]);
    }

    // The grant an area's page needs: for the instance when the area is instance-only, in the site otherwise.
    private void GrantArea(string permission, bool instanceOnly) => Grant(instanceOnly ? [] : [permission], instanceOnly ? [permission] : []);

    private IRenderedComponent<AdminApp> Load(string route = "")
    {
        Services.AddScoped<IAdminAssemblyLoader>(_ => Loader);
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Ready));
        app.Settle();
        return app;
    }

    private static string Heading(IRenderedComponent<AdminApp> app) => app.Find("main h1").TextContent;

    // The routes of the navigation's links, Home's as the empty route.
    private string[] Links(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("#admin-nav a.fl-navigation__link").Select(link => Navigation.ToBaseRelativePath(Navigation.ToAbsoluteUri(link.GetAttribute("href")).ToString()))];

    private static string[] Trail(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("header .fl-breadcrumb li").Select(item => item.TextContent.Trim())];

    // The administration assembly is in the test's process already, so a load only counts.
    private sealed class AdministrationLoader : IAdminAssemblyLoader
    {
        public int Loads { get; private set; }

        // What a load of the administration assembly answers.
        public Assembly Administration { get; set; } = AdministrationGateTests.Administration;

        public async Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken)
        {
            Loads++;
            await Task.Yield();
            return assemblyName == AdministrationAreas.AssemblyName ? Administration
                : assemblyName == typeof(ReviewsAdminPlugin).Assembly.GetName().Name ? typeof(ReviewsAdminPlugin).Assembly
                : throw new InvalidOperationException($"{assemblyName} is not an assembly the app lists as lazy.");
        }
    }
}
