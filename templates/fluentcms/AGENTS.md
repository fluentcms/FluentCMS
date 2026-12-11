# AGENTS.md

Instructions for a coding agent working in this project, a FluentCMS host made with `dotnet new fluentcms`. [README.md](README.md) has the same ground in more detail.

<!--#if (sqlite) -->
It runs on SQLite.
<!--#elseif (postgresql) -->
It runs on PostgreSQL.
<!--#else -->
It runs on SQL Server.
<!--#endif -->
<!--#if (blog) -->
Its content types are the Blog sample, in `Blog/`, with a seeder that writes sample content at the first start.
<!--#else -->
Its content type is `Article`, in `Content/Article.cs`.
<!--#endif -->
<!--#if (admin) -->
It serves the admin at `/admin`, the prebuilt build of the `FluentCMS.Admin.Hosting` package.
<!--#endif -->

## Layout

| Path | Holds |
| --- | --- |
<!--#if (admin) -->
| `Program.cs` | the host: `AddFluentCms`, `UseFluentCms`, `MapFluentCms`, `MapFluentCmsOpenApi`, the command entry point `RunFluentCmsCommandAsync`, and the admin's `MapFluentCmsAdmin` after it |
<!--#else -->
| `Program.cs` | the host: `AddFluentCms`, `UseFluentCms`, `MapFluentCms`, `MapFluentCmsOpenApi` and the command entry point `RunFluentCmsCommandAsync` after them |
<!--#endif -->
| `CmsSetup.cs` | what the host and the design-time factory share: the schema, the data provider and the plugins (media, webhooks, search) |
<!--#if (blog) -->
| `Blog/` | the content types, the settings and the seeder of the Blog sample |
<!--#else -->
| `Content/` | the content types |
<!--#endif -->
| `CmsContextFactory.cs` | the design-time factory that `fluentcms migrations add` builds the content model with |
| `Migrations/Content/` | the content migrations, written by `fluentcms migrations add` |
| `appsettings.json`, `appsettings.Development.json` | the connection string `ConnectionStrings:FluentCms` and the `FluentCms` options |
| `.config/dotnet-tools.json` | the `fluentcms` tool, pinned at the version of the FluentCMS packages |

Every class of the project marked `[Collection]`, `[Singleton]`, `[Component]` or `[Block]` is a content type: `CmsSetup.BuildSchema` reads them from the assembly, so a new type needs no registration.

## Run

```bash
dotnet run
```

The host listens on `https://localhost:5443`, with the ASP.NET Core development certificate (`dotnet dev-certs https --trust`). `/health/ready` answers once it is ready, and the OpenAPI document is at `/openapi/v1.json` in Development.

<!--#if (sqlite) -->
In Development on SQLite, schema sync creates the tables of the content types in `fluentcms.db` and adds the column of a new field, so a changed class needs only a new start. A change it cannot apply, such as a new required field on a table that has rows, is logged as a warning: delete `fluentcms.db` and start again.
<!--#else -->
The connection string of `appsettings.Development.json` names a local server without a password. Keep the password in user secrets (`dotnet user-secrets set "ConnectionStrings:FluentCms" "<connection string>"`) or in `ConnectionStrings__FluentCms`, never in a file of the project. The tables come from migrations, so add and apply them, as below, before the first start.
<!--#endif -->

## The fluentcms tool

```bash
dotnet tool restore
dotnet fluentcms --help
```

<!--#if (admin) -->
Run its commands in this folder. A command builds the project and runs inside the host, with its configuration and plugins, so `Program.cs` keeps the call to `RunFluentCmsCommandAsync` after `MapFluentCmsOpenApi` and before `MapFluentCmsAdmin` and `RunAsync()`. Commands run in Production unless told otherwise: pass `--environment Development` to read `appsettings.Development.json` and the user secrets, as `dotnet run` does. Stop a running host first, or pass `--no-build`, since the build cannot write over a running host.
<!--#else -->
Run its commands in this folder. A command builds the project and runs inside the host, with its configuration and plugins, so `Program.cs` keeps the call to `RunFluentCmsCommandAsync` after `MapFluentCmsOpenApi` and before `RunAsync()`. Commands run in Production unless told otherwise: pass `--environment Development` to read `appsettings.Development.json` and the user secrets, as `dotnet run` does. Stop a running host first, or pass `--no-build`, since the build cannot write over a running host.
<!--#endif -->

```bash
dotnet fluentcms user create --email you@example.com --role "Super Admin" --password-stdin --environment Development
dotnet fluentcms apikey create --name website --class delivery --role Editor --environment Development
```

The password is read from standard input, at least 12 characters. A key is shown once and sent as `Authorization: ApiKey <key>`; `--class` is `delivery` (published content), `preview` (drafts too) or `management`.

