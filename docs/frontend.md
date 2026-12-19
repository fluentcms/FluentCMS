# Frontend developers

A frontend reads published content from the Delivery API, `/api/delivery/v1`, with an API key or without one, as the instance allows.

- [The REST API](rest-api.md): every Delivery and Management route, with its parameters and answers.
- [The TypeScript client](../clients/typescript/README.md): `@fluentcms/client`, with the types `fluentcms generate typescript` writes.
- [The C# client](../src/FluentCMS.Client/README.md): `FluentCMS.Client`, with the types `fluentcms generate csharp` writes.
- [Scaffold a frontend on the Delivery API](agents/frontend.md): the steps, from a key to a page.
- [Render content in a .NET frontend](rendering.md): `FluentCMS.Rendering`, with Blazor components and Razor tag helpers for rich text, images with `srcset`, the SEO head, draft preview, and a sitemap and robots.
- [The GraphQL plugin](../src/plugins/FluentCMS.Plugins.GraphQL/README.md): the same content over GraphQL.

Still to be written: a guide to queries on the Delivery API (filters, sorting, paging and locales), preview of drafts in a frontend that is not on .NET, and webhooks that rebuild a site.
