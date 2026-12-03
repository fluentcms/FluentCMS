# Admin design

The approved look of each slice of the admin rebuild, drawn before the code. A slice adds its screens here as static HTML on the stylesheet of FluentCMS.Components; the maintainer approves them, and the screens are then coded to match.

This folder holds slice S1: the shell and the dashboard (issue #3746, part of #3743), approved on 2 December 2026. What was decided is under [Decided](#decided).

## How to open it

Open `index.html` from the file system. No server, no build, no network: every page links the stylesheet copy in `assets/` and carries its own icons.

- The bar at the end of a page sets the theme (auto follows the system), the density and the direction. The choice is kept, and can be given in the address: `dashboard.html?theme=dark&density=compact&dir=rtl`.
- An overlay named in the address opens with the page: `shell.html#user-menu`, `shell.html#palette`, `dashboard.html#nav-drawer`.
- Make the window narrow to see the drawer (below 768 CSS pixels) and the folded header (below 1280). `shell-narrow.html` frames the narrow views side by side.

## What is in the folder

| File | What it is |
| --- | --- |
| `assets/fluentcms-components.css` | The stylesheet of FluentCMS.Components 0.1.0-preview.1, unchanged: `staticwebassets/fluentcms-components.css` of the package `fluentcms.components.0.1.0-preview.1.nupkg` from nuget.org (241,142 bytes, SHA-256 `75de6c209c143560aa09c6bd5ac4318e80584dc3cebc512972a3f359763e5d9c`). |
| `design.css` | What the screens need and the library lacks. Every rule is listed under [Rules of design.css](#rules-of-designcss). |
| `assets/mockups.css`, `assets/mockups.js` | The chrome of the mockup pages: the bar, the index, the frames of `shell-narrow.html`. No part of the admin. |
| `*.html` | One file per screen or state. |

The script of the library is not used. It is an ES module, which a browser does not load from the file system, and the screens do not need it: the menus are native popovers, the drawer and the dialogs are native dialogs opened by invoker commands. `mockups.js` only adds what makes a mockup pleasant to try: the state of a menu's button and its arrow keys, the theme items of the user menu, Ctrl+K and the filter of the command palette.

The icons are the library's own set (Lucide). A page inlines the symbols it uses, because a browser does not load an external SVG sprite from the file system.

## The screens

| File | Route | State |
| --- | --- | --- |
| `index.html` | none | The list of the mockups |
| `shell.html` | `users` | The frame for an administrator: every entry of the navigation, both groups open, the page waiting for its part of the admin |
| `shell.html#site-menu` | `users` | The site switcher, open |
| `shell.html#locale-menu` | `users` | The content locale, open |
| `shell.html#user-menu` | `users` | The user menu, open: account, theme, interface language, sign out |
| `shell.html#palette` | `users` | The command palette, open |
| `shell.html#sign-out-dialog` | `users` | Sign out with an unsaved form |
| `shell.html#switch-site-dialog` | `users` | Switch site with an unsaved form |
| `shell-entry.html` | `content/article/{id}` | The frame on an entry: a trail of three levels, the type current in the sidebar |
| `shell-narrow.html` | any | The shell at 320 and at 768 CSS pixels: drawer, folded header, a menu, a state |
| `state-loading.html` | any | First load, while `/me`, the sites, the access, the schema and the plugins are read |
| `state-load-failed.html` | any | The first reads failed |
| `state-no-site.html` | any | A user with no role in any site |
| `state-no-schema.html` | home | A user without `schema.read`: no types in the sidebar, a notice, an empty home page. The site has one locale, so the header has no content locale |
| `state-no-access.html` | `users` | A route the user may not open |
| `state-not-found.html` | `no-such-page` | An address with no page |
| `state-plugin-problems.html` | `system/plugins` | The plugin admin parts that could not be loaded |
| `state-config-error.html` | any | `config.json` has a problem; no shell, nothing else has run |
| `sign-in.html` | any | Signing in: before the redirect, and while a session is restored. "Signing out…" is the same page |
| `sign-in-callback.html` | `authentication/login-callback` | Back from the sign-in server |
| `sign-in-ended.html` | any | The session ended right after sign-in. The other failures of the sign-in are this page with their own title and text |
| `sign-in-error.html` | `authentication/login-callback` | An error from the authority |
| `dashboard.html` | home | The home page of an administrator, with the widget of the media half |
| `dashboard-limited.html` | home | The home page and the navigation of an editor of one site |
| `dashboard-states.html` | home | The parts loading, empty and failed; a widget loading and one that failed; the notice of plugin admin parts |

## Sample data

- Sites: Northwind Journal (3 locales), Northwind Docs (2), Northwind Careers (1).
- Content locales of Northwind Journal: English (EN, default), Français (FR), Deutsch (DE). Interface languages: English, Deutsch.
- Collections: Articles, Authors, Pages, Events, Tags (global). Singletons: Homepage, Navigation, Footer.
- Halves installed: media, webhooks, MCP, AI assist, multi-site, search.
- Elena Marsh, Administrator: every permission, three sites, working in Northwind Journal.
- Jonas Weber, Editor: Northwind Journal only; content of Articles, Authors, Tags and Homepage; `media.read`. No `activity.read`, nothing under Administration or Settings.
- Priya Nair, Reviewer: Northwind Careers only, a site with one locale; no `schema.read`.
- The moment: Wednesday, 2 December 2026, about 09:00.

Texts are the English texts of `AdminResources.resx` where the admin has them. The new texts are listed under [Decided](#decided).

## What feeds the dashboard

Every part reads the Management API as it is today; none needs a new endpoint. `N` is the number of content types the user may read. A part whose permission is missing is absent, and the others close the gap.

| Part | Call | Needs | Requests |
| --- | --- | --- | --- |
| Greeting, site name, "New entry" menu | `/me`, `/me/sites`, the schema and the access | | 0: the shell has read them |
| Tile "Your drafts" and card "Continue editing" | `GET /content/{type}?filter[status][in]=draft,modified&filter[updatedBy][eq]={me.id}&sort=-updatedAt&pageSize=5` for each type. The tile adds the totals; the card merges the rows and keeps the five newest. The pending badge is `scheduledPublishAt` of the row | read of the type | N |
| Tile "Published this week" | `GET /content/{type}?filter[publishedAt][gte]={Monday}&sort=-publishedAt&pageSize=1` for each type: the total, and the newest `publishedAt` for the note | read of the type | N |
| Tile "Entries" and card "Content by type" | `GET /content/{type}?pageSize=1&fields=id` for each type: the total | read of the type | N |
| Card "Recent activity" | `GET /activity?action=content.*&pageSize=6`. A content row carries no label, so each title is one more read of the entry | `activity.read` | 1 + up to 6 |
| Card "System": Health checks | `GET /system/health` | `system.read` (instance) | 1 |
| Card "System": Database, Version | `GET /system/diagnostics` | `system.read` (instance) | 1 |
| Card "System": Jobs, Dead letters | `GET /jobs?status=running&pageSize=1`, `GET /jobs?status=dead_lettered&pageSize=1` | `jobs.manage` (instance) | 2 |
| Card "System": Plugins | `GET /plugins` | | 0: the shell has read it |
| Widget "Latest uploads" (media half, `PluginWidgetTile`) | `GET /media?pageSize=5`, read by the half | `media.read` | 1 |

With the sample data (8 types) the home page makes about 35 requests: three per type, and twelve for the rest.

A widget of a half is a card that the half draws. Its declared size sets its place: small in the side column, medium in the main column, wide in a row of its own under the tiles. While it loads its card says "Loading the widget…"; when it fails its card is titled "Widget of {plugin} unavailable".

### What is left out of the dashboard

| Part | Why it is left out |
| --- | --- |
| Tile "Missing translations" and card "Translation coverage" | They can be served, at one request per localized type and locale (twelve more for the sample site), which is too many for a home page. They return with a summary endpoint, which is asked for after the merge |
| Tile and card "Scheduled" | No call lists the schedules of a site. `scheduledPublishAt` comes with an entry and can be neither filtered nor sorted; the jobs count is instance-wide and needs `jobs.manage`. A draft in "Continue editing" still shows its own schedule |
| The small chart and the trend of a tile | No time series. A trend against last week would double the requests of its tile |
| System: "Webhooks 99.2% delivered" | Deliveries are read per webhook; there is no total |
| Card "Agents and AI" | The MCP clients and the AI usage can be read, but they belong to the MCP and AI halves, which declare no widget. The daily budget is only in the AI settings, and the operator ceiling and the reset time are not exposed |
| Action "Open site" | No response carries the public address of a site |
| Link "All my drafts" | No list crosses the content types |
| Counts beside the types in the sidebar | One request per type on every load of the admin |
| Global content search in the header | The search half has no call the admin can search with |
| Notifications | No API |

## Decided

Approved by the maintainer on 2 December 2026. Each point states what holds for the code of the slice.

### Navigation

- **Site switcher.** It is in the sidebar, above the navigation, as a menu. A user with one site sees the site named there with no button. The menu ends with "Sites and locales" for a user with `sites.manage`.
- **Sections.** Home and Activity log; Collections; Singletons; Media; then "Manage" with Trash, Export and import, and two groups that open: Administration and Settings.
- **Trash, Activity log, Export and import.** Activity log is under Home; Trash and "Export and import" are under Manage. Each is absent until it is built, not disabled.
- **"Site settings".** The first entry of the group Settings is "Site settings".
- **Icons.** One icon for every collection and one for every singleton, since the schema gives a type no icon. The links inside a group have none.
- **No rail for now.** The sidebar is not drawn as a rail and has no collapse button. The rail returns when content types carry an icon.
- **Search half.** It has no entry in the sidebar: its manifest declares none. Its page is reached from Plugins.
- **Drawer.** The sidebar is a drawer below 768 CSS pixels.
- **An entry the access hides is absent**, as `dashboard-limited.html` shows.

### Header

- **Content locale.** It is in the header on every page, and absent when the site has one locale (`state-no-schema.html`).
- **Command palette.** A button "Go to…" (Ctrl+K) opens a palette with the destinations of the navigation and "New entry in {type}" for the types the user may create. No search field in the header and no global content search.
- **No notifications.**
- **User menu.** Account (with the e-mail address), the three themes, "Interface language" (shown when more than one is offered), Sign out.

### Dashboard

- **Cost.** Three tiles (Your drafts, Published this week, Entries) and the cards Continue editing, Recent activity, Content by type and System. The parts load independently, each with its skeleton. The translation tile and card are left out until a summary endpoint exists.
- **"New entry".** One primary button that opens the list of the types the user may create. No "Upload media", no "Open site".
- **MCP and AI.** Their halves get no widget on the home page.
- **Greeting.** "Good morning, {first name}" with the date and the site replaces the heading "FluentCMS admin". The link to the component gallery leaves the home page.
- **A user with little access.** Tiles and cards count only what the user may read; a card whose permission is missing is absent. With no type to read and no widget the page shows "There is nothing to show you in this site yet."

### States and pages outside the shell

- **A state that is the whole page.** No access, not found, no site and "could not load" are one card with an empty state whose title is the heading of the page.
- **The notice without `schema.read`.** An info alert on the home page.
- **No site, and the first load failed.** The frame stays, with the brand and the user menu, so that the user can sign out; the sidebar is empty.
- **Pages outside the shell.** The sign-in pages and the configuration error are one centred card, without the logo.
- **Plugin admin parts not loaded.** One warning alert lists the problems, in today's sentences. On the home page the notice is a warning alert with a button to that page.
- **First load.** The frame draws at once with skeletons in the sidebar, and the user's name from the sign-in.
- **New texts.** "Manage", "Activity log", "Trash", "Export and import", "Site settings", "Interface language", "Go to…", the texts of the palette, the dashboard's labels, "System › Plugin admin parts" as the trail of `system/plugins`, and the empty and failed texts of the dashboard cards. All other texts are today's.

### Rules of design.css

- **`.admin-standalone`** centres one card in the window for a page with no shell (sign-in pages, configuration error). A stand-in: it goes when the library has a layout for a page outside the shell, for which an issue is being opened there.
- **`.admin-facts`** puts a term and its value on one line in the System card. It stays the admin's: the library leaves this rule to the host.

### Stand-ins without a rule

- An `h1` inside the empty state of a whole-page state is a stand-in until `FlEmptyState` takes heading level 1.
- The menu button that still shows in a shell without navigation (no site, first load failed) is the library's to fix.
- "Loading the page…" with a spinning icon is composed from a cluster and an icon.
- A long entry title makes the table of "Continue editing" scroll sideways at 320 pixels; the library has no wrapping or truncating cell yet.
