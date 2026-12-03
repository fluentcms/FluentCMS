# Admin design

The approved look of each slice of the admin rebuild, drawn before the code. A slice adds its screens here as static HTML on the stylesheet of FluentCMS.Components; the maintainer approves them, and the screens are then coded to match.

This folder holds slice S1: the shell and the dashboard (issue #3746, part of #3743), approved on 2 December 2026. What was decided is under [Decided](#decided).

It also holds slice S2: the lists (issue #3753, part of #3743), approved on 2 December 2026. Its part starts at [The screens of slice S2](#the-screens-of-slice-s2); what was decided is under [Decided in slice S2](#decided-in-slice-s2).

## How to open it

Open `index.html` from the file system. No server, no build, no network: every page links the stylesheet copy in `assets/` and carries its own icons.

- The bar at the end of a page sets the theme (auto follows the system), the density and the direction. The choice is kept, and can be given in the address: `dashboard.html?theme=dark&density=compact&dir=rtl`.
- An overlay named in the address opens with the page: `shell.html#user-menu`, `shell.html#palette`, `dashboard.html#nav-drawer`.
- Make the window narrow to see the drawer (below 768 CSS pixels) and the folded header (below 1280). `shell-narrow.html` and `lists-narrow.html` frame the narrow views side by side. Opened from the file system, the browser's console reports for each frame that it blocked the focus a dialog asks for (`autofocus` in a frame of another origin); the frames are drawn right, and the message is gone when the folder is served by a local server.
- A page that holds several states shows one at a time, the one named in the address: `list-states.html#failed`. The bar has a switch for them.
- In `list-selection.html` the checkboxes, "Select all 64 that match" and the button that clears the selection work, and the confirmation of the action on all that match opens its run.

## What is in the folder

| File | What it is |
| --- | --- |
| `assets/fluentcms-components.css` | The stylesheet of FluentCMS.Components 0.1.0-preview.1, unchanged: `staticwebassets/fluentcms-components.css` of the package `fluentcms.components.0.1.0-preview.1.nupkg` from nuget.org (241,142 bytes, SHA-256 `75de6c209c143560aa09c6bd5ac4318e80584dc3cebc512972a3f359763e5d9c`). |
| `design.css` | What the screens need and the library lacks. Every rule is listed under [Rules of design.css](#rules-of-designcss) and, for the lists, under [Rules of design.css for the lists](#rules-of-designcss-for-the-lists). |
| `assets/mockups.css`, `assets/mockups.js` | The chrome of the mockup pages: the bar, the index, the frames of the narrow pages, the switch between the states of a page, and the dashed note that stands for a part another slice draws. No part of the admin. |
| `*.html` | One file per screen or state. |

The script of the library is not used. It is an ES module, which a browser does not load from the file system, and the screens do not need it: the menus are native popovers, the drawer and the dialogs are native dialogs opened by invoker commands. `mockups.js` only adds what makes a mockup pleasant to try: the state of a menu's button and its arrow keys, the theme items of the user menu, Ctrl+K and the filter of the command palette, and the selection of `list-selection.html`.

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

## The screens of slice S2

The lists: the list of a content type, its selection and bulk actions, its states, and the record list that the pages of administration share. Approved by the maintainer on 2 December 2026.

| File | Route | State |
| --- | --- | --- |
| `list.html` | `content/article` | The list of a localized collection for an administrator: search, the Status filter, "Add filter", the columns, the first 25 of 128 entries by "Updated", the status in the content locale and in the two others, pending schedules, the pager, "New" |
| `list.html#status-menu` | `content/article` | The Status filter, open |
| `list.html#filter-dialog` | `content/article` | "Add a filter": a date field with "is between" |
| `list.html#columns-menu` | `content/article` | The choice of columns, open |
| `list.html#columns-dialog` | `content/article` | The order of the columns |
| `list.html#entry-panel` | `content/article` | The side panel of an entry. Its form is drawn in slice S3 |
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
| `list-singleton.html` | `content/homepage` | A singleton has no list: its route is the form of its entry, which slice S3 draws |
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
| Side panel | The entry form of slice S3; the list is read again after a save in it | |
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

- **`.admin-clip`** cuts the cell of a long text, a URL or a JSON value at one line of 40 characters. A stand-in: it goes when the table has a truncating cell, which the library declined until a second screen needs it. This list is the second.
- **`.admin-table-state`** keeps the empty state of a table in view when the table is wider than the region it scrolls in, as at 320 pixels. A stand-in: it goes when the table keeps its empty content inside the region.

### Stand-ins of the lists

- **A failed read of a table.** The empty-state pattern takes the place of the table, inside `role="alert"`: the stand-in of the tracking issue. The library answers this with a recipe and no new part (its issue 206): the table keeps its name, its header and its frame, and the alert with the empty state and "Try again" is the content of its empty row; the sort links stay and the checkbox of the page is disabled. The recipe is in the library from `v0.1.0-preview.2`. When the admin moves to a package that has it, `list-states.html#failed` and `records-states.html#failed` get their header row back and nothing else changes.
- The cell of a media field shows an icon and the file name. A thumbnail is the cell of the media half, which the library leaves to the host.
- A JSON value and the prefix of a key are plain `code` elements; the library has no monospace text outside an input.
- The description of a dialog that also has content (the order of the columns, the run) is not a paragraph: inside the stack that the library's dialog puts around both, a paragraph keeps the browser's margins.
- At 320 pixels the selection bar wraps and its clear button takes a row of its own; this is the library's toolbar.
- At 320 pixels the table of results in the run's dialog shows the entry; the result and the problem are reached by scrolling the table.
