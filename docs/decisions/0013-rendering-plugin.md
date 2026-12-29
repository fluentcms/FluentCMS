# 0013 Ship the rendering plugin as a frontend package on FluentCMS.Client

## Status

Accepted. It settles [#4169](https://github.com/fluentcms/FluentCMS/issues/4169).

## Date

2026-12-17

## Context

The rendering plugin is the first feature of 1.2.0. The specification makes it a Should: Blazor components and Razor tag helpers for rich text, image URLs and `srcset`, the SEO head, draft preview, and a sitemap and robots (decision 2 of the [decisions log](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/12-decisions-log.md) and its sequencing note, the [locked decisions](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/00-scope-tiers-locked-decisions.md)). Slug routing and redirects are a Could; templates, themes, layouts and a page builder are Won't. Section 5.7 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md) assumed a plugin in the CMS host whose server pieces reuse the renderers of `FluentCMS.Core/RichText`.

What exists to build on:

- **Rich text** is stored as ProseMirror JSON with a fixed node and mark set (`RichTextNodeTypes`, `RichTextMarkTypes`), and no node holds raw HTML. Every write checks every URL against `FluentCms:RichText:LinkSchemes`. Core's `RichTextRenderer` writes HTML and Markdown, escaping everything, and the Delivery API returns either with `richText=html` or `markdown`. It writes an `inlineBlock` as an empty placeholder (`data-fcms-block`) unless a host plugin registers an `IRichTextNodeRenderer`, and an `entryLink` without `href`, since the Delivery API sets no entry URL resolver. The renderer is public in Core, which a plugin may not reference; the SDK has only its interfaces.
- **Images.** The media plugin serves `/media/{id}/{fileName}` with `w`, `h`, `fit`, `q`, `f=auto` and focal points, signed by default (`RequireSignedUrls`). Host code signs any size with `IMediaService.GetImageUrlAsync`. A client gets only the signed `original`, one URL for each preset of the site, and `template` when URLs are unsigned. With the defaults, a frontend therefore cannot build a `srcset`.
- **SEO.** Nothing in core. The Blog sample has a `Seo` component of its own (`MetaTitle`, `MetaDescription`).
- **Draft preview.** A preview token reads the draft of one entry, optionally in one locale, on the Delivery API (`Authorization: Preview`), and populates relation targets in their published rows. The settings area `preview` holds a URL template per type, and the admin frames it for origins in `PreviewOrigins` and speaks version 2 of the `fluentcms-preview` `postMessage` protocol.
- **Sites and locales.** The multi-site plugin's primary host is data for a frontend. The Delivery API has no route for a site's locales.
- **The starters.** [`starter-blazor`](https://github.com/fluentcms/starter-blazor) (14 Dec 2026, static server-side rendering on `FluentCMS.Client`) and `starter-nextjs` each carry their own rich text renderer from the JSON, image tag, preview endpoints and cookie, and preview bridge. Neither has a sitemap, robots or SEO head. The Blazor starter's renderer, image component and `Preview/` folder are about 770 lines that each new Blazor site copies.
- **The `fluentcms` template** makes an API host with the admin at `/admin`; no page of a site is served there.

## Decision

We will build the rendering plugin as **`FluentCMS.Rendering`**, a Razor class library for a frontend app that reads the Delivery API through `FluentCMS.Client`. It is not an `IPlugin` and does not run in the CMS host in 1.2.0. Each piece is below, with the options weighed.

### 1. Where it runs, and the package

| Option | For | Against |
| --- | --- | --- |
| A. In the CMS host, an `IPlugin` on `IContentService` and core's renderers | What section 5.7 assumed; no HTTP hop | A site on the host's origin shares the admin's origin, whose `sessionStorage` holds the refresh token, so a script of the site could take it ([host configuration](../host-configuration.md) already says to serve nothing else there); preview in the host needs a new SDK seam to validate a preview token; core's renderer is in Core, which a plugin may not reference; no starter, template or user runs a site in the host today |
| B. In a frontend app, on `FluentCMS.Client` | Matches both starters and the 14 Dec 2026 decision; the delivery key stays on the frontend's server; no change to the host's security model | A second rich text renderer, kept in step with core's |
| C. Both now | Covers every shape | Two data paths to build and test in one minor, for a shape no one asked for yet |

**We take B.** The components take inputs of the package's own (a rich text `JsonElement`, an image record with its sources, an SEO record), with adapters from the types of `FluentCMS.Client`, so an in-host plugin can feed the same components from `IContentService` later (A, left out below).

- **References.** `FluentCMS.Client` among FluentCMS packages, and the ASP.NET Core framework. No server package. An architecture rule enforces it, as for the client.
- **Public API.** The package has `PublicAPI.Shipped.txt` and `Unshipped.txt` and package validation, and is under semantic versioning from its first release, as `FluentCMS.Client` is. Its surface is kept small: the options and the registration, the components, the endpoint mappings and the preview context.
- **Render modes.** Static server-side rendering is the supported mode, as in the Blazor starter. Rich text and image components render in any mode, since they need no `HttpContext`; preview, the head's canonical and the endpoints need a request. WebAssembly is not supported, since the delivery key would reach the browser.
- **Routes.** The app declares once how an entry of a type becomes a path, with the fields that needs: `options.Routes.Map("article", ["slug"], e => $"/{e.Locale}/articles/{e["slug"]}")`. Entry links in rich text, the canonical URL, `hreflang` alternates, the preview redirect and the sitemap all use it. It is not routing: the app keeps its own `@page` routes.
- **The site.** The app configures its public origin and its locales (`FluentCms:Rendering:Origin`, `Locales`). Absolute URLs are built from that origin, never from a request's `Host`. One app serves one site in 1.2.0.

### 2. Rich text

| Option | For | Against |
| --- | --- | --- |
| A. `richText=html` from the Delivery API, written as `MarkupString` | One renderer; the host's `LinkSchemes` apply | Inline blocks are placeholders unless the CMS host carries a renderer for them, which ties the site's markup to the host's deployment; no CSS classes; entry links have no `href` |
| B. A component that walks the stored JSON into the render tree | The app renders custom blocks with its own components and classes; text and attributes are encoded by Blazor; what both starters already do | A second renderer to keep in step with core's node set |

**We take B**, as `CmsRichText`:

- **The node set** is core's: paragraphs, headings, lists, blockquote, code block (a `language-*` class only for a name of the same pattern core allows), rule, hard break, `media` and `inlineBlock`, and the marks bold, italic, underline, strike, code, `link` and `entryLink`. An unknown node renders its children and an unknown mark is ignored, so a newer host does not break an older site. The tests run the documents of core's renderer tests through both and compare the elements they write.
- **Sanitizing.** The model holds no HTML and the component writes only elements it knows, through the render tree, so nothing an author typed becomes markup. A URL passes the rule of core's `SafeUrl` before it is written, with the schemes of `Rendering:RichText:LinkSchemes`, which defaults to core's `http`, `https`, `mailto` and `tel`; a link that fails keeps its text. A link with `target="_blank"` gets `rel="noopener noreferrer"`. No HTML sanitizer is added.
- **Custom renderers.** An `inlineBlock` renders the component registered for its `blockType` (`options.RichText.Block<CalloutBlock>("callout")`), which receives the block's id, its `data` as a `JsonElement` and whether it is inline. A block type with no component renders nothing. Any built-in node type can be replaced the same way (a heading with an anchor, a `figure` with a caption), the replacement getting the node's attributes and its rendered children. `options.RichText.Classes` sets a class per element for utility CSS. A parameter of one `CmsRichText` overrides the options for that use.
- **References.** A rich text value holds only ids for entry links and media. `RichTextReferences.Find(json)` lists them, and a loader resolves them through the client before the page renders: entry links to paths by the routes, with one list read per type (`filter[id][in]` in batches of 99 ids, with the route's fields), and media nodes to images by the Delivery media route. A link the app cannot resolve keeps its text without `href`, and a media node without a public asset renders nothing, as in the starters.

### 3. Image URLs and `srcset`

| Option | For | Against |
| --- | --- | --- |
| A. Unsigned URLs and `template` | No backend change | Off by default and flagged by the startup report: anyone may ask any size within the limits, each one stored as a variant |
| B. A preset per width, by a naming convention | No backend change | Every site sets up a ladder of presets by hand; a name that breaks the convention breaks `srcset` |
| C. The media plugin signs a fixed ladder of widths for each image | Signed and bounded: the same few variants for every client, cached once; works for the TypeScript client too | A media setting and an additive member of the Delivery answer |

**We take C.** A new media setting of the site, `responsiveWidths` (320, 640, 960, 1280, 1920 by default, each at most `maxTransformWidth`), gives every image the processor reads `urls.sources`: one signed URL for each width under the image's own, and the image's own width, each with `w` and `f=auto`. It is in the Delivery media answer and wherever a media field is populated. `FluentCMS.Client`'s `MediaUrls` gains `Sources`, an init-only property outside its primary constructor, so the change is additive; `@fluentcms/client` gains the same.

`CmsImage` writes `src` (the largest source up to 1280 pixels), `srcset`, the `sizes` the page passes (`100vw` by default), `width` and `height` from the asset so the layout does not shift, `alt` (the node's, else the asset's; empty for a decorative image the page marks so), `loading="lazy"` unless the page asks for `eager`, and `decoding="async"`. With `Preset` it writes that preset's single URL instead, for a cropped aspect ratio.

### 4. The SEO head

| Option | For | Against |
| --- | --- | --- |
| A. A standard `Seo` component type that FluentCMS ships in the schema | Every site the same; the head fills itself | A frontend package cannot add to a host's schema, so it would be core or SDK work; it fixes a content model for every site |
| B. A convention on field names (`seo.metaTitle`) | No parameters to map | Silent when a name differs |
| C. Explicit parameters, which the page maps from its own fields | Fits any model, the sample's `Seo` included; nothing silent | A few lines per page |

**We take C**, as `CmsHead` (written through `HeadContent`): `Title` with an optional site suffix from the options, `Description`, the canonical URL from the route and the site's origin, `robots` (`noindex` when the page asks and always in preview), Open Graph (`og:title`, `og:description`, `og:url`, `og:type`, `og:locale`, and `og:image` from an image's source nearest 1200 pixels wide) and a Twitter card, and `link rel="alternate" hreflang` for each locale the page passes, with `x-default` for the site's default locale.

### 5. Draft preview

The Blazor starter's flow, which works across origins in today's browsers, moves into the package:

- **Start.** `MapFluentCmsPreview()` maps `GET /fluentcms/preview` (the path is an option). The type's preview template points there, such as `https://www.example.com/fluentcms/preview?type=article&id={id}&locale={locale}&token={token}`. The endpoint reads the draft with the token, which proves it for that entry and locale, sets a cookie with the token, type, id and locale (`HttpOnly`, `Secure`, `SameSite=None`, `Partitioned`, for the token's remaining lifetime), and redirects to the entry's route built from the draft's own fields, never from the query. A refused token answers 401 with a sentence; a host that does not answer, 502.
- **Pages.** `IPreviewContext` is scoped: `IsActive`, the entry, and `ReadDraftAsync<T>` for the page whose route is that entry's. Every other read stays published, with the delivery key; a request never carries both credentials, which the host refuses. The media of a draft's rich text is read with the delivery key, since a token reads no media route, so only public assets show, as on the published page.
- **Headers.** A request with the preview cookie skips the output cache (a policy the package gives) and answers `Cache-Control: no-store`, `Referrer-Policy: no-referrer`, `X-Robots-Tag: noindex` and `Content-Security-Policy: frame-ancestors` with the admin's origin (`Rendering:Preview:AdminOrigin`). The token is never written to a page or a log.
- **Bridge.** `PreviewBridge` writes a custom element and loads its script, a static web asset of the package, which speaks version 2 of the `fluentcms-preview` protocol to the admin's origin only: `ready` when a draft page is shown, `navigated` when enhanced navigation leaves it, and a reload when the admin says the draft was saved. No message carries the token.
- **Exit.** `GET /fluentcms/preview/exit` ends the cookie and goes to the published page, or the site's root when there is none.

Live preview of unsaved changes (row 3.23) stays out; the protocol already leaves room for it.

### 6. Sitemap and robots

- **`MapFluentCmsSitemap()`** maps `/sitemap.xml`. Each type that the routes mark `Sitemap = true` is listed in each locale of the site, with the route's fields and `updatedAt`, paged by cursor. A row whose route fields fell back to another locale is left out, as the Blazor starter leaves out such a translation. Each URL is absolute on the site's origin, with `lastmod` and `xhtml:link` alternates for the locales the same entry has and `x-default`. Past 50,000 URLs it becomes a sitemap index of numbered files. The answer is in the output cache, tagged `sitemap` and by type, so the app's webhook eviction refreshes it.
- **`MapFluentCmsRobots()`** maps `/robots.txt`: `Sitemap:` with the absolute URL, `Disallow:` for the preview path, lines the options add, and `Disallow: /` outside Production unless an option says otherwise.
- **Sites and locales** come from the app's configuration, since the Delivery API has no route for them. One app is one site.

### 7. The starters and the template

- **`starter-blazor`** replaces its rich text renderer, image component, `Preview/` folder and bridge script with the package, and gains `srcset`, the SEO head, a sitemap and robots, in a pull request of that repository after 1.2.0 is published.
- **`starter-nextjs`** gains `urls.sources` for `srcset` through `@fluentcms/client`; a React counterpart of the package is not planned.
- **The `fluentcms` template** is unchanged: it makes an API host. Its README and the [frontend guide](../frontend.md) name the package beside the starters.

### Left out of 1.2.0

- Rendering in the CMS host (option A of 1): an `IPlugin` that feeds the same components from `IContentService`, with an SDK seam for preview tokens, decided when someone needs it.
- Slug routing and redirects (Could), and URL patterns per site in the CMS (row 7.16); the routes stay the app's.
- A component for block lists (`blocks` fields); an app dispatches its blocks by `type` itself, as the starter does.
- A standard `Seo` content component, JSON-LD and other structured data.
- Width ladders of a cropped preset, and art direction with `<picture>`.
- A Delivery route for a site's locales, a Delivery read of several assets by id, and several sites in one app.
- Webhook-driven cache eviction in the package. [#4248](https://github.com/fluentcms/FluentCMS/issues/4248) added it for 1.4.0 (below).
- Blazor WebAssembly, Markdown output, live preview of unsaved changes, and templates, themes, layouts or a page builder (Won't).

### The webhook receiver, added for 1.4.0

Decided on 29 December 2026 in [#4248](https://github.com/fluentcms/FluentCMS/issues/4248). The endpoint each site copied from the starter had faults that a fix in the starter does not reach: it evicted on drafts, evicted nothing for a change of images, and failed without a secret. The package has the names its sitemap is tagged with, so it takes the receiver too.

- **API.** `app.MapFluentCmsWebhook()` and `RenderingOptions.Webhook`, with `Path` (`/fluentcms/webhook`) and `Secret`.
- **Tags.** A page carries the name of each type it reads, or `entry:<id>`, the host's own tag. The app sets them, since only the page knows what it reads.
- **Media.** A page does not say which images it shows, so a base policy of the output cache tags every answer once the webhook is mapped, and a change of an image, of the presets or of the site evicts them all.
- **Events.** Only those that change published content evict. An event the package does not know is answered with 200, so that the CMS neither retries it nor disables the webhook.
- **Without a secret** the endpoint answers 404 and the app logs it at start, so that a site runs before its webhook exists.
- **Left out:** a handler of the app for an event, and several secrets at once, since the CMS signs with both while it rotates one.

## Not taken

- **Reusing core's renderer in the frontend** by moving it to a shared package. It would put Core's internal model under semantic versioning for one consumer, and the HTML string it writes still could not hold the app's components.
- **An HTML sanitizer library.** No stored node holds HTML, so there is nothing to sanitize; encoding and the URL rule are enough, as on the host.
- **The frontend holding the media signing key** to sign any width. A key that signs every transform would sit on every frontend.
- **A server-side store for preview sessions.** The token is short-lived and bound to one entry; a cookie that holds it needs no store and no shared state between instances of the app.

## Consequences

- A new package, `FluentCMS.Rendering`, packed and released with the others, with an architecture rule (only `FluentCMS.Client` among FluentCMS packages), a test project that renders with the framework's `HtmlRenderer` and adds no test dependency, and a line in the public API rule of `AGENTS.md`.
- Two renderers of rich text, core's and the package's, which the shared test documents keep in step. A new node or mark is added to both.
- The media plugin gets `responsiveWidths` and `urls.sources`, and both clients an additive member. A site's first requests for each width make variants, bounded by the ladder.
- Decision 2 and row 47 of the decisions log, the locked decisions, section 5.7 of the backend specification and the roadmap say that the rendering plugin is a frontend package in 1.2.0.
- A guide, `docs/rendering.md`, goes into `docs/guides/toc.yml`, and the 1.2.0 release notes name the package and the media setting.

## Decisions

The maintainer answered the open questions on 2026-12-17, each as recommended.

1. **Where it runs in 1.2.0:** in a frontend app only, as `FluentCMS.Rendering` on `FluentCMS.Client`. In-host rendering is left for later, on the same components.
2. **Names:** package and namespace `FluentCMS.Rendering`; components `CmsRichText`, `CmsImage`, `CmsHead` and `PreviewBridge`; tag helpers `<cms-rich-text>`, `<cms-img>` and `<cms-head>`; configuration under `FluentCms:Rendering`.
3. **Public API:** frozen from 1.2.0 under semantic versioning, with public API files and package validation, as `FluentCMS.Client`.
4. **Rich text:** rendered from the stored JSON, not from `richText=html`.
5. **`srcset`:** the media plugin signs a ladder of widths, `responsiveWidths`, answered as `urls.sources`; both clients gain `Sources`.
6. **`Seo` component:** none in 1.2.0; `CmsHead` takes explicit parameters.
7. **Sitemap sites and locales:** from the app's configuration, with no new Delivery route.
8. **Tag helpers:** in 1.2.0, as the last build issue.
9. **`starter-blazor`:** moves to the package in its own repository after 1.2.0 is published.

## Build issues

In order; each is one pull request. The documentation of each piece goes with it.

1. **Sign a width ladder for each image (`urls.sources`).** The media setting `responsiveWidths` and its validation, `urls.sources` in the Delivery media answer and in populated media, tests and the media README. Depends on nothing.
2. **Add `Sources` to the media URLs of both clients.** `MediaUrls.Sources` and a `MediaSource` record in `FluentCMS.Client`, with the public API entries, and the same type in `@fluentcms/client`. Depends on 1.
3. **Add the `FluentCMS.Rendering` package.** The Razor class library, `AddFluentCmsRendering` with the site's origin, locales and routes, public API files, packing, the architecture rule and the test project. Depends on nothing.
4. **Render rich text from its JSON (`CmsRichText`).** Core's node and mark set, the URL rule, unknown nodes, block and node components, classes, and the shared test documents with core's renderer. Depends on 3.
5. **Render images with `srcset` (`CmsImage`).** Sources, sizes, dimensions, `alt`, loading, presets, and adapters from the client's media types. Depends on 2 and 3.
6. **Resolve the references of rich text.** `RichTextReferences.Find`, the loader of entry links by the routes and of media nodes by the Delivery media route, and their use in `CmsRichText`. Depends on 4 and 5.
7. **Write the SEO head (`CmsHead`).** Title, description, canonical, robots, Open Graph, Twitter card and `hreflang` alternates. Depends on 3 and 5.
8. **Preview drafts in a frontend.** The start and exit endpoints, the cookie, `IPreviewContext`, the output cache policy and headers, and `PreviewBridge` with its script. Depends on 3.
9. **Serve a sitemap and robots.** `MapFluentCmsSitemap` with paging, alternates, the index past 50,000 URLs and cache tags, and `MapFluentCmsRobots`. Depends on 3.
10. **Add Razor tag helpers.** `<cms-rich-text>`, `<cms-img>` and `<cms-head>` over the components. Depends on 4, 5 and 7.
11. **Write the rendering guide.** `docs/rendering.md` and its place in the table of contents, the frontend guide and `docs/agents/frontend.md`, the specification rows this record changes, and the 1.2.0 release notes. Depends on 1 to 10.
12. **Move `starter-blazor` to the package** (in `fluentcms/starter-blazor`, after 1.2.0 is published), and use `urls.sources` in `starter-nextjs`. Depends on the release.
