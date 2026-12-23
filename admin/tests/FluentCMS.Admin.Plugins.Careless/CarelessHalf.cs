using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Careless;

[assembly: FluentCmsAdminPlugin(typeof(CarelessPlugin))]

namespace FluentCMS.Admin.Plugins.Careless;

// A route of the router only, outside the plugin's segment.
[Microsoft.AspNetCore.Components.Route("/content/careless")]
public sealed class CarelessRoute;

[FluentCmsAdminPlugin("system", AdminRange = "soon")]
public sealed class CarelessPlugin;

[AdminPage("/system/careless")]
[AdminPage("/system/careless/other", InstanceOnly = true, AllResources = true)]
[AdminMenuItem("Careless.Pages")]
[SettingsPage("careless")]
[DashboardWidget("Careless.Widget", AllResources = true)]
public sealed class CarelessPage;

[AdminMenuItem("Careless.Menu")]
[FieldEditor("careless")]
[ListCell("careless")]
public sealed class CarelessMenuItem;

[BulkAction("careless", AllResources = true)]
[FieldAction("careless", AllResources = true, FieldsFrom = "../ai/fields#fields")]
[EntryPanel("careless", AllResources = true)]
[AdminService(typeof(IDisposable))]
public sealed class CarelessAction;

// A last segment a host takes for a file.
[Microsoft.AspNetCore.Components.Route("/system/export.csv")]
[AdminPage("/system/export.csv")]
public sealed class CarelessFile;

// Two routes the router gives the same parameters, under two permissions, and a third of other parameters.
[Microsoft.AspNetCore.Components.Route("/system/notes/{Id:guid}")]
[Microsoft.AspNetCore.Components.Route("/system/notes/{Id:guid}/edit")]
[Microsoft.AspNetCore.Components.Route("/system/notes/new")]
[AdminPage("/system/notes/{Id:guid}", Permission = "notes.read")]
[AdminPage("/system/notes/{Id:guid}/edit", Permission = "notes.update")]
[AdminPage("/system/notes/new", Permission = "notes.create")]
public sealed class CarelessNote;

// Its FieldsFrom passes ApiRequest, but the client cannot resolve file:x under the Management API.
[AdminPage("/careless/item")]
[AdminMenuItem("Careless.Item", Route = "/careless/items")]
[FieldAction("twin", FieldsFrom = "file:x#fields")]
[AdminService(typeof(IDisposable))]
public sealed class CarelessTwin;
