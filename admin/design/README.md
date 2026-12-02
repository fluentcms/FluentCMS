# Admin design

The approved look of each slice of the admin rebuild, drawn before the code. A slice adds its screens here as static HTML on the stylesheet of FluentCMS.Components; the maintainer approves them, and the screens are then coded to match.

This folder holds slice S1: the shell and the dashboard (issue #3746, part of #3743).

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

The script of the library is not used. It is an ES module, which a browser does not load from the file system, and the screens do not need it: the menus are native popovers, the drawer and the dialogs are native dialogs opened by invoker commands. `mockups.js` only adds what makes a mockup pleasant to try: the state of a menu's button and its arrow keys, the theme items of the user menu, Ctrl+K, the filter of the command palette and the rail button.

The icons are the library's own set (Lucide). A page inlines the symbols it uses, because a browser does not load an external SVG sprite from the file system.

## The screens

| File | Route | State |
| --- | --- | --- |
| `index.html` | | The list of the mockups |
| `shell.html` | `users` | The frame for an administrator: every entry of the navigation, both groups open, the page waiting for its part of the admin |
| `shell.html#site-menu` | `users` | The site switcher, open |
| `shell.html#locale-menu` | `users` | The content locale, open |
| `shell.html#user-menu` | `users` | The user menu, open: account, theme, interface language, sign out |
| `shell.html#palette` | `users` | The command palette, open |
| `shell.html#sign-out-dialog` | `users` | Sign out with an unsaved form |
| `shell.html#switch-site-dialog` | `users` | Switch site with an unsaved form |
| `shell-rail.html` | `content/article/{id}` | The sidebar as a rail; a trail of three levels |
| `shell-narrow.html` | | The shell at 320 and at 768 CSS pixels: drawer, folded header, a menu, a state |
| `state-loading.html` | any | First load, while `/me`, the sites, the access, the schema and the plugins are read |
| `state-load-failed.html` | any | The first reads failed |
| `state-no-site.html` | any | A user with no role in any site |
| `state-no-schema.html` | home | A user without `schema.read`: no types in the sidebar, a notice, an empty home page |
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

- Sites: Northwind Journal (3 locales, the current one), Northwind Docs (2), Northwind Careers (1).
- Content locales: English (EN, default), Français (FR), Deutsch (DE). Interface languages: English, Deutsch.
- Collections: Articles, Authors, Pages, Events, Tags (global). Singletons: Homepage, Navigation, Footer.
- Halves installed: media, webhooks, MCP, AI assist, multi-site, search.
- Elena Marsh, Administrator: every permission, three sites.
- Jonas Weber, Editor: one site; content of Articles, Authors, Tags and Homepage; `media.read`. No `activity.read`, nothing under Administration or Settings.
- Priya Nair, Reviewer: one site, no `schema.read`.
- The moment: Wednesday, 2 December 2026, about 09:00.

Texts are the English texts of `AdminResources.resx` where the admin has them. New texts are listed in Q19.

## What feeds the dashboard

Every part reads the Management API as it is today; none needs a new endpoint. `N` is the number of content types the user may read, `L` the number of enabled locales. A part whose permission is missing is absent, and the others close the gap.

| Part | Call | Needs | Requests |
| --- | --- | --- | --- |
| Greeting, site name, "New entry" menu | `/me`, `/me/sites`, the schema and the access | | 0: the shell has read them |
| Tile "Your drafts" and card "Continue editing" | `GET /content/{type}?filter[status][in]=draft,modified&filter[updatedBy][eq]={me.id}&sort=-updatedAt&pageSize=5` for each type. The tile adds the totals; the card merges the rows and keeps the five newest. The pending badge is `scheduledPublishAt` of the row | read of the type | N |
| Tile "Published this week" | `GET /content/{type}?filter[publishedAt][gte]={Monday}&sort=-publishedAt&pageSize=1` for each type: the total, and the newest `publishedAt` for the note | read of the type | N |
| Tile "Entries" and card "Content by type" | `GET /content/{type}?pageSize=1&fields=id` for each type: the total | read of the type | N |
| Tile "Missing translations" and card "Translation coverage" | `GET /content/{type}?locale={locale}&pageSize=1&fields=id` for each localized type and each locale but the default: the total in that locale, compared with the total in the default locale | read of the type | up to N × (L − 1) |
| Card "Recent activity" | `GET /activity?action=content.*&pageSize=6`. A content row carries no label, so each title is one more read of the entry | `activity.read` | 1 + up to 6 |
| Card "System": Health checks | `GET /system/health` | `system.read` (instance) | 1 |
| Card "System": Database, Version | `GET /system/diagnostics` | `system.read` (instance) | 1 |
| Card "System": Jobs, Dead letters | `GET /jobs?status=running&pageSize=1`, `GET /jobs?status=dead_lettered&pageSize=1` | `jobs.manage` (instance) | 2 |
| Card "System": Plugins | `GET /plugins` | | 0: the shell has read it |
| Widget "Latest uploads" (media half, `PluginWidgetTile`) | `GET /media?pageSize=5`, read by the half | `media.read` | 1 |

With the sample data (8 types, 6 of them localized, 3 locales) the home page makes about 45 requests. See Q13.

A widget of a half is a card that the half draws. Its declared size sets its place: small in the side column, medium in the main column, wide in a row of its own under the tiles. While it loads its card says "Loading the widget…"; when it fails its card is titled "Widget of {plugin} unavailable".

### What the reference dashboard shows and the API cannot serve

| In the reference | Why it is left out |
| --- | --- |
| Tile and card "Scheduled" | No call lists the schedules of a site. `scheduledPublishAt` comes with an entry and can be neither filtered nor sorted; the jobs count is instance-wide and needs `jobs.manage`. A draft in "Continue editing" still shows its own schedule |
| The small chart and the trend of a tile | No time series. A trend against last week would double the requests of its tile |
| System: "Webhooks 99.2% delivered" | Deliveries are read per webhook; there is no total |
| Card "Agents and AI" | The MCP clients and the AI usage can be read, but they belong to the MCP and AI halves, which declare no widget today. The daily budget is only in the AI settings, and the operator ceiling and the reset time are not exposed. See Q15 |
| Action "Open site" | No response carries the public address of a site |
| Link "All my drafts" | No list crosses the content types |
| Counts beside the types in the sidebar | One request per type on every load of the admin |
| Global content search in the header | The search half has no call the admin can search with |
| Notifications | No API |

## Questions for the maintainer

Each item says what was drawn and what the other option is.

### Navigation

- **Q1. Site switcher in the sidebar.** Today it is a select in the header. Drawn: the reference's place, at the top of the sidebar, as a menu. A user with one site sees the site named there with no button. The menu ends with "Sites and locales" for a user with `sites.manage`.
- **Q2. Sections.** Today: Collections, Singletons, Content, Media, Administration, Settings, all flat. Drawn: Home and Activity log; Collections; Singletons; Media; then a section "Manage" with Trash, Export and import, and two groups that open, Administration (11 entries with the MCP and AI halves) and Settings (4). Flat, the sidebar would be about 30 links long. Other option: Administration and Settings as flat sections.
- **Q3. Trash, Activity log, Transfer.** Drawn: Activity log under Home (it is about what happened in the site), Trash and "Export and import" under Manage. Until each is built its link is absent, not disabled. Is "Export and import" the label for Transfer?
- **Q4. "Settings" twice.** The group is "Settings", so its first entry is drawn as "Site settings". Today that entry is "Settings".
- **Q5. Icons.** The schema gives a type no icon, so every collection has one icon and every singleton another. The links inside a group have none, as the library's navigation draws them.
- **Q6. The rail.** Kept, as the reference has it. It is weak here: five identical icons for the collections and three for the singletons, told apart only by their tooltip. Other option: drop the rail until a type can carry an icon.
- **Q7. Search half.** Its manifest declares a page and no menu item, so the sidebar has no entry for it; the page is reached from Plugins. Should the half declare a menu item?
- **Q8. Drawer below 768 pixels.** Today the sidebar becomes a drawer below 1024. Drawn: the library's own point, 768.

### Header

- **Q9. Content locale in the header.** Today the switcher is on the content list and form only. Drawn: in the header on every page, as the reference has it. Other option: keep it on the content pages and leave it out of the header. Should it hide when the site has one locale?
- **Q10. Command palette: added.** A button "Go to…" (Ctrl+K) opens a palette with the destinations of the navigation and "New entry in {type}" for the types the user may create. It needs no API. No search field in the header, and no global content search (see the table above).
- **Q11. Notifications: left out.** No API feeds them.
- **Q12. User menu.** Account (with the e-mail address), the three themes, "Interface language" (shown when more than one is offered), Sign out. The reference's Preferences, My API keys and Keyboard shortcuts are left out: the admin has no such pages.

### Dashboard

- **Q13. The cost of the content tiles.** The four tiles and three cards about content need one request per type, and the translations one per type and locale: about 45 requests for the sample site. Options: accept it and load the parts independently with skeletons, as drawn; ask the backend for one summary endpoint (an issue for the API); or keep only "Your drafts" and "Continue editing".
- **Q14. "New entry" as a menu button.** The reference has a split button with a default type. Drawn: one primary button that opens the list of types, since the admin does not know which type is the main one. "Upload media" and "Open site" are left out.
- **Q15. MCP and AI on the home page.** Left out. Should the MCP and AI halves each declare a widget, as the media half does?
- **Q16. Greeting.** "Good morning, {first name}" with the date and the site replaces today's heading "FluentCMS admin". The link to the component gallery leaves the home page.
- **Q17. A user with little access.** Tiles and cards count only what the user may read; a card whose permission is missing is absent. With no type to read and no widget the page shows "There is nothing to show you in this site yet."

### States and pages outside the shell

- **Q18. A state that is the whole page.** No access, not found, no site and "could not load" are one card with an empty state whose title is the heading of the page. Other option: the gallery's pattern, a page header above a card, which needs a second text for each state.
- **Q19. New texts.** "Manage", "Activity log", "Trash", "Export and import", "Site settings", "Interface language", "Go to…", the texts of the palette, the dashboard's labels, "System › Plugin admin parts" as the trail of `system/plugins`, and the empty and failed texts of the dashboard cards. All other texts are today's.
- **Q20. The notice without `schema.read`.** Today it is a line in the sidebar. Drawn: an info alert on the home page, because the navigation has no part for a note. Should it show on every page instead?
- **Q21. No site, and the first load failed.** The frame stays, with the brand and the user menu, so that the user can sign out; the sidebar is empty and the menu button still shows on a narrow window.
- **Q22. Pages outside the shell.** The sign-in pages and the configuration error are one centred card, without the brand. Should they carry the logo?
- **Q23. Plugin admin parts not loaded.** One warning alert lists the problems, in today's sentences. On the home page the notice is a warning alert with a button to that page.
- **Q24. First load.** The frame draws at once with skeletons in the sidebar, and the user's name from the sign-in; today it is one line, "Loading the admin…".

### Rules of design.css

- **Q25. `.admin-standalone`.** Centres one card in the window for a page with no shell (sign-in pages, configuration error). The library lays a page out only inside the app shell.
- **Q26. `.admin-rail-footer`.** Hides the footer of the navigation, which holds the rail button, while the navigation is a modal drawer: a drawer has no rail. The library keeps the footer there.
- **Q27. `.admin-facts`.** Term and value on one line in the System card. It is the `screen-facts` rule of the reference dashboard, which the library left to the host.

### What the library lacks, without a rule

- **Q28. A page title in an empty state.** `FlEmptyState` takes heading levels 2 to 6, so the pages of Q18 cannot have their title as the first heading without the gallery's pattern.
- **Q29. A loading line.** "Loading the page…" with a spinning icon is composed from a cluster and an icon; the alert cannot spin its icon.
- **Q30. A wrapping table cell.** A long entry title in "Continue editing" makes the table scroll sideways at 320 pixels; truncation of a long title is on the library's declined list.
- **Q31. Four stat tiles.** In a window of 1024 pixels the group puts three tiles in a row and leaves the fourth alone.
- **Q32. An app shell without a navigation.** The menu button of the header still shows (Q21).
