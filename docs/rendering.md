# Render content in a .NET frontend

`FluentCMS.Rendering` renders FluentCMS content in an ASP.NET Core frontend that reads the Delivery API through `FluentCMS.Client`: rich text with its links and images, images with `srcset`, the SEO head, draft preview, and a sitemap and robots. It serves Blazor pages, with components, and Razor Pages and MVC views, with tag helpers. This guide takes you through a site from start to finish; the [package README](../src/FluentCMS.Rendering/README.md) is the reference for every option and parameter.

The package runs in the frontend, never in the CMS host, and references no FluentCMS package but the client ([decision record 0013](decisions/0013-rendering-plugin.md)). The delivery key stays on the frontend's server, so static server-side rendering is the supported Blazor render mode. The rich text and image components need no request and render in any mode, but Blazor WebAssembly is not supported, since the key would reach the browser.

For a Blazor site you can also start from [fluentcms/starter-blazor](https://github.com/fluentcms/starter-blazor), which is built on this package. The examples here use the content types of the Blog sample (`dotnet new fluentcms --sample blog`) and the classes `fluentcms generate csharp` writes for them ([Scaffold a frontend](agents/frontend.md#2b-c)).

## Install and configure

Add the client and the package at the version of the host's FluentCMS packages:

```bash
dotnet add package FluentCMS.Client --version <version>
dotnet add package FluentCMS.Rendering --version <version>
```

Register the client with the host's address and a delivery key, then the package with a route for each type the site shows:

```csharp
using System.Net.Http.Headers;
using FluentCMS.Client;
using FluentCMS.Rendering;
using Site.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient<FluentCmsClient>(http =>
{
    http.BaseAddress = new Uri(builder.Configuration["FluentCms:Url"]!);
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", builder.Configuration["FluentCms:Key"]);
});

builder.Services.AddRazorComponents();
builder.Services.AddOutputCache();
builder.Services.AddFluentCmsRendering(rendering =>
{
    rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}").Sitemap = true;
    rendering.Routes.Map("author", ["slug"], entry => $"/authors/{entry["slug"]}");
    rendering.RichText.Block<CalloutBlock>("callout");
});

var app = builder.Build();

app.UseOutputCache();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>();
app.MapFluentCmsPreview();
app.MapFluentCmsSitemap();
app.MapFluentCmsRobots();

app.Run();
```

`appsettings.json` holds the site; the key comes from the environment or a secret store, never from a file in the repository:

```json
{
  "FluentCms": {
    "Url": "https://cms.internal.example.com/",
    "Rendering": {
      "Origin": "https://www.example.com",
      "MediaUrl": "https://cms.example.com",
      "Locales": ["en", "fr"],
      "TitleSuffix": " | Example",
      "Preview": {
        "AdminOrigin": "https://cms.example.com"
      }
    }
  }
}
```

- **`Origin`** is the public origin of the site. Canonical URLs, alternates, the sitemap and robots are built from it, never from a request's `Host`.
- **`MediaUrl`** is where a visitor's browser loads `/media/...` from: the public address of the CMS, a CDN in front of it, or the site's own origin when it proxies `/media`. It is not `FluentCms:Url`, which may be an internal address. Images need it.
- **`Locales`** are the site's locales; the first is the default, used for `x-default` and for a read that names none.
- **`TitleSuffix`** follows the title in `<title>`.
- **`Preview:AdminOrigin`** is the admin's origin, which `MapFluentCmsPreview` needs ([Preview drafts](#preview-drafts)).

The app does not start when `Origin` is missing or not an origin, or `Locales` is empty, malformed or lists a locale twice; the error names the key. The root component writes the head through `<HeadOutlet />`:

```razor
<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <base href="/" />
    <HeadOutlet />
</head>
<body>
    <Routes />
    <script src="_framework/blazor.web.js"></script>
</body>
</html>
```

Add `@using FluentCMS.Client`, `@using FluentCMS.Rendering` and `@using Microsoft.Extensions.Options` to `_Imports.razor`.

## Routes

A route says once how an entry of a type becomes a path of the site, with the fields the path reads. Entry links in rich text, the canonical URL, the `hreflang` alternates, the preview redirect and the sitemap all use it. It is not routing: the app keeps its own `@page` routes, which must answer the paths the routes give.

- A route reads only the entry's `Type`, `Id`, `Locale` and the fields it lists, and returns a path that starts with a single `/`. Asking for a field it does not list throws.
- A field is the entry's own or a component's, such as `seo.slug`, not a related entry's, such as `category.slug`.
- A whole date and time, such as `publishedAt`, is given as the Delivery API writes it, `2026-12-31T10:00:00Z`. Let the page read the segment as a date and time and not compare it as text, since some paths of 1.4.0 ended in `+00:00`.
- `Sitemap = true` lists the type's entries in the sitemap.
- A site under a base path, such as `/shop`, puts it in the paths its routes give, since `Origin` has no path.

A list page, a menu or a link of the app's own takes the path of an entry from its route with `PathOf`, new in 1.5.0:

```razor
@page "/{Locale}/articles"
@inject FluentCmsClient Cms
@inject IOptions<RenderingOptions> Site

<ul>
    @foreach (var item in items)
    {
        <li><a href="@Site.Value.Routes.PathOf(item, Locale)">@item.Title</a></li>
    }
</ul>

@code {
    [Parameter] public string Locale { get; set; } = "";
    private IReadOnlyList<Article> items = [];

    protected override async Task OnInitializedAsync() =>
        items = (await Cms.ListAsync<Article>(new ContentQuery { Locale = Locale, Fields = ["title", "slug"] })).Items;
}
```

It is computed as the sitemap computes its paths. It is null, which writes no `href`, for a type with no route and for an entry whose route field is empty, was not read or came from a fallback locale, whose value gives no path of the site or makes the route throw, or that was read in another locale than the one asked for. Read a long list with `Fields`, as here, since each call serialises the entry. The [package README](../src/FluentCMS.Rendering/README.md#the-path-of-an-entry) has the details.

## A page

The page of an article reads the draft when the admin previews it and the published entry otherwise, loads the references of its rich text, reads its translations for `hreflang`, and renders the head, the image and the body:

```razor
@page "/{Locale}/articles/{Slug}"
@inject FluentCmsClient Cms
@inject RichTextLoader Loader
@inject IPreviewContext Preview
@inject IOptions<RenderingOptions> Site

@if (article is null)
{
    <p>Not found.</p>
}
else
{
    <CmsHead Title="@(article.Seo?.MetaTitle ?? article.Title)" Description="@article.Seo?.MetaDescription"
             Image="ImageAsset.From(article.Hero)" Entry="article" Translations="translations" OpenGraphType="article" />

    @if (draft)
    {
        <PreviewBridge />
    }

    <article>
        <h1>@article.Title</h1>
        <CmsImage Image="ImageAsset.From(article.Hero)" Sizes="(min-width: 60rem) 60rem, 100vw" loading="eager" />
        <CmsRichText Value="article.Body" References="references" />
    </article>
}

@code {
    [Parameter] public string Locale { get; set; } = "";
    [Parameter] public string Slug { get; set; } = "";

    private Article? article;
    private bool draft;
    private ResolvedReferences? references;
    private readonly List<Article> translations = [];

    protected override async Task OnInitializedAsync()
    {
        if (!Site.Value.Locales.Contains(Locale))
        {
            return;
        }

        var query = new ContentQuery { Locale = Locale, Populate = ["hero"] };
        article = await Preview.ReadDraftAsync<Article>(query);
        draft = article is not null;
        try
        {
            article ??= await Cms.GetByAsync<Article>("slug", Slug, query);
        }
        catch (FluentCmsProblemException problem) when (problem.Status == System.Net.HttpStatusCode.NotFound)
        {
            return;
        }

        references = await Loader.LoadAsync(RichTextReferences.Find(article.Body), Locale);

        foreach (var other in Site.Value.Locales.Where(locale => locale != Locale))
        {
            try
            {
                translations.Add(await Cms.GetAsync<Article>(article.Id, new ContentQuery { Locale = other }));
            }
            catch (FluentCmsProblemException problem) when (problem.Status == System.Net.HttpStatusCode.NotFound)
            {
            }
        }
    }
}
```

`fluentcms generate csharp` types a rich text field as `JsonElement?`, which `CmsRichText` and `RichTextReferences.Find` take as it is; an empty field renders nothing.

## Rich text

`CmsRichText` renders a rich text value from the JSON the Delivery API returns, with the elements FluentCMS's own renderer writes: paragraphs, headings, lists, block quotes, code blocks, rules, line breaks, images, and the marks bold, italic, underline, strike, code and links. Nothing the document holds is written as markup: text and attributes are encoded, and a link's URL passes the host's rule, with the schemes of `FluentCms:Rendering:RichText:LinkSchemes` (`http`, `https`, `mailto` and `tel` by default). A link that fails keeps its text, and a link that opens a new tab gets `rel="noopener noreferrer"`. A node of a type this version does not know renders its children, so content of a newer host still renders.

The app shapes the output with components and classes:

```csharp
builder.Services.AddFluentCmsRendering(rendering =>
{
    rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}").Sitemap = true;
    rendering.RichText.Block<CalloutBlock>("callout");
    rendering.RichText.Node<Figure>("media");
    rendering.RichText.Classes["p"] = "leading-7";
    rendering.RichText.Classes["h2"] = "text-2xl font-semibold";
});
```

- **Inline blocks** render the component registered for their type, which takes the block as `Block`. A block type with no component renders nothing.

  ```razor
  @* CalloutBlock.razor *@
  <aside class="callout">@Block.Data.GetProperty("text").GetString()</aside>

  @code {
      [Parameter] public RichTextBlock Block { get; set; } = default!;
  }
  ```

- **Built-in nodes** can be replaced by a component, which takes the node as `Node`, with its attributes as stored and its rendered `Children`. A URL in the attributes has not been checked. A replacement of `media` gets the `<img>` as its children, for a figure with a caption:

  ```razor
  @* Figure.razor *@
  <figure class="figure">
      @Node.Children
      @if (Node.Attributes.TryGetProperty("title", out var title) && title.GetString() is { Length: > 0 } caption)
      {
          <figcaption>@caption</figcaption>
      }
  </figure>

  @code {
      [Parameter] public RichTextNode Node { get; set; } = default!;
  }
  ```

- **Classes** set a class per element name, such as `p`, `h2`, `a` or `img`, for utility CSS.

A component of a block list field (`blocks`) is not part of rich text, and the package has none: dispatch the blocks by their type in the page.

### Links and images in rich text

A rich text value holds only ids for its entry links and images. `RichTextReferences.Find` lists them, of one value or of every rich text field of the page, and `RichTextLoader.LoadAsync` reads them through the app's client before the page renders, as the page above does:

- **Entry links** are read published, in the locale given, with one list read for each type for every 99 ids, and get the path their type's route gives. A link to a type with no route, or to an entry that is not published in that locale, keeps its text without `href`. A read that fails is logged as a warning and the page still renders.
- **Images** are read from the Delivery media route, one read for each asset, and drawn by `CmsImage`. A private asset, or a file that is not an image, renders nothing.
- A batch of 99 ids makes a query string of about 3.7 KB. A server or proxy between the app and the CMS must take it: IIS allows 2,048 characters by default, so raise `maxQueryString` where the CMS runs behind IIS.
- `ResolvedReferences.PathOf(type, id)` and `ImageOf(id)` give the same paths and images to markup of the app's own.
- A loader of the app's own, or a test of its components, builds the references with `new ResolvedReferences(paths, images)`, new in 1.5.0 ([an example](../src/FluentCMS.Rendering/README.md#references-of-your-own)).

## Images and `srcset`

The media plugin signs a ladder of widths for each image, the site's media setting `responsiveWidths` (320, 640, 960, 1280 and 1920 pixels by default, below the image's own width, and the image's own), and answers them as `urls.sources` ([media plugin](../src/plugins/FluentCMS.Plugins.Media/README.md)). A frontend so builds a `srcset` without the signing key. The ladder is a setting of each site, in the settings area `media`.

```razor
<CmsImage Image="ImageAsset.From(article.Hero)" Sizes="(min-width: 60rem) 50vw, 100vw" />
<CmsImage Image="ImageAsset.From(article.Hero)" loading="eager" class="hero" />
<CmsImage Image="ImageAsset.From(author.Avatar)" Preset="avatar" Alt="" width="64" height="64" />
```

- **`ImageAsset.From`** takes a populated media field (`Populate = ["hero"]`), and answers null, which draws nothing, for no asset, a field that was not populated, a private asset and a file that is not an image.
- **`srcset`** lists every source and `src` is the widest up to 1280 pixels. An image with no sources, such as an SVG, gets its original and no `srcset`.
- **`Sizes`** says how wide the page draws the image, `100vw` by default.
- **`width` and `height`** are the asset's, so the layout does not shift; let the CSS scale it, such as `img { max-width: 100%; height: auto; }`.
- **`Alt`** replaces the asset's alternative text, and `Alt=""` marks the image decorative. With neither, the attribute is left out, so an accessibility audit finds the image.
- **`Preset`** writes that preset's single URL, for a cropped aspect ratio, without `srcset`, `width` or `height`.
- The image is `loading="lazy"` and `decoding="async"`; any other attribute is written on the `<img>`.

## The SEO head

`CmsHead` writes the head from what the page gives it, mapped from the page's own fields, since FluentCMS has no standard SEO content type:

- the title with the suffix, `description`, and `robots` when `NoIndex` is set or a draft is previewed;
- the canonical URL, `Origin` and the path the route of `Entry` gives, or `Path` for a page with no routed entry; none for an entry whose route field is empty, was read from a fallback locale, gives no path of the site or makes the route throw, unless `Path` gives one;
- `hreflang` alternates from `Translations`, the same entry read in the site's other locales, with `x-default` for the default locale, as the sitemap writes them;
- Open Graph (`og:title`, `og:description`, `og:url`, `og:type`, `og:locale` and its alternates for locales with a region, and `og:image` from the source nearest 1200 pixels wide) and a Twitter card.

A page with no entry gives a path and its locale:

```razor
<CmsHead Title="Blog" Path="@($"/{Locale}/blog")" Locale="@Locale" />
```

The entry and its translations may be read with `Fields` that name the route's fields: such a read still has the entry's `locale`, by which the head tells the page's locale and which translation is which. Blazor keeps one `HeadContent` for a page, so a second one on the same page replaces the head; put elements every page shares in the root's `<head>`.

## Preview drafts

The admin shows a draft in a frame of the site. The start endpoint proves the admin's preview token by reading the draft with it, keeps the token in a cookie and redirects to the draft's route; the page then reads the draft with `IPreviewContext`.

In the CMS host and its admin:

1. List the site's origin in the admin's preview origins: `previewOrigins` of its `config.json`, or `FluentCms:Admin:PreviewOrigins` where the host serves the admin ([admin configuration](admin-configuration.md)).
2. In the settings area `preview`, point the template of each type to the site's start endpoint ([preview tokens](host-configuration.md#preview-tokens)):

   ```text
   https://www.example.com/fluentcms/preview?type=article&id={id}&locale={locale}&token={token:post}
   ```

   With `{token:post}` the admin posts the token in a form, so that no access log holds it. It needs a host and an admin of 1.4.0 or later; with an older one, or where a redirect in front of the site drops the form, `{token}` in its place puts the token in the address.

   A type that is not localized has no `{locale}`, and its draft is read in the site's default locale.

In the app:

1. Set `FluentCms:Rendering:Preview:AdminOrigin` to the admin's origin. `MapFluentCmsPreview` throws at start-up when it is not set, and the app does not start when it is the site's own origin.
2. Map the endpoints with `app.MapFluentCmsPreview()`: `/fluentcms/preview` starts, with a `GET` that has the token in its query or a `POST` that has it in a form, and `GET /fluentcms/preview/exit` ends, which goes to the published page. A `GET` without `token`, as the admin opens the published page, ends the preview as exit does. `Preview:Path` moves them.
3. In the page of each previewed type, call `ReadDraftAsync<T>` before the published read, and render `<PreviewBridge />` when it gave a draft, as the [page above](#a-page) does. The bridge speaks the admin's `fluentcms-preview` protocol, so the pane reloads the page when the draft is saved.

`ReadDraftAsync` answers the draft only on the page at the draft's route and for a `T` of its type, and null elsewhere or when the host refuses the token. A 400 of the host that is not the token's, such as for a field of the page's query that the type does not have, is thrown as for a published read, not turned into null. `PreviewBridge` writes nothing on any other page, so it may also stand in the layout. Every other read of the page stays published, with the delivery key.

### Security

- The start answers only a navigation of a frame (`Sec-Fetch-Dest: iframe`), and redirects to the path the route builds from the draft's own fields, never from the query.
- The cookie `__Host-fluentcms-preview` is `HttpOnly`, `Secure`, `SameSite=None` and `Partitioned`, for the token's remaining life. The preview works in a browser that keeps partitioned or third-party cookies in a frame of another site. A `CookiePolicy` whose `MinimumSameSitePolicy` is stricter than `None` breaks it.
- An answer to a request with a well-formed preview cookie has `Cache-Control: no-store`, `Referrer-Policy: no-referrer`, `X-Robots-Tag: noindex` and `Content-Security-Policy: frame-ancestors` with the admin's origin, and the output cache never stores it or serves it a stored page. A CDN in front of the site must pass a request with the cookie to the app, and a cache of the app's own, such as `HybridCache` or the `<cache>` tag helper, must not keep a draft.
- On a site that does not call `MapFluentCmsPreview` the cookie means nothing: the answer keeps its headers and comes from the output cache as any other, and the token in the cookie is not sent to the host.
- The token is never written to a page, a readable cookie or a log of the package. The body of a posted start holds it, which only a log of request bodies records, such as `HttpLogging` with `RequestBody`. With `{token}` in the template the start URL holds it in its query, so whatever records request URLs records it too: keep `Microsoft.AspNetCore.Hosting` at `Warning` in production, and check the access logs of a reverse proxy or CDN. The token is short-lived and reads one entry only.
- On a CMS with several sites, name the app's site, by slug or id, and a token minted in another site is refused. Name it in the default headers of its `FluentCmsClient`, as `http.DefaultRequestHeaders.Add("X-Cms-Site", "my-site")`, or in `FluentCms:Rendering:Preview:Site` where the client does not name it, as when the app relies on the binding of its key or on the host name it calls. `Preview:Site` is sent with the reads of a draft only, and wins over the default header; an empty value counts as not set. When the host refuses a token at the start, the app logs it with the host's code, `FCMS3121` for a token of another site or a site name that does not exist: a warning once an hour for a type and a code, and at `Debug` between. A page whose token is refused later shows its published content and logs nothing. A header set by a handler of the client (`AddHttpMessageHandler`) is not seen, unlike one that a handler of `ConfigureHttpClientDefaults` sets, and a default header that a handler overrides refuses the tokens of the site the handler names, so an app that chooses the site per request does it in the callback, without `Preview:Site`, `AddHttpClient<FluentCmsClient>((services, http) => ...)`. The callback also runs outside a request, as when the app starts, where `HttpContext` is null ([an example](../src/FluentCMS.Rendering/README.md#draft-preview)), and such an app must not map the sitemap, which is one for the whole app ([one site](#limits)). An app that names its site in neither way is not covered: a token of another site starts a preview there when its type and locale are routed, in the frame of the editor who opened it only.
- A draft's rich text images are read with the delivery key, since a token reads no media route, so only public assets show; its entry links go to published entries.

### Without the package

A front end that does not use the package takes the posted token itself, at the address of its preview template:

- Give the start an address of its own, not the page's address, since many frameworks do not take a `POST` at a page. Name the final address in the template: a 301 or 302 in front of it, such as one that adds a slash, turns the `POST` into a `GET` without the token.
- Take the token from the `POST`, a form of the type `application/x-www-form-urlencoded` whose field has the name of the template's token parameter. Refuse a request whose `Sec-Fetch-Dest` is not `iframe` or `frame`, and read the draft with the token before you set a cookie.
- Exempt the address from the framework's check of posts from other sites: the admin is another site, and its `Origin` is `null`. A CDN in front has to let the `POST` through.
- Keep the token in a cookie that is `HttpOnly`, `Secure`, `SameSite=None` and `Partitioned`, for the token's remaining life, and redirect to the page with **303**. A 307 or 308 would post the token to the page as well.
- Answer a `GET` whose token parameter says `posted` with an error: something in front of the site dropped the form. Answer a `GET` without the parameter by ending the preview and going to the published page, which the admin opens so.

## Sitemap and robots

`MapFluentCmsSitemap` maps `/sitemap.xml`: the published entries of each type whose route has `Sitemap = true`, in each locale of the site, read through the app's client. Each URL is absolute on `Origin`, with `lastmod` and `xhtml:link` alternates for the locales the entry has, with `x-default`. A row whose route field is empty or was read from a fallback locale is left out, and so is one whose value gives no path of the site, such as a slug with a space, or makes the route throw, with a warning in the log that names the entry and the cause; while one is, the output cache keeps the answers for five minutes at first and not for six hours, and longer each time the same entries are left out again ([what it costs and how to end it](../src/FluentCMS.Rendering/README.md#sitemap-and-robots)). Past 50,000 URLs it becomes an index of `/sitemap-1.xml`, `/sitemap-2.xml` and on; a number written in another way, such as `/sitemap-01.xml`, answers 404.

`MapFluentCmsRobots` maps `/robots.txt`, which names the sitemap when the app maps it and disallows the preview path, and disallows the whole site outside the `Production` environment:

```json
{
  "FluentCms": {
    "Rendering": {
      "Robots": {
        "Lines": ["Disallow: /search"],
        "IndexOutsideProduction": false
      }
    }
  }
}
```

A large site reads many pages of entries for its sitemap, against the rate limit of its key, 600 requests a minute by default ([rate limits](host-configuration.md#rate-limits)); the output cache keeps it from reading them again on every request.

## Razor Pages and MVC

Tag helpers render the same components in Razor Pages and MVC views. Register `AddRazorPages` or `AddControllersWithViews` beside `AddFluentCmsRendering`, and add the package to `_ViewImports.cshtml`:

```cshtml
@using FluentCMS.Rendering
@addTagHelper *, FluentCMS.Rendering
```

```csharp
using System.Net;
using FluentCMS.Client;
using FluentCMS.Rendering;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

public sealed class ShowModel(FluentCmsClient cms, RichTextLoader loader) : PageModel
{
    public Article Article { get; private set; } = default!;

    public ResolvedReferences References { get; private set; } = default!;

    public async Task<IActionResult> OnGetAsync(string locale, string slug)
    {
        try
        {
            Article = await cms.GetByAsync<Article>("slug", slug, new ContentQuery { Locale = locale, Populate = ["hero"] });
        }
        catch (FluentCmsProblemException problem) when (problem.Status is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            return NotFound();
        }

        References = await loader.LoadAsync(RichTextReferences.Find(Article.Body), locale);
        return Page();
    }
}
```

```cshtml
@page "/{locale}/articles/{slug}"
@model ShowModel

<!DOCTYPE html>
<html lang="@Model.Article.Locale">
<head>
    <meta charset="utf-8" />
    <cms-head title="@Model.Article.Title" description="@Model.Article.Seo?.MetaDescription"
              image="ImageAsset.From(Model.Article.Hero)" entry="Model.Article" open-graph-type="article" />
</head>
<body>
    <article>
        <h1>@Model.Article.Title</h1>
        <cms-img image="ImageAsset.From(Model.Article.Hero)" sizes="(min-width: 60rem) 60rem, 100vw" class="hero" />
        <cms-rich-text value="Model.Article.Body" references="Model.References" />
    </article>
</body>
</html>
```

- `<cms-head>` goes inside `<head>`, once for a page, and needs no `<HeadOutlet />`. Leave out a `<title>` of the layout's own when it has a `title`.
- `<cms-rich-text>` and `<cms-head>` write no element of their own and drop an attribute they do not list, such as `class`; `<cms-img>` writes any other attribute on the `<img>`.
- Razor passes an empty string for a null `@` expression, and an empty `alt` marks an image decorative, so for a text that may be missing write `alt="@(caption ?? Model.Article.Hero?.Alt)"`.

The [package README](../src/FluentCMS.Rendering/README.md#razor-pages-and-views) lists the attributes of each tag helper.

## Caching

The package works with the ASP.NET Core output cache and adds none of its own:

- **Pages.** Cache a page with an output cache policy or `@attribute [OutputCache(Duration = 300, Tags = ["article"])]`, and evict it by tag when content changes. On a site that maps the preview, a request with a well-formed preview cookie is never served from the cache or stored in it; without `MapFluentCmsPreview` the cookie does not change the cache.
- **Sitemap.** With `AddOutputCache`, the sitemap and its files are kept for six hours and tagged `sitemap` and with the name of each listed type. `app.MapFluentCmsSitemap().CacheOutput(policy => policy.Expire(TimeSpan.FromHours(1)))` sets another duration. Without an output cache, every request reads the entries again.
- **Eviction.** A webhook of the CMS evicts what a change touches ([below](#evict-pages-when-content-changes)). Without one, a page stays as it is until its duration ends.
- **Delivery answers.** The host caches its own Delivery answers, and evicts them itself when content, an image or the media settings change.

### Evict pages when content changes

`MapFluentCmsWebhook`, new in 1.4.0, maps the target of a webhook of the CMS, `POST /fluentcms/webhook`, which evicts pages from the output cache by their tags:

```csharp
builder.Services.AddOutputCache();

app.UseOutputCache();
app.MapFluentCmsWebhook();
```

1. Create a webhook in the admin with the URL `https://www.example.com/fluentcms/webhook`, for no types in particular, and the events `content.published`, `content.unpublished`, `content.trashed`, `content.restored`, `content.purged`, `media.updated`, `media.replaced`, `media.deleted` and `cache.invalidated`. The host needs the [webhooks plugin](../src/plugins/FluentCMS.Plugins.Webhooks/README.md).
2. Give the app the secret that the admin shows once, as `FluentCms:Rendering:Webhook:Secret`, from the environment (`FluentCms__Rendering__Webhook__Secret`) or a secret store. Without it the endpoint answers 404, and the app says so in its log at start.
3. Tag each cached page with the name of every type it reads, as the sitemap is:

```razor
@page "/{Locale}/articles"
@attribute [OutputCache(Duration = 3600, Tags = ["article", "author"])]
```

A page that shows one entry can carry `entry:<id>` in place of the entry's type, so that a change of another entry leaves it cached. The id is known only once the entry is read:

```csharp
httpContext.Features.Get<IOutputCacheFeature>()?.Context.Tags.Add($"entry:{article.Id}");
```

A change of an entry evicts its type and `entry:<id>`. A change of an image, of the image presets or of the site itself evicts every cached answer of the app, tagged or not, since a page does not say which images it shows. So does a move of an asset to another folder, which the host reports as a change of the asset. Other events are answered with 200 and evict nothing. The [package README](../src/FluentCMS.Rendering/README.md#webhook) lists what each event evicts and what the endpoint answers.

With several instances of the app, each has its own in-memory cache and a delivery reaches one of them, so use a store that they share, such as `AddStackExchangeRedisOutputCache`.

Some changes do not reach the webhook, so give a cached page a duration you can accept for them:

- A webhook gets the events of its own site. On a CMS with several sites, a change made in another site to a global type, to the shared media library or to the media settings of the whole instance is not among them.
- `cache.invalidated` is sent only while the host caches its Delivery answers or sets a `CacheTagHeader` ([host configuration](host-configuration.md#delivery-caching)).
- When several instances of the CMS each keep their own output cache, a page that is rendered right after the eviction can still read the old answer from another instance.
- A page that is being rendered while the eviction runs is cached with what it had read.

## Limits

What 1.2.0 does not do, and what to know:

- **One site.** One app renders one site, with its origin and locales in its configuration; the Delivery API has no route for a site's locales. Routes are the app's, not URL patterns stored in the CMS, and there is no slug routing or redirects.
- **Render modes.** Static server-side rendering is supported; preview, the canonical URL and the endpoints need a request. Blazor WebAssembly is not supported.
- **Content shapes.** No component for block list fields, no standard SEO content type, no JSON-LD or other structured data.
- **Images.** No width ladder for a cropped preset and no art direction with `<picture>`. An animated image counts every frame against `maxSourcePixels`, and one over it has no sources, since the transform route refuses them.
- **Preview.** No live preview of unsaved changes. The token is in the start URL, so it can reach access logs for its short life. A save that changes the route's fields reloads the old path, where no draft shows; the pane's Reload opens the new one. Only public images of a draft's rich text show.
- **Head.** `og:locale` and its alternates need a locale with a region, such as `en-US`; none is written for a bare `en`, which consumers such as Facebook ignore, nor any alternate on a page in such a locale. An entry whose route field was read from a fallback locale has no canonical URL, as the sitemap leaves it out.
- **Sitemap.** Files are split by URL count only, not by the 50 MB limit of the protocol.
- **Tag helpers.** `alt="@x"` with a null `x` marks the image decorative (above).
- **Cache.** The webhook endpoint takes one secret, and has no hook for the app's own handling of an event; an app that needs one maps an endpoint of its own.

Several of these are follow-ups on the [tracking issue](https://github.com/fluentcms/FluentCMS/issues/4185).
