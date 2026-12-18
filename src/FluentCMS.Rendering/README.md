# FluentCMS.Rendering

Renders [FluentCMS](https://github.com/fluentcms/FluentCMS) content in an ASP.NET Core frontend app that reads the Delivery API through `FluentCMS.Client`. It references no other FluentCMS package and runs in the frontend, never in the CMS host. Static server-side rendering is the supported render mode; Blazor WebAssembly is not, since the delivery key would reach the browser.

This version holds the site's settings, renders rich text and images, and serves the sitemap and robots. The other components and endpoints of the [design](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0013-rendering-plugin.md), such as the SEO head and draft preview, are added before 1.2.0 is released.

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
      "MediaUrl": "https://cms.example.com",
      "Locales": ["en", "fr-CA"]
    }
  }
}
```

- **`Origin`** is the public origin of the site, an `http` or `https` origin with no path, query or fragment, kept as scheme, host and port (`https://www.example.com/` becomes `https://www.example.com`). Absolute URLs are built from it, never from a request's `Host`.
- **`MediaUrl`** is the base URL a visitor's browser loads `/media/...` from, an `http` or `https` URL that may have a path, with no user, query or fragment: the public host of the CMS, a CDN in front of it, or your own `Origin` where the site proxies `/media` to the CMS. It is not the address your `FluentCmsClient` calls the Delivery API at, which may be internal, and it is never taken from the client. It is needed to draw images whose URLs are relative.
- **`Locales`** are the locales of the site, well-formed BCP 47 tags written in the casing of FluentCMS (`en-us` becomes `en-US`), each once; the first is the default. The locales of configuration and those the code adds are one list, so a locale listed in both is refused as a duplicate.
- **`Routes`** say once how an entry of a type becomes a path of the site, with the fields the path reads. A route reads only the entry's `Type`, `Id`, `Locale` and the fields it lists, and returns a path that starts with a single `/`. It is not routing: the app keeps its own `@page` routes.

`AddFluentCmsRendering` binds the section `FluentCms:Rendering` and then applies the code, and the app does not start when `Origin` is missing or not an origin, or `Locales` is empty, malformed or lists a locale twice; the error names each key.

## Rich text

`CmsRichText` renders a rich text value as the Delivery API returns it, the stored JSON document, as a `JsonElement`:

```razor
<CmsRichText Value="article.Body" />
```

It writes the elements FluentCMS's own renderer writes for the same document: paragraphs, headings, lists, block quotes, code blocks, rules, line breaks, and the marks bold, italic, underline, strike, code and links. Text and attributes go through the render tree, which encodes them, and nothing the document holds is written as markup. It needs no `HttpContext`, so it renders in any render mode.

- **Links** pass the URL rule of the host: a URL with no scheme, or with a scheme of `FluentCms:Rendering:RichText:LinkSchemes`, which takes the place of `http`, `https`, `mailto` and `tel`. A link that fails the rule keeps its text. A link that opens in a new tab gets `rel="noopener noreferrer"`. Schemes that run script or reach local content, such as `javascript` and `data`, are refused at start, and dropped from options given to one `CmsRichText`.
- **Entry links and media** get their `href` and their image from the references the page loads (below). An entry link is an `<a>` with `data-entry-type` and `data-entry-id`, and has no `href` when it is not loaded; a media node is drawn by `CmsImage`, in a `<figure>` between blocks, and renders nothing when it is not loaded.
- **Unknown content.** A node of a type this version does not know renders its children, and an unknown mark is ignored, so content of a newer host still renders.
- **Inline blocks** render the component registered for their type, which takes the block as its parameter `Block`, a `RichTextBlock` with the block's `Type`, `Id`, `Data` (an object) and `IsInline`. A block of a type with no component renders nothing.
- **Built-in nodes** can be replaced by a component, which takes the node as its parameter `Node`, a `RichTextNode` with the node's `Type`, `Attributes` (an object, as stored), `IsInline` and its rendered `Children`. A URL in the attributes has not been checked. A component that replaces `media` gets the loaded `Image`, an `ImageAsset`, and the `<img>` of `CmsImage` as `Children`, for a figure with a caption.
- **Classes** set a class for each element by its name: `p`, `h1` to `h6`, `ul`, `ol`, `li`, `blockquote`, `pre`, `hr`, `br`, `a`, `strong`, `em`, `u`, `s`, `code` (inline code; a code block takes the class of `pre`), `figure` and `img` (of a media node).
- **Depth.** A node nested deeper than 128 levels, the most FluentCMS stores, renders nothing.

