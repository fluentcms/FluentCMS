# FluentCMS documentation

FluentCMS is a headless CMS for .NET 10. It comes as NuGet packages that you add to an ASP.NET Core host, a reference host image for Docker, and a Blazor WebAssembly admin. Developers define the content model in C#, or administrators define it in the admin; developers read content over the Delivery API, editors work in the admin, and AI agents work through an MCP server.

| Start here | For |
| --- | --- |
| [Getting started](getting-started.md) | a running host with the Blog sample in a few minutes |
| [Concepts](concepts.md) | content types, entries, publishing, plugins and access |
| [Frontend developers](frontend.md) | reading content from a website or an app, with the TypeScript or the C# client |
| [.NET developers](dotnet.md) | the host, content types in C#, plugins and their admin halves, tests |
| [Editors](editors.md) | working with content in the admin |
| [Content types in the admin](runtime-content-types.md) | defining content types without code or a deployment |
| [Approval workflows](workflows.md) | reviewing entries before they are published |
| [Administrators](administrators.md) | running, configuring, securing and backing up an instance |
| [Upgrade guides](upgrading.md) | what changes from one release to the next |

The reference is generated from the code: the [.NET API](api/index.md) of the packages that plugins and hosts compile against, and the [REST API](rest-api.md) of the Delivery and Management endpoints.

FluentCMS is open source, under the MIT license, on [GitHub](https://github.com/fluentcms/FluentCMS). To take part, read [Contributing](contribute.md).
