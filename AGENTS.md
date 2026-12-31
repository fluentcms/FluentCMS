# AGENTS.md

Instructions for a coding agent, or any automated contributor, working in this repository. People read [CONTRIBUTING.md](CONTRIBUTING.md); this file points to it and to the other guides rather than repeating them, and lists the rules that are easiest to break.

## What this is

FluentCMS is a headless CMS for .NET 10. It ships as NuGet packages that a host adds to an ASP.NET Core app, a reference host image, a Blazor WebAssembly admin served at `/admin`, `dotnet new` templates, the `fluentcms` tool, and a C# and a TypeScript client. Content types are C# classes, or are defined at run time through the content types plugin; the Delivery API (`/api/delivery/v1`) reads published content and the Management API (`/api/management/v1`) does the rest.

## Layout

| Path | Holds |
| --- | --- |
| `src/FluentCMS.Sdk` | the public contract of plugins and host code: attributes, services, hooks, events |
| `src/FluentCMS.Plugins.Abstractions` | the plugin contract: `IPlugin`, `PluginDbContext<T>`, migrations of a plugin |
| `src/FluentCMS.Core` | the engine, one folder per area (`Schema`, `Storage`, `Content`, `Api`, `Identity`, `Authorization`, ...) |
| `src/FluentCMS.Data.Sqlite`, `.PostgreSql`, `.SqlServer` | the data providers and their system migrations |
| `src/FluentCMS.Host` | the reference host, its Dockerfile and compose file |
| `src/FluentCMS.Cli` | the `fluentcms` tool |
| `src/FluentCMS.Client`, `clients/typescript` | the C# client and `@fluentcms/client` |
| `src/FluentCMS.Rendering` | the rendering package, for a frontend app that reads the Delivery API through `FluentCMS.Client` |
| `src/FluentCMS.Generators`, `src/FluentCMS.Analyzers` | the source generator (typed field builders) and the schema analyzers |
| `src/FluentCMS.Testing` | `FluentCmsTestHost`, the in-process test host |
| `src/plugins/` | the first-party plugins: media (with S3 and Azure Blob), webhooks, GraphQL, MCP, AI assist, multi-site, search, workflows, content types |
| `admin/src/`, `admin/tests/` | the admin: the app, its libraries, the hosting package and the seven first-party admin halves |
| `templates/` | `fluentcms`, `fluentcms-admin` and `fluentcms-plugin`, packed by `templates/FluentCMS.Templates.csproj` |
| `samples/Blog` | the Blog sample host that the docs and tests use |
| `tests/` | one test project per package, plus `FluentCMS.Architecture.Tests` and the data tests |
| `eng/` | build and CI scripts, such as `eng/fresh-machine.ps1` and `eng/test-shards.sh` |
| `docs/` | the guides; `docs/planning/` holds the specifications, `docs/decisions/` the decision records |

## Layering

