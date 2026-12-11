# Scaffold a plugin

Steps for a coding agent, or a person, making a FluentCMS plugin with its server half and its admin half, and running it in a host. The examples name the plugin `Acme.Reviews`, the host `MyCms` (from `dotnet new fluentcms`) and the admin app `MyAdmin` (from `dotnet new fluentcms-admin`), all in one parent folder; use your own names.

## 1. Make the solution

```bash
dotnet new fluentcms-plugin -n Acme.Reviews
cd Acme.Reviews
dotnet build
dotnet test
```

The last segment of the name gives the classes their prefix and the plugin its name: `ReviewsPlugin`, named `reviews`, with the tables `cms_reviews_*`, the settings area `reviews`, the routes under `/api/management/v1/reviews` and the admin pages under `/reviews`. A plugin's name is lower kebab case and at most 32 characters, and an admin half's may not be one of the admin's own first segments, such as `content`, `settings` or `users`. `--admin false` makes the server half alone.

| Project | Holds |
| --- | --- |
| `src/Acme.Reviews` | the server half: `ReviewsPlugin`, its permission and settings (`ReviewsContributions.cs`), its table (`ReviewsModel.cs`), its endpoints and a hook |
| `src/Acme.Reviews.Admin` | the admin half: `ReviewsAdminPlugin`, a page with its menu item, a settings page, a widget and the manifest `wwwroot/fluentcms-admin.json` |
| `tests/Acme.Reviews.Tests` | tests on `FluentCmsTestHost`, and the design-time factory of the migrations |
| `tests/Acme.Reviews.Admin.Tests` | the manifest test and bUnit tests of the page |

The generated `AGENTS.md` of the solution lists its rules. The server half references `FluentCMS.Sdk` and `FluentCMS.Plugins.Abstractions` only, never `FluentCMS.Core`; the admin half references `FluentCMS.Admin.Abstractions` and `FluentCMS.Components` only, never the server half.

## 2. Add a column and its migrations

Add a property to `ReviewsNote` in `src/Acme.Reviews/ReviewsModel.cs` and map it in `ReviewsModel.Configure`:

```csharp
public int Rating { get; set; }
```

```csharp
note.Property(item => item.Rating).HasColumnName("rating");
```

Scaffold the migration once for each provider's set, with the same name. `dotnet-ef` is a global tool (`dotnet tool install --global dotnet-ef`):

```bash
dotnet ef migrations add AddRating --project src/Acme.Reviews --startup-project tests/Acme.Reviews.Tests --output-dir Migrations/Sqlite -- Sqlite
dotnet ef migrations add AddRating --project src/Acme.Reviews --startup-project tests/Acme.Reviews.Tests --output-dir Migrations/PostgreSql -- PostgreSql
dotnet ef migrations add AddRating --project src/Acme.Reviews --startup-project tests/Acme.Reviews.Tests --output-dir Migrations/SqlServer -- SqlServer
dotnet test
```

The tests fail when a set is behind the model. Never edit a migration that has shipped ([plugin migrations](../plugin-migrations.md)).

## 3. Add to the server half

- **An endpoint**: map it in `ReviewsEndpoints.MapReviewsEndpoints`, which `ReviewsPlugin.Configure` puts under `/api/management/v1/reviews` with the management scope. The group checks the scope only, so each endpoint asks `IPermissionChecker.RequireAsync` for its permission, as the two endpoints there do.
- **A permission**: add a constant and a `Permission` to `ReviewsPermissions` in `ReviewsContributions.cs`. Keep it lower case, dotted and prefixed with the plugin's name, such as `reviews.notes.delete`.
- **A setting**: add a property to `ReviewsSettings`, with a validation attribute such as `[Range]`. It is read per site with `ISettings<ReviewsSettings>`.
- **A hook**: implement `IBefore{Operation}Hook<T>` or `IAfter{Operation}Hook<T>` of `FluentCMS.Hooks`, as `ReviewsHook` does for `IAfterPublishHook<ContentDocument>`, and register it in `ConfigureServices`.

Add a test for each to `tests/Acme.Reviews.Tests/ReviewsPluginTests.cs`, which shows how a test makes a role with a permission, a key for it, and calls the endpoints.

## 4. Add to the admin half

- A page is a `.razor` file with `@page "/reviews/..."` and `[AdminPage]` carrying the same route, and a menu item is `[AdminMenuItem]` on a page.
- After every contribution attribute you add, change or remove, change `src/Acme.Reviews.Admin/wwwroot/fluentcms-admin.json` with it, then run `dotnet test`: the manifest test names each difference between the file and the attributes.
- A component reaches the half's services with `IAdminPluginServices.ProviderOf(GetType())`, as `ReviewsPage.razor` does, and draws itself with the `Fl*` components of `FluentCMS.Components`.
- A record the half reads from the server half is declared in the half, with source-generated JSON, as in `ReviewsApi.cs`.

[Writing an admin half](../admin-plugins.md) has every kind of contribution, such as field editors, list cells, actions and widgets.

## 5. Run it in a host

From the parent folder, make a host, or use yours, and reference the server half:

```bash
cd ..
dotnet new fluentcms -n MyCms
cd MyCms
dotnet add reference ../Acme.Reviews/src/Acme.Reviews/Acme.Reviews.csproj
```

The host discovers the plugin; to fix its place among the plugins, add `cms.AddPlugin<ReviewsPlugin>();` in `CmsSetup.Configure`. On SQLite the host applies the plugin's migrations at start; on a server database run `dotnet fluentcms migrate --environment Development` first. Start the host with `dotnet run` and check that `GET /api/management/v1/plugins`, with a management key, lists `reviews`.

A key or a user needs a role with `reviews.notes.manage` to call the endpoints; the role `Super Admin` has every permission.

## 6. Run the admin half

The prebuilt admin at `/admin` holds the first-party halves only. For the plugin's half, make an admin app, reference the half with its lazy line, and reference the app from the host:

```bash
cd ..
dotnet new fluentcms-admin -n MyAdmin
```

In `MyAdmin/MyAdmin.csproj`:

```xml
<ItemGroup>
  <ProjectReference Include="../Acme.Reviews/src/Acme.Reviews.Admin/Acme.Reviews.Admin.csproj" />
  <BlazorWebAssemblyLazyLoad Include="Acme.Reviews.Admin.wasm" />
</ItemGroup>
```

```bash
dotnet build MyAdmin
cd MyCms
dotnet add reference ../MyAdmin/MyAdmin.csproj
dotnet run
```

The app's build stops when the half has no lazy line, and names the line. The host now serves `MyAdmin` at `https://localhost:5443/admin/`, with the plugin's menu item under Content for a user who holds its permission ([README of the admin template](../../templates/fluentcms-admin/README.md)).

## Done when

- `dotnet build -warnaserror` and `dotnet test` pass in the plugin's solution.
- Each of the three migration sets has the new migration.
- The host starts with the plugin and lists it at `GET /api/management/v1/plugins`.
- The admin app builds with the half, and the host serves `fluentcms-admin.plugins.json` at `/admin/fluentcms-admin.plugins.json` with the half's assembly in it.
