# FluentCMS.Rendering

Renders [FluentCMS](https://github.com/fluentcms/FluentCMS) content in an ASP.NET Core frontend app that reads the Delivery API through `FluentCMS.Client`. It references no other FluentCMS package and runs in the frontend, never in the CMS host. Static server-side rendering is the supported render mode; Blazor WebAssembly is not, since the delivery key would reach the browser.

This version holds the site's settings and renders rich text. The other components and endpoints of the [design](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0013-rendering-plugin.md), such as images, the SEO head, draft preview and the sitemap, are added before 1.2.0 is released.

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
