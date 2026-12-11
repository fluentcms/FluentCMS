# AGENTS.md

Instructions for a coding agent working in this solution, a FluentCMS plugin made with `dotnet new fluentcms-plugin`. [README.md](README.md) has the same ground in more detail.

<!--#if (admin) -->
The plugin has two halves: the server half, which a host loads, and the admin half, which the admin loads in the browser. Its name is `starter-plugin`: its tables are `cms_starter_plugin_*`, its settings area is `starter-plugin`, its Management routes are under `/api/management/v1/starter-plugin` and its admin pages under `/starter-plugin`.
<!--#else -->
This is the server half of a plugin, which a host loads. Its name is `starter-plugin`: its tables are `cms_starter_plugin_*`, its settings area is `starter-plugin` and its Management routes are under `/api/management/v1/starter-plugin`.
<!--#endif -->

## Layout

| Path | Holds |
| --- | --- |
| `src/FluentCms-Plugin1/StarterPlugin.cs` | the plugin class, `[FluentCmsPlugin]` with its name and SDK range, and what it adds in `ConfigureServices` and `Configure` |
| `src/FluentCms-Plugin1/StarterContributions.cs` | the permission `starter-plugin.notes.manage` and the settings class `StarterSettings` |
| `src/FluentCms-Plugin1/StarterModel.cs` | the plugin's table, mapped by `StarterModel` on `PluginDbContext<StarterPlugin>` |
| `src/FluentCms-Plugin1/StarterEndpoints.cs` | the Management endpoints, which check the permission themselves |
| `src/FluentCms-Plugin1/StarterHook.cs` | a hook that runs after an entry is published |
| `src/FluentCms-Plugin1/Migrations/` | the migration sets, one per provider: `Sqlite`, `PostgreSql` and `SqlServer` |
| `tests/FluentCms-Plugin1.Tests/` | tests on `FluentCmsTestHost`, and `StarterDbContextFactory`, the design-time factory of the migrations |
<!--#if (admin) -->
| `src/FluentCms-Plugin1.Admin/StarterAdminPlugin.cs` | the admin half's class, `[FluentCmsAdminPlugin]` with the server plugin's name |
| `src/FluentCms-Plugin1.Admin/*.razor` | a page with its menu item, a settings page and a dashboard widget |
| `src/FluentCms-Plugin1.Admin/StarterApi.cs` | the half's client of the server half's endpoints, with records of its own |
| `src/FluentCms-Plugin1.Admin/StarterAdminResources.resx` | the half's texts |
| `src/FluentCms-Plugin1.Admin/wwwroot/fluentcms-admin.json` | the half's manifest, written by hand |
| `tests/FluentCms-Plugin1.Admin.Tests/` | the manifest test and bUnit tests of the page |
<!--#endif -->

## Build and test

```bash
dotnet build
dotnet test
dotnet test --project tests/FluentCms-Plugin1.Tests --filter-class "*StarterPluginTests"
```

`global.json` chooses the Microsoft Testing Platform, so `dotnet test` takes `--project` and `--filter-class`. The tests start a host on in-memory SQLite that discovers the plugin, applies its SQLite migrations and serves its endpoints, and check each migration set against the model on its provider. No database server is needed.

## Rules

- The server half references `FluentCMS.Sdk` and `FluentCMS.Plugins.Abstractions` only among FluentCMS packages, never `FluentCMS.Core`: the host brings core.
- An endpoint checks its permission with `IPermissionChecker`, as `StarterEndpoints` does; mapping it under the Management group checks only the scope.
- A new permission is lower case and dotted, prefixed with the plugin's name, and returned by `StarterPermissions.GetPermissions`. A name under `content.` is refused: those are generated per content type.
- The plugin's name in `StarterPlugin.Name` is lower kebab case, at most 32 characters, and names its tables, settings and routes: changing it after a release orphans its tables.
<!--#if (admin) -->
- The admin half references `FluentCMS.Admin.Abstractions` and `FluentCMS.Components` only among FluentCMS packages, never the server half: it runs in the browser and reads the server half through the Management API.
<!--#endif -->

## Change the table

Change `StarterModel`, then scaffold the migration once per set, with the same name. You need `dotnet-ef` (`dotnet tool install --global dotnet-ef`):

```bash
dotnet ef migrations add AddRating --project src/FluentCms-Plugin1 --startup-project tests/FluentCms-Plugin1.Tests --output-dir Migrations/Sqlite -- Sqlite
dotnet ef migrations add AddRating --project src/FluentCms-Plugin1 --startup-project tests/FluentCms-Plugin1.Tests --output-dir Migrations/PostgreSql -- PostgreSql
dotnet ef migrations add AddRating --project src/FluentCms-Plugin1 --startup-project tests/FluentCms-Plugin1.Tests --output-dir Migrations/SqlServer -- SqlServer
```

Run all three, then `dotnet test`: a set behind the model fails the tests. A host applies the set of its own provider with `fluentcms migrate`, or at start on SQLite.
<!--#if (admin) -->

## Change the admin half

- A page carries its route twice, `@page` for the router and `[AdminPage]` for the manifest, under `/starter-plugin`.
- `wwwroot/fluentcms-admin.json` lists every page, menu item, settings page and widget with the full name of its class. Change it with each contribution attribute you add, change or remove; the manifest test names each difference.
- A component draws itself with the `Fl*` components and `fl-` classes of `FluentCMS.Components`. It reaches the half's own services through `IAdminPluginServices.ProviderOf(GetType())`, as `StarterPage.razor` does, not through `[Inject]`.
- A record the half reads has source-generated JSON, as `StarterAdminJson` in `StarterApi.cs`, since the admin is published trimmed.
- A menu label's texts are in the `.resx` and, by culture, under `labels` in the manifest, where `en` is required.

The half runs in an admin app made with `dotnet new fluentcms-admin`, which references it with a `BlazorWebAssemblyLazyLoad` line ([README.md](README.md#use-the-admin-half-in-an-admin-app)).
<!--#endif -->

## Use it in a host

Reference the server project, or the package that `dotnet pack` makes, from a host such as one of `dotnet new fluentcms`. The host discovers the plugin, or adds it with `cms.AddPlugin<StarterPlugin>()` inside `AddFluentCms`. `fluentcms migrate` applies its migrations, in the history table `cms_starter_plugin__migrations`. A role needs `starter-plugin.notes.manage` to call the endpoints.

## Do not edit by hand

- A migration that has shipped, and the `*.Designer.cs` and `*ModelSnapshot.cs` files that `dotnet ef` writes. Undo an unshipped migration of one set with `dotnet ef migrations remove --force --project src/FluentCms-Plugin1 --startup-project tests/FluentCms-Plugin1.Tests -- Sqlite`, and so on for each set; without `--force` it tries to connect to a database to check the migration is not applied.
- The SDK range of `[FluentCmsPlugin]`, `[1.0.0,2.0.0)`, unless the plugin needs a later minor version of the SDK.

## More

- [The plugin guide](https://github.com/fluentcms/FluentCMS/blob/main/docs/agents/plugin.md), step by step
- [Plugin migrations](https://github.com/fluentcms/FluentCMS/blob/main/docs/plugin-migrations.md)
<!--#if (admin) -->
- [Writing an admin half](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin-plugins.md)
<!--#endif -->
