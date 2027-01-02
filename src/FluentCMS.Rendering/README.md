# FluentCMS.Rendering

Renders [FluentCMS](https://github.com/fluentcms/FluentCMS) content in an ASP.NET Core frontend app that reads the Delivery API through `FluentCMS.Client`. It references no other FluentCMS package and runs in the frontend, never in the CMS host. Static server-side rendering is the supported render mode; Blazor WebAssembly is not, since the delivery key would reach the browser.

This version holds the site's settings, renders rich text, images and the SEO head, with components and with [Razor tag helpers](#razor-pages-and-views), serves the sitemap and robots, previews drafts, and evicts cached pages when a webhook of the CMS says that content changed.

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
- **`Routes`** say once how an entry of a type becomes a path of the site, with the fields the path reads. A route reads only the entry's `Type`, `Id`, `Locale` and the fields it lists, and returns a path that starts with a single `/`. A field is the entry's own or a component's, such as `seo.slug`, not a related entry's such as `category.slug`; a relation or a media field gives its id. It is not routing: the app keeps its own `@page` routes.
- **A whole date and time** in a route, such as `publishedAt`, is given as the Delivery API writes it, `2026-12-31T10:00:00Z`. Some paths of 1.4.0 ended in `+00:00`, the same moment, and such an address may still be linked to. So let the page read its segment as a date and time, which takes both, and do not compare it as text.

`AddFluentCmsRendering` binds the section `FluentCms:Rendering` and then applies the code, and the app does not start when `Origin` is missing or not an origin, or `Locales` is empty, malformed or lists a locale twice; the error names each key.

### The path of an entry

`ContentRoutes.PathOf(entry, locale)` gives the path the route of an entry's type gives it, for a list page, a menu or a link of the app's own. It is computed as the sitemap computes its paths, but it does not ask whether the sitemap lists the entry: a type without `Sitemap = true` has paths too, and so does a locale that is not one of `Locales`, which the caller checks.

```razor
@inject FluentCmsClient Cms
@inject IOptions<RenderingOptions> Site

@foreach (var item in items)
{
    <li><a href="@Site.Value.Routes.PathOf(item, Locale)">@item.Title</a></li>
}

@code {
    [Parameter] public string Locale { get; set; } = "";
    private IReadOnlyList<Article> items = [];

    protected override async Task OnInitializedAsync() =>
        items = (await Cms.ListAsync<Article>(new ContentQuery { Locale = Locale, Fields = ["title", "slug"] })).Items;
}
```

- **The type** is the `[ContentType]` of the entry's class, as for `CmsHead`. A class without one throws `InvalidOperationException`.
- **The locale** goes to the route as `entry.Locale`. The package adds no prefix of its own, so the path has the locale where the route writes it. A malformed locale throws `ArgumentException`.
- **It is null**, and Blazor then writes no `href`, for a type with no route and for an entry that is no page of the locale: a field of the route is empty or was read from a fallback locale, or the entry was read in another locale, whose slug would make a wrong link. Read the entry in the locale of the link. An entry of a type that is not localized has a path in every locale.
- **A bad value of one entry**, such as a slug with a space, for which the route gives no path that is local to the site, or for which it throws, gives null as well, so that a list still shows the others. A route that is wrong for every entry, such as one that forgets the first `/` or reads a field it does not list, gives null for all of them. Look in the log then, as [the next section](#a-route-that-gives-no-path) says. Only an `OperationCanceledException` of a route is not caught.
- **Fallbacks** are told by the entry's member `Fallbacks`, which the classes of `fluentcms generate csharp` have. A class written by hand without one can get a path where the sitemap lists none.
- **The fields of the route** have to be in the `Fields` of the read. One that is left out counts as empty. For a list of many entries, name in `Fields` only what the page shows and the route reads: each call serialises the whole entry.

### A route that gives no path

`PathOf`, the sitemap, `CmsHead` and entry links leave out the address of an entry whose route throws or gives no path that is local to the site, and the app still answers. Each logs why, under `FluentCMS.Rendering`, with the type and the id of the entry, and so does the start of a [draft preview](#draft-preview), which answers 400 then:

```text
The route of 'article' reads the field 'slgu', which it does not list, for the entry 0f8fad5b-d9cb-469f-a165-70867728950e, so PathOf gives no path for it; a path of the site starts with a single '/' and has no spaces.
```

- **A field the route does not list** is named. Correct its name in the route, or add it to the fields of `Map`. A route that takes the name of a field from a value, such as `entry[entry["x"]]`, has that value of the entry in the log as the name. The start of a preview leaves the name out, since nothing of a draft is logged; its line has the stack trace, which finds the field.
- **Any other exception** is logged with its type and its stack trace, and so are those inside it, each one of an `AggregateException` too: at most ten inside each other and twenty in all, with at least how many are not shown. Their messages are left out in every environment, since they may quote the entry, as the one of a number that cannot be parsed does.
- **A path that is not local** is logged as the route gave it, in one line of at most 200 characters. A control or format character in it shows as U+FFFD, in the log only. The zero-width joiner and non-joiner (ZWJ and ZWNJ) of a Persian or Indic slug are such characters, so find the entry by its id. The start of a preview says only that the path is not local.
- **How often.** Each of the five logs at most ten warnings an hour for a type, whatever the number of kinds of fault: an unlisted field, a path that is not local, or a type of exception. They are one for the first entry of each of the first five kinds, so that one kind hides no other, and five for more entries of any kind, so six for a type with one kind. The rest, and the same entries again, are at `Debug` until an hour after the first of them; then it starts over. For 20 types whose routes all fail that is at most 1,000 warnings an hour over the five places, and up to twice that in an hour in which each starts over. The start of a preview whose route throws a `NullReferenceException` or an `ArgumentNullException` while the draft has no value for a field of the route is at `Information` in place of a warning, since a draft need not be finished, and is counted apart. The sitemap writes one line for each kind in a whole read, [as below](#sitemap-and-robots).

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
https://www.example.com/fluentcms/preview?type=article&id={id}&locale={locale}&token={token:post}
```

With `{token:post}` the admin, from 1.4.0 on, posts the token to the start in a form; `{token}` in its place puts it in the start's address. The template of a type that is not localized, the default of the SDK, has no `{locale}`, which the host refuses there; such a link is read in the site's default locale, the first of `Locales`.

- **`Preview:AdminOrigin`** is the origin of the admin, which `MapFluentCmsPreview` needs and throws without; the app does not start when it is not an `http` or `https` origin or is the site's own `Origin`, since the admin keeps its refresh token on its origin. **`Preview:Path`** is where the endpoints are mapped, `/fluentcms/preview` by default; the admin's `PreviewOrigins` lists the site's origin.
- **Start**, `{Path}`, takes the token of a `GET` from the query and that of a `POST` from the field `token` of a form (`application/x-www-form-urlencoded`, at most 16 KB), where no access log records it. It answers only a navigation of a frame (`Sec-Fetch-Dest: iframe`), since the admin opens it in its preview pane; any other gets 403. It reads the draft with the token, on a client of its own at the address of the app's `FluentCmsClient` that carries the token and never the app's key, which proves the token for that entry and locale. It then sets the cookie `__Host-fluentcms-preview` (`HttpOnly`, `Secure`, `SameSite=None`, `Partitioned`, `Path=/`, for the token's remaining life and at most a day) with the token, type, id and locale, and redirects with 303 to the path the type's route builds from the draft's own fields, never from the query, below the request's `PathBase`. A malformed link, a type without a route or a locale outside the site's answers 400, a token that has ended or that the host refuses 401, a host that does not answer or fails 502, a 400 without an API code, as from a proxy, included, and a route that throws or does not give a local path 400, with [the cause in the log](#a-route-that-gives-no-path). A 400 of the API for the app's own read, such as a field of the route that the type does not have, is not the token's: it answers 500 and is logged as an error that names the type. A `POST` without a token answers 400, and so does a `GET` with `token=posted`, in a frame or not, which a 301 or 302 in front of the site makes of a `POST`. The template without its token, as the admin opens the published page, ends the preview as exit does.
- **Several sites on one CMS.** A token reads the site it was minted in. The host refuses a token of another site, and the start answers 401, only where the app names its own site, by slug or id. There are two ways:

  ```json
  { "FluentCms": { "Rendering": { "Preview": { "Site": "my-site" } } } }
  ```

  ```csharp
  builder.Services.AddHttpClient<FluentCmsClient>(http => http.DefaultRequestHeaders.Add("X-Cms-Site", "my-site"));
  ```

  - **`Preview:Site`** is for an app whose client does not name the site in its default headers: one that relies on the binding of its key or on the host name it calls, or that sets the header in a handler. It is sent as `X-Cms-Site` with the reads of a draft only. The app's other reads, of its pages, its rich text and the sitemap, go through its client as before, so the option does not choose their site. Where the default headers of the client name another site, `Preview:Site` wins, and only it is sent. An empty value counts as not set, as a variable without a value does.
  - The app does not start when `Preview:Site` is neither a slug nor an id. A name that no site has is not found at start: the host then refuses every token, and each start answers 401. The app logs a start whose token the host refuses, with the host's code and the site of `Preview:Site`: `FCMS3121` says that the token is of another site, or that no site has that name. It is a warning once an hour for a type and an answer of the host, and at `Debug` between, since anyone can send a made-up token. A page whose token the host refuses later shows its published content and logs nothing.
  - A header that a handler (`AddHttpMessageHandler`) sets on the app's client is not seen, since the draft is read on a client of the package's own, without the handlers of the app's. A handler that `ConfigureHttpClientDefaults` adds runs on every client of the app, that one included, so one that sets `X-Cms-Site` there can replace `Preview:Site`. An app that chooses the site per request does it in the callback instead, without `Preview:Site`, which is one for the whole app. The callback runs each time the client is made. That is also outside a request, as when `MapFluentCmsPreview` checks the client at start, so `HttpContext` can be null there:

    ```csharp
    builder.Services.AddHttpClient<FluentCmsClient>((services, http) =>
    {
        http.BaseAddress = new Uri("https://cms.example.com/");
        if (services.GetRequiredService<IHttpContextAccessor>().HttpContext is { } context)
        {
            http.DefaultRequestHeaders.Add("X-Cms-Site", SiteOf(context.Request));
        }
    });
    ```

  - The package still renders one site in an app: one `Origin`, one list of locales and one sitemap. In an app that chooses the site per request, the sitemap of the site that is asked first is served for every site until it expires or is evicted, so do not map `MapFluentCmsSitemap` there.
  - Do not name one site in the default headers and another in a handler: the draft is then read in the first, and the tokens of the other are refused.
  - An app that names its site in neither way is not covered: a token of another site starts a preview there when its type and locale are routed, in the frame of the editor who opened it only.
- **Exit**, `GET {Path}/exit`, ends the cookie and goes to the published page of the entry the query or the cookie names, read with the app's key, or to the site's root below the `PathBase` when there is none. When the route throws or gives no path of the site for the published entry, it goes to the root too, and the log says why at `Information`, as the [start](#a-route-that-gives-no-path) does, with nothing of the entry but its type and its id, and no more often than the warnings of a type.
- **Pages.** `IPreviewContext` is scoped: `IsActive` and `Entry` come from the cookie, and `ReadDraftAsync<T>` reads the draft with the token only at the path of the draft's route and for a `T` of its type, and is null otherwise or when the host refuses the token; a 400 of the host for the page's own query is thrown, as for a published read. A cookie of that name that is not of the shape the start sets is no preview, and neither is any cookie on a site that does not call `MapFluentCmsPreview`. Every other read stays published, with the key. A token reads no media route, so the media of a draft's rich text is read with the key, and only public assets show.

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

- **Headers.** An answer to a request with a well-formed preview cookie, or to the endpoints, has `Cache-Control: no-store`, `Referrer-Policy: no-referrer`, `X-Robots-Tag: noindex` and `Content-Security-Policy: frame-ancestors` with the admin's origin, beside any policy of the app, whatever the page wrote. The package adds a base policy of the output cache that stores no such answer and gives such a request a key of its own, so it never gets a page the cache stored, whatever policy the page has. Without `MapFluentCmsPreview` the cookie changes neither the headers nor the cache. A CDN in front of the site must pass a request with the cookie to the app. A cache of the app's own, such as `HybridCache`, `IMemoryCache` or the `<cache>` tag helper, must not keep what `ReadDraftAsync` returns or a page built from it.
- **`PreviewBridge`** writes the custom element `fluentcms-preview` with the entry and the admin's origin, and its module `_content/FluentCMS.Rendering/preview-bridge.js`, on the page at the draft's path only, which it checks with the same read as `ReadDraftAsync`, so the admin hears `ready` from no other page of the frame. Put it in the page that shows the draft, or in the layout. It speaks version 2 of the admin's `fluentcms-preview` protocol to the admin's origin only: `ready` when the draft is shown and on the admin's `hello`, a reload on `refresh`, and `navigated` when an enhanced navigation leaves the page. No message carries the token. On a `[StreamRendering]` page it arrives in a streamed update, and its script runs. A save that changes the route's fields reloads the old path, where no draft shows; the pane's Reload opens the new one.
- **The token** is never written to a page, a cookie the page can read or a log of the package. A posted start holds it in its body. With `{token}` in the template the start URL holds it in its query, so whatever records request URLs records it too: the "Request starting" line of `Microsoft.AspNetCore.Hosting.Diagnostics` at `Information` (keep `Microsoft.AspNetCore.Hosting` at `Warning` in production, as the templates of ASP.NET Core do), the access logs of a reverse proxy or a CDN, and the request telemetry of classic Application Insights.
- **Cookies.** The preview works in a browser that keeps partitioned (CHIPS) or third-party cookies in a frame of another site. A `CookiePolicy` whose `MinimumSameSitePolicy` is stricter than `None` rewrites the cookie and breaks the preview.

## Rich text

`CmsRichText` renders a rich text value as the Delivery API returns it, the stored JSON document, as a `JsonElement`. The `JsonElement?` of a class made by `fluentcms generate csharp` is taken as it is, and null renders nothing; `RichTextReferences.Find` and `<cms-rich-text>` take it too:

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

- **Entry links** are read published, in the locale given (the site's default when left out), with one list read per type for every 99 ids, which asks only the fields of the type's route, and get the path the route gives. A host whose `MaxPageSize` is under the batch is read in its default page size, and one whose `MaxFilterNodes` refuses the batch in smaller batches. A singleton, whose route refuses a filter, is read whole; the loader learns once which routed types are singletons. A link to a type with no route is not read. A link to an entry that is not published in the locale, whose route fields are empty or read from another locale, whose route throws or gives no path of the site, or whose type cannot be read keeps its text without `href`; a read that fails is logged as a warning once an hour for its type and at `Debug` between, and the page still renders.
- **Query length.** A batch of 99 ids makes a query string of about 3.7 KB. A server or proxy between the app and the CMS must take it: IIS allows 2,048 characters by default (`requestFiltering/requestLimits/@maxQueryString`), so raise that limit where the CMS runs behind IIS.
- **Media nodes** are read from the Delivery media route, `GET /api/delivery/v1/media/{id}`, one read per asset. A node whose asset is private, is not an image or cannot be read renders nothing. Images need `MediaUrl`, as `CmsImage` does.
- `ResolvedReferences.PathOf(type, id)` gives the path of a linked entry and `ImageOf(id)` its image, for markup of the app's own.

### References of your own

An app that reads the linked entries and media itself, or a test of its components, builds a `ResolvedReferences` from the path of each entry and the image of each asset:

```csharp
var references = new ResolvedReferences(
    paths: new Dictionary<(string Type, Guid Id), string> { [("article", article.Id)] = "/en/articles/boats" },
    images: new Dictionary<Guid, ImageAsset> { [imageId] = new ImageAsset { Urls = urls, Width = 1600, Height = 900 } });
```

- Either may be left out. [`ContentRoutes.PathOf`](#the-path-of-an-entry) gives the path of an entry and `ImageAsset.From` the image of a populated media field. Leave out an entry or an asset for which they give null: its link then keeps its text and its media node renders nothing, as with the loader.
- A path that does not start with a single `/`, an empty type and a null image throw `ArgumentException`. The dictionaries are copied, so a later change to them does not reach the references.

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

## Razor pages and views

Razor Pages and MVC views write the same markup with tag helpers, which render the components above:

```cshtml
@using FluentCMS.Rendering
@addTagHelper *, FluentCMS.Rendering

<cms-head title="@Model.Article.Title" image="ImageAsset.From(Model.Article.Hero)" entry="Model.Article"
          translations="Model.Translations" open-graph-type="article" />

<cms-img image="ImageAsset.From(Model.Article.Cover)" sizes="50vw" class="hero" />
<cms-rich-text value="Model.Article.Body" references="Model.References" />
```

The two lines at the top can go in `_ViewImports.cshtml`. The app registers `AddRazorPages` or `AddControllersWithViews`, and `AddFluentCmsRendering`.

| Element | Attributes |
| --- | --- |
| `<cms-rich-text>` | `value`, `options`, `references` |
| `<cms-img>` | `image`, `sizes`, `alt`, `preset`, and any other attribute of the `<img>` |
| `<cms-head>` | `title`, `description`, `image`, `entry`, `translations`, `path`, `locale`, `no-index`, `open-graph-type` |

- **The element** is not written, so `<cms-rich-text>` and `<cms-head>` drop an attribute they do not list, such as a `class`: put it on an element around them.
- **Null values.** Razor gives a string attribute an empty string where its `@` expression is null. An empty `sizes`, `path` or `open-graph-type` counts as not given, but `alt="@x"` with a null `x` is `alt=""`, which marks the image decorative, so for a text that may be missing write `alt="@(caption ?? Model.Article.Cover?.Alt)"`. An attribute of `<cms-img>` it does not list is written the same way: `class="@null"` is `class=""` on the `<img>`, so leave out an attribute that has no value.
- **`<cms-head>`** writes the head where it stands, so put it inside `<head>`, in the layout or in a section of it, once for a page, and without a `<title>` of the layout's own when it has a `title`. It needs no `<HeadOutlet />`.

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
- A row with a field of its route that is empty, or that was read from a fallback locale, is left out. So is one whose value gives no path of the site, such as a slug with a space, or makes the route throw. One line for the type and [the kind of fault](#a-route-that-gives-no-path) says how many there are and names one, and why. It is a warning when a read finds one that is new, and at `Debug` when it finds only those it has found before. Only the first few of a type count as new, [ten over all kinds and six of one](#a-route-that-gives-no-path): once they have been found, another one stays at `Debug` too, until an hour after the first of them. Then the next read warns again.
- A singleton with no entry in a locale is left out, and logged at debug level. A type the Delivery API answers 404 for in every locale, such as a misspelled one or one the key does not read, is left out and logged as an error, once an hour and at `Debug` between. Any other refusal fails the request.
- Past 50,000 URLs `/sitemap.xml` is a sitemap index of `/sitemap-1.xml`, `/sitemap-2.xml` and on. A number written in any other way, such as `/sitemap-01.xml`, answers 404.
- With an output cache (`AddOutputCache`), the entries are read once, 100 in a request or fewer when the host allows fewer, for the index and every numbered file, and the answers are kept for six hours. They are tagged `sitemap` and with the name of each listed type, so that the [webhook](#webhook) refreshes them. Without an output cache, every request reads them again.
- **While an entry is left out** because its route threw or gave no path of the site, the answers are kept for a shorter time: five minutes at first, and then for as long as the same entries have been left out already, so for 5, 5, 10, 20, 40 minutes and on, up to the six hours. A mended route so shows soon after the new version of the app is deployed, which evicts nothing. An entry that is newly left out starts it over, and so does a restart of the app.
  - **It costs** a full read of the list each time, when a request asks for it: for 50,000 entries in two locales, about 1,000 requests to the Delivery API, against the rate limit of the key that the pages of the site may share. That is about eight such reads in the first six hours, for each instance with an output cache of its own, where a complete list is read once. A read that the CMS refuses or does not answer makes the sitemap a 500 until one succeeds.
  - **To end it**, mend what the warning names: correct the slug of the entry and publish it, and the [webhook](#webhook) refreshes the sitemap at once, or correct the route. In an app without the webhook, or with an output cache that outlives a deployment, the mend shows when the time of the kept answer ends, or when the app evicts `sitemap`.
- Instances that share an output cache each read a list of their own, which can differ until the next refresh. A file that the cached index names answers on each of them, and has no URL where that instance's list has nothing for it: a `urlset` without a `url`, which the sitemap schema does not allow but which is better than a 404 for a file the index names. A file without a URL is not kept in the output cache. A file can keep answering so for up to one cache lifetime after the index no longer names it, or until an eviction. Any file is kept as the instance that was asked first wrote it, `/sitemap-1.xml` included, so URLs that only another instance's list has can be missing until the next refresh.
- An eviction in the moment between the last check of the list and the store of an answer comes too early for that answer. So the list is checked once more when the answer is complete, and the answer is evicted if its list was. It stays for up to one cache lifetime, or until the next eviction, only where the app stops or the cache fails in between. The files of an index that were noted in the cache after such an eviction stay noted, and one that the next index no longer names answers without a URL in place of a 404.
- `app.MapFluentCmsSitemap().CacheOutput(policy => policy.Expire(TimeSpan.FromHours(1)))` sets another duration.
- A very large site may still meet the rate limit of its key, 600 requests a minute by default ([rate limits](https://github.com/fluentcms/FluentCMS/blob/main/docs/host-configuration.md#rate-limits)).

**`MapFluentCmsRobots`** maps `/robots.txt`, which names the sitemap when the app maps `MapFluentCmsSitemap` and disallows the preview path, `Preview:Path` below the request's `PathBase`. Outside the `Production` environment it disallows the whole site.

- `FluentCms:Rendering:Robots:Lines` are written after the lines for every user agent, such as `Disallow: /search`.
- `FluentCms:Rendering:Robots:IndexOutsideProduction` set to `true` writes the production file in every environment.

## Webhook

```csharp
builder.Services.AddOutputCache();

app.UseOutputCache();
app.MapFluentCmsWebhook();
```

**`MapFluentCmsWebhook`** maps the target of a webhook of the [webhooks plugin](https://github.com/fluentcms/FluentCMS/blob/main/src/plugins/FluentCMS.Plugins.Webhooks/README.md), which evicts pages from the output cache. It throws at start-up in an app with no output cache.

- **`Webhook:Secret`** is the signing secret the CMS shows once, from the environment or a secret store. Without one the endpoint answers 404, and the app logs a warning at start. **`Webhook:Path`** is where the endpoint is mapped, `/fluentcms/webhook` by default.
- **Tags.** Tag a cached page with the name of each type it reads, or with `entry:<id>` for an entry it shows. The sitemap has its tags already.

| Event | Evicts |
| --- | --- |
| `content.published`, `content.unpublished`, `content.trashed`, `content.restored`, `content.purged` | the name of the type and `entry:<id>` |
| `media.updated`, `media.replaced`, `media.deleted` | every cached answer of the app, tagged or not |
| `cache.invalidated` | the types it names and its `entry:<id>` tags; every cached answer for a tag of an asset, of the image presets or of the site |
| any other, such as `ping` or `content.draft_saved` | nothing |

The CMS sends `cache.invalidated` for a move of an asset too. The [guide](https://github.com/fluentcms/FluentCMS/blob/main/docs/rendering.md#evict-pages-when-content-changes) names the changes that do not reach a webhook.

- **It answers** 200 with the tags it evicted, 401 for a signature that is missing, does not match or is more than five minutes from the app's clock, 413 for a body over 1 MiB, and 400 for a body that is no delivery. A refused signature is logged as a warning with its reason.
- **While a secret is rotated** the CMS signs with the old and the new one, so the app takes the new one at any time before the old one ends.
- **Several instances** need an output cache store they share, since a delivery reaches one of them.

## SEO head

`CmsHead` writes the head of a page from what the page gives it, mapped from its own fields. The app's root component needs `<HeadOutlet />` in its `<head>`.

```razor
<CmsHead Title="@Article.Title" Description="@Article.Seo?.MetaDescription" Image="ImageAsset.From(Article.Hero)"
         Entry="Article" Translations="translations" OpenGraphType="article" />

<CmsHead Title="Blog" Path="@($"/{Locale}/blog")" Locale="@Locale" />
```

- **It writes** the title, `description`, `robots`, the canonical link, `hreflang` alternates, `og:type` (`website` unless `OpenGraphType` says another), `og:title`, `og:description`, `og:url`, `og:locale` and its alternates (for a locale with a region only, such as `fr-CA` as `fr_CA`, since consumers such as Facebook ignore a bare `fr`; a page whose own locale has none gets no alternates either), `og:image` with its size and alternative text, and `twitter:card`. What has no value is left out.
- **Title** is followed by `FluentCms:Rendering:TitleSuffix`, such as `" | Example"`, in `<title>`; `og:title` has no suffix.
- **Canonical** is `Origin` and the path the route of `Entry` gives, or `Path` where the page has no routed entry or wants another one. `Origin` has no path, so a site under a base path such as `/shop` includes it in the paths its routes give and in `Path`. An entry with a field of its route that is empty, or that was read from a fallback locale, or whose value gives no path of the site or makes the route throw, has none, as the sitemap leaves it out; give a `Path` to name one. The last is [logged](#a-route-that-gives-no-path), as a warning for the first few such entries of a type in an hour and at `Debug` for the rest. The type is the `[ContentType]` of the entry's class, and it needs a route.
- **Alternates.** `Translations` are the same entry read in the other locales of the site, which costs the page one read for each locale. They are written as the sitemap writes them: when the entry has more than one address, with `x-default` for the default locale. A translation whose route field was read from a fallback locale is left out, which the classes of `fluentcms generate csharp` tell by their `Fallbacks`.
- **`Locale`** is the locale of the page where the entry does not say it: a page with no entry, or a type that is not localized, whose alternates are every locale of the site. A route field must be read for the alternates and the canonical URL, so keep it in the `Fields` of the read; a read with `Fields` still answers the entry's `locale`, by which the head tells the page's locale and matches each translation to its own. With several locales, an entry of a type that is not localized and no `Locale` has a canonical URL only when the route gives every locale the same path; otherwise neither it nor the alternates are written.
- **`Image`** is drawn from its source nearest 1200 pixels wide.
- **`NoIndex`** writes `<meta name="robots" content="noindex">`, which a [draft preview](#draft-preview) always has.
- Blazor keeps the head of one `HeadContent` of a page, so another on the same page takes the place of this one. Put head elements of every page in the root's `<head>`.
