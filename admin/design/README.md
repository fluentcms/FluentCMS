# Admin design

The approved look of each slice of the admin rebuild, drawn before the code. A slice adds its screens here as static HTML on the stylesheet of FluentCMS.Components; the maintainer approves them, and the screens are then coded to match.

This folder holds slice S1: the shell and the dashboard (issue #3746, part of #3743), approved on 2 December 2026. What was decided is under [Decided](#decided).

It also holds slice S2: the lists (issue #3753, part of #3743), approved on 2 December 2026. Its part starts at [The screens of slice S2](#the-screens-of-slice-s2); what was decided is under [Decided in slice S2](#decided-in-slice-s2).

It also holds slice S3: the entry editor (issue #3764, part of #3743), approved on 3 December 2026. Its part starts at [The screens of slice S3](#the-screens-of-slice-s3); what was decided is under [Decided in slice S3](#decided-in-slice-s3).

## How to open it

Open `index.html` from the file system. No server, no build, no network: every page links the stylesheet copy in `assets/` and carries its own icons.

- The bar at the end of a page sets the theme (auto follows the system), the density and the direction. The choice is kept, and can be given in the address: `dashboard.html?theme=dark&density=compact&dir=rtl`.
- An overlay named in the address opens with the page: `shell.html#user-menu`, `shell.html#palette`, `dashboard.html#nav-drawer`.
- Make the window narrow to see the drawer (below 768 CSS pixels) and the folded header (below 1280). `shell-narrow.html`, `lists-narrow.html` and `entry-narrow.html` frame the narrow views side by side. Opened from the file system, the browser's console reports for each frame that it blocked the focus a dialog asks for (`autofocus` in a frame of another origin); the frames are drawn right, and the message is gone when the folder is served by a local server.
- A page that holds several states shows one at a time, the one named in the address: `list-states.html#failed`. The bar has a switch for them.
- In `list-selection.html` the checkboxes, "Select all 64 that match" and the button that clears the selection work, and the confirmation of the action on all that match opens its run.
- The tabs of an entry work, and a tab named in the address is the one shown: `entry.html#tab-details`. An overlay that belongs to a side panel, or that follows another, opens over it: `entry-panel.html#p-schedule-popover`, `entry-inspector.html#restore-dialog`.

## What is in the folder

| File | What it is |
| --- | --- |
| `assets/fluentcms-components.css` | The stylesheet of FluentCMS.Components 0.1.0-preview.3, the version the admin pins, byte for byte: `staticwebassets/fluentcms-components.css` of the package `fluentcms.components.0.1.0-preview.3.nupkg` from nuget.org (253,861 bytes, SHA-256 `1904ad5022d049aa9a0fffc280396ad751d6345831989fac1cb3b90c078fe81a`). [The stylesheet of the library](#the-stylesheet-of-the-library) says how to replace it. |
| `design.css` | What the screens need and the library lacks. Every rule is listed under [Rules of design.css](#rules-of-designcss) for the lists under [Rules of design.css for the lists](#rules-of-designcss-for-the-lists), and for the entry editor under [Rules of design.css for the editor](#rules-of-designcss-for-the-editor). The rules that wait for the library are under [The stylesheet of the library](#the-stylesheet-of-the-library). |
| `assets/mockups.css`, `assets/mockups.js` | The chrome of the mockup pages: the bar, the index, the frames of the narrow pages, the switch between the states of a page, and the dashed note that stands for a part another slice or another file draws. No part of the admin. |
| `assets/sample-spring.svg`, `assets/sample-lisbon.svg` | Two invented pictures that stand for files of the media half. |
| `*.html` | One file per screen or state. |

The script of the library is not used. It is an ES module, which a browser does not load from the file system, and the screens do not need it: the menus are native popovers, the drawer and the dialogs are native dialogs opened by invoker commands. `mockups.js` only adds what makes a mockup pleasant to try: the state of a menu's button and its arrow keys, the theme items of the user menu, Ctrl+K and the filter of the command palette, the selection of `list-selection.html`, and the tabs of an entry.

The icons are the library's own set (Lucide). A page inlines the symbols it uses, because a browser does not load an external SVG sprite from the file system.

## The stylesheet of the library

The mockups were drawn on 0.1.0-preview.1 and moved to 0.1.0-preview.3 with issue #3809. The copy in `assets/` is never edited.

To replace it at the next preview:

1. Take a screenshot of every page, and of every state the tables below name, at 1440 and at 320 CSS pixels, light and dark.
2. Restore the package and copy `staticwebassets/fluentcms-components.css` from `%USERPROFILE%\.nuget\packages\fluentcms.components\{version}\` over `assets/fluentcms-components.css`. The SHA-256 of both files must be the same (`Get-FileHash`, `sha256sum`). The file has LF line endings, which `.gitattributes` keeps (`* text=auto eol=lf`), so a checkout does not change it; a file with CRLF would be changed and would need its own line there.
3. Write the new version, size and hash in the table of [What is in the folder](#what-is-in-the-folder), and the version in the first comment of `design.css` and in the first paragraph of `index.html`.
4. Read the `docs/` folder of the package for what the version adds. A rule of `design.css` that it now provides is removed and the markup moves to the classes of the library; the same holds for a stand-in without a rule.
5. Take the screenshots again and compare each pair. A difference is the newer look of the library, or it is fixed.

What still waits for the library. The issues are in `fluentcms/FluentCMS.Components`; the tracking issue #3743 has the whole table.

| Rule or stand-in | Waits for |
| --- | --- |
| `.admin-clip` of `design.css`: the cell that cuts a long value | Issue 223 |
| The description of a dialog that also has content is the first element of the content | Issue 225 |
| The links "Switch to {locale}" of `shell-no-content-in-locale.html`, written on the classes of the navigation | Issue 227 |
| The summary of a form's problems: an alert with a plain list of links | Issue 229 |
| "Loading…" with a spinning icon in a state | Issue 230 |
| The globe in the label of a field, the actions after the help of a field, the handle of an open block | Issue 231 |
| The lock inside the slug's input, the remove button of a chosen entry or file, the hidden part of the preview's widths, the picker's table for several entries | Issue 235 |

`.admin-clip` is the only rule of `design.css` that waits. Every other rule is the admin's own and stays: `.admin-facts`, `.admin-fields` with `.admin-span-1` to `.admin-span-11`, `.admin-editor`, `.admin-thumb`, `.admin-preview`, and the rule that lifts the toasts over the bar with "Save".

Moved to the library with 0.1.0-preview.3:

- `.admin-standalone` is the library's `fl-standalone`, without its brand (the sign-in pages, `state-config-error.html`).
- `.admin-table-state` is gone: the library keeps the empty content of a table inside the region the table scrolls in.
- A shell without navigation (`state-no-site.html`, `state-load-failed.html`) has no sidebar and no menu button; the brand is at the start of its header.
- A failed read of a table (`list-states.html#failed`, `records-states.html#failed`) is the library's recipe: the table keeps its header, and the alert is the content of its empty row.
- The dot of a tab that holds a problem stands after the tab's text, as the library's tab draws it (`entry-unsaved.html#refused`).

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
| `shell-no-content-in-locale.html` | home | A user who reads no content type in the content locale and some in another: the navigation names the locale and offers the others |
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
- **No content in the content locale.** When the content locale shows no type the user can read and another locale does, a section "No content in {locale}" takes the place of the content types, with one link "Switch to {name}" for each locale that has some, the locale's code as its badge (`shell-no-content-in-locale.html`). Today's sidebar says it in a sentence with a locale switcher under it. Decided on 2 December 2026, after the review of the shell.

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
- **No site, and the first load failed.** The frame stays, with the brand and the user menu, so that the user can sign out. It is the library's shell without navigation: no sidebar and no menu button, the brand at the start of the header.
- **Pages outside the shell.** The sign-in pages and the configuration error are one centred card, without the logo.
- **Plugin admin parts not loaded.** One warning alert lists the problems, in today's sentences. On the home page the notice is a warning alert with a button to that page.
- **First load.** The frame draws at once with skeletons in the sidebar, and the user's name from the sign-in.
- **New texts.** "Manage", "Activity log", "Trash", "Export and import", "Site settings", "Interface language", "Go to…", the texts of the palette, the dashboard's labels, "System › Plugin admin parts" as the trail of `system/plugins`, and the empty and failed texts of the dashboard cards. All other texts are today's.

### Rules of design.css

- **`.admin-standalone`** is gone: the pages with no shell (sign-in pages, configuration error) use the library's `fl-standalone`, which 0.1.0-preview.3 has.
- **`.admin-facts`** puts a term and its value on one line in the System card. It stays the admin's: the library leaves this rule to the host.

### Stand-ins without a rule

- "Loading the page…" with a spinning icon is composed from a cluster and an icon (the library's issue 230).
- A long entry title makes the table of "Continue editing" scroll sideways at 320 pixels; the library has no wrapping or truncating cell yet (its issue 223).

No longer stand-ins with 0.1.0-preview.3: the `h1` inside the empty state of a whole-page state is what `FlEmptyState` draws at heading level 1, and a shell without navigation has no menu button.

## The screens of slice S2

The lists: the list of a content type, its selection and bulk actions, its states, and the record list that the pages of administration share. Approved by the maintainer on 2 December 2026.

| File | Route | State |
| --- | --- | --- |
| `list.html` | `content/article` | The list of a localized collection for an administrator: search, the Status filter, "Add filter", the columns, the first 25 of 128 entries by "Updated", the status in the content locale and in the two others, pending schedules, the pager, "New" |
| `list.html#status-menu` | `content/article` | The Status filter, open |
| `list.html#filter-dialog` | `content/article` | "Add a filter": a date field with "is between" |
| `list.html#columns-menu` | `content/article` | The choice of columns, open |
| `list.html#columns-dialog` | `content/article` | The order of the columns |
| `list.html#entry-panel` | `content/article` | The side panel of an entry. Its form is in `entry-panel.html` |
| `list.html#panel-leave-dialog` | `content/article` | Closing the panel with an unsaved form |
| `list-selection.html` | `content/article?filter[category][in]=news,guide` | A filtered list, 64 entries, three rows selected: the filter as a button, "Clear filters", the selection bar with the bulk actions |
| `list-selection.html#filter-dialog` | the same | "Change the filter": a select field with a set of values, "Remove filter" |
| `list-selection.html#confirm-publish` | the same | Confirming "Publish" for the three selected entries, in one locale |
| `list-selection.html#confirm-trash` | the same | Confirming "Move to trash", which reaches every locale |
| `list-selection.html#confirm-publish-all` | the same | Confirming "Publish" for all 64 that match, with the filter the action is bound to |
| `list-selection.html#progress` | the same | The run: 50 of 64, the results so far |
| `list-selection.html#progress-question` | the same | Entries 51 to 64 could not be sent: try again, or stop |
| `list-selection.html#progress-stop` | the same | "Cancel" during the run asks "Stop the run?" |
| `list-selection.html#progress-done` | the same | The result: 61 succeeded, 3 failed, the failures listed |
| `list-fields.html` | `content/event?sort=startsAt,title` | The cell of each field type and of the system columns, in a type with one locale, sorted by two keys. The table is wider than its card and scrolls inside it |
| `list-states.html#loading` | `content/article` | The rows are being read |
| `list-states.html#empty` | `content/article` | No entry yet, for a user who may create one |
| `list-states.html#no-match` | `content/article?q=…&filter[category][eq]=news` | Nothing matches the search and the filters |
| `list-states.html#failed` | `content/article` | The read failed |
| `list-states.html#refused` | `content/article` | The API refuses the read of a type that is in the navigation |
| `list-limited.html#entries` | `content/tag` | The list for an editor who may only read the type: no "New", no selection. The type has no searchable field, so no search |
| `list-limited.html#empty` | `content/tag` | No entry yet, for a user who may not create one |
| `list-singleton.html` | `content/homepage` | A singleton has no list: its route is the form of its entry, which `entry-singleton.html` draws |
| `list-not-found.html` | `content/event` | A type that does not exist in the site, or that the user may not read |
| `records-users.html` | `users` | The record list with a search: Users |
| `records-api-keys.html` | `api-keys` | The record list with an introduction, "New key" and a wide table: API keys |
| `records-jobs.html` | `jobs` | The record list with the filters of its page, no search and many pages: Jobs |
| `records-states.html#loading` | `users` | The rows are being read |
| `records-states.html#empty` | `users` | No record yet |
| `records-states.html#no-match` | `users?q=zoe` | Nothing matches the search |
| `records-states.html#failed` | `users` | The read failed |
| `records-states.html#refused` | `users` | The API refuses the read |
| `lists-narrow.html` | several | The lists at 320 and at 768 CSS pixels: the list, the selection bar, a filter, the result of a bulk action, a failed read, a record list |

### Sample data of the lists

- Articles: 128 entries, localized in the three locales. Fields: Title (the label), Slug, Summary, Body, Author (a relation to Authors), Category (a select), Tags, Cover (media), Reading time, Featured, Published on. The filter of `list-selection.html`, "Category is one of News, Guide", finds 64.
- Events: 9 entries, one locale, a field of every type a cell can show.
- Tags: 36 entries, global. Jonas Weber may read them and nothing more; Events is a type he may not read.
- Authors of the articles: Ada Lindqvist, Jonas Weber, Marco Rossi, Priya Nair, Sofia Alvarez, Elena Marsh.
- Administration: 12 users, 7 API keys, 1,284 jobs.

## What feeds the lists

Every part reads the Management API as it is today, through calls that are on the branch `feature/admin-rebuild`; none needs a new endpoint.

| Part | Call or stored choice | Needs |
| --- | --- | --- |
| Title, subtitle (kind, locales, "Global"), the columns a type offers, the fields a filter offers | The schema and the sites, which the shell has read | read of the type |
| "New", the selection column, the bulk actions | The access of the user for the type, which the shell has read; the bulk actions that the halves declare for the type | create; publish or delete |
| Rows, the count beside the title, the pager | `GET /content/{type}?fields=…&populate=…&sort=-updatedAt&page=1&pageSize=25&withTotal=true`. `fields` names the label and the shown columns, and the two schedules when the status is shown; `populate` names the shown relations and media | read of the type |
| Search | `q=` on the same read. Offered when the type has a searchable field and the site has a search index | |
| Filters, the Status filter among them | `filter[{field}][{operator}]={value}` on the same read; several are joined with "and" | |
| Sort | `sort=-updatedAt,title` on the same read; a column sorts when the API sorts by it, by several keys as today | |
| Status in the other locales | `locale=all` on the same read, while the status column is shown and the address names no locale. With a locale in the address: one read per other locale the user may read, `GET /content/{type}?locale={code}&filter[id][in]=…&fields=id,status,scheduledPublishAt,scheduledUnpublishAt` | read of the type in that locale |
| Chosen columns and their order | Kept in the browser per user, site and type (`IColumnStorage`), and written to the address as `columns=` | |
| What a reload and Back keep | The address: `q`, `filter[…]`, `sort`, `page`, `pageSize`, `columns`, `locale` | |
| "Select all N that match" | The ids are read when an action is asked for: the same query with `pageSize=100`, at most 1,000 entries in the order of the list | |
| A bulk action | `POST /content/{type}/bulk` with at most 50 ids for each request, each with its own idempotency key; the result of every entry comes back with its warnings and its problem | publish or delete |
| Side panel | The entry form of slice S3 (`entry-panel.html`); the list is read again after a save in it | |
| Users | `GET /users?page=1&pageSize=25&search=` | `users.manage` (instance) |
| API keys | `GET /api-keys` answers every key; the search and the pages are made in the browser | `apikeys.manage` |
| Jobs | `GET /jobs?page=1&pageSize=25&status=&type=&queue=` | `jobs.manage` (instance) |
| What a reload and Back keep in a record list | The address: `q`, `page` and the filters of the page | |

A page of the content list makes one request, or up to three in a site with three locales when the address names a locale. A record list makes one.

### What is left out of the lists

The reference screen of the library's design shows more than today's admin can do. These are not drawn, because nothing feeds them or today's list has no such feature:

| Part | Why it is left out |
| --- | --- |
| Tabs of saved views | No place stores a view; the address is the view |
| "More actions" of the page (import, export, schema) | Export and import are a page of their own, absent until built; the schema is not edited in the admin |
| A menu on each row | Today's row has two actions: it opens the entry, and it opens the side panel. The other actions on one entry are in its form |
| A control for the locales shown and one for the density of the rows | Every locale the user may read is shown; the density is the choice of the whole admin |
| The badge of an entry that an MCP client wrote | The list read does not say who wrote an entry, only the id of the user |
| "Schedule" among the bulk actions | The bulk endpoint publishes, unpublishes and deletes |
| A toast with "Undo" after a bulk action | The bulk endpoint has no undo. The result is the dialog |
| An avatar in the cell of an author | A relation is read with the label of its target, not its picture |
| A column for rich text and for blocks | Today no cell shows them, so the choice of columns does not offer them |

Not drawn, with no loss: the record lists of Roles, Members and the halves are the pattern of the three drawn; the invitations of Users and the dead letters of Jobs belong to their pages in slice S4.

## Decided in slice S2

Approved by the maintainer on 2 December 2026. Each point departs from today's admin and holds for the code of the slice.

1. **Search without a button.** Enter searches and the cross clears, in the content list and in the record lists; today each has a "Search" button.
2. **A Status filter in the toolbar.** Every content list offers "Status" beside "Add filter"; today a filter is set on a field of the type only. The API filters by status already.
3. **An applied filter is one button.** The button names the field, the condition and the value and opens "Change the filter", which has "Remove filter"; "Clear filters" removes all. Today each filter has a button to change it and one to remove it.
4. **Columns in a menu.** The menu shows and hides a column at once; "Order of the columns…" opens a list to drag or move with the keyboard, and "Reset to default" is in the menu. Today one dialog does all three and waits for "Apply".
5. **The other locales as codes.** The status of the content locale is written out; each other locale is its code in the colour of its status, with the status as hidden text and a key under the table. Today every locale is written out.
6. **The slug under the title.** The first slug field of the type is shown under the label, without being a column.
7. **Bulk actions as buttons.** Publish, Unpublish and Move to trash are buttons of the selection bar, the actions of the halves are under "More actions", and "Select all N that match" is offered as soon as a row is selected. Today all actions are in one menu, and "Select all" appears when the whole page is selected.
8. **No selection without an action.** A user who has no bulk action for the type gets no checkboxes, as `list-limited.html` shows; today the checkboxes are always there.

### Changed with the library's parts

What changes with the library's parts, with no feature added or dropped:

- **Pager.** The library's: "1 to 25 of 128", "Rows per page" with 10, 25, 50 and 100, and page numbers. It replaces "128 entries", "Per page" and "Page 1 of 6". The record lists have no size to choose, as today.
- **Count.** The number beside the title is the total of the query, so it follows the search and the filters.
- **Subtitle.** The kind of the type and its locales, from the schema; "Global, shared by all sites" for a global type.
- **Updated.** A relative time for the last days, then the date, as on the dashboard; the cell keeps the exact moment. "Updated by" shows "You" or the id of the user, as today.
- **Schedules.** A pending publish or unpublish is a badge under the title, with the locale code when it is not the content locale's, and without the name of the time zone, as on the dashboard.
- **Cells.** A long text, a URL and a JSON value show one line and cut the rest (today a long text shows two lines); a media field shows the file name and the number of the others; a list of values is joined with commas.
- **Empty and no match.** The empty state carries "New" for a user who may create, and "Clear filters" or "Clear the search" when a search or a filter finds nothing.
- **Failed read.** The title, the detail and the trace id of the answer, "Try again", and "Go to the first page" when the page is past the first. A refusal has no "Try again", as today.
- **Side panel.** Its title is the title of the entry; today it is the label of the type.
- **Confirmation.** "Move to trash" is confirmed with a danger button. The filters an action on all that match is bound to are tags.
- **Run.** One dialog from the first request to the result, with today's sentences. While it runs it has no close button, and "Cancel" asks "Stop the run?".
- **Jobs.** The status filter is a menu button like the Status filter of the content list; today it is a select.
- **Locale switcher.** The list has none of its own: the content locale is in the header (decided in S1).

Today's sentences that are described, not drawn as a file: "Reading the entries that match." and its failure, the warning above 1,000 matches, "Stopping after the entries being sent now.", the entries sent without an answer, and a half's action that failed.

### New texts of the lists

"Order of the columns…", "Order of the columns", "{0} is always shown first. Move the other columns up or down; the table follows.", "Done", "Remove filter", "More actions", "Clear the search", "Rows per page", "{0} to {1} of {2}", "Collection", "Singleton", "Localized in {0}", "Global, shared by all sites". All other texts are today's.

### Rules of design.css for the lists

- **`.admin-clip`** cuts the cell of a long text, a URL or a JSON value at one line of 40 characters. A stand-in: it goes when the table has a truncating cell, which the library declined until a second screen needs it. This list is the second (the library's issue 223).
- **`.admin-table-state`** is gone: from 0.1.0-preview.3 the library's table keeps its empty content inside the region it scrolls in, as at 320 pixels.

### Stand-ins of the lists

- **A failed read of a table.** No longer a stand-in: `list-states.html#failed` and `records-states.html#failed` follow the library's recipe (its issue 206, in the library from `v0.1.0-preview.2`). The table keeps its name, its header and its frame, and the alert with a small empty state and "Try again" is the content of its empty row; the sort links stay and the checkbox of the page is disabled. A refused read stays an empty state in place of the table, with no toolbar.
- The cell of a media field shows an icon and the file name. A thumbnail is the cell of the media half, which the library leaves to the host.
- A JSON value and the prefix of a key are plain `code` elements; the library has no monospace text outside an input.
- The description of a dialog that also has content (the order of the columns, the run) is not a paragraph: inside the stack that the library's dialog puts around both, a paragraph keeps the browser's margins.
- At 320 pixels the selection bar wraps and its clear button takes a row of its own; this is the library's toolbar.
- At 320 pixels the table of results in the run's dialog shows the entry; the result and the problem are reached by scrolling the table.

## The screens of slice S3

The entry editor: the form of an entry, the editor of each field type, the details of the entry beside the form, the relation picker, unsaved work and the states of an entry. Approved on 3 December 2026.

| File | Route | State |
| --- | --- | --- |
| `entry.html` | `content/article/{id}` | An entry of a localized type for an administrator: the header with its status and its actions, the fields in their groups and tabs, and the details of the entry beside them: the status in each locale, the schedule, the versions, the facts |
| `entry.html#tab-details` | the same | The second tab: a relation to one entry, a select, a relation to several in their order, a file of the media half, and a group with a number, a date and time and a switch |
| `entry.html#publish-menu` | the same | What goes with "Publish": unpublish, discard the changes |
| `entry.html#entry-menu` | the same | The other actions of the entry: the versions, the keyboard shortcuts, the trash |
| `entry.html#title-actions` | the same | The actions the halves add to a field, here the ones of AI assist on a text |
| `entry.html#action-toast` | the same | What a field action says when it changed the field |
| `entry.html#schedule-popover` | the same | Scheduling: the action, the date and time, the time zone, what happens to later saves |
| `entry.html#unpublish-dialog` | the same | Unpublishing asks first |
| `entry.html#discard-dialog` | the same | Discarding the changes asks first |
| `entry.html#trash-dialog` | the same | Moving the entry to the trash asks first |
| `entry.html#shortcuts-dialog` | the same | The keyboard shortcuts of the form |
| `entry.html#related-panel` | the same | An entry a relation holds opens in a side panel |
| `entry-new.html` | `content/article/new` | A new entry: each field starts from its default (Category and Reading time, under "Details"), a placeholder in the title, the slug follows the title, "Save" and "Publish" |
| `entry-new-locale.html` | `content/article/{id}?locale=de` | An entry in a locale it does not exist in yet: the notice with "Copy from", the fields of the locale at their defaults, the fields shared by all locales filled and read-only, "Save" and "Publish" |
| `entry-new-locale.html#copy-dialog` | the same | Copying another locale over typed values asks first |
| `entry-side-by-side.html` | `content/article/{id}` | Two locales side by side: each field that has a value per locale beside its read-only value in the other locale (decided, point 8) |
| `entry-singleton.html` | `content/homepage` | A singleton: no list to go back to and no trash. It is the home of a list of blocks, a component inside a block, a list of components, an empty list and a single component |
| `entry-singleton.html#sections-1-menu` | the same | The actions of a block: duplicate, move, remove |
| `entry-singleton.html#sections-add-menu` | the same | "Add a block": the types the field takes |
| `entry-panel.html#entry-panel` | `content/article` | The form in the side panel of the list: the same form at the width of the panel, with Save and Publish at its foot |
| `entry-panel.html#panel-leave-dialog` | the same | Closing the panel with unsaved changes asks first |
| `entry-read-only.html` | `content/tag/{id}` | An entry the user may read and not change, of a type that is the same in every locale: the notice, read-only fields, no Save |
| `entry-limited.html#own-locale` | `content/article/{id}` | An editor who may change the entry and not publish, unpublish or delete it: "Save" alone, no schedule to set, a pending publish they cannot move, "Discard changes" at the foot of the status card, no "New Tag" |
| `entry-limited.html#read-only-locale` | `content/article/{id}?locale=fr` | The same entry in a locale that editor may read and not write: the notice, read-only fields, no Save, the versions without "Restore" |
| `entry-narrow.html` | several | The entry editor at 320 and at 768 CSS pixels |
| `entry-fields.html#fields` | `content/event/{id}` | One field of every other type, in groups: text, slug, date and time, date, select, switch, whole number, decimal, a choice of several, relations, a file, email, address, long text, JSON, a type without an editor, a read-only field |
| `entry-fields.html#invalid` | the same | A publish that was refused: the summary with a link to each problem, and each field with its message |
| `entry-fields.html#read-only` | the same | Every editor read-only |
| `entry-rich-text.html#editor` | `content/article/{id}` | The rich text: the toolbar, a link, a link to an entry, a list, a quote, an embedded media, a code block, a block, a media that is gone |
| `entry-rich-text.html#body-style-menu` | the same | The text styles, in one menu |
| `entry-rich-text.html#body-link-popover` | the same | A link |
| `entry-rich-text.html#body-link-invalid-popover` | the same | A link address the editor does not take |
| `entry-rich-text.html#body-entry-popover` | the same | A link to an entry |
| `entry-rich-text.html#media-dialog` | the same | An embedded media: its alternative text, replace, remove |
| `entry-rich-text.html#block-dialog` | the same | "Insert a block": its type |
| `entry-rich-text.html#block-form-dialog` | the same | The form of a block inside the text |
| `entry-rich-text.html#read-only` | the same | Read-only: the text without the toolbar |
| `entry-rich-text.html#not-loaded` | the same | The editor could not be loaded: the text as it is stored |
| `entry-rich-text.html#not-editable` | the same | Content the editor cannot change: the text as it is stored, read-only |
| `entry-relation.html#author-picker` | the same | Choosing one entry: search, filters, one row |
| `entry-relation.html#tags-picker` | the same | Choosing several: checkboxes, the count, "Load more" |
| `entry-relation.html#picker-loading` | the same | The picker while its entries are read |
| `entry-relation.html#picker-empty` | the same | A type with no entry yet: "New Author", for a user who may create one |
| `entry-relation.html#picker-no-match` | the same | Nothing matches the search and the filters |
| `entry-relation.html#picker-failed` | the same | The read failed |
| `entry-relation.html#created-toast` | the same | "New Author" saved in its panel: the entry is chosen |
| `entry-inspector.html#scheduled` | the same | A scheduled publish: in the header, in the row of the locale, and with "Move" and "Cancel" |
| `entry-inspector.html#both-scheduled` | the same | A publish and an unpublish scheduled |
| `entry-inspector.html#never-published` | the same | An entry that was never published: nothing to unpublish or to discard |
| `entry-inspector.html#schedule-popover` | the same | Scheduling an unpublish beside the pending publish |
| `entry-inspector.html#move-publish-popover` | the same | Moving a schedule |
| `entry-inspector.html#versions-panel` | the same | The versions: who saved each and where from, "Restore", and the two versions to compare |
| `entry-inspector.html#compare-panel` | the same | Two versions compared: each field that changed, each change with both values |
| `entry-inspector.html#restore-dialog` | the same | Restoring a version asks first |
| `entry-inspector.html#versions-loading-panel` | the same | The versions while they are read |
| `entry-inspector.html#versions-failed-panel` | the same | The versions could not be read |
| `entry-inspector.html#versions-empty-panel` | the same | No version yet |
| `entry-preview.html#phone` | the same | The preview of the page beside the form, at the width of a phone. The details of the entry go under the form |
| `entry-preview.html#tablet` | the same | A wider preview goes under the form. The page of the site does not answer the preview |
| `entry-preview.html#loading` | the same | The preview while it loads |
| `entry-preview.html#failed` | the same | The preview could not be loaded |
| `entry-preview.html#no-page` | the same | The site has no preview page for the type |
| `entry-unsaved.html#unsaved` | the same | Changes that are not saved: the header and the bar say so |
| `entry-unsaved.html#leave-dialog` | the same | Leaving the page, or switching the content locale, with unsaved changes asks first |
| `entry-unsaved.html#sign-out-dialog` | the same | Signing out with unsaved changes asks first, as in the shell |
| `entry-unsaved.html#switch-site-dialog` | the same | Switching the site with unsaved changes asks first, as in the shell |
| `entry-unsaved.html#restored` | the same | The changes of the last session were restored |
| `entry-unsaved.html#save-failed` | the same | The save failed: the server could not be reached |
| `entry-unsaved.html#refused` | the same | A publish that was refused: the summary, the fields, and the mark on each tab that holds a problem |
| `entry-unsaved.html#conflict` | the same | Someone saved the entry first |
| `entry-unsaved.html#conflict-dialog` | the same | The conflict: your values beside the saved ones |
| `entry-unsaved.html#conflict-compare-dialog` | the same | The conflict, field by field |
| `entry-unsaved.html#warnings` | the same | Published, with warnings about its references |
| `entry-states.html#loading` | the same | The entry is being read |
| `entry-states.html#not-found` | the same | No entry at this address |
| `entry-states.html#read-failed` | the same | The read failed: the sentence and "Try again", as today |
| `entry-states.html#in-the-trash` | the same | The entry is in the trash: "Restore" (decided, point 2) |

The pages carry more overlays than the table names, so that a button does what it says: the menus, the confirmations and the versions of `entry.html` are on the other pages too, and a result is a toast (`entry.html#saved-toast`, `entry.html#published-toast`, `entry-new-locale.html#copied-toast`, `entry-inspector.html#scheduled-toast`, `entry-inspector.html#restored-toast`, `entry-states.html#restored-toast`). A page that draws one part of the form stands a dashed note in for the rest.

### Sample data of the editor

- The article "What's new in the spring release": Modified in English, Draft in Français, Published in Deutsch; version 14, saved 12 minutes ago by Jonas Weber. Title, Slug, Summary and Body have a value per locale; Author, Category, Tags, Cover, Reading time, Published on and Featured are shared by all locales. The type has the tabs Content and Details and the group Publishing.
- The article "Designing a content model that lasts" (`entry-new-locale.html`): Published in English, Draft in Français, not in Deutsch yet.
- The event "Meetup: editors of Lisbon" (`entry-fields.html`): Unpublished, in a type with one locale and a field of every kind, in the groups When, Tickets, People, Media and contact, and More.
- The singleton Homepage: Sections (blocks of the types Hero, Featured articles, Quote and Newsletter sign-up), Quick links (a list of components), Announcements (an empty list) and Search and sharing (one component).
- The tag "Releases" (`entry-read-only.html`): global, read by Jonas Weber, who may not change it.
- Jonas Weber in `entry-limited.html`: he may change articles in English and Deutsch and read them in Français; he may not publish, unpublish or delete them, and may not create a tag. The publish of 9 December was scheduled by someone else.
- A new article starts from the defaults of its type: Category "News" and Reading time 5. Its title has the placeholder "The headline, as readers see it".
- The 14 versions of the article were saved by Jonas Weber, Elena Marsh, Ada Lindqvist and Priya Nair, by the API key "Content Agent" through MCP, and by the system in a job.
- The help under a field, the warnings of a publish and the server's messages are sample data. The messages of the form's own checks are today's.

## What feeds the editor

Every part reads the Management API as it is today; none needs a new endpoint. The paths are under `/content/{type}`.

| Part | Call or stored choice | Needs |
| --- | --- | --- |
| The fields, their tabs, groups, widths, labels, help, placeholders and conditions; which fields the user may set | The schema and the access, which the shell has read in the content locale. A hidden field is left out | read of the type |
| The entry: its values, its status, its schedules, its version, the facts of the "Info" card | `GET /{id}?locale={code}&fallback=none`; the `ETag` is the version | read of the type |
| The status in the other locales | `GET /{id}?locale=all`: a second request, sent beside the first, for a localized type in a site with several locales. When it fails the form shows the status of its own locale only. The locales the user may read come from `GET /me/access` in each locale, read once per site | read in that locale |
| A locale the entry does not have yet | The read answers 404, and a third request, `GET /{id}?fields=id&locale=all`, tells the missing locale from a missing entry | read of the type |
| A new entry, a new locale | No read. A new entry starts from the `defaultValue` of each field, less the fields the user may not set at a create. A new locale starts from the defaults of the fields the user may change and from the fields shared by all locales as the entry has them | create; update |
| "Side by side with", "Copy from" | `GET /{id}?locale={other}`; the copy is made in the browser | read in that locale |
| A singleton | `GET /content/{type}?pageSize=1&fields=id` finds its entry, in the content locale and then in each other locale | |
| Save | `POST /content/{type}` for a new entry; `PUT /{id}` with `If-Match`, and with `If-Match: "0"` for a new locale. A refusal is a 422 with `errors` (path, code, message); a save on an older version is a 412 that carries the saved entry | create; update |
| Slug | Made in the browser from the title while it is locked: on a new entry and in a new locale, where it is empty. An entry that has a slug keeps it. The server checks that it is unique at the save | |
| "Publish" on a new entry, in a new locale or with unsaved changes | The save, then the publish: two requests | create or update; publish |
| Publish, unpublish, discard | `POST /{id}/publish`, which answers the entry and its warnings; `POST /{id}/unpublish`; `POST /{id}/discard` | publish; unpublish; update |
| Schedule | `POST /{id}/schedule` with the action, the moment and the time zone; `DELETE /{id}/schedule/{action}`. The zone is the user's (`GET /me/preferences`), else the browser's | publish; unpublish |
| Versions, comparison, restore | `GET /{id}/versions`, `GET /{id}/versions/{from}/diff/{to}`, `POST /{id}/versions/{n}/restore` | read of drafts; update to restore |
| Preview | `POST /{id}/preview-token` answers the address of the preview page and of the published page; `config.json` lists the origins the admin may frame | read of drafts |
| Relation: the labels of the chosen entries | `GET /content/{target}?filter[id][in]=…` | read of the target |
| Relation picker | `GET /content/{target}?fields=id,status,{label},updatedAt&pageSize=25`, with `filter[…]` and `cursor=` for "Load more". The search sends `q=` when the target is searchable and the site has a search index; without an index it is a `contains` filter on the label field, and a target whose label takes no such filter has no search | read of the target |
| "New {type}" at a relation and in the empty picker, and an entry opened from a relation | The form in the side panel, as `entry-panel.html` | create or read of the target |
| A file | `GET /media/{id}`, read by the media half; its picker is the half's | `media.read` |
| Field actions | The actions the halves declare for the type of a field. AI assist asks `GET /ai/fields` which fields it serves and runs `POST /ai/actions/{action}` | the permission of the half |
| Restored changes | `sessionStorage`, item `fluentcms-admin/drafts`, per user, site, type, entry and locale. Written when the session ends and when the admin reloads for another interface language, not while typing | |
| What Back and a reload keep | The address: the entry and `locale` | |
| "Move to trash" on the entry (decided, point 1) | `DELETE /{id}`. The endpoint is there; the admin's client has only the bulk call. The days the confirmation names are the type's `trashRetentionDays`, from the schema | delete |
| An entry in the trash (decided, point 2) | The read of a trashed entry answers 404. `GET /content/{type}/trash`, filtered by the id, and `POST /content/{type}/trash/{id}/restore` are there; the admin's client has no method for them yet. The trash is read in one locale, with no fallback. The day the entry is removed is its `deletedAt` and the type's `trashRetentionDays`. `/me/access` has no flag for restore, so the admin learns it from the lookup: "Restore" is offered after the lookup succeeded | restore (purge also lets it look) |
| The last four versions and "Saved … by" (decided, point 3) | `GET /{id}/versions` with the entry: one request more for each load | read of drafts |

An entry of a localized type, in a site with several locales, makes two requests side by side: the entry in the content locale, and the entry in every locale for the status of the others. Any other entry makes one. A locale the entry does not have yet costs a third, and a singleton first finds its entry. On top of those come one for each relation field whose labels it shows and one more for the last versions; the media half reads its files. The versions panel, the comparison, the picker, "Side by side with" and the preview read when they open.

The code of the slice adds what the branch does not have yet: the editors of the field types, the relation picker, the forms of blocks and components, the rich text editor, and the client methods that delete and restore one entry.

### What is left out of the editor

The reference screens of the library's design show more than today's editor can do. These are not drawn, because nothing feeds them or today's editor has no such feature:

| Part | Why it is left out |
| --- | --- |
| "Duplicate" for an entry | No endpoint copies an entry, and today's editor has no such action. A block can be duplicated, as today |
| Autosave | A save makes a version. Today nothing is saved while typing, and the changes of a session that ends are kept in the browser |
| Fields in the side column, groups that fold | The schema gives a field a tab, a group and a width, nothing more |
| Tabs of the locales on the form | The content locale is in the header (decided in S1); the details show the status of each locale and link to it |
| Entry actions of the halves | The contract has them, no half declares one and today's editor draws none. When one is declared, its place is the menu "More entry actions" |
| A check of the slug while typing, the address the slug gives | No call checks a slug before the save, and no response carries the public address of a site |
| The names of who created and who changed the entry in "Info" | The entry carries the ids of those users. The versions carry the names |
| A word count and a table in the rich text | Today's rich text has neither |
| A picture of each entry in the relation picker | A relation is read with the label of its target |

Not drawn, with no loss: the media picker and the dialog of an AI action that asks first belong to the slices of the media and AI halves, so "Choose an asset" opens nothing here; "Content type not found" is `list-not-found.html`.

Today's sentences that are described, not drawn as a file: the problems of a schedule ("Enter a date.", a moment in the past, "The schedule was not set. Try again."), the note of a time that happens twice when the clocks go back, "The scheduled publish was cancelled.", "The versions could not be compared.", "Show {0} more" under more than twenty versions, "The preview could not be refreshed; Reload tries again.", "The preview page is not on an origin the admin may show.", the states of the list of field actions ("Loading the actions…", "No action applies to this field as it is now.") and their failures, "The entry in {0} could not be read, so nothing was copied.", and what the conflict dialog reports after "Keep mine" or "Take theirs".

### Kept as today, not drawn

Each of these is today's behaviour and stays; no file draws it.

- **A field action that writes another locale**, such as "Translate" of AI assist: the form moves to that locale with the value as an unsaved change and says "{0} changed {1} in {2}. The change is not saved yet." A value that cannot be put there is dropped with today's sentence: the form stayed in its locale, it shows another entry or locale by then, the user may not change the field there, or the locale is not one of the site's that the user may write.
- **An action that failed**: "The entry was not published.", "The entry was not unpublished.", "The changes were not discarded.", "The version was not restored.", "The schedule was not cancelled. Try again.", and "The entry was not saved." with the title and the detail of the server's problem when it is neither a refusal nor a conflict.
- **Conflict**: "No field you can change differs from the saved version."
- **Locales**: "This entry has no translation in {0}." for a user who may not add the locale; the confirmation of an unpublish in a type with one locale; side by side, "No translation in {0}" and "The entry in {0} could not be read."
- **Leaving**: the browser's own question before the tab closes or reloads with unsaved changes.
- **Fields**: the placeholder of a text, long text, number, select, slug or JSON field (`entry-new.html` draws one); a hidden field is left out of a form and of the form of a block; the control of each field carries `lang` and `dir` of the content locale; "{0} (no longer an option)" for a stored value that a select no longer offers; "This time does not exist in your time zone, since the clock skips it. Choose another time."
- **Checks of the form**: "Enter at least {0} characters. This has {1}.", "Enter {0} or less.", "The value does not have the expected format.", "The JSON does not parse. It is not saved until it does."
- **Relations**: for a target type, or entries, the user may not read, the ids stand for the labels and there is no "Choose" and no "New {type}".
- **Blocks and components**: an item whose type is not in the schema is shown as read-only JSON, and a block type that would pass the greatest depth is not offered.
- **Rich text**: "Media is not enabled in this site, so nothing can be embedded.", "Media is not enabled in this site", "Media whose preview could not be read", "There is no content type to link to.", "{0}: an entry that cannot be read or no longer exists", "An entry of {0}, a type you may not read", "None of the field's block types is in the schema.", "The block type {0} is not in the schema, so the block is kept as it is.", "The block's form is not available here.", "The block was duplicated, and the copy is open."
- **Versions**: "Comparing the versions…", "No field you may read changed.", "an entry you may not read ({0})" for a target that cannot be read, the path of a change inside blocks joined with " › ", and the badge "Removed".
- **Singleton**: with no entry in the content locale the form adds the locale to the entry another locale has; with no entry at all it is the form of a new entry.

## Decided in slice S3

Approved by the maintainer on 3 December 2026. Each point departs from today's editor and holds for the code of the slice.

1. **"Move to trash" on the entry.** Today an entry is moved to the trash only from the list, as a bulk action. Drawn: the last item of "More entry actions", with a confirmation (`entry.html#trash-dialog`); a singleton has none. The endpoint is there. The text of the confirmation was corrected on 3 December 2026 to what the server does: a trashed entry is not shown in any locale, and it is neither unpublished nor are its schedules cleared, so a restore brings it back as it was and a schedule that falls due meanwhile is skipped.
2. **A page for an entry that is in the trash.** Today its address shows "Entry not found". Drawn: "This entry is in the trash", with the day it is removed and "Restore" (`entry-states.html#in-the-trash`). It is shown when the lookup in the trash succeeds, which needs restore or purge on the type; every other user keeps "Entry not found". A link to the trash comes with the trash page, which is not built yet. It costs one lookup in the trash after a 404. The trash is read in one locale with no fallback, so an entry that has no row in the content locale is found only by one more lookup for each other locale the user reads; without those it stays "Entry not found" in that locale. The lookups in the other locales are made.
3. **The last versions beside the form.** Today the versions are read when their panel opens. Drawn: the last four in the details, with "View all", and "Saved 12 min ago by Jonas Weber" in the header. It costs one request more for each load of an entry, on top of the two that an entry of a localized type makes.
4. **The facts of the entry beside the form.** Today the form shows none, and the id only in the trail. Drawn: the card "Info" with the id and a button that copies it, the dates of creation, last change and publish, the version and the type. No request more. In a locale the entry has no translation in yet, "Created" is when the entry was created, in its first locale (`entry-new-locale.html`).
5. **A mark on a field that has a value per locale.** Today such a field and a shared one look the same. Drawn: a globe after the label, with the hidden text "(a value per locale)".
6. **The browser's own date, time and number controls.** Today a date and a time are pickers in the format of the user's culture. Drawn: the library's date, date-time and number inputs, which are the browser's and follow the browser's language. They stay until the library has pickers of its own.
7. **Every problem in the summary, as a link to its field.** Today the summary names only the server's problems that belong to no field on the screen. Drawn: every problem, each a link that moves to its field and opens its tab, and a dot on a tab that holds one.
8. **Side by side: only the fields that have a value per locale.** Today every field is shown twice, a field shared by all locales too, with the same value on both sides. Drawn: only a field with a value per locale stands beside its value in the other locale; a shared field is shown once, since it has one value (`entry-side-by-side.html`).

### Changed with the library's parts in the editor

What changes with the library's parts or follows from S1 and S2, with no feature added or dropped:

- **Header.** The page header carries the title, the status of the content locale, a line with the last save, the version and the type, and the actions: Preview, Save, Publish. "Unpublish" and "Discard changes" are in the menu of the Publish button and at the foot of the status card; "Version history" and "Keyboard shortcuts" are in "More entry actions". Today they are three rows of buttons. An action that has nothing to do is absent, as today: the mockups always draw "Publish", which the app leaves out of a published locale with nothing unsaved. On a new entry and in a new locale "Publish" stands alone and saves first, as today. For a user who may not publish, "Save" is the primary button and "Discard changes" is at the foot of the status card only (`entry-limited.html`).
- **Back.** The page header has a button back to the list; the trail stays. A singleton has none.
- **Save at narrow width.** Below 768 CSS pixels "Save" moves to a bar at the foot of the screen, with the state of the form beside it.
- **Details beside the form.** The status of each locale, the schedule and "Side by side with" are one card beside the fields, and under them at narrow width. Today they are badges and rows above the fields. Each other locale is a link to the entry in it.
- **Schedule.** A notice in the status card with "Schedule", or the pending moment with "Move" and "Cancel"; the form is a popover with one date and time control. A pending moment is also in the header and beside the status of its locale. Today it is a row of buttons, a dialog and badges.
- **Results.** "Saved.", "Published." and the other results are toasts; today they are a line at the end of the toolbar. The notices that need an answer stay on the page. Below 768 CSS pixels a toast stands above the bar with "Save".
- **Tabs and groups.** A tab of the schema is a tab of the library; a group is a card with the group's name. Fields with no tab stay above the tabs, as today.
- **Slug.** A lock button inside the input replaces the switch "Keep this slug": locked, the slug follows the title. As today, a new entry and a new locale start locked, and an entry that has a slug keeps it: its lock is open, the slug can be typed, and closing the lock makes it from the title again. A copy from another locale opens the lock, so the copied slug stays (decided on 4 December 2026).
- **Field actions.** "Actions" under a field opens a menu; today it opens a row of buttons.
- **Rich text.** The text styles are one menu, the link and the link to an entry are popovers at their buttons, and an embedded media or block is a row with its name and a button that opens its dialog. The texts and the shortcuts are today's. As today, the toolbar is a `role=toolbar` with a roving focus (the arrow keys move between its buttons, Alt+F10 reaches it from the text and Escape goes back), and the text keeps the browser's spelling check; the mockup draws a group and `spellcheck="false"`. A media or a block inside a paragraph stays in its line, as today; the mockup draws only those between paragraphs.
- **Relations and files.** A chosen entry or file is a row with its remove button; several in an order are a list that is dragged or moved with the arrow buttons, as today. A file shows a thumbnail, its name and its facts.
- **Reordering by keyboard.** Today Alt with the up or down arrow moves a chosen entry, a block or a component. In the mockups the library's sortable list does it: Enter on the handle lifts the item, the arrow keys move it, Enter drops it and Escape puts it back. The arrow buttons stay.
- **Relation picker.** A table of the library with the search and the filters of the list (S2: Enter searches, "Status" beside "Add filter"). One entry is chosen with a radio button and "Choose", several with checkboxes; today Enter on a row chooses at once. Its empty state repeats "New {type}" for a user who may create one, as the field offers it; today it has the sentence only.
- **Blocks and components.** Each item is a row that opens, with its type and the start of its content as its name and a menu with Duplicate, Move up, Move down and Remove; "Add a block" is a menu of the types. A single component is one section that folds.
- **Choices.** A choice of several is a row of checkboxes; a read-only select is shown as a read-only input with the label of its value.
- **Side panel.** The same form at the width of the panel, Save and Publish at its foot, and the title of the entry as its title (decided in S2). As today it has no "Side by side with", no versions, no preview and no shortcuts. The ids of the form in a panel start with the panel's id, so a related entry's panel over an entry's page repeats none of the page's.
- **Versions.** The panel keeps today's table and its "Restore". A comparison shows each change as two values side by side, one under the other at narrow width, with the kind of change as a badge; today it is a table with four columns.
- **Conflict.** The same: each field with "Your version" and "Saved version" as two values, and in "Compare field by field" two radio buttons with the values as their descriptions.
- **Preview.** The width is a segmented control (Phone, Tablet, Full width); today it is a select. The pane is beside the form at the width of a phone from 68rem, as today, and under it otherwise; today the width of a tablet is beside the form too, from 95rem.
- **Confirmations.** "Discard changes" and "Move to trash" are confirmed with a danger button.
- **States.** Loading shows skeletons under "Loading the entry…"; the last item of the trail is "Entry" until the entry is read, and stays so when it is not found or is in the trash. Not found and a failed read are the empty state of S1, with "Back to Articles". A failed read has today's sentence and "Try again". Today's editor shows no detail of the problem and no trace id there, so none is drawn, unlike the failed list of S2.
- **Title at 320 pixels.** The page header cuts a long title when the status stands beside it. This is how the library's page header is meant to behave, not a stand-in.
- **Read-only.** The notice has a lock; the inputs are read-only inputs of the library, and "No value" stands in an empty one.

### New texts of the editor

"Saved {0} by {1}", "Unsaved changes", "Not saved yet", "Not saved yet in {0}", "More publishing actions", "More entry actions", "Back to {0}", "Entry details", "Status and schedule", "No schedule", "No schedule for {0}", "Publish or unpublish at a set time.", "An unpublish can be scheduled too.", "A publish can be scheduled too.", "Date and time", "Status", "Locales", "The same in every locale", "Info", "Copy the ID", "View all", "{0} saved version {1}", "Not saved yet. The entry can be scheduled and translated once it is saved.", "(a value per locale)", "Lock the slug to the title", "Locked to the title", "Lock to the title", "Generated from the title. Unlock to write your own.", "Lock it to generate it from the title again.", "Text style", "Alternative text: {0}", "Add a block", "{0} {1}: {2}" as the name of a block, "Duplicate", "Move up", "Move down" and "Remove" in the menu of a block, "Reorder {0}", "Chosen", "Choose {0}", "Loading the entries…", "Phone", "Tablet", "Move this entry to the trash?" with "While it is in the trash the entry is not shown in any locale. A restore brings it back as it was, published or not; a schedule that falls due meanwhile is skipped. It is kept for {0} days, with its versions, and removed for good after that.", "This entry is in the trash" with "{0} was moved to the trash on {1}. It is removed for good on {2}." and "Restore it to read it and to change it again.", "Restored from the trash.". Not drawn, added with the code: "The ID was copied." and "The ID could not be copied." after "Copy the ID", "The time is not in the future." for a schedule at a time that has passed, which the form refuses before it sends it, and the text of "Move this entry to the trash?" without its last sentence, for a server that does not say how many days the trash keeps an entry. "Your unsaved changes are not kept." after the text of "Move this entry to the trash?" when the form has unsaved changes (decided on 4 December 2026). All other texts are today's.

### Rules of design.css for the editor

- **`.admin-fields`** and **`.admin-span-1`** to **`.admin-span-11`** lay the fields of a form on twelve columns, each field as wide as the schema says. A field takes the whole row below 768 CSS pixels and wherever the form itself is narrower than 30rem. They stay the admin's: the library leaves the layout of a page to the host.
- **`.admin-editor`** is the frame of the rich text: the toolbar, the text and its headings, quote, code, line and embedded rows. It stays the admin's: the library's design has the editor as a pattern of the host.
- **`.admin-thumb`** is the square picture, or icon, of a file. It stays the admin's until the media half draws its own.
- **`.admin-preview`** puts the preview beside the form at the width of a phone from 68rem, keeps it in view while the form scrolls, and gives the frame its width; in a pane narrower than that width the frame shrinks to the pane, as before the rebuild, rather than scrolling inside it (decided on 4 December 2026). It stays the admin's.
- **`.admin-facts`**, of S1, also lays out the status of each locale and the facts of "Info".
- **Toasts over the bar with "Save".** Below 768 CSS pixels a rule lifts the toasts over the bar at the foot of the form, through the property the library places its toast region by. The library's shell has the bar and its toasts know nothing of it: a possible gap of the library.

### Stand-ins of the editor

- **The mark of a field that has a value per locale** is an icon inside the label, with hidden text. The library's field has no place for a mark in its label; it declined one until a second screen needs it, and the editor needs it on every form (the library's issue 231). The switch of a boolean field is written by hand on the classes of the library's switch for the same reason: `FlSwitch` takes its label as text, which leaves no place for the required mark and that mark (the library's issue 256).
- **The summary of problems** is a danger alert with a plain list of links. The library has no summary of errors (its issue 229).
- **A comparison** is a list of values in two columns for each change, because a cell of the library's table does not wrap a long text.
- **The preview** is a box with a note, where the admin has a frame with the page of the site.
- **The handle of a block that is open** sits at the middle of its height; the library's sortable list centres it (its issue 231).
- **"Loading the entry…"**, "Loading the entries…" and "Loading the preview…" with a spinning icon are composed from a cluster and an icon, as in S1 (the library's issue 230).
- **Underline and strikethrough** in the toolbar use two icons the library's set does not have; the admin registers them as its own.
- **A link in the rich text** flows with its words: the admin's stylesheet makes `.fl-link` inline there, as the library's link is a box of the size of a target that breaks the line after a long one (the library's issue 261).
- The table of versions and the table of the picker scroll sideways inside their panel at 320 pixels, as the tables of S2.
