using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Plugins;

// AdminPlugins.Shows for a widget, a bulk action, a field action, an entry panel and a settings page: a grant limited to resources shows
// a contribution that asks for some resources at least, and not one that sets AllResources, which a grant without a limit
// shows.
public sealed class AdminPluginContributionAccessTests : AdminTestContext
{
    private const string Permission = "reviews.notes.manage";
    private const string Settings = "settings.reviews.manage";
    private const string Sample = "FluentCMS.Admin.Plugins.Sample.";

    public enum Held
    {
        Nothing,
        Limited,
        Unlimited,
    }

    public static TheoryData<Held, bool, bool> Cases => new()
    {
        { Held.Limited, false, true },
        { Held.Limited, true, false },
        { Held.Unlimited, false, true },
        { Held.Unlimited, true, true },
        { Held.Nothing, false, false },
        { Held.Nothing, true, false },
    };

    private AdminPlugins Plugins => Services.GetRequiredService<AdminPlugins>();

    [Theory]
    [MemberData(nameof(Cases))]
    public void AWidgetShowsAsItsPermissionAndAllResourcesAsk(Held held, bool allResources, bool shown)
    {
        Ready(held, Half() with { Widgets = [new AdminManifestWidget { Type = Sample + "LatestReviewsWidget", Title = "Reviews.Widget.Title", Permission = Permission, AllResources = allResources }] });

        Plugins.Widgets().Count.ShouldBe(shown ? 1 : 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ABulkActionShowsAsItsPermissionAndAllResourcesAsk(Held held, bool allResources, bool shown)
    {
        Ready(held, Half() with { BulkActions = [new AdminManifestAction { Type = Sample + "ApproveAllAction", Name = "approveAll", Permission = Permission, AllResources = allResources }] });

        Plugins.BulkActions("review").Count.ShouldBe(shown ? 1 : 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AFieldActionShowsAsItsPermissionAndAllResourcesAsk(Held held, bool allResources, bool shown)
    {
        Ready(held, Half() with { FieldActions = [new AdminManifestFieldAction { Type = Sample + "ShoutAction", Name = "shout", Permission = Permission, AllResources = allResources }] });

        Plugins.FieldActions("text").Count.ShouldBe(shown ? 1 : 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AnEntryPanelShowsAsItsPermissionAndAllResourcesAsk(Held held, bool allResources, bool shown)
    {
        Ready(held, Half() with { EntryPanels = [new AdminManifestEntryPanel { Type = Sample + "ReviewPanel", Name = "review", Permission = Permission, AllResources = allResources }] });

        Plugins.EntryPanels("review").Count.ShouldBe(shown ? 1 : 0);
    }

    // The settings area asks Shows of the area's permission with the page's AllResources (SettingsArea.HalfPage).
    [Theory]
    [MemberData(nameof(Cases))]
    public void ASettingsPageShowsAsItsAreasPermissionAndAllResourcesAsk(Held held, bool allResources, bool shown)
    {
        var page = new AdminManifestSettingsPage { Type = Sample + "ReviewsSettingsPage", Area = "reviews", AllResources = allResources };
        var half = Half() with { SettingsPages = [page] };
        Ready(held, half, Settings);

        Plugins.Shows(half, Settings, page.AllResources).ShouldBe(shown);
    }

    [Fact]
    public void AContributionWithoutAPermissionShowsWhileItsPluginIsEnabled()
    {
        var half = Half();
        Ready(Held.Nothing, half);

        Plugins.Shows(half, null).ShouldBeTrue();
        Plugins.Shows(half, null, allResources: true).ShouldBeTrue();
    }

    private static AdminPluginManifest Half() => new() { ManifestVersion = 1, Name = "reviews", Version = "1.0.0", Assembly = "FluentCMS.Admin.Plugins.Sample" };

    private void Ready(Held held, AdminPluginManifest half, string permission = Permission)
    {
        UseNeutralResources();
        Services.AddSingleton(new AdminPluginCatalog([half], []));
        Management.Grant(MainSite, held == Held.Unlimited ? ["schema.read", permission] : ["schema.read"]);
        Management.Access[MainSite]["limitedPermissions"] = held == Held.Limited ? new JsonArray(permission) : new JsonArray();
        Management.Plugins[MainSite] = [Plugin(half.Name, enabled: true)];
        Start();
        Services.GetRequiredService<NavigationManager>().NavigateTo("system/plugins");
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
    }
}
