# FluentCMS.Rendering

Renders [FluentCMS](https://github.com/fluentcms/FluentCMS) content in an ASP.NET Core frontend app that reads the Delivery API through `FluentCMS.Client`. It references no other FluentCMS package and runs in the frontend, never in the CMS host. Static server-side rendering is the supported render mode; Blazor WebAssembly is not, since the delivery key would reach the browser.

This version holds the site's settings and images. The other components and endpoints of the [design](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0013-rendering-plugin.md), such as rich text, the SEO head, draft preview and the sitemap, are added before 1.2.0 is released.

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
