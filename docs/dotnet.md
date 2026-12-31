# .NET developers

A host is an ASP.NET Core app that adds FluentCMS with `AddFluentCms()`. Content types are C# classes, or are [defined in the admin](runtime-content-types.md), and plugins are NuGet packages on the public SDK.

- [Host configuration](host-configuration.md): the settings of a host and the endpoints it maps.
- [Scaffold a content type](agents/content-type.md), [content migrations](content-migrations.md) and [analyzer rules](analyzers.md).
- [Scaffold a plugin](agents/plugin.md), [plugin migrations](plugin-migrations.md) and [writing an admin half](admin-plugins.md).
- [Approval workflows](workflows.md): stages an entry goes through before it is published, defined in C#.
- [The test host](../src/FluentCMS.Testing/README.md): `FluentCmsTestHost`, for integration tests on SQLite.
- [The .NET API](api/index.md): `FluentCMS.Sdk`, `FluentCMS.Plugins.Abstractions` and `FluentCMS.Admin.Abstractions`.

The first-party plugins: [media](../src/plugins/FluentCMS.Plugins.Media/README.md) (with [S3](../src/plugins/FluentCMS.Plugins.Media.S3/README.md) and [Azure Blob](../src/plugins/FluentCMS.Plugins.Media.AzureBlob/README.md)), [webhooks](../src/plugins/FluentCMS.Plugins.Webhooks/README.md), [GraphQL](../src/plugins/FluentCMS.Plugins.GraphQL/README.md), [MCP](../src/plugins/FluentCMS.Plugins.Mcp/README.md), [AI assist](../src/plugins/FluentCMS.Plugins.AiAssist/README.md), [multi-site](../src/plugins/FluentCMS.Plugins.MultiSite/README.md), [search](../src/plugins/FluentCMS.Plugins.Search/README.md), [workflows](../src/plugins/FluentCMS.Plugins.Workflows/README.md) and [content types](../src/plugins/FluentCMS.Plugins.ContentTypes/README.md).