`tests/FluentCMS.Architecture.Tests` fails the build on a break of these rules (section 3.4 of the [backend technical specification](docs/planning/backend-technical-spec.md#34-architecture-tests), section 3.3 of the [admin technical specification](docs/planning/admin-technical-spec.md#33-architecture-tests)):

- HTTP, GraphQL and MCP code carries identity and intent only: `Api/*` never references `Storage/*` or `CmsDbContext`, and never evaluates a permission itself. Rules are enforced once, in the in-process services such as `IContentService<T>`.
- Only the content service and the storage layer touch `CmsDbContext` and the content tables; only `Authorization/*` reads the role permission tables.
- `FluentCMS.Sdk` references no implementation package. `FluentCMS.Plugins.Abstractions` references only the SDK, EF Core and ASP.NET Core.
- A plugin references `FluentCMS.Sdk` and `FluentCMS.Plugins.Abstractions` among FluentCMS packages, never `FluentCMS.Core`. Some plugins have tighter lists, named in the tests.
- `FluentCMS.Client` references no other FluentCMS package, and `FluentCMS.Rendering` references `FluentCMS.Client` only. Only the tool references the command-line parser.
- An admin assembly that runs in the browser references no server package and no user interface library but `FluentCMS.Components`. An admin half references `FluentCMS.Admin.Abstractions` and `FluentCMS.Components` only, and `FluentCMS.Admin.Hosting` is the only admin package that references Core.

## Build and test

You need the .NET SDK of `global.json`. The tests run on SQLite and need no database server or Docker.

```bash
dotnet build -c Release -warnaserror
dotnet test --project tests/FluentCMS.Core.Tests -c Release --no-build
dotnet test --project tests/FluentCMS.Core.Tests -c Release --no-build --filter-class "*ErrorCodeRegistryTests"
```

Run the test project, or the test class, that your change touches, by `--project` and `--filter-class`. Before a pull request, run the fast checks of [CONTRIBUTING.md](CONTRIBUTING.md#local-development) once. Do not run the whole suite locally for an issue: CI runs it. The data tests on PostgreSQL or SQL Server need Docker and `FLUENTCMS_TEST_PROVIDER` ([CONTRIBUTING.md](CONTRIBUTING.md#local-development)). Lint Markdown with:

```bash
npx --yes markdownlint-cli2 "**/*.md"
```

The TypeScript client builds and tests with `npm ci` and `npm test` in `clients/typescript`.

## Rules that are easy to break

- **Issue first.** Every change starts from an issue, and a pull request keeps to its issue. Name the branch `<issue-number>-<short-slug>`, cut from `main` or from the agreed `feature/*` branch, and put `Closes #<issue-number>` in the description. Titles are short and imperative, since pull requests are squash-merged.
- **No AI attribution.** Commits and pull requests carry no tool-generated co-author trailers and no "generated by" footers ([Authorship](CONTRIBUTING.md#authorship)).
- **Dependencies.** A new NuGet package, npm package or GitHub Action is named with its version in the issue before it is added. Versions live in `Directory.Packages.props`.
- **Migrations for three providers.** A change to a system table needs a migration in each of `FluentCMS.Data.Sqlite`, `.PostgreSql` and `.SqlServer` ([system migrations](docs/system-migrations.md)). A change to a plugin's model needs a migration in each of its sets `Migrations/Sqlite`, `PostgreSql` and `SqlServer` ([plugin migrations](docs/plugin-migrations.md)). Add `// <auto-generated />` as the first line of each new migration file. Never edit a migration that has shipped.
- **Public API files.** A public member added to or changed in `FluentCMS.Sdk`, `FluentCMS.Plugins.Abstractions`, `FluentCMS.Client`, `FluentCMS.Rendering`, `FluentCMS.Admin.Abstractions`, `FluentCMS.Admin` or `FluentCMS.Admin.Hosting` goes into the project's `PublicAPI.Unshipped.txt`, or the build fails with `RS0016`. A release moves the entries of the first five to `PublicAPI.Shipped.txt`, and a change to a shipped entry is a break, which waits for a major version ([releasing](docs/releasing.md#breaking-changes)). Public SDK types carry XML docs; implementation code does not.
- **Error codes.** A code is `FCMS` plus four digits, grouped by area. A new code is a constant of an `*ErrorCodes` class of its area and a line of `ErrorCodeRegistry` (`src/FluentCMS.Core/Api/Common/ErrorCodeRegistry.cs`), with the status a client sees; `ErrorCodeRegistryTests` fails on an unlisted or repeated code. Never reuse a code for another meaning.
- **Templates.** A file under `templates/` is packed as it is, with `{{version:<package>}}` replaced at pack time. Its conditionals (`#if (admin)`, `<!--#if (blog) -->`) and the names the template replaces (`FluentCms-App`, `Starter`, `starter-plugin`) must stay valid in every option; `templates/test-templates.sh` creates and builds each combination.
- **End-to-end tests of the admin.** A case waits through the helpers of `Ui` and never by a fixed delay; `EndToEndRulesTests` fails the build otherwise ([CONTRIBUTING.md](CONTRIBUTING.md#local-development)).
- **Docs with the change.** A change of behaviour updates the guide or README that describes it, and a change that breaks a plugin or a host is named in the notes of the next release under `docs/releases/`. The guides, the READMEs of the templates, the tool, the clients and the plugins, and the release notes are pages of the documentation site (`docfx.json`): a new guide goes into `docs/guides/toc.yml`, and a link to a file the site does not publish, such as a specification or a script, is a link to it on GitHub.

## Where decisions are

- The [specification](docs/planning/specification/README.md), sorted into Must, Should, Could and Won't, and its [decisions log](docs/planning/specification/12-decisions-log.md).
- The [backend technical specification](docs/planning/backend-technical-spec.md) and the [admin technical specification](docs/planning/admin-technical-spec.md): the architecture, conventions and milestones.
- [Decision records](docs/decisions/README.md) for choices made during implementation. A choice that none of these settles is proposed in an issue labelled `type:adr` before it is built.
- [ROADMAP.md](ROADMAP.md) for what comes next.

## Guides

- Scaffolding, step by step, for a project made with the templates: [a content type](docs/agents/content-type.md), [a plugin with its admin half](docs/agents/plugin.md) and [a frontend on the Delivery API](docs/agents/frontend.md).
- [Content migrations](docs/content-migrations.md), [system migrations](docs/system-migrations.md), [plugin migrations](docs/plugin-migrations.md), [writing an admin half](docs/admin-plugins.md), [approval workflows](docs/workflows.md), [host configuration](docs/host-configuration.md), [analyzer rules](docs/analyzers.md), [the `fluentcms` tool](src/FluentCMS.Cli/README.md) and [the templates](templates/README.md).
- Each template has an `AGENTS.md` of its own, for the project it makes.
