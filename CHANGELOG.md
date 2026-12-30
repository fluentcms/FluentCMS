# Changelog

The releases of FluentCMS, newest first. Each links to its notes, which name every change that breaks a plugin or a host built on the release before.

## Versions

Every package, the image of the reference host and `@fluentcms/client` carry one version. A version with a pre-release part, such as `1.0.0-preview.1`, is a preview: it may break the public contract and makes no promise to upgrade a database. From 1.0.0 the contract packages (`FluentCMS.Sdk`, `FluentCMS.Plugins.Abstractions` and `FluentCMS.Admin.Abstractions`) follow semantic versioning, and from 1.2.0 `FluentCMS.Rendering` does too. [Releasing](docs/releasing.md) has the details.

## 1.4.0 (29 Dec 2026)

The fourth minor release after 1.0.0, with autosave: what an editor types in an entry is kept on the server, for that user only, until it is saved or discarded. `FluentCMS.Rendering` gains a receiver for the webhooks of the CMS, which evicts the cached pages a change touches, and a preview template can keep the preview token out of the address and so out of access logs. Fixes since 1.3.0 are in, among them one for writes on SQLite that waited for each other until they timed out. Code built against 1.3.0 compiles without a change, unless it has a content type named `autosave`, and a database of 1.3.0 upgrades in place, with one system migration.

[Notes](docs/releases/1.4.0.md) and [GitHub release](https://github.com/fluentcms/FluentCMS/releases/tag/v1.4.0).

## 1.3.0 (23 Dec 2026)

The third minor release after 1.0.0, with approval workflows: `FluentCMS.Plugins.Workflows`, a new plugin with its admin half, takes an entry through review stages before it is published, with assignees, a review queue and notifications. Core gains the publish gate, which any plugin can use, and the admin contract a panel beside the form of an entry. Ending every session of a user or a member now ends the sign-in of their browsers too. Code built against 1.2.0 compiles without a change, but for a warning on a C# class of a content type with a field `publishGate`, and a database of 1.2.0 upgrades in place; the workflows plugin has migrations of its own.

[Notes](docs/releases/1.3.0.md) and [GitHub release](https://github.com/fluentcms/FluentCMS/releases/tag/v1.3.0).

## 1.2.0 (19 Dec 2026)

The second minor release after 1.0.0, with `FluentCMS.Rendering`, a new package that renders FluentCMS content in a .NET frontend: rich text, images with `srcset`, the SEO head, draft preview, a sitemap and robots. An administrator ends every session of a user or a member at once, the admin is on `FluentCMS.Components` 1.2.0, and fixes since 1.1.0 are in. Code built against 1.1.0 compiles without a change, and a database of 1.1.0 upgrades in place; the media plugin has one migration.

[Notes](docs/releases/1.2.0.md) and [GitHub release](https://github.com/fluentcms/FluentCMS/releases/tag/v1.2.0).

## 1.1.0 (15 Dec 2026)

The first minor release after 1.0.0, with the follow-ups of its reviews: fixes in the admin, content, identity, storage, the plugins and the tools, new commands of the `fluentcms` tool, and the admin on `FluentCMS.Components` 1.1.0. Code built against 1.0.0 compiles without a change, and a database of 1.0.0 upgrades in place; the search plugin has one migration.

[Notes](docs/releases/1.1.0.md) and [GitHub release](https://github.com/fluentcms/FluentCMS/releases/tag/v1.1.0).

## 1.0.0 (11 Dec 2026)

The first release that is not a preview. It has the code of `1.0.0-preview.4` and freezes the public contract: `FluentCMS.Sdk`, `FluentCMS.Plugins.Abstractions` and `FluentCMS.Admin.Abstractions` follow semantic versioning from now on, and a database of `1.0.0-preview.4` upgrades in place. The other packages of the admin and the six admin halves stay a preview.

[Notes](docs/releases/1.0.0.md) and [GitHub release](https://github.com/fluentcms/FluentCMS/releases/tag/v1.0.0).

## 1.0.0-preview.4 (11 Dec 2026)

The fourth preview, with the contract changes made before 1.0.0 freezes the contract: a rich text field names the block types it takes, webhooks and MCP prompts and instructions require `If-Match` on their saves, and a host calls `RunFluentCmsCommandAsync` after `MapFluentCmsOpenApi`. A database that the webhooks or MCP plugin wrote with an earlier preview is recreated. A documentation site, `llms.txt` and the documentation as MCP resources are new.

[Notes](docs/releases/1.0.0-preview.4.md) and [GitHub release](https://github.com/fluentcms/FluentCMS/releases/tag/v1.0.0-preview.4).

## 1.0.0-preview.3 (10 Dec 2026)

The third preview. The admin's view layer is rebuilt on the [FluentCMS.Components](https://github.com/fluentcms/FluentCMS.Components) package: `FluentCMS.Admin.Components` is no longer a package, an admin half references `FluentCMS.Components`, and a database of an earlier preview is recreated.

[Notes](docs/releases/1.0.0-preview.3.md) and [GitHub release](https://github.com/fluentcms/FluentCMS/releases/tag/v1.0.0-preview.3).

## 1.0.0-preview.2 (25 Nov 2026)

The second preview, the first with the admin, in its three distributions: served at `/admin` by the reference image and by a host of `dotnet new fluentcms`, a prebuilt static build on the GitHub release, and an app of your own from `dotnet new fluentcms-admin`.

[Notes](docs/releases/1.0.0-preview.2.md) and [GitHub release](https://github.com/fluentcms/FluentCMS/releases/tag/v1.0.0-preview.2).

## 1.0.0-preview.1 (16 Nov 2026)

The first public preview of the backend: the engine with the Delivery and Management APIs and the authorization server, the data providers for SQLite, PostgreSQL and SQL Server, the first-party plugins, the `fluentcms` tool and the templates, two minimal clients, and the reference host as an image. The admin, the documentation site and the starters were not part of it.

[Notes](docs/releases/1.0.0-preview.1.md) and [GitHub release](https://github.com/fluentcms/FluentCMS/releases/tag/v1.0.0-preview.1).

## Before the restart

The 0.0.x releases of 2024 belong to the earlier code, which stays under `archive/*` and is not maintained.
