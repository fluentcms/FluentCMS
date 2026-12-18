# FluentCMS.Rendering

Renders [FluentCMS](https://github.com/fluentcms/FluentCMS) content in an ASP.NET Core frontend app that reads the Delivery API through `FluentCMS.Client`. It references no other FluentCMS package and runs in the frontend, never in the CMS host. Static server-side rendering is the supported render mode; Blazor WebAssembly is not, since the delivery key would reach the browser.

This version holds the site's settings and draft preview. The other components and endpoints of the [design](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0013-rendering-plugin.md), such as rich text, images, the SEO head and the sitemap, are added before 1.2.0 is released.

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

## Draft preview

The admin shows a draft in a frame of the site. The site maps the preview endpoints, and the type's preview template in the admin's settings area `preview` points to the start endpoint:

```csharp
builder.Services.AddHttpClient<FluentCmsClient>(http =>
{
    http.BaseAddress = new Uri("https://cms.example.com/");
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", builder.Configuration["FluentCms:Key"]);
});
app.MapFluentCmsPreview();
```

```json
{ "FluentCms": { "Rendering": { "Preview": { "AdminOrigin": "https://cms.example.com" } } } }
```

```text
https://www.example.com/fluentcms/preview?type=article&id={id}&locale={locale}&token={token}
```

The template of a type that is not localized, the default of the SDK, has no `{locale}`, which the host refuses there; such a link is read in the site's default locale, the first of `Locales`.

- **`Preview:AdminOrigin`** is the origin of the admin, which `MapFluentCmsPreview` needs; the app does not start when it is not an `http` or `https` origin or is the site's own `Origin`, since the admin keeps its refresh token on its origin. **`Preview:Path`** is where the endpoints are mapped, `/fluentcms/preview` by default; the admin's `PreviewOrigins` lists the site's origin.
- **Start**, `GET {Path}`, answers only a navigation of a frame (`Sec-Fetch-Dest: iframe`), since the admin opens it in its preview pane; any other gets 403. It reads the draft with the token, on a client of its own at the address of the app's `FluentCmsClient` that carries the token and never the app's key, which proves the token for that entry and locale. It then sets the cookie `__Host-fluentcms-preview` (`HttpOnly`, `Secure`, `SameSite=None`, `Partitioned`, `Path=/`, for the token's remaining life and at most a day) with the token, type, id and locale, and redirects with 303 to the path the type's route builds from the draft's own fields, never from the query, below the request's `PathBase`. A malformed link, a type without a route or a locale outside the site's answers 400, a token that has ended or that the host refuses 401, a host that does not answer 502, and a route that throws or does not give a local path 400. The template without its token, as the admin opens the published page, ends the preview as exit does.
- **Exit**, `GET {Path}/exit`, ends the cookie and goes to the published page of the entry the query or the cookie names, read with the app's key, or to the site's root below the `PathBase` when there is none.
- **Pages.** `IPreviewContext` is scoped: `IsActive` and `Entry` come from the cookie, and `ReadDraftAsync<T>` reads the draft with the token only at the path of the draft's route and for a `T` of its type, and is null otherwise or when the host refuses the token. Every other read stays published, with the key. A token reads no media route, so the media of a draft's rich text is read with the key, and only public assets show.

```razor
@inject IPreviewContext Preview
@inject FluentCmsClient Cms

@if (article is not null)
{
    @if (draft) { <PreviewBridge /> }
    <h1>@article.Title</h1>
}

@code {
    [Parameter] public string Slug { get; set; } = "";
    private Article? article;
    private bool draft;

    protected override async Task OnInitializedAsync()
    {
        article = await Preview.ReadDraftAsync<Article>();
        draft = article is not null;
        article ??= await Cms.GetByAsync<Article>("slug", Slug, new ContentQuery { Locale = "en" });
    }
}
```

- **Headers.** An answer to a request with the preview cookie, or to the endpoints, has `Cache-Control: no-store`, `Referrer-Policy: no-referrer`, `X-Robots-Tag: noindex` and `Content-Security-Policy: frame-ancestors` with the admin's origin, beside any policy of the app, whatever the page wrote. The package adds a base policy of the output cache that stores no such answer and gives such a request a key of its own, so it never gets a page the cache stored, whatever policy the page has. A CDN in front of the site must pass a request with the cookie to the app.
- **`PreviewBridge`** writes the custom element `fluentcms-preview` with the entry and the admin's origin, and its module `_content/FluentCMS.Rendering/preview-bridge.js`. Put it in the page that shows the draft. It speaks version 2 of the admin's `fluentcms-preview` protocol to the admin's origin only: `ready` when the draft is shown and on the admin's `hello`, a reload on `refresh`, and `navigated` when an enhanced navigation leaves the page. No message carries the token. A save that changes the route's fields reloads the old path, where no draft shows; the pane's Reload opens the new one.
- **The token** is never written to a page, a cookie the page can read or a log of the package. The start URL holds it in its query, so whatever records request URLs records it too: the "Request starting" line of `Microsoft.AspNetCore.Hosting.Diagnostics` at `Information` (keep `Microsoft.AspNetCore.Hosting` at `Warning` in production, as the templates of ASP.NET Core do), the access logs of a reverse proxy or a CDN, and the request telemetry of classic Application Insights.
- **Cookies.** The preview works in a browser that keeps partitioned (CHIPS) or third-party cookies in a frame of another site. A `CookiePolicy` whose `MinimumSameSitePolicy` is stricter than `None` rewrites the cookie and breaks the preview.
