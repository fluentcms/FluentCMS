# FluentCMS.Rendering

Renders [FluentCMS](https://github.com/fluentcms/FluentCMS) content in an ASP.NET Core frontend app that reads the Delivery API through `FluentCMS.Client`. It references no other FluentCMS package and runs in the frontend, never in the CMS host. Static server-side rendering is the supported render mode; Blazor WebAssembly is not, since the delivery key would reach the browser.

This version holds the site's settings and renders rich text, images and the SEO head. The other components and endpoints of the [design](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0013-rendering-plugin.md), such as draft preview and the sitemap, are added before 1.2.0 is released.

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

- **Links** pass the URL rule of the host: a URL with no scheme, or with a scheme of `FluentCms:Rendering:RichText:LinkSchemes`, which takes the place of `http`, `https`, `mailto` and `tel`. A link that fails the rule keeps its text. A link that opens in a new tab gets `rel="noopener noreferrer"`. Schemes that run script or reach local content, such as `javascript` and `data`, are refused at start.
- **Entry links and media.** An entry link is written as `<a>` with `data-entry-type` and `data-entry-id` and no `href`, and a media node renders nothing, until the package resolves them.
- **Unknown content.** A node of a type this version does not know renders its children, and an unknown mark is ignored, so content of a newer host still renders.
- **Inline blocks** render the component registered for their type, which takes the block as its parameter `Block`, a `RichTextBlock` with the block's `Type`, `Id`, `Data` (an object) and `IsInline`. A block of a type with no component renders nothing.
- **Built-in nodes** can be replaced by a component, which takes the node as its parameter `Node`, a `RichTextNode` with the node's `Type`, `Attributes` (an object, as stored), `IsInline` and its rendered `Children`. A URL in the attributes has not been checked.
- **Classes** set a class for each element by its name: `p`, `h1` to `h6`, `ul`, `ol`, `li`, `blockquote`, `pre`, `hr`, `br`, `a`, `strong`, `em`, `u`, `s` and `code` (inline code; a code block takes the class of `pre`).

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

A component without that parameter is refused when it is registered. `LinkSchemes` and `Classes` are read from `FluentCms:Rendering:RichText` too. `Options` of one `CmsRichText` takes the place of the app's rich text options for that use.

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

## SEO head

`CmsHead` writes the head of a page from what the page gives it, mapped from its own fields. The app's root component needs `<HeadOutlet />` in its `<head>`.

```razor
<CmsHead Title="@Article.Title" Description="@Article.Seo?.MetaDescription" Image="ImageAsset.From(Article.Hero)"
         Entry="Article" Translations="translations" OpenGraphType="article" />

<CmsHead Title="Blog" Path="@($"/{Locale}/blog")" Locale="@Locale" />
```

- **It writes** the title, `description`, `robots`, the canonical link, `hreflang` alternates, `og:type` (`website` unless `OpenGraphType` says another), `og:title`, `og:description`, `og:url`, `og:locale` and its alternates, `og:image` with its size and alternative text, and `twitter:card`. What has no value is left out.
- **Title** is followed by `FluentCms:Rendering:TitleSuffix`, such as `" | Example"`, in `<title>`; `og:title` has no suffix.
- **Canonical** is `Origin` and the path the route of `Entry` gives, or `Path` where the page has no routed entry or wants another one. `Origin` has no path, so a site under a base path such as `/shop` includes it in the paths its routes give and in `Path`. An entry with an empty field of its route has none. The type is the `[ContentType]` of the entry's class, and it needs a route.
- **Alternates.** `Translations` are the same entry read in the other locales of the site, which costs the page one read for each locale. They are written as the sitemap writes them: when the entry has more than one address, with `x-default` for the default locale. A translation whose route field was read from a fallback locale is left out, which the classes of `fluentcms generate csharp` tell by their `Fallbacks`.
- **`Locale`** is the locale of the page where the entry does not say it: a page with no entry, or a type that is not localized, whose alternates are every locale of the site. A route field must be read for the alternates and the canonical URL, so keep it in the `Fields` of the read. With several locales, an entry of a type that is not localized and no `Locale` has a canonical URL only when the route gives every locale the same path; otherwise neither it nor the alternates are written.
- **`Image`** is drawn from its source nearest 1200 pixels wide.
- **`NoIndex`** writes `<meta name="robots" content="noindex">`.
- Blazor keeps the head of one `HeadContent` of a page, so another on the same page takes the place of this one. Put head elements of every page in the root's `<head>`.
