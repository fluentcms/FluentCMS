# 0010 Build the admin on FluentCMS.Components, with no wrapper layer

## Status

Accepted. It replaces decision 26 of the [decisions log](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/12-decisions-log.md) and section 2.3 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md) as it stood until this record.

## Date

2026-12-02

## Context

[#3744](https://github.com/fluentcms/FluentCMS/issues/3744), part of the rebuild tracked in [#3743](https://github.com/fluentcms/FluentCMS/issues/3743).

What the admin did before:

- **Decision 26** put the admin on Fluent UI Blazor, wrapped behind FluentCMS components so that the library could be swapped. `FluentCMS.Admin.Components` held the wrapped set (`CmsButton`, `CmsDataGrid` and the rest) with its theme tokens in `cms.css`, and an architecture test kept every other admin assembly from compiling against the library.
- **The look was the library's.** The wrappers hid the library's parameters, not its design: the admin could not be drawn in a design of its own without fighting the library's web components, their shadow roots and their script. The wrapped set was used 863 times in 115 Razor files (measured on 26 November 2026).
- **The cost of the seam.** Each wrapper was a second public contract to keep under semver, with its own tests.

What changed: the admin got a design of its own, and the components that draw it became a library of their own, [FluentCMS.Components](https://github.com/fluentcms/FluentCMS.Components). It has its own repository, tests and releases, renders native HTML with one stylesheet and one small script, works in static rendering, interactive server and WebAssembly, and has no dependency but the framework's. [Section 9 of its plan](https://github.com/fluentcms/FluentCMS.Components/blob/main/docs/planning/implementation-plan.md#9-rebuilding-the-fluentcms-admin) describes the rebuild of the admin on it.

## Decision

We will build the admin's views on `FluentCMS.Components` directly, and remove `FluentCMS.Admin.Components` and Fluent UI Blazor.

- **One user interface library, no wrappers.** The shell, administration, the rich text editor and every admin half reference `FluentCMS.Components` and use its `Fl*` components and the classes of its stylesheet. The swap that the wrappers promised is given up: the library is FluentCMS's own, and a wrapper around it would repeat its contract.
- **An exact version.** `Directory.Packages.props` pins the package as `[x.y.z]`, a preview until the library's `1.0.0`. The pin moves in a pull request of its own, at the end of a slice of the rebuild or when a needed fix is published.
- **A local checkout on request.** `-p:FluentCmsComponentsSource=<path>` swaps the package reference for a project reference to that checkout, so that a change of the library can be tried in the admin before it is published. Without the property the build uses the package, and CI never sets it.
- **The seams.** The app links the library's stylesheet before its own and puts `fl-root` on the body. `AddFluentCmsComponents` registers the services. The library's own words (`FlText`) are answered from the admin's resource files through `IFlTextProvider`, so a translation of the admin covers them. Toasts and results that are only read go through `IFlToastService`, drawn by one `FlToastRegion` in the shell; the admin keeps no live regions of its own beside it. The accent of `config.json` is set as `--fl-color-accent`. The library's script is a JavaScript initializer that the framework loads; no admin type loads it.
- **What stays the admin's.** A CMS concept is built in the admin, on the library's components and classes: the field editors, the rich text editor and its toolbar, the relation and media pickers, status and publishing, grants, the unsaved-changes guard.
- **A gap in the library.** What a generic component library can use is asked for in an issue of that repository, and the admin uses a stand-in until a preview carries it. The stand-ins are listed in the tracking issue of the rebuild and, after it, in the area's follow-up list.
- **The design comes first.** A screen follows the library's reference screens and design system. A screen they do not show is drawn first, as static HTML on the library's stylesheet. The admin's own stylesheets hold only what the library declines as host CSS, such as the rich text surface and a media thumbnail.
- **The architecture rule.** The rules about the wrapped set are replaced by one: an admin assembly references no user interface library but `FluentCMS.Components`. The other rules of section 3.3 of the specification hold.
- **Browsers.** The library needs the last two releases of Chrome, Edge, Firefox and Safari and carries no polyfill ([its guide for a host](https://github.com/fluentcms/FluentCMS.Components/blob/main/docs/guides/setting-up-a-host.md#what-you-need); [its record 0003](https://github.com/fluentcms/FluentCMS.Components/blob/main/docs/decisions/0003-script-policy.md) lists the features). That is the admin's target of section 1.3 already; it is now a floor, since an older browser loses the placement of menus and the commands of dialogs at once.

## Not taken

- **Keeping the wrappers over the new library.** A second name for each component, a second contract, and no library left to swap to.
- **Both layers side by side on `main`.** Two stylesheets, two scripts and two sets of overlays in one app, for the length of the rebuild. The two layers meet only on the feature branch of the rebuild, and `main` gets the result.
- **A floating version of the package.** A preview may break its contract, and a build that changes without a commit cannot be bisected.
- **Moving CMS concepts into the library.** It stays generic: nothing in it knows an entry, a field or a grant.

## Consequences

- **A breaking change for the author of an admin half**, before `1.0.0`: `FluentCMS.Admin.Components` is no longer published, a half references `FluentCMS.Components`, and its pages are written with `Fl*`. The release notes carry a table from each `Cms*` component to the nearest `Fl*` one, and the plugin template and guide follow.
- **Two repositories to release.** A fix of a component needs a published preview before `main` of FluentCMS can use it; the source property covers the time between.
- **The admin's tests get lighter.** The library tests its components in three render modes and three browser engines; the admin tests its own logic and a smoke flow for each area. Which of the admin's former gates return is decided after the rebuild.
- **The first download shrinks**, and its budget is measured again at the end of the rebuild.
- **The component gallery** at `/system/components` goes; the library's gallery replaces it.