```csharp
builder.Services.AddFluentCmsRendering(rendering =>
{
    rendering.RichText.Block<CalloutBlock>("callout");
    rendering.RichText.Node<AnchoredHeading>("heading");
    rendering.RichText.Classes["h2"] = "text-2xl font-semibold";
});
```

```razor
@* CalloutBlock.razor *@
<aside class="callout">@Block.Data.GetProperty("text").GetString()</aside>

@code {
    [Parameter] public RichTextBlock Block { get; set; } = default!;
}
```

A component without that parameter is refused when it is registered. `LinkSchemes` and `Classes` are read from `FluentCms:Rendering:RichText` too. `Options` of one `CmsRichText` takes the place of the app's rich text options for that use, and a change to its `LinkSchemes` applies from the next render.

### Entry links and media

A rich text value holds only ids for its entry links and media nodes. `RichTextReferences.Find` lists them, of one value or of every rich text field of the page, and `RichTextLoader`, which `AddFluentCmsRendering` registers, reads them through the app's `FluentCmsClient` before the page renders:

```csharp
builder.Services.AddHttpClient<FluentCmsClient>(http => http.BaseAddress = new Uri("https://cms.internal"));
```

```razor
@inject FluentCmsClient Cms
@inject RichTextLoader Loader

<CmsRichText Value="article.Body" References="references" />

@code {
    [Parameter] public string Slug { get; set; } = "";

    private Article article = default!;
    private ResolvedReferences? references;

    protected override async Task OnInitializedAsync()
    {
        article = await Cms.GetByAsync<Article>("slug", Slug, new ContentQuery { Locale = "en" });
        references = await Loader.LoadAsync(RichTextReferences.Find(article.Body), "en");
    }
}
```

- **Entry links** are read published, in the locale given (the site's default when left out), with one list read per type for every 99 ids, which asks only the fields of the type's route, and get the path the route gives. A host whose `MaxPageSize` is under the batch is read in its default page size, and one whose `MaxFilterNodes` refuses the batch in smaller batches. A singleton, whose route refuses a filter, is read whole; the loader learns once which routed types are singletons. A link to a type with no route is not read. A link to an entry that is not published in the locale, whose route fields are empty or read from another locale, whose route gives no path of the site, or whose type cannot be read keeps its text without `href`; a read that fails is logged as a warning the first time for its type and at `Debug` after, and the page still renders.
- **Query length.** A batch of 99 ids makes a query string of about 3.7 KB. A server or proxy between the app and the CMS must take it: IIS allows 2,048 characters by default (`requestFiltering/requestLimits/@maxQueryString`), so raise that limit where the CMS runs behind IIS.
- **Media nodes** are read from the Delivery media route, `GET /api/delivery/v1/media/{id}`, one read per asset. A node whose asset is private, is not an image or cannot be read renders nothing. Images need `MediaUrl`, as `CmsImage` does.
- `ResolvedReferences.PathOf(type, id)` gives the path of a linked entry and `ImageOf(id)` its image, for markup of the app's own.

## Images

```razor
@using FluentCMS.Rendering

<CmsImage Image="ImageAsset.From(Article.Cover)" Sizes="(min-width: 60rem) 50vw, 100vw" />
<CmsImage Image="ImageAsset.From(Article.Cover)" loading="eager" class="hero" />
<CmsImage Image="ImageAsset.From(Article.Avatar)" Preset="avatar" Alt="" width="64" height="64" />
```

`Article.Cover` is a populated media field of `FluentCMS.Client`. `ImageAsset.From` answers null, and `CmsImage` draws nothing, for no asset, a field that was not populated, a private asset, which has no URLs, and a file that is not an image. An image read another way is an `ImageAsset` with its `MediaUrls`.

- **`src` and `srcset`** come from `urls.sources`, the widths the media plugin signs (`responsiveWidths` of the site): `srcset` lists them all and `src` is the widest of up to 1280 pixels, or the narrowest where all are wider. An image with none, such as an SVG, gets its original as `src` and no `srcset`. A URL that is not `http` or `https` is not written.
- **`Sizes`** says how wide the page draws the image, `100vw` by default.
- **`width` and `height`** are the asset's, so the layout does not shift when the image loads. Let your CSS size it, such as `img { max-width: 100%; height: auto; }`.
- **`Alt`** replaces the asset's alternative text, and `Alt=""` marks the image decorative. When neither has a text, the attribute is left out, so that an accessibility audit finds the image.
- **`Preset`** writes that preset's one URL, for a cropped aspect ratio, without `srcset`, `width` or `height`: give the dimensions of the preset yourself. An image without that preset, such as an SVG, is drawn as with no preset.
- The image is `loading="lazy"` and `decoding="async"`. Any other attribute is written on the `<img>`, and replaces the component's own of the same name.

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