## Add a content type

<!--#if (blog) -->
New types go in `Blog/`, beside the types of the sample, or in a folder of their own.
<!--#else -->
New types go in `Content/`, beside `Article.cs`.
<!--#endif -->

1. Add a class there, derived from `ContentItem` and marked `[Collection("name")]`, with an attribute of `FluentCMS.Schema` on each field, such as `[Text]`, `[Slug]`, `[RichText]`, `[DateTime]`, `[Relation]` or `[Media]`. Copy the shape of an existing type.
2. Build: `dotnet build`. The analyzers report a wrong attribute as an `FCMS0xxx` error, and the source generator writes a typed filter and sort builder per type, such as `ArticleFields`.

<!--#if (sqlite) -->
Then, in Development, run again: schema sync makes the table. For a database that schema sync does not make, such as production, add and apply a migration as below.
<!--#else -->
Then add and apply a migration, as below.
<!--#endif -->

The type is served at `/api/delivery/v1/<name>` and `/api/management/v1/content/<name>`. The [content type guide](https://github.com/fluentcms/FluentCMS/blob/main/docs/agents/content-type.md) has every step with examples.

## Migrations

```bash
dotnet fluentcms migrations add AddProduct
dotnet fluentcms migrate --environment Development
```

`migrations add` compares the content types with the newest migration and writes the difference to `Migrations/Content`, for this project's provider only. It refuses a change that loses data, such as a removed field, unless you pass `--allow-destructive`; a renamed field keeps its values with `[FormerNames("old")]` on the new property. `migrate` applies what is pending in every stream: the system tables, the plugins' tables and the content tables. `dotnet fluentcms migrate --check --environment Development` exits with 1 while a migration is pending.
<!--#if (sqlite) -->

The first migration holds every content type. A `fluentcms.db` that schema sync made has no content history, so `migrate` fails on it with `table "cms_article" already exists`: delete the file, and its content, to make it again from the migrations. On SQLite the host also applies pending migrations at start (`FluentCms:Database:MigrateOnStartup`).
<!--#endif -->

## Types for a front end or a .NET client

```bash
dotnet fluentcms generate typescript --output ../web/src/cms
dotnet fluentcms generate csharp --namespace MyApp.Cms --output ../MyApp/Cms
dotnet fluentcms generate openapi --output openapi.json
```

Each reads the schema of this project without starting it; `--url <instance>`, with a management key in `FLUENTCMS_TOKEN`, reads a running instance instead. Run the command again after each change of the content types. The [frontend guide](https://github.com/fluentcms/FluentCMS/blob/main/docs/agents/frontend.md) shows a front end built on the output.

## Add a plugin

Reference its package or project, then add it inside `CmsSetup.Configure`, beside the others:

```csharp
cms.AddPlugin<ReviewsPlugin>();
```

A host also discovers a referenced plugin without the call; the call fixes its place in the order. A plugin with tables brings its own migrations, which `dotnet fluentcms migrate` applies. `dotnet new fluentcms-plugin` makes a plugin of your own, and the [plugin guide](https://github.com/fluentcms/FluentCMS/blob/main/docs/agents/plugin.md) has the steps.
<!--#if (admin) -->

The prebuilt admin at `/admin` holds the first-party admin halves only. For a plugin's own admin half, make an admin app with `dotnet new fluentcms-admin`, add the half to it, and reference the app's project from this host, which then serves that app at `/admin` ([README.md](README.md#the-admin)).
<!--#endif -->

## Tests

The template makes no test project. A test project of xUnit v3 that references this project and `FluentCMS.Testing` boots the content types in process on SQLite with `new FluentCmsTestHost().WithContentTypes<Article>()`; the content type guide has an example.

## Do not edit by hand

- `Migrations/Content/`: the files that `migrations add` writes. To undo the newest migration before it is applied anywhere, run `dotnet fluentcms migrations remove`; once it is applied, add a migration that undoes it.
- The output of `generate typescript` and `generate csharp`, which marks its files as generated and replaces them on the next run.
- The FluentCMS package versions and the version of the tool in `.config/dotnet-tools.json`: they move together, to one version.
- The call to `RunFluentCmsCommandAsync` in `Program.cs`, which every command of the tool needs.

## More

- [README.md](README.md) of this project
- [Content migrations](https://github.com/fluentcms/FluentCMS/blob/main/docs/content-migrations.md), [host configuration](https://github.com/fluentcms/FluentCMS/blob/main/docs/host-configuration.md) and [analyzer rules](https://github.com/fluentcms/FluentCMS/blob/main/docs/analyzers.md)
- [The `fluentcms` tool](https://github.com/fluentcms/FluentCMS/blob/main/src/FluentCMS.Cli/README.md)
