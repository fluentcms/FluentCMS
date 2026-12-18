# FluentCMS.Rendering

Renders [FluentCMS](https://github.com/fluentcms/FluentCMS) content in an ASP.NET Core frontend app that reads the Delivery API through `FluentCMS.Client`. It references no other FluentCMS package and runs in the frontend, never in the CMS host. Static server-side rendering is the supported render mode; Blazor WebAssembly is not, since the delivery key would reach the browser.

This version holds the site's settings, the sitemap and robots. The components and endpoints of the [design](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0013-rendering-plugin.md), such as rich text, images, the SEO head and draft preview, are added before 1.2.0 is released.

## The site

```csharp
builder.Services.AddFluentCmsRendering(rendering =>
{
    rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");
});
```

```json
{
  "FluentCms": {
    "Rendering": {
      "Origin": "https://www.example.com",
      "Locales": ["en", "fr-CA"]
    }
  }
}
```

- **`Origin`** is the public origin of the site, an `http` or `https` origin with no path, query or fragment, kept as scheme, host and port (`https://www.example.com/` becomes `https://www.example.com`). Absolute URLs are built from it, never from a request's `Host`.
- **`Locales`** are the locales of the site, well-formed BCP 47 tags written in the casing of FluentCMS (`en-us` becomes `en-US`), each once; the first is the default. The locales of configuration and those the code adds are one list, so a locale listed in both is refused as a duplicate.
- **`Routes`** say once how an entry of a type becomes a path of the site, with the fields the path reads. A route reads only the entry's `Type`, `Id`, `Locale` and the fields it lists, and returns a path that starts with a single `/`. It is not routing: the app keeps its own `@page` routes.

`AddFluentCmsRendering` binds the section `FluentCms:Rendering` and then applies the code, and the app does not start when `Origin` is missing or not an origin, or `Locales` is empty, malformed or lists a locale twice; the error names each key.

## Sitemap and robots

```csharp
builder.Services.AddHttpClient<FluentCmsClient>(http => { /* the host's address and a delivery key */ });
builder.Services.AddOutputCache();
builder.Services.AddFluentCmsRendering(rendering =>
{
    rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}").Sitemap = true;
});

var app = builder.Build();
app.UseOutputCache();
app.MapFluentCmsSitemap();
app.MapFluentCmsRobots();
```

**`MapFluentCmsSitemap`** maps `/sitemap.xml`, the published entries of the routed types whose `Sitemap` is `true`, in each locale of the site, read through the app's `FluentCmsClient`.

- Each URL has `lastmod` and, when the entry has another address in another locale, `xhtml:link` alternates with `x-default` for the default locale. An address that locales share is listed once.
- A row with a field of its route that is empty, or that was read from a fallback locale, is left out.
- A singleton with no entry in a locale is left out, and logged at debug level. A type the Delivery API answers 404 for in every locale, such as a misspelled one or one the key does not read, is left out and logged as an error. Any other refusal fails the request.
- Past 50,000 URLs `/sitemap.xml` is a sitemap index of `/sitemap-1.xml`, `/sitemap-2.xml` and on.
- With an output cache (`AddOutputCache`), the entries are read once, 100 in a request or fewer when the host allows fewer, for the index and every numbered file, and the answers are kept for six hours. They are tagged `sitemap` and with the name of each listed type, so that the app's webhook refreshes them with `EvictByTagAsync`. Without an output cache, every request reads them again.
- `app.MapFluentCmsSitemap().CacheOutput(policy => policy.Expire(TimeSpan.FromHours(1)))` sets another duration.
- A very large site may still meet the rate limit of its key, 600 requests a minute by default ([rate limits](https://github.com/fluentcms/FluentCMS/blob/main/docs/host-configuration.md#rate-limits)).

**`MapFluentCmsRobots`** maps `/robots.txt`, which names the sitemap and disallows `/fluentcms/preview`. Outside the `Production` environment it disallows the whole site.

- `FluentCms:Rendering:Robots:Lines` are written after the lines for every user agent, such as `Disallow: /search`.
- `FluentCms:Rendering:Robots:IndexOutsideProduction` set to `true` writes the production file in every environment.
