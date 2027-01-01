# Admin design

The approved look of each slice of the admin rebuild, drawn before the code. A slice adds its screens here as static HTML on the stylesheet of FluentCMS.Components; the maintainer approves them, and the screens are then coded to match.

This folder holds slice S1: the shell and the dashboard (issue #3746, part of #3743), approved on 2 December 2026. What was decided is under [Decided](#decided).

It also holds slice S2: the lists (issue #3753, part of #3743), approved on 2 December 2026. Its part starts at [The screens of slice S2](#the-screens-of-slice-s2); what was decided is under [Decided in slice S2](#decided-in-slice-s2).

It also holds slice S3: the entry editor (issue #3764, part of #3743), approved on 3 December 2026. Its part starts at [The screens of slice S3](#the-screens-of-slice-s3); what was decided is under [Decided in slice S3](#decided-in-slice-s3).

It also holds slice S4 (issue #3812, part of #3743), drawn on 6 December 2026 and not approved yet, in three areas: the settings, the sites and the account from [The screens of slice S4](#the-screens-of-slice-s4), decided under [Decided in slice S4](#decided-in-slice-s4); administration from [The screens of slice S4, administration](#the-screens-of-slice-s4-administration), decided under [Decided in slice S4, administration](#decided-in-slice-s4-administration); and media from [The screens of slice S4, media](#the-screens-of-slice-s4-media), decided under [Decided in slice S4, media](#decided-in-slice-s4-media). What the three areas share is under [Wording and confirmations of slice S4](#wording-and-confirmations-of-slice-s4).

It also holds the admin half of the workflows plugin (issue #4219, part of #4222), drawn on 22 December 2026, revised on 23 December after a second review, and not approved yet. Its part starts at [The screens of the workflows half](#the-screens-of-the-workflows-half); what was decided is under [Decided in the workflows half](#decided-in-the-workflows-half).

It also holds the content type builder, the admin half of the content types plugin (issue #4313), drawn and approved on 30 December 2026. Its screens, its decisions, its rules of `design.css` and what the API still needs for it are in [types-decisions.md](types-decisions.md).

## How to open it

Open `index.html` from the file system. No server, no build, no network: every page links the stylesheet copy in `assets/` and carries its own icons.

- The bar at the end of a page sets the theme (auto follows the system), the density and the direction. The choice is kept, and can be given in the address: `dashboard.html?theme=dark&density=compact&dir=rtl`.
- An overlay named in the address opens with the page: `shell.html#user-menu`, `shell.html#palette`, `dashboard.html#nav-drawer`.
- Make the window narrow to see the drawer (below 768 CSS pixels) and the folded header (below 1280). `shell-narrow.html`, `lists-narrow.html`, `entry-narrow.html` and `settings-narrow.html` frame the narrow views side by side. `workflows-narrow.html` and `types-narrow.html` frame the screens of their halves at 390. Opened from the file system, the browser's console reports for each frame that it blocked the focus a dialog asks for (`autofocus` in a frame of another origin); the frames are drawn right, and the message is gone when the folder is served by a local server.
- A page that holds several states shows one at a time, the one named in the address: `list-states.html#failed`. The bar has a switch for them.
- A part that only one address shows has no switch: `shell.html#apple` (the key caps of an Apple platform), `entry-side-by-side.html#no-translation`.
- In `list-selection.html` the checkboxes, "Select all 64 that match" and the button that clears the selection work, and the confirmation of the action on all that match opens its run.
- The tabs of an entry work, and a tab named in the address is the one shown: `entry.html#tab-details`. An overlay that belongs to a side panel, or that follows another, opens over it: `entry-panel.html#p-schedule-popover`, `entry-inspector.html#restore-dialog`.

## What is in the folder

| File | What it is |
| --- | --- |
| `assets/fluentcms-components.css` | The stylesheet of FluentCMS.Components 1.2.0, the version the admin pins, byte for byte: `staticwebassets/fluentcms-components.css` of the package `fluentcms.components.1.2.0.nupkg` from nuget.org (279,739 bytes, SHA-256 `ce1f3166aec10f6dd3db3074973dd8bd8b33c24e9dea9fd1db7c18b6df88e6f1`). [The stylesheet of the library](#the-stylesheet-of-the-library) says how to replace it. |
| `design.css` | What the screens need and the library lacks. Every rule is listed under [Rules of design.css](#rules-of-designcss) for the lists under [Rules of design.css for the lists](#rules-of-designcss-for-the-lists), for the entry editor under [Rules of design.css for the editor](#rules-of-designcss-for-the-editor), for slice S4 under [Rules of design.css for S4](#rules-of-designcss-for-s4), and for its media screens under [Rules of design.css for the media screens](#rules-of-designcss-for-the-media-screens), for the workflows half under [Stand-ins of the workflows half](#stand-ins-of-the-workflows-half), and for the content type builder in [types-decisions.md](types-decisions.md#rules-of-designcss). The rules that wait for the library are under [The stylesheet of the library](#the-stylesheet-of-the-library). |
| `assets/mockups.css`, `assets/mockups.js` | The chrome of the mockup pages: the bar, the index, the frames of the narrow pages, the switch between the states of a page, and the dashed note that stands for a part another slice or another file draws. No part of the admin. |
| `assets/sample-spring.svg`, `assets/sample-lisbon.svg` | Two invented pictures that stand for files of the media half. |
| `*.html` | One file per screen or state. |

The script of the library is not used. It is an ES module, which a browser does not load from the file system, and the screens do not need it: the menus are native popovers, the drawer and the dialogs are native dialogs opened by invoker commands. `mockups.js` only adds what makes a mockup pleasant to try: the state of a menu's button and its arrow keys, the theme items of the user menu, Ctrl+K and the filter of the command palette, the selection of `list-selection.html` with the mixed state of the header's checkbox, the tabs of an entry, and the parts that one address shows.

The icons are the library's own set (Lucide). A page inlines the symbols it uses, because a browser does not load an external SVG sprite from the file system.

## The stylesheet of the library

The mockups were drawn on 0.1.0-preview.1 and moved to 0.1.0-preview.3 with issue #3809, to 0.1.0-preview.5 with issue #3884, to 0.1.0-preview.7 with issue #3916, to 0.1.0-preview.8 with issue #3978, to 1.0.0 with issue #4010, and to 1.2.0 with issue #3986. The copy in `assets/` is never edited.

To replace it at the next version:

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
| `.admin-text` of `design.css`: a paragraph of plain text in a card; and a read-only value with a copy button (slice S4) | No issue yet: the texts proposed for the library are under [Stand-ins of S4](#stand-ins-of-s4) |

`.admin-clip` and `.admin-text` are the rules of `design.css` that wait. Every other rule is the admin's own and stays: `.admin-facts`, `.admin-fields` with `.admin-span-1` to `.admin-span-11`, `.admin-editor`, `.admin-thumb`, `.admin-preview`, and the rule that lifts the toasts over the bar with "Save".

Moved to the library with 0.1.0-preview.3:

- `.admin-standalone` is the library's `fl-standalone`, without its brand (the sign-in pages, `state-config-error.html`).
- `.admin-table-state` is gone: the library keeps the empty content of a table inside the region the table scrolls in.
- A shell without navigation (`state-no-site.html`, `state-load-failed.html`) has no sidebar and no menu button; the brand is at the start of its header.
- A failed read of a table (`list-states.html#failed`, `records-states.html#failed`) is the library's recipe: the table keeps its header, and the alert is the content of its empty row.
- The dot of a tab that holds a problem stands after the tab's text, as the library's tab draws it (`entry-unsaved.html#refused`).

With 0.1.0-preview.5:

- The library's issues in the table above are closed (223 to 235, and 256 to 284 for the stand-ins of S4 and S5). The mockups keep their stand-ins until each area moves to the library's parts, in issues of their own opened from #3884.
- The dot of a tab stands before its text, and the tab is named with what the dot means after a comma, as the library's tab now draws it (`entry-unsaved.html#refused`, `account-two-factor.html`).

With 0.1.0-preview.7:

- The stylesheet only adds rules (`fl-label`, `fl-truncate`, `fl-card__intro` in a padded card, `fl-sortable-list--wrap`, the page count of a pager, the text and the refused cell of a checkbox grid), and no page used them then, so no screen looked different. The stand-ins move to them in the areas of #3916. `fl-sortable-list--wrap` is now on the blocks and components field, the hosts of a site and the media field, whose rows of several assets put their buttons under the name at narrow widths.

With 0.1.0-preview.8:

- The stylesheet is the same file, byte for byte, as that of 0.1.0-preview.7, so no screen looks different.

With 1.0.0:

- The stylesheet only gives the count of the files of a choice beyond `MaxBatch` (`fl-file-drop-zone__more`) the place and look of the hint of a drop zone. No page draws it, so no screen looks different.

With 1.2.0:

- The stylesheet only adds rules: `fl-table__wrap` and its least width, and the lock and the reason of a box that ticks all, which stay hidden with the box where no script runs. No page draws either, so no screen looks different.

## The screens

| File | Route | State |
| --- | --- | --- |
| `index.html` | none | The list of the mockups |
| `shell.html` | `users` | The frame for an administrator: every entry of the navigation, both groups open, the page waiting for its part of the admin |
| `shell.html#site-menu` | `users` | The site switcher, open |
| `shell.html#locale-menu` | `users` | The content locale, open |
| `shell.html#user-menu` | `users` | The user menu, open: account, theme, interface language, sign out |
| `shell.html#palette` | `users` | The command palette, open |
| `shell.html#apple` | `users` | The key caps of the palette's button on an Apple platform: ⌘ K (decided in S4, point 25). The address shows the state through `mockups.js`; no element has this id |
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
| `entry-side-by-side.html#no-translation` | the same | Shown by the address through `mockups.js`, not an element's id: the help of "Side by side with" when the entry has no translation in the chosen locale; the values of the other side are then empty, which is not drawn |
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
| `entry-relation.html#picker-filter` | the same | A filter on a relation inside the picker: the entries are found and chosen in place (decided in S4, point 11) |
| `entry-relation.html#created-toast` | the same | "New Author" saved in its panel: the entry is chosen |
| `entry-inspector.html#scheduled` | the same | A scheduled publish: in the header, in the row of the locale, and with "Move" and "Cancel" |
| `entry-inspector.html#both-scheduled` | the same | A publish and an unpublish scheduled: the locale shows the two one under the other |
| `entry-inspector.html#never-published` | the same | An entry that was never published: nothing to unpublish or to discard |
| `entry-inspector.html#schedule-popover` | the same | Scheduling an unpublish beside the pending publish |
| `entry-inspector.html#move-publish-popover` | the same | Moving a schedule |
| `entry-inspector.html#versions-panel` | the same | The versions: who saved each and where from, "Restore", and the two versions to compare |
| `entry-inspector.html#compare-panel` | the same | Two versions compared: each field that changed, each change with both values, but for a change that only moved an item or changed formatting; "Back to versions" above |
| `entry-inspector.html#restore-dialog` | the same | Restoring a version asks first |
| `entry-inspector.html#versions-loading-panel` | the same | The versions while they are read |
| `entry-inspector.html#versions-failed-panel` | the same | The versions could not be read |
| `entry-inspector.html#versions-empty-panel` | the same | No version yet |
| `entry-preview.html#phone` | the same | The preview of the page beside the form, at the width of a phone. The details of the entry go under the form |
| `entry-preview.html#tablet` | the same | A wider preview goes under the form. The page of the site does not answer the preview |
| `entry-preview.html#loading` | the same | The preview while it loads |
| `entry-preview.html#failed` | the same | The preview could not be loaded |
| `entry-preview.html#blocked` | the same | The admin's policy did not let the token be posted to the site |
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
| `entry-autosave.html` | the same | Autosave: the line beside Save says when the changes were kept; `#not-kept` when the last try failed |
| `entry-autosave.html#restored`, `#restored-changed` | the same | The changes kept earlier are back in the form, also on an entry that was saved since; `#discard-kept-dialog` asks before they are discarded |
| `entry-autosave.html#changed` | the same | Someone saved the entry while the user types |
| `entry-autosave.html#elsewhere` | the same | The same user has the form open in another tab or on another device |
| `entry-autosave.html#two-sets` | the same | The browser and the server hold different changes: which to keep |
| `entry-new.html#kept-text` | `content/article/new` | Text kept for a new entry is offered, to continue with or to discard |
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
| Restored changes | `sessionStorage`, item `fluentcms-admin/drafts`, per user, site, type, entry and locale. Written when the session ends and when the admin reloads for another interface language, for changes the server does not keep | |
| Kept changes ([ADR 0015](../../docs/decisions/0015-autosave.md)) | `GET`, `PUT` and `DELETE /{id}/autosave`, and `/autosave` of the type for a new entry: read with the entry, written two seconds after the last change, removed by a save or a discard | update, or create for a new entry |
| What Back and a reload keep | The address: the entry and `locale` | |
| "Move to trash" on the entry (decided, point 1) | `DELETE /{id}`. The endpoint is there; the admin's client has only the bulk call. The days the confirmation names are the type's `trashRetentionDays`, from the schema | delete |
| An entry in the trash (decided, point 2) | The read of a trashed entry answers 404. `GET /content/{type}/trash`, filtered by the id, and `POST /content/{type}/trash/{id}/restore` are there; the admin's client has no method for them yet. The trash is read in one locale, with no fallback. The day the entry is removed is its `deletedAt` and the type's `trashRetentionDays`. `/me/access` has no flag for restore, so the admin learns it from the lookup: "Restore" is offered after the lookup succeeded | restore (purge also lets it look) |
| The last four versions and "Saved … by" (decided, point 3) | `GET /{id}/versions?limit=4` with the entry: one request more for each load ([#3919](https://github.com/fluentcms/FluentCMS/issues/3919)) | read of drafts |

An entry of a localized type, in a site with several locales, makes two requests side by side: the entry in the content locale, and the entry in every locale for the status of the others. Any other entry makes one. A locale the entry does not have yet costs a third, and a singleton first finds its entry. On top of those come one for each relation field whose labels it shows and one more for the last versions; the media half reads its files. The versions panel, the comparison, the picker, "Side by side with" and the preview read when they open.

The code of the slice adds what the branch does not have yet: the editors of the field types, the relation picker, the forms of blocks and components, the rich text editor, and the client methods that delete and restore one entry.

### What is left out of the editor

The reference screens of the library's design show more than today's editor can do. These are not drawn, because nothing feeds them or today's editor has no such feature:

| Part | Why it is left out |
| --- | --- |
| "Duplicate" for an entry | No endpoint copies an entry, and today's editor has no such action. A block can be duplicated, as today |
| Fields in the side column, groups that fold | The schema gives a field a tab, a group and a width, nothing more |
| Tabs of the locales on the form | The content locale is in the header (decided in S1); the details show the status of each locale and link to it |
| Entry actions of the halves | Taken out of the contract (#3610, wave 3), since no half declared one and no view drew one. Should they come back, their place is the menu "More entry actions" |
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
- **Leaving**: the browser's own question before the tab closes or reloads with unsaved changes the server does not keep.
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

Added on 29 December 2026 with autosave ([ADR 0015](../../docs/decisions/0015-autosave.md), [#4279](https://github.com/fluentcms/FluentCMS/issues/4279)): the changes are kept on the server while the user types, without a version. The line beside "Save" says so, leaving asks only about a change that is not kept, and what was kept is put back with a notice. A panel that creates a related entry has no autosave.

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
- **Blocks and components.** Each item is a row that opens, with its type, its place and the first text of its content as its name and a menu with Duplicate, Move up, Move down and Remove; "Add a block" is a menu of the types. Every item is open when the form opens, as today. A row has no icon, and every type in "Add a block" has the same one: the schema gives a type no icon. A single component is one section that folds. The mockup was corrected to this on 7 December 2026 (issue #3804): it drew the items after the first closed, an icon of each type in a row and in "Add a block", and "3 entries" as the name of a block of relations.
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

Autosave: "Unsaved changes, kept at {0}", "Unsaved changes, not kept since {0}", "Your unsaved changes are back", "They were kept at {0} and are not saved yet.", "The entry has changed since, so saving asks which values to keep.", "Discard my changes", "Discard your unsaved changes?" with "What you typed and did not save is removed, on your other devices too. The entry stays as it was saved." and "Keep editing", "You have this form open somewhere else", "There are two sets of unsaved changes" with "Keep the ones shown" and "Use the others", "You have unsaved text for a new entry" with "Continue with it" and "Discard it". For another day than today "at" is "on" and the day is told. Not drawn: "Your unsaved changes were discarded." and "Your unsaved changes were not discarded. Try again.".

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

## The screens of slice S4

Settings, sites and the account: the settings areas of a site and of the instance, the site with its locales, and the account of the signed-in user. Drawn on 6 December 2026 for issue #3812. The administration and the media screens of the slice follow, each with its own parts.

| File | Route | State |
| --- | --- | --- |
| `settings.html` | `settings` | The settings areas the user may manage, as tiles under "Core" and "Plugins": the area, whose settings it holds, and the plugin that registered it |
| `settings-states.html#loading` | the same | The areas are being read |
| `settings-states.html#none` | the same | No area the user may manage in this site |
| `settings-states.html#failed` | the same | The read failed: "Try again" |
| `settings-states.html#part` | the same | A user who manages part of the areas: an area in "This site" alone, and one in "The defaults of the instance" alone |
| `settings-states.html#refused` | the same | The roles of the user manage no settings here (403): no "Try again" |
| `settings-area.html` | `settings/{area}` | The area "AI assist" in the site, which follows the defaults of the instance: the areas as tabs, "Follows the defaults" beside the title, the two scopes as tabs of the card, the generated form (a select, texts, a secret, whole numbers, switches, JSON), Save off until something changes |
| `settings-area.html#own` | the same | The site has its own values and one is changed: "Own values", "Unsaved changes", Save on, and "More actions" beside it |
| `settings-area.html#more-menu` | the same | "More actions": "Reset to the defaults…" |
| `settings-area.html#site-only` | the same | The area for a user who manages it in the site only: no tabs of the scopes, and the tabs of the areas the user manages, "Media" among them as a link to its defaults |
| `settings-area.html#reset-dialog` | the same | The confirmation of a reset in the site |
| `settings-area.html#conflict-dialog` | the same | Saved elsewhere meanwhile: each setting that differs with "Yours" and "Theirs", "Take theirs" and "Keep mine" |
| `settings-area.html#leave-dialog` | the same | Leaving with unsaved changes, also by a tab of another area or of the other scope |
| `settings-area.html#saved-toast`, `#reset-toast`, `#took-theirs-toast` | the same | The results |
| `settings-defaults.html` | `settings/{area}/defaults` | The defaults of the instance of "AI assist": "Set for the instance", the same form, "Reset to the code's defaults…" under "More actions" |
| `settings-defaults.html#only` | the same | "Branding", an area every site reads from the defaults: "The code's defaults", no tabs of the scopes |
| `settings-defaults.html#granted` | the same | "Media" for a user who manages it in the defaults only: no tabs of the scopes, "These are the defaults of the instance.", and the tabs of the areas that user manages |
| `settings-defaults.html#reset-dialog` | the same | The confirmation of a reset of the defaults |
| `settings-area-states.html#loading` | `settings/{area}` | The settings are being read |
| `settings-area-states.html#missing` | the same | No such area, or one the user may not manage here |
| `settings-area-states.html#read-failed` | the same | The read failed: "Try again" |
| `settings-area-states.html#not-valid` | the same | A save the server refused: the summary with a link to each field, the message at each field, and the help of a secret that is not set |
| `settings-area-states.html#save-failed` | the same | The save failed |
| `settings-area-states.html#reset-conflict` | the same | A reset over an older version: nothing was reset, the settings are shown as they are now |
| `settings-area-states.html#reset-failed` | the same | The reset failed |
| `settings-area-states.html#plugin-page-failed` | the same | The settings page a plugin's admin half declares could not be shown |
| `sites.html` | `sites` | The locales of the site in their order, each with a handle to drag, its fallbacks, "Default" or a switch that enables it, and a menu; beside them the site: its name with "Rename…", its slug and its default locale. "Add a locale" is the button of the page |
| `sites.html#de-menu`, `#en-menu`, `#es-menu`, `#fr-menu` | the same | The menu of a locale: "Move up", "Move down", "Make it the default locale" (an enabled locale), "Change the fallbacks…", "Remove…" (not the default locale) |
| `sites.html#add-dialog` | the same | "Add a locale": the language tag, the fallbacks, Enabled |
| `sites.html#fallbacks-dialog`, `#fallbacks-choosing` | the same | The fallbacks of a locale: the other locales of the site as tags in the order they are read; the list open |
| `sites.html#rename-dialog` | the same | "Rename the site": Save off until the name changes |
| `sites.html#remove-dialog` | the same | The confirmation of a removal (decided, point 3) |
| `sites.html#saved-toast`, `#default-toast`, `#moved-toast`, `#disabled-toast`, `#enabled-toast`, `#fallbacks-toast`, `#added-toast`, `#removed-toast` | the same | The results |
| `sites-states.html#loading` | the same | The site is being read |
| `sites-states.html#failed` | the same | The read failed: "Try again" |
| `sites-states.html#dragging` | the same | A locale lifted by its handle, and the place it would drop |
| `sites-states.html#one-locale` | the same | A site with its default locale alone |
| `sites-states.html#default-not-enabled`, `#default-not-a-tag`, `#default-failed` | the same | "Make it the default locale" refused: a locale the site has not enabled (`FCMS2312`), one that is no language tag (`FCMS2311`); the save failed |
| `sites-states.html#default-in-use` | the same | Disabling refused: the locale is the default of the site |
| `sites-states.html#named`, `#named-by-many` | the same | A removal refused because one or several locales name the locale as a fallback: the alert in the card, and the mark on each locale that keeps it |
| `sites-states.html#has-entries` | the same | A removal refused because the site has entries in the locale |
| `sites-states.html#locale-gone` | the same | The locale was removed elsewhere meanwhile |
| `sites-states.html#change-failed` | the same | A change of a locale failed |
| `sites-states.html#gone` | the same | The site no longer exists: nothing on the page takes input |
| `sites-states.html#add-no-tag`, `#add-refused`, `#add-not-a-tag`, `#add-fallbacks-refused`, `#add-failed` | the same | "Add a locale" with no tag, a tag the site has, one that is no language tag, fallbacks the server refused; the request failed |
| `sites-states.html#fallbacks-refused`, `#fallbacks-failed` | the same | Fallbacks the server refused; the request failed |
| `sites-states.html#rename-no-name`, `#rename-refused`, `#rename-failed`, `#rename-gone` | the same | "Rename the site" without a name, with a name the server refused ("A name has 1 to 128 characters."; the sample is within the limit of the field, since the server counts for itself), a failed save, and a site that no longer exists |
| `account.html` | `account` | The account, with its areas as tabs: "Preferences" first. "Appearance" with the theme, which changes at once, and "Language and formats", saved with the account |
| `account.html#zone-popover` | the same | The time zones, open |
| `account.html#changed` | the same | A preference changed: "Save preferences" on |
| `account.html#loading`, `#failed` | the same | The preferences are being read; the read failed. The theme is there at once |
| `account.html#one-language` | the same | One interface language, so no choice of it |
| `account.html#not-a-user` | the same | Signed in with a key or a service account: the preferences are a user's only; the tabs are the same |
| `account.html#refused`, `#not-saved` | the same | A value the server does not know; the save failed |
| `account.html#no-mcp` | the same | The MCP plugin is not enabled: no tab "MCP clients" |
| `account.html#preferences-saved-toast` | the same | The result |
| `account-sign-in.html` | `account?tab=sign-in` | "Sign-in": the password, two-factor sign-in (on) with "Turn off…" and "New recovery codes…" beside what they change, and the external logins |
| `account-sign-in.html#loading`, `#failed`, `#not-a-user` | the same | Each card being read; each read failed; a key or a service account |
| `account-sign-in.html#no-login` | the same | No external login, and a password page that does not come back |
| `account-sign-in.html#last-way-in`, `#already-removed`, `#remove-failed` | the same | A login that stays as the last way to sign in; one removed already; the removal failed |
| `account-sign-in.html#sign-in-failed` | the same | The sign-in server was not reached to sign in again after a login was removed |
| `account-sign-in.html#remove-login-dialog`, `#new-codes-dialog`, `#turn-off-dialog` | the same | The confirmations (decided, point 3) |
| `account-two-factor.html#off` | the same | Two-factor sign-in off: "Set up two-factor sign-in" |
| `account-two-factor.html#required`, `#pending` | the same | A role requires it, with a dot on the tab "Sign-in"; a setup was started and not finished |
| `account-two-factor.html#recent`, `#unreachable` | the same | The setup needs a recent sign-in: "Sign in again"; the sign-in server was not reached |
| `account-two-factor.html#changed`, `#already-on`, `#action-failed` | the same | Changed meanwhile, so nothing was done; on already; a step that failed after its dialog closed |
| `account-two-factor.html#turned-on` | the same | Two-factor sign-in on, after the setup |
| `account-two-factor.html#sign-in-failed` | the same | The sign-in server was not reached to sign in again after two-factor sign-in was turned off |
| `account-two-factor.html#set-up-dialog` | the same | Step 1 of 2 of the setup: the QR code, the key, the code from the app |
| `account-two-factor.html#set-up-key-only` | the same | The address is too long for a QR code: the key alone |
| `account-two-factor.html#set-up-wrong-code`, `#set-up-no-code`, `#set-up-failed` | the same | A code that is not right; no code; a step that failed, as an alert in its dialog |
| `account-two-factor.html#codes-dialog` | the same | Step 2 of 2: the recovery codes, shown once, "Copy the codes", "I have saved them", and no other way to close |
| `account-two-factor.html#new-codes-shown`, `#new-codes-wrong-code` | the same | The recovery codes after "New recovery codes"; a code that is not right |
| `account-two-factor.html#turn-off-dialog`, `#turn-off-failed` | the same | Turning it off when a role requires it; a code that is not right |
| `account-two-factor.html#on-toast`, `#off-toast`, `#codes-closed-toast`, `#codes-copied-toast` | the same | The results |
| `account-sessions.html` | `account?tab=sessions` | "Sessions", with their number on the tab: the app, the moment of the sign-in, "End…" |
| `account-sessions.html#loading`, `#failed`, `#none` | the same | Being read; the read failed; no session |
| `account-sessions.html#already-ended`, `#end-failed` | the same | A session that had ended already; the request failed |
| `account-sessions.html#tab-ended` | the same | The sign-in of this tab was ended: the card says that the admin signs in again, as today, and the tab has no number, since nothing is read any more |
| `account-sessions.html#end-session-dialog`, `#session-ended-toast` | the same | The confirmation and the result |
| `account-mcp.html` | `account?tab=mcp` | "MCP clients", with their number on the tab: the client, whether the consent holds and since when, "End consent…" |
| `account-mcp.html#loading`, `#failed`, `#none` | the same | Being read; the read failed; no client |
| `account-mcp.html#gone`, `#changed`, `#busy`, `#end-failed` | the same | A client that no longer counts; one changed at the same moment; other consents being changed; the request failed |
| `account-mcp.html#end-consent-dialog`, `#consent-ended-toast` | the same | The confirmation and the result |
| `settings-narrow.html` | | The screens above framed at 320 and at 768 CSS pixels |

The frame of every page leads to the pages of the slice: "Media", "Image presets", "Users", "Roles", "API keys", "Members", "Plugins", "Jobs", "Diagnostics", "Site settings" and "Sites and locales" of the navigation, and "Sites and locales" and "Account" of the user menu. The other links of the frame lead nowhere.

### Sample data of settings, sites and the account

- The areas: Branding and Preview of core, AI assist of the plugin `ai-assist`, MCP of the plugin `mcp`, Media of the plugin `media`. Branding and MCP are read from the defaults of the instance by every site.
- AI assist: the defaults of the instance have the provider `openAi`, the model `gpt-4o-mini`, no endpoint, a key that is set and 1024 output tokens, and the site follows them (`settings-area.html`, `settings-defaults.html`). The site's own values of `settings-area.html#own` are the model `gpt-4.1`, 2048 output tokens, a daily budget of 250000 tokens and "Asset alt text" on; someone else saved `gpt-4o`, 1500 tokens and an endpoint meanwhile. The refused save of `settings-area-states.html#not-valid` has the provider `openAiCompatible`, the model `llama3.1` and an endpoint on the machine. The names of the settings are the server's member names made readable ("Api key", "Max output tokens"), as today. The messages of a refusal are sample data.
- Northwind Journal has the locales English (default), French, German and Spanish, the last one disabled; the frame's "3 locales" counts the enabled ones. German falls back to French, then English.
- The site of the samples keeps German falling back to French, then English, in the fallbacks dialog; `sites.html#fallbacks-choosing` shows French alone chosen, with the list open.
- Elena Marsh has four sessions of three apps, three MCP clients (one whose consent no longer holds), the external logins Microsoft and GitHub, two-factor sign-in on with 8 recovery codes left, the time zone Europe/Berlin and the formats of English (United Kingdom).
- The QR code is a drawing, not a code a phone reads. The key and the recovery codes are invented.
- Authors have "Expertise", a relation to Tags, for the filter of `entry-relation.html#picker-filter`.

## What feeds settings, sites and the account

Every part reads the Management API, or the account API of the sign-in server, as today; none needs a new endpoint.

| Part | Fed by | Access |
| --- | --- | --- |
| The settings areas, and the tabs of the areas on the page of one | `GET /settings`: each area with who registered it and whether the caller may manage it in the site, in the defaults, or both. The page of an area makes this read today, for the scopes | `settings.{area}.manage` in the site or on the instance; without any, 403 |
| The form of an area | `GET /settings/{area}` or `/settings/{area}/defaults`: the values, their schema, the version, where the values come from, and for a secret only whether it is set | the same |
| Save | `PUT` on the same path with `If-Match`; 412 opens "Changed elsewhere", 422 carries a message for each setting | the same |
| Reset | `DELETE` on the same path with `If-Match`; 412 resets nothing | the same |
| The settings page of a plugin | The page the plugin's admin half declares for the area; no half declares one today | the same |
| The site | `GET` and `PATCH /sites/{id}`: "Rename the site" sends the name alone, "Make it the default locale" the default locale alone, as today's Save sends the members that changed | `sites.manage` |
| The locales | `GET` and `POST /sites/{id}/locales`, `PATCH` and `DELETE /sites/{id}/locales/{code}`; a drop sends one move for each locale whose position changes, as a click on "Move up" does today; after each change the shell reads the sites again, so the header and the switcher follow | `sites.manage` |
| Sessions | `GET /me/sessions`, and the end of one | signed in |
| MCP clients | `GET /mcp/consents`, `DELETE /mcp/consents/{id}`; the tab is there while the MCP plugin is enabled | signed in |
| External logins | `GET /me/logins`, and the removal of one | a user |
| Two-factor sign-in | The account API of the sign-in server: the status, the enrolment with its key and address, the check of a code, new recovery codes, turning it off. Enrolling needs a sign-in of the last few minutes | a user |
| Password | A link to the page of the sign-in server | |
| Preferences | `GET` and `PATCH /me/preferences` with the members that changed; the theme is kept in the browser | a user |

A page of settings makes the reads it makes today. The account makes one read for each card when it opens, as today, whichever tab is shown: the numbers on "Sessions" and "MCP clients" and the dot on "Sign-in" come from them, and a tab that is opened later has its content already.

### What is left out of settings, sites and the account

| Left out | Why |
| --- | --- |
| The settings of blocks inside rich text (`blocks`, issue #3804) | The server took the setting with #3922; the insert menu offers the field's `blocks` (decided, point 14) |
| An editor for a map or a list of a settings area | The schema of an area gives its shape as JSON, and today's form edits it as JSON |
| Creating or deleting a site, and a list of all sites | Today's page changes the site of the request only; "All sites" of the navigation belongs to the administration screens |
| Changing the slug of a site | The API does not change it |
| A list of language tags to pick from when a locale is added | Today's page takes the tag as text and the server checks it |
| An explicit empty chain of fallbacks | Today's page cannot set one either: an empty field is the implicit chain. A locale that has one shows "No fallback" |
| Which scope of an area has values of its own, on the tab of the other scope | It would take a second read of the area; the title of the page says it for the scope that is shown |
| The device, the address or "this session" of a session, and its scopes | The read of the sessions gives the app, its scopes and the moment of the sign-in; today's card shows the app and the moment, and so does the tab |
| Linking an external login, and changing the name or the e-mail address | Done on the sign-in server; today's page has neither |
| Downloading or printing the recovery codes | Today's page shows them only; copying is added (decided, point 8) |

### Kept as today, not drawn in S4

- **No access to the site page**: without `sites.manage` the navigation does not offer "Sites and locales", and its address shows the state of S1 (`state-no-access.html`).
- **The default locale** cannot be disabled or removed, so it has no switch and no "Remove…". The server's refusal for a change made elsewhere at the same moment is the alert of `sites-states.html#default-in-use`.
- **The order of the locales** is saved with each move, one request for each locale whose position changes. A move that fails says "The locale could not be changed. Try again." and reads the locales again, so the list shows the order the server has, which may be partly moved.
- **Signing in again** after two-factor sign-in was turned on or off, or an external login was removed, happens by itself, as today. When the sign-in server is not reached, the card of that action says "The sign-in server could not be reached to sign you in again. Reload the page to sign in." (`account-sign-in.html#sign-in-failed`, `account-two-factor.html#sign-in-failed`).
- **The sign-in of this tab, ended from the Sessions card**: that card shows "The sign-in of this tab has ended. The admin signs in again." in the place of its rows, as today.
- **The recovery codes hold the page**, as today: their dialog has no other way to close, so nothing behind it takes input, the tabs included.
- **A consent without a date** has its badge alone, "Holds", or "No longer holds" over "The client still counts".
- **A locale named as a fallback by locales the server does not name** keeps today's text, "{0} stays, since other locales name it as a fallback. Take it out of their fallbacks first.".
- **"Enter a code."** stands under the code of "New recovery codes" and of "Turn off" as `account-two-factor.html#set-up-no-code` draws it for the setup.
- **The other texts of the screens** are today's.

## The screens of slice S4, administration

The pages of administration: users and their invitations, roles and their grants, API keys, members and their groups, plugins, jobs and diagnostics. Each route is today's; a tab is a query on its route (A1).

Two changes came with these pages to the lists of S2. "Apply" of `records-jobs.html` no longer wraps: Type and Queue stand in a `fl-toolbar__search` each, and "Apply" in a group after them, one row at 1440 pixels and one control a row at 320. The mixed state of the header checkbox (#3773) changed nothing here: no `records-*.html` has a selection column.

| File | Route | State |
| --- | --- | --- |
| `records-users.html` | `users` | The tab "Users" of the page; "Invite a user" in the page header |
| `records-users.html#invite-dialog` | `users` | The invitation, empty |
| `users-invitations.html#invitations` | `users?tab=invitations` | The tab "Invitations": address, roles, sent, open until, "Revoke…" |
| `users-invitations.html#invite-filled`, `#invite-open` | `users` | The invitation with two roles chosen; the list of roles open |
| `users-invitations.html#invite-required`, `#invite-not-valid`, `#invite-invalid` | `users` | No address; not an address (FCMS3002); the address is taken (FCMS3003) |
| `users-invitations.html#invite-refused`, `#invite-unknown-role`, `#invite-failed` | `users` | A role above the reach of the user (FCMS3103); a role that no longer exists (FCMS3004), with the roles cleared; not sent |
| `users-invitations.html#invite-roles-loading`, `#invite-roles-failed` | `users` | The roles being read; not read |
| `users-invitations.html#refused`, `#gone`, `#revoke-failed` | `users?tab=invitations` | A revoke refused (FCMS3103); no longer pending (FCMS3048); failed |
| `users-invitations.html#loading`, `#none`, `#failed` | `users?tab=invitations` | The states of the list |
| `users-invitations.html#revoke-dialog` | `users?tab=invitations` | Confirming the revoke |
| `users-user.html` | `users/{id}` | A user: the account with its actions beside the facts, the roles with "Add a role", the sessions, the external logins |
| `users-user.html#reset-dialog`, `#end-session-dialog`, `#remove-login-dialog` | `users/{id}` | The three confirmations |
| `users-states.html#above-reach` | `users/{id}` | A change refused: the user holds a role above the reach of the caller |
| `users-states.html#second-factor` | `users/{id}` | The reset refused: the caller has no second factor, with "Your account" and "Sign out" |
| `users-states.html#last-super-admin` | `users/{id}` | The last active Super Admin keeps the role |
| `users-states.html#deactivated` | `users/{id}` | A deactivated user: "Reactivate" |
| `users-states.html#locked-out` | `users/{id}` | A lockout, a password that must change, the last way in refused |
| `users-states.html#own` | `users/{id}` | The caller's own user: no "Deactivate", no reset |
| `users-states.html#parts` | `users/{id}` | No role; the sessions being read; the logins and the roles to add failed |
| `users-states.html#loading`, `#not-found`, `#failed` | `users/{id}` | The states of the whole page |
| `roles-list.html` | `roles` | The roles the user manages: name with "Built in" and "Public", site, description, second factor; "New role" |
| `roles-role.html#role` | `roles/{id}` | A role of a site: its details, the grants as a grid of content types and operations, the limits in force; "Save" in the band. One permission has two grants, one row is given by a pattern, and a wider pattern (`media.*`) is named above the tabs |
| `roles-role.html#tab-core`, `#tab-plugins` | `roles/{id}` | The other kinds: check lists, those of plugins grouped by plugin; a box with a line is given by a wider grant |
| `roles-role.html#all-grants` | `roles/{id}` | The tab "All grants": every grant as it is stored, with "Matches N permissions", and the field that adds a permission or a pattern |
| `roles-role.html#already-granted` | `roles/{id}` | Adding an unlimited grant the role has already |
| `roles-role.html#grants-drawer` | `roles/{id}` | The two grants of one permission, in a drawer |
| `roles-role.html#limits-drawer` | `roles/{id}` | The limits of one grant in a drawer: locales, fields with one no longer offered, the row rule |
| `roles-role.html#media-limits-drawer`, `#new-limits-drawer`, `#rules-unread-drawer` | `roles/{id}` | The limits of a grant with resources; of one just ticked; the row rules not read |
| `roles-role.html#invalid` | `roles/{id}` | A name that is taken; a description that is too long |
| `roles-role.html#refused`, `#r-limits-drawer`, `#refused-plugins` | `roles/{id}` | The server refused a grant, a limit and a row rule: the box is marked and the drawer says why |
| `roles-role.html#changed` | `roles/{id}` | Another saved meanwhile (FCMS3045): read again with the changes kept |
| `roles-role.html#above-reach`, `#in-use`, `#save-failed` | `roles/{id}` | The other refusals of a save and of a delete |
| `roles-role.html#delete-dialog`, `#leave-dialog` | `roles/{id}` | Confirming the delete; leaving with unsaved changes |
| `roles-new.html#new` | `roles/new` | A new role: the site is chosen, nothing ticked |
| `roles-new.html#filled`, `#filled-all`, `#f-limits-drawer` | `roles/new` | A role of every site with the pattern `*.manage`; its grants as a list; the limit "Sites" in the drawer |
| `roles-new.html#invalid`, `#refused` | `roles/new` | No name; above the reach of the user |
| `roles-states.html#super-admin` | `roles/{id}` | Super Admin, the one fixed role: `*`, said in one line; only the second factor changes |
| `roles-states.html#fixed`, `#last-super-admin` | `roles/{id}` | The two refusals of a change of Super Admin |
| `roles-states.html#built-in` | `roles/{id}` | A built-in role (Editor): it keeps its name and has no delete; its grants are edited as any role's |
| `roles-states.html#public`, `#public-every-site` | `roles/{id}` | The Public role of a site; the seeded Public role of every site, each with its notice |
| `roles-states.html#loading`, `#not-found`, `#not-managed`, `#gone`, `#failed` | `roles/{id}` | The states of the whole page |
| `roles-states.html#none` | `roles` | No role to manage in this site |
| `api-keys-new.html#new`, `#filled` | `api-keys/new` | The form: the key with its class as radio buttons, what it reaches (the current site ticked), its limits |
| `api-keys-new.html#invalid`, `#gone` | `api-keys/new` | Each field's error; a role, a site and a type that no longer exist (FCMS3004, FCMS3011, FCMS3012) |
| `api-keys-new.html#roles-failed`, `#roles-loading` | `api-keys/new` | The roles not read, or being read: the field "Role" alone says so, the rest of the form stays |
| `api-keys-new.html#refused`, `#failed` | `api-keys/new` | The roles of the user do not allow the key; not created |
| `api-keys-key.html#key` | `api-keys/{id}` | A key: its facts, its allowed addresses; "Rotate…" and the menu with "Expire…" and "Revoke…" in the page header |
| `api-keys-key.html#created`, `#shown`, `#rotated` | `api-keys/{id}` | The secret, shown once, in a card on top: hidden; shown; after a rotate, with the replaced one in its overlap |
| `api-keys-key.html#k-rotate-dialog`, `#k-expire-dialog`, `#k-revoke-dialog` | `api-keys/{id}` | The three dialogs; rotate holds the overlap, expire the date and time, revoke no field |
| `api-keys-key.html#rotate-invalid`, `#expire-invalid`, `#addresses-invalid` | `api-keys/{id}` | The errors of the three fields |
| `api-keys-key.html#refused`, `#changed`, `#not-answered` | `api-keys/{id}` | Above the reach of the user; changed meanwhile (FCMS3025); no answer |
| `api-keys-key.html#expired`, `#revoked`, `#unknown` | `api-keys/{id}` | An expired key keeps "Revoke…" and its addresses; a revoked key is read only; a role and a site the user may not read |
| `api-keys-key.html#leave-secret-dialog` | `api-keys/{id}` | Leaving while the secret shows |
| `api-keys-states.html#loading`, `#not-found`, `#forbidden`, `#failed` | `api-keys/{id}` | The states of the whole page |
| `members-list.html#members` | `members` | The tab "Members": search, the three filters, the list; "Add a member" in the page header |
| `members-list.html#add-dialog`, `#add-filled` | `members` | The dialog that adds a member |
| `members-list.html#add-required`, `#add-invalid`, `#add-refused`, `#add-failed` | `members` | No address; the address is taken (FCMS3163); no link to send (FCMS3173); not added |
| `members-list.html#none`, `#groups-failed` | `members` | No member; the groups of the filter not read |
| `members-groups.html#groups` | `members/groups` | The tab "Groups": name, description, role, members, "Change…", "Delete…"; "New group" in the page header |
| `members-groups.html#group-dialog`, `#group-change` | `members/groups` | The dialog of a new group; of a group being changed |
| `members-groups.html#group-invalid`, `#group-taken`, `#group-role-gone` | `members/groups` | A name that is not allowed; a name that is taken (FCMS3170) and a description too long; a role that no longer exists |
| `members-groups.html#group-refused`, `#group-gone`, `#group-roles-failed` | `members/groups` | Above the reach of the user; the group no longer exists (FCMS3168); the roles not read |
| `members-groups.html#refused`, `#loading`, `#none`, `#failed` | `members/groups` | A delete refused; the states of the list |
| `members-groups.html#delete-group-dialog` | `members/groups` | Confirming the delete of a group |
| `members-member.html` | `members/{id}` | A member: the account, the groups with "Add to a group", the sessions, the logins, "Delete…" |
| `members-member.html#name-dialog`, `#name-invalid` | `members/{id}` | Changing the display name |
| `members-member.html#delete-dialog`, `#end-session-dialog`, `#remove-login-dialog` | `members/{id}` | The confirmations |
| `members-states.html#added` | `members/{id}` | The page of a member just added, which opens after "Add the member" as today |
| `members-states.html#deactivated`, `#not-verified`, `#above-reach`, `#changed`, `#parts` | `members/{id}` | The states of a member |
| `members-states.html#loading`, `#not-found`, `#failed` | `members/{id}` | The states of the whole page |
| `plugins.html#plugins` | `plugins` | Each plugin: what it brings, its admin pages, a switch for each site |
| `plugins.html#refused`, `#not-answered`, `#no-sites` | `plugins` | A switch refused; no answer; no site to switch |
| `plugins.html#loading`, `#none`, `#failed` | `plugins` | The states of the whole page |
| `records-jobs.html` | `jobs` | The tab "Jobs" of the page |
| `jobs-dead-letters.html#dead-letters` | `jobs?tab=dead-letters` | The tab "Dead-lettered": the jobs with "Retry" and "More" |
| `jobs-dead-letters.html#refused`, `#not-answered`, `#loading`, `#none`, `#failed` | `jobs?tab=dead-letters` | Its states |
| `jobs-deliveries.html#deliveries` | `jobs?tab=deliveries` | The tab "Failed deliveries": "Retry", "Remove…", and "Purge a handler…" in the page header |
| `jobs-deliveries.html#purge-dialog`, `#purge-chosen`, `#purge-not-answered` | `jobs?tab=deliveries` | The purge: the handler is chosen in the dialog |
| `jobs-deliveries.html#remove-delivery-dialog` | `jobs?tab=deliveries` | Confirming the remove |
| `jobs-deliveries.html#refused`, `#not-answered`, `#loading`, `#none`, `#failed` | `jobs?tab=deliveries` | Its states |
| `jobs-job.html#dead-lettered` | `jobs/{id}` | A dead-lettered job: its last error, its facts, its five attempts, "Retry" |
| `jobs-job.html#pending`, `#due`, `#running`, `#succeeded` | `jobs/{id}` | "Cancel the job…" on a job set for later, which is not followed; a pending job that is due and a running one, both followed; a job that ended |
| `jobs-job.html#not-cancelled`, `#not-retried`, `#not-answered` | `jobs/{id}` | The refusals |
| `jobs-job.html#p-cancel-dialog` | `jobs/{id}` | Confirming the cancel |
| `jobs-job.html#loading`, `#not-found`, `#gone`, `#failed` | `jobs/{id}` | The states of the whole page |
| `diagnostics.html#well` | `system/diagnostics` | Four tiles (health, pending migrations, schema, insecure defaults), the health checks, the startup report: nothing to act on |
| `diagnostics.html#problems` | `system/diagnostics` | The tiles and their cards with insecure defaults, pending migrations, a drifted schema, a degraded and an unhealthy check |
| `diagnostics.html#incomplete`, `#not-ready`, `#loading`, `#failed`, `#check-failed` | `system/diagnostics` | The states of the report and of the checks |

### Sample data of administration

It continues the data of the README. Elena Marsh holds the role "Manager", a role an administrator made, and is not a Super Admin, so grants and roles above her reach are real cases; the word "Administrator" under her name in the frame is S1's and was left. Changed in `records-users.html`: her role reads "Manager", omar.haddad holds Super Admin beside Developer, and Translator is a role of Northwind Journal. There are 15 roles, of which Super Admin, Editor, Author, Member and the Public role of every site are built in; 12 users and 4 invitations; 214 members in 4 groups; 3 plugins beside Media; 1,284 jobs, 4 dead-lettered jobs and 3 failed deliveries. The catalogue of the samples is the code's: the 11 core permissions, 8 operations for each of 8 content types, the permissions of the plugins (Media among them) and 3 settings areas. `users-states.html#last-super-admin` is drawn on Omar's page although Elena would be refused there for being above her reach first; it shows the alert, not a path she can take.

### What feeds administration

Every part reads the Management API as today, through the calls of `IManagementApi` that today's pages make; none needs a new endpoint.

| Screen | Calls | Needs |
| --- | --- | --- |
| Users, the tab | The list as S2 feeds it; for the count of the other tab one more `GetInvitations` | `users.manage` (instance) |
| Invitations | `GetInvitations`, `GetRoles`, `Invite`, `RevokeInvitation` (`DELETE invitations/{id}`); for the count of the other tab one more read of the users with a page of one row | `users.manage` (instance) |
| User | `GetUser` (`users/{id}`), `GetRoles`, `GetSessions`, `GetLogins`; `Deactivate`, `Reactivate`, `ResetTwoFactor`, `SetMustChangePassword`, `AddRole`, `RemoveRole`, `RevokeSession`, `RemoveLogin` | `users.manage` (instance), and every grant of the user's roles |
| Roles | `GetRoles` answers every role the user may read; the page narrows it to those managed, searches and pages it in the browser | `roles.manage`, for the instance or in the site |
| Role | `GetRole` (`roles/{id}`), `GetPermissions`, `GetRowRules` (`permissions/row-rules`), `GetFolders` for the names of resources, the schema and the sites of the shell; `CreateRole`, `UpdateRole` (PUT, every grant), `DeleteRole` | the same, and every grant of the role |
| New key | `GetRoles`, the sites and the schema of the shell; `CreateApiKey` | `apikeys.manage` in each site of the key, or for the instance for a key bound to no site ("Every site, bound to none" is offered only then); and every grant of the key's role as the key is bound |
| Key | `GetApiKey` (`api-keys/{id}`), `GetRoles`; `RotateApiKey`, `SetApiKeyAddresses`, `ExpireApiKey`, `RevokeApiKey` | the same |
| Members | `GetMembers` with the search, the three filters and the page; `GetMemberGroups` for the filter and for the count of the other tab; `CreateMember`. The count of "Members" is the total without filters: while a filter or a search is set, one more `GetMembers` with a page of one row | `members.manage` (instance) |
| Member | `GetMember` (`members/{id}`), `GetMemberGroups`, `GetMemberSessions`, `GetMemberLogins`; `RenameMember`, `DeactivateMember`, `ReactivateMember`, `DeleteMember`, `AddToGroup`, `RemoveFromGroup`, `RevokeMemberSession`, `RemoveMemberLogin` | the same; a group needs every grant of its role |
| Member groups | `GetMemberGroups`, `GetMemberGroup` (`member-groups/{id}`) before a change, `GetRoles`; `CreateMemberGroup`, `UpdateMemberGroup`, `DeleteMemberGroup`; for the count of the other tab one more `GetMembers` with a page of one row | the same |
| Plugins | `GetPlugins`; `SetPluginEnabled` (`plugins/{name}/sites/{site}`); the admin pages come from what the shell loaded | `plugins.manage` in the site switched |
| Jobs, the tab | The list as S2 feeds it; for the count of "Dead-lettered" one more `GET jobs?status=dead_lettered&pageSize=1` | `jobs.manage` (instance) |
| Dead-lettered jobs | `GetDeadJobs` (`jobs/dead-letter?page=&pageSize=`), which answers no total, so the count of the tab is the same extra read; `RetryJob` | the same |
| Failed deliveries | `GetFailedDeliveries` (`events/dead-letter?page=&pageSize=`), `RetryDelivery`, `RemoveDelivery`, `PurgeDeliveries` (`events/dead-letter?handler=`). No read answers a total, so this tab has no count | the same |
| Job | `GetJob` (`jobs/{id}`), read again every five seconds while it is running, or pending and due; `CancelJob`, `RetryJob`. "Started from" is the `origin` of the answer as it is, in code | the same |
| Diagnostics | `GetStartupReport` (`system/diagnostics`), `GetHealth` (`system/health`); the four tiles are worked out from the two answers | `system.read` |

**How the role editor is fed.** `GET permissions` answers concrete permissions only, each `{name, description, source}`; it answers no pattern. The admin builds the rest itself, as `GrantCatalogue` does today:

- The grid: every name of source `content` is split into `content.{type}.{operation}`; the types are the rows and the eight operations (create, read, update, delete, publish, unpublish, restore, purge) the columns.
- The row "Every content type" is the pattern `content.*.{operation}`, the column "Every action" is `content.{type}.*`, and the corner is `content.*.*`. The first two are the patterns today's pick offers; the corner and every other pattern (`*`, `media.*`, `*.manage`) are typed under "All grants".
- "Matches N permissions" counts the names of the catalogue a pattern matches, segment by segment, as the server does (`media.*` does not match `media.folders.manage`).
- A box is ticked when the role has one grant of exactly that permission, with or without limits. It shows a line (the mixed state) when the role has no grant of its own for it and a pattern of the role matches it; ticking it adds a grant of its own beside the pattern. It turns into "2 grants" when the role has more than one grant of the permission, which the server allows when their limits differ (`GrantDraft.IdentityOf`).
- The limits of the drawer are the constraints of that one grant, kept whole as today: members the admin does not know are sent back as read.
- Whether the user holds a grant is `GrantCatalogue.Holds`, as today.

### What is left out of administration

| Part | Why |
| --- | --- |
| A picture of a user or a member | Neither read answers one |
| "Send a password reset" for a user, "Resend the invitation" | Today's pages have neither |
| Who holds a role, on the page of the role | No read answers it; the refusal "in use" says what to look at |
| The name of who started a job, or of the event behind it | The answer has an `origin` and an id only; today shows the origin |
| A count on the tab "Failed deliveries" | No read answers a total, and S4 adds no endpoint |
| Copying a role, comparing two roles | No call makes a copy; the grid makes a role quick to fill |
| A chart of jobs or of health over time | Nothing stores a history |
| Selection and bulk actions in the record lists | Today's lists have none |

### Kept as today, not drawn in administration

- The lists of users, API keys and jobs themselves: slice S2 drew them. The lists of roles and members are that pattern.
- The states of a record list (loading, empty, no match, failed, refused): `records-states.html`.
- A site switch on a role with unsaved changes asks first, as "Leave with unsaved changes?".
- The page of a role reads the role again after FCMS3045 and puts the changes of the user back on it (`RoleDraft.Rebase`).
- After "Add the member" the page of the new member opens, as today (`members-states.html#added` draws it).
- The focus after an action, the announcements to a screen reader and the order of the alerts are today's. A dialog that the server refuses stays open with the reason in it; one that succeeds closes and answers with a toast.
- `system/plugins`, the admin parts that did not load: `state-plugin-problems.html` of slice S1.

**Refusals and answers that are today's and are not drawn.** Each shows where the table says, with today's text, and does what it does today.

| Where | Case | Text | Shows in | Then |
| --- | --- | --- | --- | --- |
| User | Last active Super Admin, on deactivate (FCMS3052) | "Not changed: this is the last active Super Admin, and the instance would be left without one." | The alert of the account card | |
| User | No password (FCMS3049 on `mustChangePassword`) | "Not changed: the user has no password, since it signs in through a provider only." | The alert of the account card | The switch turns back |
| User | Two-factor already off (FCMS3061) | "Not reset: the user has no two-factor sign-in any more." | The alert of the account card | The user is read again |
| User | A change failed | "The change could not be made. Try again." | The alert of the account card | |
| User | The password change withdrawn | "The user no longer has to change its password." | A toast | |
| User | Role already held or no longer held (FCMS3050, FCMS3051) | "The roles of the user changed meanwhile; they are shown as they now stand." | The alert of the roles card | The user is read again |
| User | A role change above reach (FCMS3103) | "Not changed: the role gives a permission you do not hold. Giving or taking a role needs every grant of it." | The alert of the roles card | |
| User | A role change failed | "The role could not be changed. Try again." | The alert of the roles card | |
| User | Session already ended (FCMS3047) | "That session had ended already." | The alert of the sessions card | The sessions are read again |
| User | End of a session above reach, or failed | "Not changed: the user holds a role…" (drawn in `#above-reach`); "The session could not be ended. Try again." | The alert of the sessions card | |
| User | Login already removed (FCMS3091) | "That login had been removed already." | The alert of the logins card | The logins are read again |
| User | Remove of a login failed | "The login could not be removed. Try again." | The alert of the logins card | |
| User | No email address | "None" | The row "Email address" | |
| Members | Not an address (FCMS3164); a display name not allowed (FCMS3162) | "This is not a valid email address."; "A display name has at most 128 characters and no control character." | Under the field, in the dialog | |
| Member | A change failed; the delete failed | "The change could not be made. Try again."; "The member could not be deleted. Try again." (drawn in `#parts`) | The alert on top of the page | |
| Member | The display name emptied | "The display name was cleared." | A toast | |
| Member | Already in the group, or no longer in it (FCMS3171, FCMS3172) | "The groups of the member changed meanwhile; they are shown as they now stand." | The alert of the groups card | The member is read again |
| Member | The group no longer exists (FCMS3168) | "That group no longer exists." | The alert of the groups card | The groups are read again |
| Member | A group change failed | "The group could not be changed. Try again." | The alert of the groups card | |
| Member | Session already ended (FCMS3047); end failed | "That session had ended already."; "The session could not be ended. Try again." | The alert of the sessions card | The sessions are read again after the first |
| Member | Login already removed (FCMS3185); remove failed | "That login had been removed already."; "The login could not be removed. Try again." | The alert of the logins card | The logins are read again after the first |
| Member | The member no longer exists, during an action (FCMS3161) | "Member not found" (the page state) | The page | The member is read again |
| Groups | No name; no role | "Enter the name of the group."; "Choose the role the members of the group hold." (the second drawn in `#group-invalid`) | Under the field, in the dialog | |
| Groups | The group already deleted (FCMS3168 on delete or on "Change") | "The group {0} had been deleted already." | The alert of the list | The list is read again |
| Groups | The read before a change failed | "The group {0} could not be read to change it. Try again." | The alert of the list | The dialog does not open |
| Groups | The delete failed; the save failed | "The group could not be deleted. Try again." in the list; "The group could not be saved. Try again." in the dialog | | |
| Roles | Another saved meanwhile and the role could not be read again | "Someone saved a change of this role while you edited it, and it could not be read again. Your changes are kept; save again." | The alert on top of the page | |
| Roles | The delete failed | "The role could not be deleted. Try again." | The alert on top of the page | |
| API keys | Rotate, expire or revoke of a key that is gone (FCMS3015) | "API key not found" (the page state) | The page | |
| Plugins | The host no longer runs the plugin (FCMS1551) | "Not changed: the host no longer runs {0}." | The alert of the plugin's card | The switch turns back |
| Plugins | The site no longer exists (FCMS2301) | "Not changed: the site {0} no longer exists." | The alert of the plugin's card | The switch turns back |
| Dead-lettered | The job no longer exists (FCMS3132) | "{0} no longer exists: jobs are removed 30 days after they end." | The alert of the list | The row leaves the list |
| Failed deliveries | The delivery is no longer failed (FCMS3139) | "The delivery of {0} to {1} is no longer failed: it was retried meanwhile." | The alert of the list | The row leaves the list |
| Job | The status changed while it is followed | "The job is now {0}." | A toast (today a line for a screen reader only) | |

## The screens of slice S4, media

| File | Route | What it shows |
| --- | --- | --- |
| `media.html` | `media` | The library: the folders as a tree beside the files, the open folder as the title of the card, "New folder" and the actions of the folder, search, Type, Tag, Grid and List, the files as tiles, the pager. Dialogs: `#new-folder-dialog`, `#new-folder-taken-dialog`, `#rename-folder-dialog`, `#move-folder-dialog`, `#delete-folder-dialog`, and the refusals `#rename-folder-taken-dialog`, `#rename-folder-gone-dialog`, `#move-folder-cycle-dialog`, `#move-folder-forbidden-dialog`, `#new-folder-failed-dialog`. Toasts: `#folder-created-toast`, `#folder-renamed-toast`, `#folder-moved-toast`. |
| `media-list.html` | `media?view=list&q=…&type=…&tag=…` | The same library as a table, with a search and two filters applied and "Clear filters". |
| `media-selection.html` | `media` | Twelve files selected: the selection bar with "Move". `#move-choose-dialog` opens with no folder chosen and "Move" off, `#move-dialog` has the folder chosen, `#move-progress` runs, `#move-stop` asks before stopping, `#move-done` and `#move-done-all` give the result per file. |
| `media-upload.html` | `media` | An upload: `#queue` (waiting, uploading, done, refused for its type, as a program, as an SVG, as too large, failed), `#finished` with "Clear finished", `#drop` while files are held over the page, `#pasted`. Toasts: `#finished-toast`, `#uploaded-toast`. |
| `media-states.html` | `media` | `#loading`, `#empty-library`, `#empty-folder`, `#no-match`, `#failed`, `#folder-gone`, `#no-access`, `#folders-failed`; `#folder-deleted-toast`. |
| `media-read-only.html` | `media` | A user with `media.read` only: no upload, no selection, no folder actions; `#asset-panel` is the panel with every field read-only and Download alone. |
| `media-access.html` | `media` | Two more users: `#upload-only` (`media.read` and `media.upload`: "Upload files", no check boxes, no folder actions; `#upload-only-panel` is read-only with Download alone) and `#no-delete` (`media.read`, `media.upload` and `media.update`: check boxes and "Move"; `#no-delete-panel` has Move and Replace and no Delete). |
| `media-asset.html` | `media` (the panel over the library) | `#asset-panel`: the actions, the locale, the focal point with three crops, the alt text, the details form, the facts, "Used in". Dialogs: `#asset-panel-move-dialog`, `#asset-panel-replace-dialog`, `#asset-panel-replace-chosen-dialog`, `#asset-panel-delete-dialog`. Toasts: `#alt-saved-toast`, `#focal-saved-toast`, `#saved-toast`, `#moved-toast`, `#replaced-toast`, `#deleted-toast`. |
| `media-asset-states.html` | `media` | Panels: `#loading-panel`, `#failed-panel`, `#gone-panel`, `#unsaved-panel` (with `#unsaved-panel-leave-dialog` and `#unsaved-panel-locale-dialog`), `#conflict-panel` (the conflict notice of the image part and of the form), `#refused-panel`, `#french-panel` (another locale with no value yet, "Used in" still being read, `#french-panel-delete-reading-dialog`), `#document-panel` (a private PDF no entry uses: no image part, the delete of an unused file), `#document-panel-delete-refused-dialog`, `#video-panel` (`#video-panel-replace-refused-dialog`, `#video-panel-move-refused-dialog`), `#usage-failed-panel` ("Used in" not read). |
| `media-presets.html` | `media/presets` | `#presets` (the table), `#loading`, `#empty`, `#failed`, `#no-access`. Dialogs: `#new-preset-dialog`, `#taken-preset-dialog`, `#change-preset-dialog`, `#refused-preset-dialog` (a value the server refuses, at its field), `#forbidden-preset-dialog`, `#delete-preset-dialog`, `#delete-preset-refused-dialog`. Toasts: `#preset-added-toast`, `#preset-saved-toast`, `#preset-deleted-toast`. |
| `media-picker.html` | any editor (`IMediaPicker`) | The picker as a dialog, with Grid and List as the library: `#picker-one` (one image: radio tiles and "Choose"), `#picker-many` (several images or videos: check tiles, the Type menu held to the accepted types, the count kept across folders), `#picker-upload` (an upload inside, in place), `#picker-uploaded` (after it). |
| `media-picker-states.html` | any editor | `#picker-loading`, `#picker-empty`, `#picker-no-match`, `#picker-failed`, `#picker-folders-failed`, `#picker-choose-failed`. |
| `media-field.html` | `content/{type}/{id}` | The media field of an entry: `#closed`, `#open` ("Details" of a chosen image: alt text and focal point at the field), `#conflict`, `#read-only`, `#none` ("No asset chosen.", "The media picker could not be opened. Try again." at the field, and a chosen file that cannot be read, shown by its id). Toasts: `#alt-saved-toast`, `#focal-saved-toast`. |
| `media-narrow.html` | — | The media screens framed at 320 and at 768 CSS pixels. |

### Sample data of media

Northwind Journal. Folders: Articles (2025, 2026), Authors, Brand (Logos),
Documents, Events. Articles / 2026 holds 56 files, 48 on the first page:
JPEG and PNG images, one MP4, one MP3, two PDFs of which one is private.
The pictures are the two of `assets/` and drawings of the same kind inlined
as data. Six presets: avatar, card, hero, inline, social, thumbnail.

### What feeds the media screens

Every call is one today's admin makes; none is added.

- The files: `GET media` with `folder`, `q`, `type`, `tag`, `page` and the
  page size of 48. The address keeps `folder`, `view=list`, `q`, `type`,
  `tag` and `page`, as today.
- The folders: `GET media/folders`; `POST media/folders`,
  `PATCH media/folders/{id}`, `POST media/folders/{id}/move`,
  `DELETE media/folders/{id}`. The refusals FCMS1586 (folder gone), FCMS1587
  (name taken), FCMS1588 (not empty) and FCMS1589 (into itself) keep their
  texts.
- An upload: `POST media`, one file a call, one after another. The refusals
  FCMS1581 (type), FCMS1582 (size, also checked in the browser against
  256 MB), FCMS1583 (a program) and FCMS1584 (an SVG) keep their texts.
- A move: `POST media/{id}/move`, one file a call.
- The panel: `GET media/{id}`, `PATCH media/{id}` (the focal point, the alt
  text of a locale, and the details form, each with the version it read),
  `GET media/{id}/usage`, `POST media/{id}/replace`,
  `POST media/{id}/download-url` for a private file, and the delete of a file,
  forced when entries use it (FCMS1594 when entries the user cannot see use
  it).
- "Used in": `GET media/{id}/usage` gives the entries by type; their labels
  are read per type (`MediaApi.EntriesAsync`, in pieces, with the label field
  of the type from `GET schema`). An entry whose label cannot be read is
  shown by its id, as today.
- The locales of the panel are the enabled ones of `Context.Site.Locales`
  (code, position, enabled), in their order. The site holds no names: the
  name beside the tag ("English (EN)") is the culture name the client makes
  from the code, in the language of the admin. Today the select shows the
  code alone.
- The presets: `GET media/presets`, `PUT media/presets/{name}`,
  `DELETE media/presets/{name}`.
- The picker and the field: the same reads as the library, held to the
  accepted types of `MediaPickerRequest` (`Multiple`, `Selected`, `Accept`,
  `Locale`).
- No call lists the tags in use, so the Tags box of the panel and the Tag
  filter take free entry only: nothing is suggested.

### Access rules of the media screens

Each permission and what it shows; the pages keep to it.

| Permission | What needs it |
| --- | --- |
| `media.read` | The page, the tree, the files, the panel and Download. The "Choose an asset" button of a media field, where the field is not read-only. |
| `media.upload` | "Upload files", dropping and pasting on the page, and "Upload files" inside the picker. |
| `media.update` | The check boxes and "Move" of the selection; in the panel Move, "Replace the file", the focal point, the alt text and the details form; "Details" of the field as an editable part (read-only without it). |
| `media.delete` | Delete in the panel. |
| `media.folders.manage` | "New folder" and the menu of the open folder. |
| `media.presets.manage` | The page of the presets and its link in the navigation. |

Drawn: every permission (`media*.html` with Elena Marsh), `media.read` alone
(`media-read-only.html`), read and upload (`media-access.html#upload-only`),
read, upload and update (`media-access.html#no-delete`). Not drawn, and
following the same table: the picker for a user without `media.upload` (no
"Upload files" in its toolbar, and no button in its empty state), and a media
field for a user without `media.read` or in a read-only editor (the rows with
no "Choose an asset" and no "Remove").

### What is left out of the media screens

Not in today's admin or its API, so not drawn:

- A count of files beside each folder of the tree.
- Deleting several files at once, and selecting across pages.
- Retrying or cancelling one file of an upload, and a percentage in its row:
  a file is sent whole.
- A refusal by a virus scan: the server has none (see "Could not be
  settled").
- Restoring a deleted file: the server keeps it, the admin has no screen for
  it, so every text says "cannot be brought back from here".
- A choice of the page size.

### Refusals shown as the alert of another drawing

- The folder dialogs: a refusal at a field is the name taken (FCMS1587, drawn
  for new and for rename). Every other refusal is an alert in the dialog, as
  `media.html#move-folder-cycle-dialog` (FCMS1589), `#rename-folder-gone-dialog`
  (FCMS1586), `#move-folder-forbidden-dialog` (403, "You may not make this
  change.") and `#new-folder-failed-dialog` ("The change could not be saved.
  Try again.") draw it; each of the four dialogs shows each of them the same
  way. The delete dialog shows them in the place of "not empty".
- The panel: a refused or failed move is the alert of
  `media-asset-states.html#video-panel-move-refused-dialog`; a refused replace
  the one of `#video-panel-replace-refused-dialog`; a refused delete the one of
  `#document-panel-delete-refused-dialog`, with the server's text.
- The presets: a value the server refuses is shown at its field
  (`#refused-preset-dialog`); any other refusal of a save is the alert of
  `#forbidden-preset-dialog`, and of a delete the one of
  `#delete-preset-refused-dialog`.

### Kept as today, not drawn in the media screens

- The video and audio player of the panel, if the build shows one: the panel
  of a file that is no image has the form, the facts and "Used in" only.
- The field action "Suggest the image's alt text" of AI assist: it stays in
  the "Actions" menu of the field, as `entry.html` draws it.
- The announcements for screen readers of each result.

## Decided in slice S4

Decided on 6 December 2026 with the mockups, for the maintainer's approval. Each point departs from today's screens and holds for the code of the slice. Points 15 to 24 came with the redraw of the same day, which designs the screens anew on the library's parts; every action, field, state, refusal and access rule of today's screens stays, on the routes and with the calls of today. A point marked **costly to change later** shapes the code beyond the markup.

1. **Save of a settings area is off until something changes, and so are Save of "Rename the site", "Save the fallbacks" and "Save preferences".** Today the settings area does this already. The site keeps Save on and answers "Nothing has changed."; the preferences keep "Save preferences" on and, with nothing changed, send no request and answer "The preferences are saved.". Drawn: one rule for every form of the slice, the one of the entry editor. The fallbacks keep "Save the fallbacks" on and send a request with nothing changed. "Nothing has changed." is gone, and "The preferences are saved." follows a save only.
2. **The results are toasts; a refusal or a failure is an alert in the card it belongs to.** Today each card ends with a line of text that carries both. Drawn: "The site is saved.", "{0} is enabled.", "The preferences are saved." and the like are toasts, as in S3; what went wrong stays in its card until the next action, as an alert, and a refusal of a form names each field with a link (S3, point 7).
3. **Confirmations: what cannot be undone from the same screen, or takes access or data away, is confirmed in a dialog that names what is affected.** Confirmed with a danger button: resetting the settings of an area (today: a dialog with a primary button), removing a locale (today: at once), ending a session (today: at once), ending the consent to an MCP client (today: confirmed), removing an external login (today: at once), new recovery codes and turning two-factor sign-in off (today: an inline step with the code). Not confirmed, since the same screen undoes them: moving, enabling and disabling a locale, the fallbacks, the theme and the preferences. The same rule holds for the administration and the media screens. **Costly to change later.**
4. **The steps of two-factor sign-in are dialogs.** Today the setup, the new codes and turning it off replace the card's content in place, and the rest of the page stays in use meanwhile; only the recovery codes, which are a dialog today too, hold the other cards. Drawn: each step is a dialog, so the page behind it takes no input until the step is finished or cancelled: a hold these three steps do not have today. The setup that needs a recent sign-in comes back to the page and opens its dialog again, as today's step. **Costly to change later.**
5. **New recovery codes and turning two-factor sign-in off say what is lost.** Today the step has a heading and the code field. Drawn: "The {0} codes you have left stop working. The new codes are shown once, right after this." and "Signing in no longer asks for a code, and your recovery codes stop working.", before today's sentences.
6. **The recovery codes stay a dialog that only "I have saved them" closes**, as today, and are not moved into a card: they are shown once, and a card can be scrolled away or left by a link. They stand in a read-only field, two codes on a line, so they can be selected as one text and the dialog fits a screen of 320 CSS pixels; today they are a list with one code on a line.
7. **Fallbacks and "Add a locale" are dialogs; the actions of a locale are a menu.** Today the fallbacks form opens under the table, "Add a locale" is a card of its own under it, and each row has up to five buttons. Drawn: "Add a locale" is the primary button of the page, and "Move up", "Move down", the fallbacks and the removal are in the menu of the row (see point 19 for the order).
8. **"Copy the codes".** Today the recovery codes can only be selected by hand. Drawn: a button copies all of them, with the toast "The recovery codes are copied."; the key of the setup has no button, since it is typed into another device.
9. **The areas are tiles under "Core" and "Plugins".** Today they are lists of links under the headings "Core" and "Plugin {0}", one heading for each plugin, and each link carries its scope in words. Drawn: one tile for an area, with whose settings it holds under its name and the plugin as a badge; the whole tile is the link. The page is titled "Site settings", the label of the navigation (S1); today its heading is "Settings".
10. **A locale shows its name beside its tag, and no position.** Today the table has the tag alone and a column with the position as a number, and the select of the default locale lists the tags alone. Drawn: the name of the language as the frame's menu shows it, the tag under it, and the order of the rows as the position; the site's card, the tags of the fallbacks and the titles of the dialogs name a locale the same way, "English (en)".
11. **A relation is chosen in place in a filter inside the relation picker** (`entry-relation.html#picker-filter`, issue #3792). Before the rebuild the filter opened a second picker; a picker cannot open itself, and the rebuilt one takes ids as text. Drawn: the library's combobox for several values; typing finds the entries of the target type by their label, the first 25 that match, and the chosen ones are tags in the box. No second dialog opens over the filter. The filter of the list keeps its picker.
12. **A dialog that is cancelled says nothing.** Today "Cancel" of the fallbacks form says "The fallbacks were not changed." and "Cancel" of a two-factor step says "Nothing was changed.". Drawn: closing the dialog is the answer, for the fallbacks, "Add a locale" and the steps of two-factor sign-in alike; both texts are gone. "The recovery codes are no longer shown." stays, since it follows an action.
13. **A failure of a step in a dialog is an alert in that dialog** (`account-two-factor.html#set-up-failed`), by point 2; today it is the line of text under the card.
14. **Blocks inside rich text have no setting in S4** (issue #3804): nothing is drawn, and the setting is left for a follow-up issue. The server took it with #3922, and the insert menu offers the blocks the field names.
15. **An area shows the other areas as tabs, and its scopes as tabs of its card.** Today the page of an area has the shell's trail and, above the form, a navigation list of the two scopes; another area is reached through the list of the areas, two steps away. ("Back to the settings" stands in the state of a missing area only.) Drawn: the areas the user manages are link tabs under the title, each to its page (`settings/{area}`, or `settings/{area}/defaults` for an area every site reads from the defaults), and "This site" and "Instance defaults" are link tabs inside the card of the form, since they change whose values the form holds and not which form it is. A tab leaves the page, so unsaved changes ask first, as any link does. No route and no call is new: the page reads the areas today. **Costly to change later.**
16. **Where the values come from is a badge beside the title; reset is under "More actions".** Today the source is a sentence above the form, and "Reset to the defaults" is a button beside Save whenever the scope has values of its own. Drawn: "Follows the defaults" or "Own values" in the site, "The code's defaults" or "Set for the instance" in the defaults, beside the title, where it stays in view with Save; today's sentence stays as plain text at the head of the form. Under the title stands who registered the area, "Core" or "Plugin {0}", from the `GET /settings` the page makes; today the list of the areas alone says it. The reset is the one item of the menu beside Save, shown as the button is today, and is confirmed as before (point 3): it is rare and takes values away, and Save stands alone as the action of the page.
17. **The locales are the page; the site is a card of facts beside them.** Today the site is a form above the locales (name, slug as a line of text, a select of the default locale, Save) and the locales are a table under it. Drawn: the locales in the wide column, since they are what is worked on, and the site beside them as three facts, each changed where it stands. "Rename…" opens a dialog with the name alone, whose Save is off until the name changes and which shows today's refusals; the slug is a fact; the default locale is changed from the locales (point 18). Below the width of the two columns the site follows the locales. **Costly to change later.**
18. **The default locale is made from a locale's menu, and saved at once.** Today it is a select in the site's form, listing the enabled locales, saved with the name by Save. Drawn: "Make it the default locale" in the menu of an enabled locale sends the same change of the site with the default locale alone, and answers "The site is saved." with "{0} is the default locale."; the refusals of today's select are an alert in the Locales card. The row of the default shows the badge "Default" in the place of its switch.
19. **A locale is dragged to its place, and enabled by a switch in its row.** Today each row has "Move up" and "Move down" as buttons, and "Enable" or "Disable" as a button. Drawn: the library's sortable list, with a handle that is dragged, or lifted and moved with the keyboard; "Move up" and "Move down" stay in the menu of the row. A drop saves at once with the calls of today, one move for each locale whose position changes. The switch enables and disables at once, as the button does today, and a disabled locale says "Disabled" in its line.
20. **The fallbacks are chosen, not typed.** Today they are a text of tags with commas, and an empty text is the implicit chain. Drawn: the library's combobox for several values over the other locales of the site, each chosen one a tag, in the order they are read; empty is the implicit chain, with that as the placeholder. The server's refusal "Each fallback is another locale of the site, named once." stays, for a locale removed meanwhile. "Add a locale" has the same field, where today it has the text too. Save of the fallbacks is off until they change (point 1).
21. **The account has four tabs: Preferences, Sign-in, Sessions, MCP clients.** Today it is one page with a grid of six cards: Sessions, MCP clients, Two-factor sign-in, External logins, Password, Preferences. Drawn: link tabs under the title, each a query on the route (`account`, `account?tab=sign-in`, `?tab=sessions`, `?tab=mcp`), so a tab can be linked and the browser's Back works. "Preferences" is first, being what is opened most; "Sign-in" holds the password, two-factor sign-in and the external logins, which are one subject; "Sessions" and "MCP clients" are lists and carry their number. A role that requires two-factor sign-in while it is off puts a warning dot on "Sign-in". "MCP clients" is there while the plugin is enabled, as its card is today. The reads are today's (see "What feeds"). **Costly to change later.**
22. **The theme stands apart from the preferences that are saved.** Today the theme is the first select of the Preferences card, above "Save preferences", though it changes at once and is kept in the browser. Drawn: a card "Appearance" with the theme alone, and a card "Language and formats" with what "Save preferences" saves, which says that it follows the account to every browser.
23. **Two-factor sign-in shows its facts with their actions beside them, and the setup counts its steps.** Today the card has a sentence and its buttons under it. Drawn: "On" or "Off" beside the card's title; when on, "Two-factor sign-in is on" with "Turn off…" and "Recovery codes", "{0} left", with "New recovery codes…", each beside what it changes. The two dialogs of the setup are titled "Step 1 of 2: add your account to an authenticator app" and "Step 2 of 2: save your recovery codes".
24. **An action that asks or needs more before it acts ends with "…"**: "Rename…", "Remove…", "End…", "End consent…", "Turn off…", "New recovery codes…", "Reset to the defaults…", "Change the fallbacks…". An action that acts at once has none, and neither has "Add a locale", which names the form it opens. The rule for the three areas is under [Wording and confirmations of slice S4](#wording-and-confirmations-of-slice-s4).
25. **From the follow-up issues of S1 to S3**, drawn in the mockups they concern:
    - The value of "Database" on the dashboard is the provider's name alone (#3756).
    - The key caps of the palette's button are "⌘ K" on an Apple platform and "Ctrl K" elsewhere (`shell.html#apple`, #3762). The frames of the other pages show "Ctrl K".
    - The checkbox in the header of a list shows the library's mixed state, a dash, while some rows of the page are selected (#3773).
    - A change of the kinds "moved" and "formatting only" shows no values, as before the rebuild, and "Back to versions" stands above a comparison (`entry-inspector.html#compare-panel`, #3798).
    - A locale with a publish and an unpublish scheduled shows its badges one under the other, each naming what it does (`entry-inspector.html#both-scheduled`, #3802).
    - "No translation in {0}" is the help of "Side by side with" (`entry-side-by-side.html#no-translation`, #3802).
    - The status line of the side panel has no "by {name}", since a panel does not read the versions; its fields stand in the groups and tabs of the page, as `entry-panel.html` has drawn them since S3 (#3806).
    - The popover of a link to an entry has lines, not paragraphs, and the two rules of the rich text that the admin's stylesheet gained are in `design.css` (#3822).

### Wording and confirmations of slice S4

The three areas of the slice were drawn apart and made to agree on 6 December 2026.

- **One rule for confirmations** (point 3 above, the table under [Decided in slice S4, administration](#decided-in-slice-s4-administration), and the folders, files and presets of media): what cannot be undone from the same screen, or takes access or data away, asks in the library's dialog with a danger button and names what is affected; what the same screen undoes acts at once and answers with a toast. Cancelling a pending job is the one confirmation without a danger button (A-table).
- **The title of a confirmation asks the action** ("End the session?", "Remove the login?", "Delete the role?"), and names the thing where a page holds several of a kind ("Remove the locale {0}?", "Delete the folder {0}?", "Delete the preset {0}?", "End your consent to {0}?"); its text always names what is affected.
- **A session is ended with "End the session"** on the account, on a user and on a member: the title "End the session?", the button "End the session", the button of the row "End…". The account said "End the sign-in" before; a user reads "Sessions" as the title of the list.
- **An external login is removed with "Remove the login"**, the title "Remove the login?", on the account, on a user and on a member.
- **A label ends with "…" when the action asks or needs more before it acts**: "End…", "Remove…", "Revoke…", "Delete…", "Change…", "Rename…", "Move…", "Replace the file…", "Reset to the defaults…", "Rotate…", "Purge a handler…". The button that opens the form of something new names it and has none: "Add a locale", "Invite a user", "Add a member", "New group", "New preset", "New folder", "Set up two-factor sign-in". The buttons of a role's limits open a drawer and have none. Point 24 is this rule.
- **Results are toasts, refusals are alerts** in the card or dialog they belong to, in the three areas (point 2, A5).
- **Not made to agree**: the tense of a result. The settings, the sites and the account keep today's texts ("The site is saved.", "{0} is removed."); the new toasts of administration say "was" ("The role {0} was removed."); media has no verb form ("Folder {0} created."). A plain change of the resource files, left for the build.

### Changed with the library's parts in S4

These follow from drawing the screens with the parts of the library and decide nothing about what the screens do.

- **Save of an area** is in the page header, which stays in view, and in the bar at the foot below 768 CSS pixels, as in S3; "Unsaved changes" stands in the header.
- **Conflict.** Each setting that differs is a pair of values, "Yours" and "Theirs", as the conflict of S3; today it is a table.
- **A missing area** is the empty state of S1 with "Back to the settings", titled "Settings area not available".
- **Forms.** A settings area and the account use the narrow measure of a form; each setting takes a whole row, since the schema of an area gives no width.
- **MCP clients** are a table of the library; a table wider than its card scrolls inside it. **Sessions, external logins and the facts of two-factor sign-in** are rows of the library's sortable list without handles, as the short lists of the administration screens; the sessions card is the one of a user and a member. The mockup was corrected to this on 7 December 2026 (issue #3860): it drew the sessions as a table.
- **The consent of an MCP client** is a badge, "Holds" or "No longer holds", over "Given {0}".
- **Theme** is a segmented control; time zone and the two formats are comboboxes that filter as one types, with "As the browser" as their placeholder and a button that clears the value. Today all four are selects.
- **States.** A card that is read shows "Loading…" over skeletons; a failed read is an empty state with "Try again"; "Only a user has this." is an empty state with a lock.

### New texts of S4

"Site settings" as the title of the areas, "What core and the plugins let you set, for this site or for every site of the instance.", "Core", "Plugins", "Plugin {0}", "No settings area", "Settings area not available", "Settings areas", "This site", "Instance defaults", "Follows the defaults", "Own values", "The code's defaults", "Set for the instance", "More actions", "Yours", "Theirs", "Reset the settings of {0} in this site?", "Reset the defaults of the instance of {0}?", "The site you work in, and the languages its entries are written in.", "{0}, {1} enabled", "Reorder {0}", "Press Enter to lift the locale, the arrow keys to move it, and Enter again to drop it. Escape puts it back.", "{0} is enabled" as the name of a switch, "Disabled", "Implicit fallbacks", "Falls back to {0}", "No fallback", "Actions for {0}", "Make it the default locale", "{0} is the default locale.", "Drag a locale to change the order the locale menus and the editor show. Moving, enabling and disabling take effect at once.", "Rename…", "Rename the site", "The site switcher and the page titles show it. The slug stays as it is.", "The default locale is one of the enabled locales: choose “Make it the default locale” in a locale's menu. It is neither disabled nor removed.", "The other locales of the site to read in turn when an entry has no translation, in this order. Leave it empty for the implicit chain.", "Show the locales", "Remove the locale {0}?", "{0} leaves the locales of {1}, with its place in the order and its fallbacks. A locale that still has entries, or that another locale names as a fallback, is not removed.", "Preferences", "Sign-in", "MCP clients" as a tab, "Appearance", "Language and formats", "Saved with your account, so they follow you to every browser.", "App", "Signed in", "Client", "Consent", "Holds", "No longer holds", "Given {0}", "Given {0}; the client still counts", "End the session?", "The sign-in of {0} of {1} stops at the app's next request. The browser stays signed in on the sign-in server, so an app it opens again signs in again." (the app, then the moment of the sign-in), "End the session", "The session of {0} is ended." (today: "The sign-in of {0} is ended."), "End your consent to {0}?", "Remove the login?", "Remove the login", "You can no longer sign in with {0}. Removing it ends your sessions, so you sign in again at once.", "On", "Off", "Two-factor sign-in is on", "Signing in also asks for a code from an authenticator app.", "Recovery codes", "{0} left", "Step {0} of 2: {1}", "Replace your recovery codes?", "The {0} codes you have left stop working. The new codes are shown once, right after this.", "Turn off two-factor sign-in?", "Signing in no longer asks for a code, and your recovery codes stop working.", "Copy the codes", "The recovery codes are copied.", "Changes at once, and is kept in this browser.", "System", "Light", "Dark", "Clear {0}", "Show the choices of {0}", and in the filter of the picker "Type to find tags by name. The first 25 that match are listed." (the type's name stands for "tags"). "Back to versions", "Publish {0}" and "Unpublish {0}" on the badges of a locale with both.

Gone with the redraw: "Area", "Registered by", "Settings of" as columns, "Position", "State", "Save" of the site with "One of the enabled locales of the site.", and the long help of the fallbacks with its example of tags.

### Rules of design.css for S4

- **`.admin-text`** takes the browser's margins from a paragraph of plain text in a card, and puts the library's space between two of them. The library does this for a paragraph in the body of a dialog, in an alert and in a popover, and not in the body of a card: a possible gap of the library (see the stand-ins).
- **`.admin-facts__lines`** puts the badges of one value of `.admin-facts` one under the other, at the end: the locale with two scheduled changes.
- **`span.admin-editor__node`** and **`.fl-link` in `.admin-editor__body`**: the two rules the admin's stylesheet gained with issue #3822, so that the two stay the same. A media or a block inside a paragraph stays in its line, and a link of the text flows with its words (the library's issue 261).

The chrome of the mockups gained two things, no part of the admin: the checkbox of a table's header follows its rows, with the mixed state, and a part marked `data-mock-at` or `data-mock-not-at` is shown or hidden at one address (`shell.html#apple`, `entry-side-by-side.html#no-translation`).

### Stand-ins of S4

- **A paragraph of plain text in a card** carries `.admin-text`. Proposed for fluentcms/FluentCMS.Components: "Card: a paragraph that is a child of the card's body keeps the browser's margins, so a card that starts or ends with a sentence has more space there than one that starts with a field. The dialog's body, the alert and the popover reset it (`& > p { margin: 0 }`, and a space between two). Do the same in `.fl-card__body`, or give a class for running text."
- **The loading line of a card** is a cluster with an icon, as "Loading…" in S1 (the library's issue 230).
- **A row of two lines** in a list (a locale with its fallbacks, a fact of two-factor sign-in) uses `fl-avatar__text` without an avatar, as the administration screens do. Proposed for fluentcms/FluentCMS.Components: "A title with a line of secondary text under it is needed in rows of lists, tiles and menus, with no avatar beside it. Today `fl-avatar__text` gives it. Give it a part of its own, or say in the docs that `fl-avatar__text` stands alone."
- **A switch with no visible label** in the row of a locale carries its name for assistive technology in a visually hidden label; the line under the locale says "Disabled".
- **A badge beside the title of a card** stands in the card's header after the title; the library's header has a title and actions.
- **The QR code** is a picture the admin draws from the address of the key; the mockup has a drawing in its place. Not a part of the library.
- **The recovery codes** are a read-only textarea in the library's monospace variant. The library has no part for a value to copy, a text with a "Copy" button beside it. Proposed for fluentcms/FluentCMS.Components: "A read-only value with a copy button (an API key shown once, an id, recovery codes): today a host composes it from a read-only input or textarea and a button, and announces the result itself. A part would give the layout, the button's states (Copy, Copied) and the announcement." The administration screens show an API key once in the same way.
- **The list of a combobox inside a dialog** (`entry-relation.html#picker-filter`) lies in the flow of the dialog, without the popover attribute, which the library allows; so one address shows it open.
- **The summary of a refusal** is a danger alert with a list of links, as in S3 (the library's issue 229).
- The tables scroll sideways inside their card at 320 pixels, as the tables of S2, and the tabs scroll in their row.

## Decided in slice S4, administration

Decided on 6 December 2026 with the mockups, for the maintainer's approval. The screens are designed anew: today's pages were read for what they do, not for how they look. Every route and every call of the Management API is today's. The points are named A1 to A34, so that they do not clash with the numbers above. Each departs from today's admin. **Costly** marks one that is expensive to change after the build.

### One rule for confirmations

An action that cannot be undone from the same screen, or that takes access or data away, asks in the library's dialog and names what is affected. An action that is undone from the same screen acts at once and answers with a toast. No page asks inline any more.

| Action | Today | Now | Why |
| --- | --- | --- | --- |
| Revoke an invitation | At once | Dialog | The link is dead for good; a new invitation is a new mail |
| Remove a role from a user | At once | At once, toast | "Add a role" on the same card puts it back |
| End a session | At once | Dialog | The person is signed out and loses unsaved work; nothing undoes it |
| Remove an external login | At once | Dialog | Takes a way to sign in away, and ends sessions |
| Deactivate a user or a member | Inline question | At once, toast | "Reactivate" stands in the same place |
| Reset two-factor sign-in | Inline question | Dialog | The authenticator and the recovery codes are gone |
| Delete a role, a member, a member group | Inline question | Dialog | Cannot be undone |
| Take a member out of a group | At once | At once, toast | "Add to a group" on the same card |
| Untick a permission, remove a grant, change its limits | At once, in the draft | The same | Nothing is sent before "Save" |
| Rotate, expire, revoke an API key | A form on the page, then a dialog | One dialog each; expire and revoke with the danger button | See A22 |
| Switch a plugin in a site | At once | At once, toast | The switch turns back |
| Retry a dead-lettered job | At once | At once, toast | Nothing is lost; the job runs again |
| Retry a failed delivery | Dialog | At once, toast | The same action as the retry of a job, which never asked |
| Remove a failed delivery, purge a handler | Dialog | Dialog, danger button | The events are never delivered |
| Cancel a pending job | Dialog | Dialog, not a danger button | A retry brings it back but runs it at once, not at its time, so the cancel is not undone |

### The shape of the pages

- **A1. A page with two or three lists has tabs, each a link. Costly.** Users: "Users" and "Invitations". Members: "Members" and "Groups". Jobs: "Jobs", "Dead-lettered" and "Failed deliveries". Decided: the address of a tab is a query on the existing route (`users?tab=invitations`, `jobs?tab=dead-letters`, `jobs?tab=deliveries`); `members/groups` keeps its route. A tab so has an address, the back button works and a list has the whole width. Today users and jobs put the second and third list under the first, where a long first list hides them, and the member groups are a link away.
- **A2. The counts of the tabs.** Decided: "Users", "Invitations", "Members" and "Groups" show a count, fed by today's reads, with one more small read for the tab that is not open (named in "What feeds"). "Members" counts every member, not the filtered list. "Dead-lettered" takes its count from one extra `GET jobs?status=dead_lettered&pageSize=1`. "Failed deliveries" has no count, since no read answers one. "Jobs" keeps its count beside the title, as S2 drew it.
- **A3. A short form is a dialog, opened from the primary button of the page header.** "Invite a user", "Add a member", "New group" and "Change…" of a group, "Change…" of a member's display name. The list stays in view behind it and gets the whole width. A refusal of the server shows in the dialog, which stays open. Today the invitation and the new member are a block under their list, the group form stands under the list of groups, and the display name is a form inside the account card.
- **A4. These four dialogs have no question before unsaved input is dropped.** Decided: a modal dialog holds the page, so there is no way to leave the page with it open; "Cancel" and Escape close it and drop what was typed, without a question. Today the four forms are part of their page, and the page asks "Leave with unsaved changes?" before a route change while one of them is filled. The long forms (a role, a new API key) keep that guard. As built (#3610): the browser's Back still leaves the page with a dialog open, so leaving with typed input in one of the four asks "Leave with unsaved changes?" first; Cancel and Escape still ask nothing.
- **A5. Results are toasts, refusals are alerts in the card or dialog they belong to.** As in S2 and S3. A refusal carries the server's reason and stays until the next action there.
- **A6. An action stands beside the fact it changes.** On a user and a member, "Deactivate" stands in the row "State", the reset in the row "Two-factor sign-in", "Change…" in the row "Display name". Today the actions are a row of buttons under the facts.
- **A7. Adding to a short list is a menu button in the header of its card**: "Add a role" on a user, "Add to a group" on a member. The menu lists what is not yet held, each with its site or its role, and a pick acts at once. Today a select and a button under the list.
- **A8. The header of a user and a member shows the state only**: Active or Deactivated, and "Locked out". Two-factor, the verified address and the lockout's end are facts of the account card; the header has no room for them at 320 pixels.

### Users

- **A9. The roles of an invitation are one combobox** that takes several: the chosen roles are tags in the box, the list shows each role with its site. Today a select, an "Add" button and a list with "Remove" buttons.
- **A10. An invitation that ends within a day is marked** "Tomorrow" beside its date.
- **A11. "Require a password change" is a switch** in the row "Password", on while the user must change it. Today one button whose label turns from "Require" to "Withdraw", and a note.

### Roles

The rule: every role that can be stored today can be shown and edited without loss.

- **A12. The grants of content are a grid. Costly.** One row for each content type and one for "Every content type", one column for each of the eight operations and one for "Every action". A role is read at a glance, and a whole row or column is one tick. Today each grant is a row of a list, added one at a time through two selects (the kind, then the permission) and a button. The grid scrolls sideways in its card at narrow widths, as every table does.
- **A13. The other permissions are check lists in tabs**: "Core", "Plugins" (grouped by plugin) and "Settings", each permission with what the catalogue says of it and its name in code. Each tab shows how many grants it holds.
- **A14. A box has three states, and a fourth form.** Ticked: the role has a grant of exactly this permission. With a line: the role has none of its own, and a pattern of the role gives it; the box stays free, so a tick adds a grant of its own beside the pattern (which matters when the pattern is limited). Empty: not granted. "2 grants": the role grants the permission more than once, which the server allows when the limits differ; the button opens the grants in a drawer, where each is changed and removed and another is added. **Costly.**
- **A15. "All grants" is the flat list. Costly.** The fifth tab lists every grant as it is stored, in the order read: its name, what the catalogue says of it or "Matches N permissions of the catalogue." for a pattern, "Not in the catalogue of this instance." for a name the catalogue no longer has, its plugin, its limits as tags, "Limit" or "Change the limits", and a remove button. This is where nothing can hide: a wider pattern (`*`, `media.*`, `content.*.*`, `*.manage`), a second grant of a permission, a grant of a plugin that was removed. The field under the list adds a permission or a pattern by its name, with the catalogue as suggestions; an unlimited grant the role has already is refused there with today's text. Typing a pattern is new: today's pick offers `*`, `content.*.{operation}` and `content.{type}.*` only, and the others reach a role through the API alone.
- **A16. A wider pattern is named above the tabs** while the role has one, with where it is listed, so that boxes with a line are explained on every tab.
- **A17. The limits of a grant open in a drawer. Costly.** A ticked permission gets a button beside it: an icon while it has no limit, "Limited" once it has one. The drawer holds what today's `details` holds (sites for a role of every site, locales, fields with those no longer offered, the row rule, the note on resources), "Remove the limits" and "Done". It changes the draft only; "Save" of the page sends it.
- **A18. A card "Limits" lists every limited grant** of the role with its limits as tags and "Change", under the permissions. A limit narrows what a tick gives, so it must not hide in a grid cell.
- **A19. A permission the user does not hold stays tickable and is marked** with a lock ("Not among your permissions") whether it is ticked or not, so that the user sees beforehand what they cannot grant (#3986, 14 Dec 2026), and the warning above the tabs says that the server refuses the save while one is granted. As today, where the option text says so. Disabling the box would hide why. The box of a row or a column of the grid leaves such a grant out, so it is cleared by its own box only (#3986, 13 Dec 2026), and a toast says how many boxes it left out.
- **A20. A refusal of the server marks the box** as invalid, opens on the tab that holds it, and says the reason in the alert of the card and in the drawer for a limit.
- **A21. The role is one page with a band. Costly.** "Save" stands in the sticky band of the page header and in the bar below 768 pixels, as in the entry editor; "Delete the role…" is in the menu beside it. Today both are buttons at the foot of the form. As today: Super Admin is the one fixed role (its `*` is said in one line and only the second factor changes); the other built-in roles (Editor, Author, Member, the Public role of every site) keep their name and have no delete, and their grants are edited as any role's; the notice of a Public role is an alert above the cards. The list of roles marks "Built in" and "Public" as badges beside the name and has a column for the second factor.

### API keys

- **A22. The actions of a key stand in its page header**: "Rotate…" and a menu with "Expire…" and "Revoke…". Today the page holds four forms: rotate with its overlap, the allowed addresses, expire with its date and time, and revoke, which has no field; the first, third and fourth then ask in a dialog. Now each of the three is one dialog that explains the action and holds its field (the overlap; the date and time; none for revoke), and the page keeps the facts and the one form that is saved in place, the allowed addresses. Today's three sentences of the rotate question (the longest overlap, {0} hours, none) became one, because the overlap is now read in the same dialog.
- **A23. The secret is shown in a card on the page of the key, not in a dialog. Costly.** After a create or a rotate the page of the key opens with a card on top: the warning that it is not shown again, the secret hidden until "Show" (as today), a copy button, what a client does with it, "Copy the secret" and "Done". "Done" removes the card. Leaving while the card shows asks "Leave this page?", as today. Today the same stands in a dialog that has no close button and does not close on Escape or on a click outside. The card was chosen because the key the secret belongs to is in view under it (its name, class and prefix), and because the brief of the slice asks for a secret in a card. The build keeps the secret in memory only and never in the address, as today.
- **A24. The class of a key is three radio buttons with what each class may do**; today a select.
- **A25. Expiry is one control**, the browser's date and time, with the time zone in its help. Today a date and a time field. As S3 decided for its date fields.
- **A26. The header of a key shows a short status** ("Secret replaced"); the row "Status" has the whole of it. A revoked key shows the facts and its note only; an expired key keeps its addresses and "Revoke…". As today.

### Members

- **A27. A member shows as its name with the address under it** in the list; one without a name shows the address. Today two columns.
- **A28. The groups are a table of the whole width** with the description as a column. "Change…" opens the dialog filled. Today a list and a form under it.
- **A29. "Delete…" of a member stands in the page header**; today under the account.

### Plugins, jobs, diagnostics

- **A30. A plugin keeps today's card** (what it brings as a description list, the switches of the sites as a group). New: "Enabled in this site" or "Disabled in this site" as a badge in the header of the card, the endpoints in a disclosure, and the answer of a switch as a toast.
- **A31. The purge of a handler is a button of the page header** on the tab of the failed deliveries; the handler is chosen in its dialog, which says what a purge does. Today a select and a button under the list, then a question.
- **A32. The page of a job**: its last error as an alert on top (today a row of the facts), the facts in two columns, the attempts as a table of the whole width. "Retry" and "Cancel the job…" stand in the page header. The note that the status is followed is the footer of the facts, shown while the job is running, or pending and due, as today. A change of the status while it is followed is a toast; today it is only announced to a screen reader. The last error of a dead letter is cut at one line in the tables and whole on this page.
- **A33. Diagnostics opens with four tiles**: health, pending migrations, schema, insecure defaults, each with its value and one line of why, each a link to its card. Whether the instance needs attention is read in a second; today the page is one long report with health at its end. Under the tiles the health checks come first, then the report. The tiles are left out while the report or the checks are not there, where the cards say why. The changes of a drifted schema are a read-only text area.
- **A34. "Apply" stays** in the filters of the jobs: type and queue are exact names, not a search.

### Changed with the library's parts in administration

The pages use the parts of S1 to S3 and five the admin had not used before: tabs (as links and, in a card, as tabs), the drawer, the combobox with several values, the radio group and the stat tile. The dialog of a confirmation is S3's trash dialog.

### Stand-ins of administration

No rule was added to any stylesheet. These are places where a part of the library is used for something it was not named for, where the markup was written from the stylesheet alone, or where the pages do without a part.

1. **Tabs that are links, under a page header.** `fl-tabs` with `a` elements and `aria-current="page"` in a `nav`, between the page header and the list. It works, but S1's band has no place for tabs. Proposed issue: *"Page tabs: a page with two or three lists shows them as tabs under the page header, each a link with a count. Document the tabs as links (`nav`, `aria-current`), and give the page header or the band a place for them so that they stay with a sticky header."*
2. **Tabs in a card.** The contained tabs give their panels no inset, which suits a table but not a list or a form, so the role editor puts plain tabs inside the body of the card. Proposed issue: *"Contained tabs: a panel that holds something other than a flush table needs the inset of a card body."*
3. **The combobox with several values** was written from the stylesheet (`fl-combobox__values`, `__tag`, `__remove`, `__option-note`, `__check`); the library has no reference page for it in this copy. Proposed issue: *"A reference page and a Blazor part for the combobox with several values and a note on each option; say how the popover is placed inside a dialog."* In `#invite-open` the list is drawn in the flow of the dialog, because a mockup cannot open a popover by its address.
4. **The mixed state of a checkbox** cannot be written in markup. The three pages of a role set it with one line of script at their end (`[data-mock-mixed]`); the build sets `indeterminate` as it does for a header checkbox. No issue.
5. **A checkbox with a button beside it in a table cell** (the grid of a role: the tick and "Limits of …", or "2 grants" in place of the box). A cluster in the cell. Proposed issue: *"A permission grid: a table of checkboxes with a row and a column that tick all, a first column that stays in view when the table scrolls sideways, the mixed state, a mark on a cell and a small action beside a ticked box. The admin builds it from the table, the checkbox and a subtle icon button."*
6. **The mark "Not among your permissions"** is a lock icon with hidden text; no part says "you may not give this". Proposed issue: *"A mark for an option the user may see but not grant, with its text for a screen reader."*
7. **The field that adds a grant** is a text input with a `datalist` and a button beside it; the combobox of the library picks from a list and does not take free text. Proposed issue: *"A combobox that also takes what is typed (a pattern such as `media.*`), with a line under it that answers the input ('Matches 4 permissions')."*
8. **A check list with a description and a code name** uses `fl-checkbox__description` for both, the name in a `code`.
9. **A list of rows with an action, without sorting.** Roles of a user, groups of a member, grants, limited grants, sessions, logins: all on `fl-sortable-list` without handles, as S3's chosen entries. Proposed issue: *"A plain item list. The sortable list is used in six places of the admin for rows that are never sorted: a content, an action at the end. Offer the row as a part of its own (`fl-item-list`), or document the sortable list without handles as that part."*
10. **Text in two lines** (a member and its address, a grant and what it gives, a session and its sign-in time) uses `fl-avatar__text` without an avatar. Proposed issue: *"A two-line text (a title and a muted line under it) outside the avatar: the admin uses `fl-avatar__text` for it in lists and table cells."*
11. **A stat tile as a link** to a card of the same page: an `a` with the class of the tile. It has no hover or focus look of its own beyond the browser's. Proposed issue: *"A stat tile that is a link: its hover and focus look, and a tone (good, warning, bad) for its value; diagnostics shows 'Unhealthy' and 'Healthy' in the same colour."*
12. **A secret hidden until it is shown** is a read-only password input with a button in the field that shows it. Proposed issue: *"A secret field: read only, hidden until shown, with a show and a copy action, and its text for a screen reader while hidden."*
13. **A filter input in a toolbar.** Type and Queue of the jobs stand in `fl-toolbar__search`, which is the only child of the toolbar with a width of its own; in a `fl-toolbar__group` a text input makes the group wrap its last control. Proposed issue: *"A text input in a toolbar group: the group is sized before the input takes its width, so the control after it wraps at every width. Give the toolbar a child for a filter input, or let the search child be used twice by name."*
14. **A long badge in the page header** does not wrap and pushes the page wider than 320 pixels. The pages keep header badges short. Proposed issue: *"The state of a page header overflows at 320 pixels with two badges or a long one; let it wrap under the title."*
15. **A sentence between the tabs and a card, and in a card body or a dialog**, is a `div`: a paragraph keeps the browser's margins, as S2 noted. There is no part for a muted line of help outside a field. Proposed issue: *"A muted line of help outside a field."*
16. **A value with its action in a description list** ("Active" and "Deactivate") is a cluster inside the `dd`. Works without a rule; listed so that the build writes it once as a component of the admin.
17. **A dialog with a form** uses the confirmation dialog with fields in its body. Nothing was missing; the build needs the focus to go to the first field and back to the button that opened it.
18. **Code names** (permissions, prefixes, job types, origins, handlers) are plain `code` elements, as in S2.

### New texts of administration

All other texts are today's, word for word; where a text below replaces one of today's, it says so.

- Tabs: "Users", "Invitations", "Members", "Groups", "Jobs", "Dead-lettered", "Failed deliveries"; in a role: "Content types", "Core", "Plugins", "Settings", "All grants".
- Page headers: "The people who sign in to this admin.", "The people who sign in to the sites, not to this admin.", "The work the host does in the background, and the events it delivers to handlers.", "A role gives its holders the permissions it grants, in its site or in every site. These are the roles you manage.".
- Confirmations: "Revoke the invitation?", "The invitation to {0} is revoked: its link no longer works, and the address gets none of its roles. To invite the address again, send a new invitation.", "Revoke"; "Reset two-factor sign-in?", "The authenticator and the recovery codes of {0} are removed and its sessions end; a role that requires two-factor sign-in asks it to enrol again.", "Reset…"; "End the session?", "The session of {0}, signed in {1}, ends at its next request. {2} signs in again to go on there.", "End the session"; "Remove the login?", "{0} can no longer sign in through {1}, and its sessions end. The server refuses to remove a user's last way to sign in.", "Remove the login"; "Delete the role?", "The role {0} of {1} is deleted, with its {2} grants. This cannot be undone. The server refuses it while users, API keys that are not revoked or member groups hold the role.", "Delete the role…"; "Delete the member?", "Delete…"; "Delete the group?", "The group {0} is deleted. Its {1} members leave it and lose what its role gives them. This cannot be undone."; "Cancel the job…", "A retry runs it at once, not at the time it was set for.".
- Toasts where today has a line only for a screen reader or none: "The role {0} was removed.", "The role was added.", "The user was deactivated.", "The user was reactivated.", "Its sessions ended, and it cannot sign in until it is reactivated.", "The two-factor sign-in of the user was reset.", "The user must change its password at its next sign-in.", "The invitation to {0} was revoked.", "It can be accepted until {0}.", "The display name was saved.", "The grant {0} was added.", "The grant {0} was removed.", "Save the role to keep the change.".
- Users: "Invite a user" as the title of the dialog, "The address gets a mail with a link to make its account.", "Roles", "Choose roles", "No role chosen: the new user gets no role until one is added.", "Show the list", "Remove {0}", "Open until", "Sent", "Tomorrow", "Add a role", "Role to add", "Require a password change", "Must be changed at the next sign-in.", "Locked out", "The user has no role.", "No invitation is waiting to be accepted.", "User not found", "There is no user at this address.".
- Roles: "Built in", "Public", "Second factor", "Required", "Its holders sign in with a second factor", "Permissions", "Every content type", "Every action", "Given by {0}", "{0} grants", "Grants of {0}", "Grant {0}", "No limit", "A role may grant a permission more than once, each time with limits of its own. A holder may do what any one of the grants allows.", "Add a grant of this permission", "Every grant of the role as it is stored, also those the other tabs have no box for: a wider pattern, a second grant of a permission, and a grant the catalogue of this instance does not list.", "Permission or pattern", "A permission of the catalogue, or a pattern with \* in place of whole segments, such as media.\* or \*.manage; \* alone is every permission. A second grant of a permission is added here and gets limits of its own.", "Add the grant", "This role has a wider grant, {0}: a box with a line is given by one of them and has no grant of its own. They are listed, added and removed under “All grants”." (and "wider grants"), "Not in the catalogue of this instance.", "The role has no grant yet.", "Limits", "Limited", "Limit", "Limits of {0}", "Change", "Change the limits", "Remove the limits", "Done", "A limited grant reaches only what each of its limits names.", "No grant of this role is limited.", "A limit narrows a grant to sites, locales, fields or rows. Set one with the button beside a checked permission.", "The site of a role cannot be changed once it is made.", "Not saved yet", "Unsaved changes", "More role actions", "Remove the grant {0}", "Someone deleted it while you had it open.", "Not deleted: " before the text of a role in use.
- API keys: "What the key reaches", "Limits", "Key", "Reads published content.", "Reads published content and drafts.", "Calls the Management API.", "Expire…", "Revoke…", "More key actions", "A new secret replaces the key's secret, and clients must change to it. The replaced one is still accepted for the overlap, so that clients can change over." (in place of today's three sentences of the rotate question), "Clients are refused from the time you set. An expiry is only brought forward, so this cannot be undone.", "Addresses the key is accepted from", "Save addresses", "Copy the secret now and keep it safe. It is not shown again." (in place of "It is shown only now. Copy it and keep it somewhere safe before you close this."), "It is hidden until you show it.", "Show the secret", "Hide the secret", "Copy the secret", "Leave this page?" as the title of today's question, "Secret replaced", "The key was not created. Check the fields marked.", "API key not found", "API keys are not yours to manage here".
- Members: "Add a member" as the title of the dialog, "A member signs up on a site, or you add one here.", "Member", "Not verified", "Verified", "Change…", "Change the display name", "Save the name", "Add to a group", "Group to put the member in", "Take the member out of the group {0}", "A group gives its members a role.", "New group", "Change the group {0}", "Create the group", "Save the group", "The members of a group hold its role.", "There is no member at this address.".
- Plugins: "Enabled in this site", "Disabled in this site".
- Jobs: "Purge a handler…", "Purge a handler", "A purge removes every failed delivery of the handler, those not shown too, and none of them is delivered. It suits a handler that no longer exists, such as one of a plugin that was removed. This cannot be undone.", "Handler", "The handlers of the deliveries shown.", "Purge", "Not purged: the server did not answer. Try again.", "Remove…", "A job that uses all its attempts, or is cancelled, is listed here.", "An event that a handler cannot take within its attempts is listed here.", "Job not found", "The job no longer exists", "Last error" as the title of the alert.
- Diagnostics: the labels of the tiles "Health", "Pending migrations", "Schema", "Insecure defaults"; their values "Healthy", "Unhealthy", "Degraded", "In step", "Differs"; their notes "{0} checks in {1} ms", "{0} check unhealthy, {1} degraded, of {2}", "The database is up to date", "In {0} streams", "The code is what the database has", "The code differs from the database", "No setting of a developer machine", "Settings that only suit a developer machine"; "Health checks", "Changes".
- Today's texts that are used and so are not new: "Sign-in time unknown", "An unnamed app", "Copied to the clipboard.", "The browser did not let it be copied. Show it, select it and copy it yourself.", "The secret goes with it and cannot be shown again.", "Stay", "Leave", "The roles could not be read.", "Reading the roles…".
- Sample only, not texts of the admin: the descriptions of roles, groups and health checks, the permissions of the plugins, and the errors of jobs.

### Unsettled in administration

- The frame of the new pages is a copy of `records-users.html` as it stood on 6 December 2026. A later change of the frame must be made in these pages too.
- `roles-states.html` draws its roles with the page header in the page, not in a sticky band, because a file with several states has one band; the build uses the band of `roles-role.html` for every role.
- The drawer of "2 grants" lists the grants; "Change" of one opens the limits drawer for it. Whether that is a second drawer over the first or the same drawer turning is left to the build.
- How the `origin` of a job reads on the wire (`admin`, `job`, …) was taken from the enum `Origin`; the samples write it in lower case.
- The permissions of the plugins in the samples are made up, except that Media is a plugin.
- The routes in "What feeds administration" are those found in the client of today's admin; where only the method of `IManagementApi` is named, the route was not looked up.

## Decided in slice S4, media

Decided on 6 December 2026 with the mockups, for the maintainer's approval. Each line: what the mockup does, what today's admin does, and why.
**Costly** marks what is expensive to change after the build.

### The library

- **Costly.** The folders are a tree beside the files where the library is
  56rem wide or more, and a region "Folders" that opens above the files where
  it is narrower: a window of 320 CSS pixels, and a narrow picker. The width
  is the part's own (a container query), so the picker follows its dialog.
  Today: the tree is always beside the files. Why: one tree everywhere, the
  hierarchy stays readable, and it works inside the picker, where a drawer
  would be a second dialog over a dialog; a select of paths would lose the
  hierarchy.
- The open folder is the title of the card of the files, with "New folder"
  and a menu "Rename folder…, Move folder…, Delete folder…" in its header.
  Today: the same four actions as buttons above the tree. Why: the actions
  act on the open folder, so they sit at its name; the tree stays navigation
  only.
- Search filters as one types, with no "Search" button (the rule of S2).
  Type is a menu button and Tag a filter button with a small popover and
  "Apply filter"; "Clear filters" shows once one is set. Today: a select, a
  text box for the tag and a "Search" button. Why: the toolbar of the lists.
- Grid and List are the library's segmented control. Today: one toggle
  button. Why: both choices are in view.
- The number beside "Media" is the number of files the query found. Today:
  "N files" in the pager. The pager is the library's, with no page size.
- A private file carries a "Private" mark on its tile and in its row. Today:
  only in the panel.
- At 320 two tiles stand in a row.
- Where the folder of the address is gone (`#folder-gone`) or may not be
  seen (`#no-access`), the card has no "New folder" and no folder menu.
  Today: both still render for `media.folders.manage`. Why: there is no
  folder to act on, and each would only be refused. Where the folders could
  not be read (`#folders-failed`) "New folder" stays, as today.

### Selection and move

- The check boxes show only with `media.update`, and the selection is
  dropped when the folder or the query changes, as today.
- **Costly.** "Move…" in the selection bar opens a small dialog for the
  folder, then the run dialog of the lists (#3771): progress, "Stop the
  run?", and the result per file, always in the dialog. The run goes on past
  a file that fails. Today: one dialog, the files moved one by one, stopping
  at the first failure with the rest left selected. Why: the same run
  everywhere, and one failure should not hold back the files after it. A
  move is undone by moving back, so it has no confirmation.

### Folders

- New, rename and move act at once and answer with a toast; each is a small
  dialog whose button is off until something is typed or chosen. A refusal
  is shown at the field or in the dialog.
- Deleting a folder is confirmed in the danger dialog; the refusal "not
  empty" is an alert in that dialog. Today: a dialog with a primary button.
  Why: the confirmations rule of S4.

### Upload

- **Costly.** "Upload files" is the primary button of the page, with a line
  that says files can be dropped anywhere or pasted. The drop area shows
  only while files are held over the page, and in the empty states. Today: a
  drop zone always on the page. Why: the zone took the first screen from the
  files; dropping anywhere and pasting already work today.
- The queue is a card "Uploads" above the library, in the file list of the
  library's drop zone: each file with its state and, where refused or
  failed, its reason. A file being sent has a bar with no percentage.
- A new state word, "Failed", for a file that could not be read or sent,
  apart from "Refused" for one the server or the field does not take. Today:
  both say "Refused". Why: a failed file is worth sending again; a refused
  one is not.
- The end of an upload answers with a toast: "{0} uploaded." or "{0}
  uploaded, {1} not uploaded." (today: "…, {1} refused.", which a failure
  does not fit). "Clear finished" stays, and no retry or cancel is added.

### The panel of a file

- **Costly.** The panel is the library's large drawer, and covers the page
  at 320. Its actions are a row at its top: Download, Move…, Replace the
  file…, Delete…. Today: the actions are steps inside the panel, under the
  form. Why: the actions are found without scrolling, and each confirmation
  is a dialog.
- The focal point shows the picture with the point on it and three crops
  (square, wide, tall) that follow it, with the two sliders for the
  keyboard. Today: one preview. Why: the point is chosen for crops of
  several shapes, so the effect on each is in view. The point and the alt
  text still save at once (the point as it is set, the alt text on leaving
  the field) and answer with a toast.
- The details (title, caption, credit, tags, private) are saved by "Save" in
  the footer, off until something changes, with "Unsaved changes" beside it.
  As today, in the place of S3.
- Tags are the library's combobox of several values. Today: one text box,
  the tags separated by commas. Why: a tag is removed or added without
  retyping the line.
- The locale is a select of names with a line that says which values are per
  locale; the per-locale fields carry the globe mark of the editor.
- "Folder" is added to the facts. "Used in" is a table: entry, type, field.
- Closing the panel with unsaved details asks first. Today: the changes are
  lost without a word. Switching the locale with unsaved alt text or caption
  asks, as today.
- Move: a small dialog and a toast. Today: a step inside the panel.
- **Costly.** Delete is confirmed in the danger dialog, which names the
  entries that use the file, or says that none does; its button is off while
  "Used in" is still read. Today: a step inside the panel with the same
  list. Why: the confirmations rule.
- **Costly.** Replace the file is confirmed: the dialog names the entries
  that show the new file, holds the drop zone for the one new file, and its
  danger button is off until a file is chosen. Today: a drop zone always in
  the panel, replacing on drop with no confirmation. Why: the old file
  cannot be brought back and every entry that uses it changes.
- The dialog of a replace says that the file name becomes the new file's,
  and that the title and the texts stay: the server takes the name from the
  new file, so the name shown changes where the file has no title.
- A panel that could not be read, or whose file is gone, is an empty state
  with "Try again" and the trace id. Today: one line of text in the panel,
  with neither. Why: the failed reads of S1 to S3.
- "Used in" that could not be read is an alert in its card with "Try again";
  Delete stays off until it is read. Today: the failure is a line at the top
  of the panel, with the text of a failed save, and Delete stays off. Why: a
  failure where it belongs, and a way out.
- Tags take free entry only: no call lists the tags in use, so the combobox
  suggests nothing.
- The conflict notice of a part stays at that part, with "Use the other
  change" and "Save mine over it", as today.

### Image presets

- The page is a record list: a table with the columns Name, Size, Fit,
  Quality, Format, and "New preset" as its primary button. Today: a table
  "Name, Parameters" and the form under it. Why: the values are compared
  down a column.
- **Costly.** A preset is added and changed in a dialog. Today: a form on
  the page. Why: forms as dialogs (the other lane of S4). "Add the preset"
  and "Save" are off until something changes; the name is read-only when
  changing, as today.
- Deleting a preset is confirmed in the danger dialog: "Image addresses that
  name this preset stop working." Today: a dialog with a primary button.
- Results are toasts: "Preset {0} added.", "saved.", "deleted.", as today's
  announcements.
- The help of the name keeps today's rule ("Lower-case letters, digits and
  hyphens, such as card or hero-wide.") and adds that it cannot change later;
  the help of the quality is today's ("From 1 to 100; 80 when left empty.");
  the name taken is today's text ("A preset named {0} exists. Change it from
  the list."). The format "auto" reads "Auto" in the table and the select,
  with today's meaning as the help. Today: "Best the browser takes". Why: a
  word that fits a column.
- A save is `PUT media/presets/{name}`, which creates or replaces, so a
  change is never refused as "gone": the refusals drawn are a value the
  server refuses, at its field, and 403.
- A user without `media.presets.manage` who opens the address gets the
  shell's "No access" state, in the form of `state-no-access.html`, as today.

### The picker

- The picker is the library inside the library's dialog, 64rem wide: the
  folders, search, Tag, Grid and List, and the files. Grid and List stay, as
  today; the list is the table of `media-list.html` with a radio button or a
  check box in each row, and is not drawn again.
- A choice that could not be read keeps the dialog open with today's text,
  "The chosen assets could not be read. Try again.", as an alert above the
  files. Today: the same text as a line in the dialog.
- **Costly.** One file: the tiles are radio buttons and "Choose" confirms.
  Today: a click on a tile chooses and closes. Why: the relation picker of
  S3 works so, and a click can be taken back before it changes the entry.
- Several files: the tiles are check boxes; the footer counts what is chosen
  and says when part of it is in another folder; the button says "Choose N".
- The Type menu lists only the accepted types, and is left out where the
  field takes one; a line under the title says what the field takes. One
  type is read at a time, as today.
- **Costly.** An upload inside happens in place: the card "Uploads" above
  the files, in the same dialog, since a dialog cannot open another over
  itself. A file of a type the field does not take is refused in its row.
  The uploaded files come first in the folder and are not chosen for the
  user, as today.

### The media field

- Each chosen image has a "Details" button in its row; the details (the
  focal point and the alt text of the locale the entry is edited in) open
  under the row, as wide as the item, with a line that says they are saved
  on the file for every entry that uses it. Today: a text button "Alt text
  and focal point of {0}" after "Remove", opening the same two parts under
  the row. Why: a short word in the row; the full name stays for screen
  readers.
- "Details" is on images only. Today: on any chosen file. Why: neither
  value means anything for a PDF or a video.
- Without `media.update` the details are read-only, with a notice.
- A field of several files is ordered by the handle of the library's
  sortable list (Enter lifts, the arrow keys move, Enter drops) and by the
  up and down buttons. Today: the up and down buttons, and Alt with an arrow
  key. This follows #3807 and the relation field of S3: Alt with an arrow no
  longer moves, the handle does.
- A chosen file that cannot be read is shown by its id in its row, as today,
  with a line "This file could not be read." where the facts would be; it has
  no "Details". "The media picker could not be opened. Try again." is the
  error of the field, under its buttons, as today. A failed read of a choice
  stays in the picker, as today.

### Rules of design.css for the media screens

`.admin-media` and its parts (the layout, the fold, the tiles, the status
line, the drop place), `.admin-media-picker` and `.admin-media-picker__chosen`, `.admin-media-panel`,
`.admin-media__quiet`, `.admin-media__mark`, `.admin-media__entries`,
`.admin-media__skeleton`, `.admin-thumb--s`, `.admin-focal` and
`.admin-focal__sliders`, `.admin-media-details`, `.admin-media-row--open`,
`.admin-preset__size`. All read the library's tokens and use logical
properties; the focal point alone is left to right in a right-to-left page,
since it is counted from the left of the picture.

### Could not be settled in the media screens

- **A refusal by a scan.** The task names it as a row of the queue; the
  server has no scan and no code for it. The queue shows the four refusals
  the server has; any other reason the server sends is shown as it comes, so
  a scan added later needs no new design.
- **Whether an uploaded file should be chosen in the picker.** Kept as
  today (not chosen). Choosing it would save a click for one file and
  surprise for several.
- **What "Default" means for Fit and Format of a preset.** Both can be left
  empty today; the mockup shows "Default" and does not say what the server
  then does.
- **The icons added** (`folder`, `folder-open`, `folder-plus`,
  `folder-input`, `upload`, `download`, `tag`, `film`, `music`) are drawn
  from the Lucide set by hand; check each against `FlIcons` in the build.

### Stand-ins of the media screens

Stand-ins in the mockups, each with what the build should use:

| Stand-in | Where | In the build |
| --- | --- | --- |
| "Upload files" is a plain button; nothing opens the file chooser | `media*.html`, `media-picker.html` | The library's drop zone has no trigger that is a button alone: issue 1 below. Until then, a hidden file input the button opens. |
| The sliders of the focal point are the browser's `input type="range"` with `accent-color` | the panel, the field | Issue 2 below, or keep the native control. |
| The folded tree is a `details` with the library's disclosure classes holding a second copy of the tree | `media*.html` narrow, the picker | One tree, in `FlDisclosure` or under a button with a region; the admin's own. |
| "Loading…" is a cluster with a spinning icon | the panel, "Used in", the delete dialog | The inline busy part of the library (issue 230 of the other lane). |
| A line of plain text in a card is a `div.admin-media__quiet` (the rule stayed beside `.admin-text` when the stylesheets were put together) | the panel, the field, the picker | The card paragraph the other lane proposed (`.admin-text`). |
| The icons added are drawn by hand from Lucide | all | The members of `FlIcons`. |
| The run of a move reuses the dialogs of `list-selection.html` | `media-selection.html` | The bulk run of #3771. |
| The Tag filter is a popover with a text box | the toolbar | The filter part of the lists, when it takes free text. |

The focal point picker (`.admin-focal`), the layout of the library
(`.admin-media`) and the behaviour of the folder tree are the admin's own and
need no library issue.

Proposed issues for FluentCMS.Components (generic parts only):

1. **File drop zone: a button as the only trigger.** *A page that accepts
   dropped files anywhere needs the file chooser behind a plain button, with
   the list of files drawn elsewhere on the page. Today `FlFileDropZone`
   always draws its area. Wanted: a mode with no area (the trigger given as
   child content or a `Browse()` method), the file list usable on its own,
   and `data-fl-dragover` set on a target the page names while files are
   held over it.*
2. **A slider (`FlSlider`).** *A range control in the library's look: a
   label, a value shown beside it, `Min`, `Max`, `Step`, `ValueText` for
   `aria-valuetext`, a disabled and a read-only state, and a rule for
   right-to-left. First use: the focal point of an image, 0 to 100 per
   cent on two axes.*
3. **File drop zone: a state word per file.** *The list of files has the
   classes "done" and "failed" and an error line. Wanted: a neutral state
   for a file that waits and for one being sent with no known percentage
   (an indeterminate bar), so that a queue reads "Waiting, Uploading, Done,
   Refused, Failed" without the page's own markup.*
4. **Tile grid: a mark on a tile.** *A small badge over the corner of a
   tile's media (as "Private", or a count), beside the check box. Today the
   mark goes into the line of facts.*

### New texts of the media screens

- "Drop files anywhere on this page, or paste them, to upload them to the
  open folder."
- "Drop the files to upload them to {0}" · "Each file is sent on its own.
  One that is refused stops no other."
- "Uploads" · "Uploading file {0} of {1} to {2}. A file is sent whole, so
  its row shows no percentage." · "Failed" · "Failed: {0}"
- "{0} uploaded, {1} not uploaded."
- "Folders" (the region) · "Rename folder" · "Move folder" · "Delete the
  folder {0}?" · "Only an empty folder can be deleted. It cannot be brought
  back from here." · "The folder moves with everything in it. A folder
  cannot move into itself or into a folder inside it."
- "Folder {0} created." · "Folder renamed to {0}." · "Folder {0} moved." ·
  "Folder {0} deleted."
- "Filter by tag" · "Apply filter" · "Remove filter" · "Clear filters"
- "Move" · "Move to {0}" · "{0} moved, {1} failed."
- "You may read this file, and not change it."
- "The alt text and the caption have a value per locale. Everything else is
  the same in every locale."
- "Click the picture, or move the sliders. A crop to a preset with the fit
  Cover keeps this point in view. Saved as you set it." · "Square" · "Wide"
  · "Tall"
- "Describes the image to someone who cannot see it, in this locale. Saved
  when you leave the field."
- "Alt text saved." · "Focal point saved." · "{0} saved." · "{0} moved to
  {1}." · "The file of {0} was replaced." · "{0} deleted."
- "Unsaved changes" · "Close with unsaved changes?" · "This file has changes
  that are not saved. They are lost when you close the panel." · "Keep
  editing" · "Close without saving"
- "Replace the file of {0}" · "These {0} entries use this file, and show the
  new one once it is replaced. The file it replaces cannot be brought back
  from here." · "Drop the new file here, or choose one" · "One file. The
  title and the texts of this one stay; the file name becomes the new
  file’s." · "The file was not
  replaced"
- "Delete {0}?" · "These {0} entries use this file. Deleting it takes it out
  of them. The file cannot be brought back from here." · "No entry uses this
  file. It cannot be brought back from here." · "Delete the file" · "Reading
  where this file is used…" · "No entry uses this file."
- "A private file is served only through a signed link that expires."
- "A preset is a size and a format under a name. A site asks for an image in
  a preset by that name." · "New preset" · "Lower-case letters, digits and hyphens, such as card or hero-wide. Image
  addresses carry it, so it cannot change later." · "The name of a preset does not change: image
  addresses carry it." · "Leave the width or the height empty to keep the
  proportions of the image." · "Cover crops the image around its focal
  point. Contain keeps all of it. Fill stretches it." · "Auto sends the best
  format the browser that asks takes." · "Delete the preset {0}?" · "Image
  addresses that name this preset stop working. It cannot be brought back
  from here." · "No preset yet." · "Without a preset a site gets each image
  as it was uploaded." · "The preset was not saved" · "The preset was not
  deleted" · "Auto"
- "Choose an image" · "Choose files" · "This field takes one image." · "This
  field takes images and videos, as many as you choose." · "{0} chosen" ·
  "{0} chosen, {1} of them in another folder" · "None chosen" · "Choose {0}"
  · "This field does not take this type." · "The new files are first below."
  · "This folder has no image."
- "Details" · "Saved on the file, for every entry that uses it. The alt text
  is the one of the locale this entry is edited in, {0}." · "You may read
  the details of this file, and not change them." · "This file could not be
  read."
- "Where this file is used could not be read." · "The file was not moved" ·
  "The folder was not renamed" · "The folder was not moved" · "The folder
  was not created"

## The screens of slice S5, webhooks, multi-site and search

| File | Route | What it shows |
| --- | --- | --- |
| `webhooks.html` | `webhooks` | The webhooks of the site: name and address, events, the switch "Enabled", a menu with "Change…" and "Delete…". A webhook whose stored headers could not be read has the warning badge "Headers not read" under its address (CDN purge). Overlays: `#new-drawer`, `#change-drawer`, `#change-edited`, `#delete-dialog`. Toasts: `#enabled-toast`, `#disabled-toast`, `#saved-toast`, `#deleted-toast`. |
| `webhooks-form.html` | `webhooks` | The form in its drawer: `#new-filled`, `#new-required`, `#new-refused` (name taken, a private address), `#new-not-valid` (address, events, types), `#new-no-types` (the schema not read), `#change-moved`, `#change-headers-refused`, `#change-forbidden`, `#change-gone`, `#change-failed`. |
| `webhooks-states.html` | `webhooks` | `#loading`, `#none`, `#failed`, `#forbidden`, `#toggle-failed`, `#toggle-forbidden`, `#gone`; `#delete-failed-dialog`, `#delete-forbidden-dialog`. |
| `webhooks-webhook.html` | `webhooks/{id}` | A webhook: the deliveries with the pager, the facts with the switch, "Send a ping", "Change…" and a menu with "Rotate the secret…" and "Delete…". States: `#webhook`, `#created` (the secret, with the toast "The webhook {0} was created.") and `#shown`, `#rotated`, `#disabled`. Overlays: `#attempt-drawer`, `#timeout-drawer`, `#rotate-dialog`, `#delete-dialog` (which returns to `webhooks.html#deleted-toast`), `#leave-secret-dialog`, and the toasts. |
| `webhooks-webhook-states.html` | `webhooks/{id}` | `#following`, `#result-failed`, `#result-error`, `#still-queued`, `#not-queued`, `#redeliver-not-queued`, `#queue-forbidden`, `#toggle-failed`, `#toggle-forbidden`, `#toggle-gone`, `#log-loading`, `#log-failed`, `#log-none`, `#loading`, `#not-found`, `#failed`, `#forbidden`; `#rotate-refused-dialog`, `#rotate-failed-dialog`, `#rotate-forbidden-dialog`, `#rotate-gone-dialog`, `#delete-failed-dialog`, `#delete-forbidden-dialog`. |
| `multisite-sites.html` | `multi-site/sites` | All sites: name with "Default" and "You are here", slug, default locale, "Host names" and "Delete…". Overlays: `#create-dialog`, `#create-filled`, `#delete-dialog`, and the toasts, `#shell-gone-toast` among them. |
| `multisite-sites-states.html` | `multi-site/sites` | `#loading`, `#failed`, `#gone`; the dialogs `#create-required-dialog`, `#create-not-valid-dialog`, `#create-taken-dialog`, `#create-failed-dialog`, `#delete-current-dialog`, `#delete-content-dialog`, `#delete-default-dialog`, `#delete-failed-dialog`. |
| `multisite-hosts.html` | `multi-site/sites/{id}/hosts` | The host names of a site, the primary first, "Make primary" and "Remove…". Overlays: `#add-dialog`, `#add-filled`, `#remove-dialog`, and the toasts. |
| `multisite-hosts-states.html` | `multi-site/sites/{id}/hosts` | `#none`, `#one`, `#primary-last`, `#host-gone`, `#busy`, `#site-gone`, `#change-failed`, `#loading`, `#not-found`, `#failed`; the dialogs `#add-first-dialog`, `#add-required-dialog`, `#add-invalid-dialog`, `#add-wildcard-dialog`, `#add-port-dialog`, `#add-taken-dialog`, `#add-busy-dialog`, `#add-site-gone-dialog`, `#add-failed-dialog`, `#remove-one-dialog`. |
| `search.html` | `search` | The searchable types with their fields, "Rebuild" on each and "Rebuild every type". Toasts: `#started-toast` (Articles), `#started-authors-toast`, `#started-events-toast`, `#started-pages-toast`, `#started-every-toast` (with the job link), `#no-jobs-toast`, `#no-jobs-every-toast` (without it). |
| `search-states.html` | `search` | `#starting`, `#types-loading`, `#types-failed`, `#no-type`, `#forbidden`, `#not-searchable`, `#not-a-type`, `#failed`. |
| `webhooks-sites-search-narrow.html` | — | The screens above framed at 320 and at 768 CSS pixels. |

### Sample data of webhooks, multi-site and search

Northwind Journal, as in S4. Four webhooks: Website rebuild, Search sync (with
a previous secret that still signs), CDN purge, and Team chat, disabled. The
log of Website rebuild has 46 deliveries; the first page draws 8 of them.
Five sites: Northwind Journal (the default), Northwind Docs, Northwind Shop,
Northwind Careers and Northwind Archive; Northwind Docs has three host names. Four of eight content types have
searchable fields.

### What feeds webhooks, multi-site and search

Every call is one today's admin makes; none is added.

- Webhooks: `GET webhooks`, `POST webhooks`, `GET`, `PUT` and `DELETE
  webhooks/{id}`, `GET webhooks/{id}/deliveries` with `page` and a page size
  of 20, `POST webhooks/{id}/deliveries/{deliveryId}/redeliver`, `POST
  webhooks/{id}/ping`. Each needs `webhooks.manage` in the site. The refusals
  FCMS1560 to FCMS1566 keep their texts. The switch and "Rotate the secret…"
  send the `PUT` of today with the webhook as it is, header values redacted.
  The content types of the form come from `GET schema`, as today.
- Multi-site: `GET` and `POST sites`, `GET` and `DELETE sites/{id}`, `GET` and
  `POST sites/{id}/hosts`, `PATCH` and `DELETE sites/{id}/hosts/{hostname}`.
  Each needs `sites.manage` in the instance. The refusals FCMS2301 to
  FCMS2304, FCMS2311 and FCMS1660 to FCMS1666 keep their texts.
- Search: `POST search/rebuild` with a type or none, answered with a `jobId`;
  it needs `search.manage`. The link to the job is shown only to a user who
  holds `jobs.manage` in the instance, as today. The types and their
  searchable fields come from `GET schema`. FCMS1700 and FCMS1701 keep their
  texts.

### Kept as today, not drawn in S5, webhooks, multi-site and search

- "Too many headers" under the headers of a webhook keeps today's text and
  place.
- The routes, the access of each page and the navigation: "Webhooks" and "All
  sites" under Settings; the search page has no entry in the navigation (S1)
  and is reached from its plugin.

## Decided in slice S5, webhooks, multi-site and search

Decided on 6 December 2026 with the mockups, for the maintainer's approval.
The screens are designed anew; every feature, field, refusal, state, route
and access rule of today's pages stays. The points are named P1 to P34, so
that they do not clash with the other tables. **Costly** marks one that is
expensive to change after the build.

| # | Area | Drawn | Today | Why | Costly |
| --- | --- | --- | --- | --- | --- |
| P1 | Webhooks | The form of a webhook is a drawer, opened by "New webhook" in the page header and by "Change…" | A card under the list, always there | The form is long (events, types, headers); the list keeps the width, and a drawer covers the screen at 320 | **Costly** |
| P2 | Webhooks | After a create the webhook's page opens with the secret in a card "Copy the signing secret": hidden until shown, "Copy the secret", "Done"; leaving while it shows asks "Leave this page?" | A secret dialog over the list | The secret belongs to the webhook; the same card as an API key shown once (S4, A23) | **Costly** |
| P3 | Webhooks | "Rotate the secret…" in the menu of the webhook's page: a confirmation, not a danger one, that sends the webhook as it is with a new secret, then shows it in the same card | A check box "Make a new secret" in the form, saved with the rest | A rotation is its own act with its own result; a check box mixed it into a save | **Costly** |
| P4 | Webhooks | Enabled is a switch in the row and in the facts, answered by a toast | "Enable" and "Disable" buttons | The switch shows the state and turns back; no confirmation (S4, rule of confirmations) | |
| P5 | Webhooks | Delete is a danger dialog titled with the name, "Cancel" and "Delete the webhook" | A question with "Delete" as the primary button and "Keep", and the line "The webhook was kept." | One rule for confirmations; a cancelled dialog says nothing (S4, point 12) | |
| P6 | Webhooks | The webhook's page has "Change…", the switch, "Rotate the secret…" and "Delete…"; after a delete it returns to `webhooks`, where the toast "The webhook {0} was deleted." shows | Read-only apart from ping, refresh and send again | One page holds what is done to a webhook | |
| P7 | Webhooks | Events are their names, grouped by area; the codes stand under each check box and in the deliveries | Codes joined by commas | Names read; codes stay where they are matched | |
| P8 | Webhooks | Content types are shown in the list and the facts | Only in the form | They limit what is delivered | |
| P9 | Webhooks | The details of a delivery open in a drawer from its time; body and answer are read-only monospace fields | A row that expands, several at once | The table stays a table; the drawer has room for the body | |
| P10 | Webhooks | Deliveries: "Answer" holds the status and the duration ("503 in 1,204 ms"), the attempt stands under the event, and "Failed, to be tried again" reads "Will be tried again" | Columns Attempt, Status, Duration | The table fits its column at 1440 beside the facts | |
| P11 | Webhooks | Queued ping or redelivery is a toast; while the page follows the result, a line in the Deliveries card; a success is a toast; a failure, "no result yet" and a refused queue are alerts in the card | One line of text for all | Results are toasts, failures are alerts where they happened | |
| P12 | Webhooks | "Ping" reads "Send a ping" | "Ping" | Says what it does | |
| P13 | Webhooks | Each header is a bordered group with "Remove"; a stored value shows the placeholder "Stored" | A row of two inputs | Name and value stand one under the other at 320 | |
| P14 | Webhooks | A forbidden read is an empty state with a lock and no "Try again" | Text with "Try again" | Trying again does not help | |
| P15 | Webhooks | A refusal of the form is a summary alert that links to each field | One line | As S3, point 7 | |
| P16 | Webhooks | Save of "Change…" is off until something changes; "Create" reads "Create the webhook" | Always on; "Create" | Rule of the README | |
| P17 | Webhooks | The note that headers moved with the address is an info alert in the form | A line of text | It asks the user to act | |
| P18 | Multi-site | "Create a site" is a dialog from the page header | A card under the table | Short forms are dialogs | |
| P19 | Multi-site | Delete is a danger dialog; deleting the site one works in adds a warning alert in it; "Nothing was deleted." is gone | A question with buttons, and the line after a cancel | One rule for confirmations | |
| P20 | Multi-site | "(default site)" and "(the site you are in)" are the badges "Default" and "You are here" | Text after the name | Scans faster | |
| P21 | Multi-site | The default locale shows its name and tag, "English (en)" | The tag | As S4, point 10 | |
| P22 | Multi-site | The toast after a create has the action "Host names" | A line of text | A new site answers nowhere until it has a host name | |
| P23 | Multi-site | "Add a host name" is a dialog; when the site has none, it says the first one is the primary | A form under the list | Short forms are dialogs | |
| P24 | Multi-site | Removing a host name asks in a danger dialog | At once | A public address stops answering, and nothing on the page undoes it | **Costly** |
| P25 | Multi-site | The hosts page shows the slug and default locale under its title; hosts are a list with "Make primary" | Title alone; a table | Says which site; the list wraps at 320 | |
| P26 | Multi-site | A site gone from under the shell is a warning toast | A line on the page | The shell leaves the page, so a line would not be seen | |
| P27 | Search | A table of the searchable types with their fields and "Rebuild" in each row, and "Rebuild every type" in the header | A select of the types and "Rebuild" | Shows what the index holds; one click per type | **Costly** |
| P28 | Search | The results are toasts; the job link is the toast's action | A line and a link in the card | Results are toasts | |
| P29 | Search | Refusals and failures are alerts above the card | A line in the card | Refusals are alerts | |
| P30 | Search | When the types cannot be read, the alert stands in the table and "Rebuild every type" still works | The select is empty | The rebuild of every type needs no list | |
| P31 | Search | New empty state "No content type has a searchable field." | An empty select | Says why nothing can be rebuilt | |
| P32 | All | Labels whose action asks first end with "…" ("Change…", "Delete…", "Remove…", "Rotate the secret…") | No ellipsis | Rule of the README | |
| P33 | All | Loading is "Loading…" over skeletons; a failed read is an empty state with "Try again" | Text | As S4 | |
| P34 | All | The facts of a webhook move under its deliveries below the width of two columns | — | No sideways scroll at 320 | |

### Stand-ins of S5, webhooks, multi-site and search

- **`.admin-checks`** lays the event check boxes of a group in columns that
  wrap.
- **`.admin-header`** is the bordered group of one header with its name and
  value, side by side when they fit.
- **`.admin-card-lead`** gives an alert at the head of a flush card the card's
  inset.
- **`.admin-break`** lets an address or a host name wrap anywhere.
- **`.admin-wrap-list`** lets the actions of a sortable list's item move under
  its text when both do not fit, as the host names at 320. Proposed for
  fluentcms/FluentCMS.Components: "Sortable list: an item whose actions do not
  fit beside its content should wrap them under it instead of overlapping."
- **A toast with a link** uses `fl-toast__action` as a link; the job link must
  stay until closed (see Left open).
- **The body and the answer of a delivery** are read-only textareas in the
  library's monospace variant, as the recovery codes of S4.

### New texts of S5, webhooks, multi-site and search

"New webhook", "Change the webhook {0}", "Create the webhook", "Delete the
webhook {0}?", "Delete the webhook", "Send a ping", "Rotate the secret…",
"Rotate the signing secret?", "Copy the signing secret", "Copy the secret",
"Stored", "Answer", "{0} in {1}", "Attempt {0}", "Will be tried again", "Not
sent yet", "Create a site", "Default", "You are here", "Add a host name",
"Remove the host name {0}?", "Make primary", "A site answers at each of its
host names. The primary host is removed last: make another one primary
first.", "Search index", "Searchable types", "{0} of {1} types", "Rebuild
every type", "Follow the job of the rebuild", "No content type has a
searchable field.", "A field is made searchable in the schema."

### Left open in S5, webhooks, multi-site and search

- The toast with the job link must stay until it is closed, or the link is
  lost; the library's toast has no such option yet.
- The icon names for `FluentCMS.Admin.Abstractions` belong to the second part
  of issue #3872.
- The dialog that deletes the site one works in is drawn while the frame shows
  Northwind Journal. Likewise `#delete-default-dialog` refuses Northwind Docs
  while the list marks Northwind Journal as the default: the list offers no
  "Delete…" on the default site, so the refusal comes only when another user
  made the site the default meanwhile.
- The pager of the deliveries says "1 to 20 of 46" over 8 sample rows; the
  body of a delivery is sample JSON.
- The search page has no entry in the navigation (S1), and `plugins.html` does
  not link it; that file belongs to another lane.
- "Too many headers" is not drawn.

## Decided in slice S5, MCP, AI assist and the plugin template

Decided on 6 December 2026 with the mockups, for the maintainer's approval. The screens are designed anew from what today's pages do (`origin/main`: the MCP pages, the AI usage page, the suggestion dialog, the media widget and cell, the starter template and the sample plugin), and show only what today's API and pages have. No feature, action, field, refusal, state, route or access rule of today is dropped. Texts are today's, word for word, unless "New texts" lists them. The points are named B1 to B29, so that they do not clash with the numbers above. **Costly** marks one that is expensive to change after the build.

### The screens of slice S5

| File | Route | States |
| --- | --- | --- |
| `mcp-clients.html` | `mcp/clients` | The list; register, no redirect URI, refused, failed, the client id to copy; approve with its role (loading, failed, role gone, failed); change the role; reject, revoke, remove; toasts |
| `mcp-instructions.html` | `mcp/instructions` | The list; write for a type, write the guidelines, change, changed; types loading, failed, all written; empty, refused, type gone, failed; remove, failed; toasts |
| `mcp-prompts.html` | `mcp/prompts` | The list; new, change, changed, discard; refused, name taken, name reserved (FCMS1626), description of two lines, too many, failed, deleted meanwhile; delete, failed; toasts |
| `mcp-activity.html` | `mcp/activity` | The agent writes, paged |
| `mcp-states.html` | the four | Loading, none and failed of each list; a client removed or changed meanwhile; no policy access; a prompt deleted meanwhile; only the agent writes; mcp.manage in the site only |
| `ai-usage.html`, `ai-usage-states.html` | `ai/usage` | The usage; loading, none, failed, the server's problem title, truncated, filtered |
| `ai-suggestion.html` | `content/{type}/{id}` | The actions menu; writing, ready, SEO texts, translate (choose, ready), alt text of an image (choose, reading, none); too many calls, budget used, failed; the alt text of an asset (ready, changed meanwhile, not saved); toasts |
| `media-widget-cell.html` | the dashboard, `content/{type}` | The widget, loading, nothing uploaded, failed; the list cell |
| `plugin-starter.html` | `starter-plugin`, the dashboard | The notes, loading, none, failed; add a note, typed, 409 "Too many notes", a text refused, 503 "Notes busy"; the widget and its failure |
| `plugin-starter-settings.html` | `settings/starter-plugin` | Saved, changed, out of range, not saved, loading, not read. Save has no Ctrl+S: decided by the owner on 7 December 2026, since a half may not bind keys and the contract has no shortcut for a settings page |
| `plugin-list.html` | `reviews` | The sample's page, with and without `reviews.notes.create` |
| `plugin-record.html` | `reviews/{id}`, `reviews/new` | A review, a new review |
| `plugin-settings.html` | `settings/reviews` | The sample's settings page |
| `plugin-parts.html` | the dashboard, `content/article`, `content/review/{id}` | The sample's widget, a widget that failed, its list cell, its field editor, its entry, bulk and field actions |
| `mcp-ai-plugin-narrow.html` | | The screens at 320 and 768 |

### Sample data and what feeds the screens of S5

- Clients: Editorial assistant (Editor), Northwind docs agent (Reviewer), Release notes bot (waits), Translation helper (its role deleted), MCP client (waits, the name of a client registered without one), Spam scraper (rejected). Roles of every site: Developer, Editor, Manager, Reviewer. Prompts: `summarize-article`, `draft-press-release`, `translate-entry`, `weekly-digest`. A type no longer in the schema: Podcast.
- Every read and write is today's: the clients endpoints with approve, reject, revoke, role and delete; the instructions and prompts endpoints; `GET activity?origin=mcp`, 50 a page; `GET ai/usage` with principal, action, from and to; the streaming suggestion and the `PUT` of an asset's alt text with its version; `GET media?pageSize=5`; the starter's `GET` and `POST starter-plugin/notes` and `GET` and `PUT settings/starter-plugin` with its version. The sample plugin reads nothing: its pages show what its components hold.
- The pending alert of the clients (B6) and the counts of the starter's header are counted from the list already read.

### Access rules of S5

- MCP: Clients needs `mcp.manage` on the instance; Instructions and Prompts need `mcp.manage` in the site; Agent writes needs `activity.read`. "Registration policy and limits" shows with `settings.mcp.manage` on the instance.
- AI: the usage page needs `ai.usage.read`, and so does the link "See the AI usage" in the budget refusal.
- Media: the latest uploads widget needs `media.read`. The empty widget has no upload button, since the widget does not know the upload access.
- Starter template (`starter-plugin`): the page, its menu item, its widget, reading and adding notes need `starter-plugin.notes.manage`; the settings page needs `settings.starter-plugin.manage`.
- Sample plugin (`reviews`): `reviews` and `reviews/{id}`, the menu item and the bulk action Approve (review and note) need `reviews.notes.manage`; `reviews/new` and so "New review" need `reviews.notes.create`; the widget "Latest reviews" needs `reviews.notes.manage` and the role `editor`; the settings page needs `settings.reviews.manage`; the field action Shout, the list cell and the field editor of `rating` need nothing of their own.

### The departures

| # | Today | Now | Why |
| --- | --- | --- | --- |
| B1 **Costly** | Four MCP pages, each with its own title, joined by a row of links (`McpLinks`) | One header "MCP" with link tabs Clients, Instructions, Prompts, Agent writes; each tab is today's route, and shows only when its access allows; the trail is Administration › MCP › {tab}; the intro of the page is the subtitle | The four are one subject; several lists of one subject are link tabs. They are routes, not a query, because each page exists today with its own address and access |
| B2 | Clients, Instructions and Prompts in the sidebar; Agent writes only through the links | The same three entries, and Agent writes still has none | The sidebar lists what each permission reaches; one "MCP" entry is left open |
| B3 | A user who reaches one MCP page sees no links | No tabs, a plain header with the page's title (`mcp-states.html#writes-only`) | One tab is no choice |
| B4 | The links had no counts | The tabs have none | A count would need an extra read for each tab |
| B5 | The register form is a card under the list | "Register a client" in the page header opens a dialog with today's fields and help; the result is a dialog with the client id | A short form is a dialog |
| B6 | Waiting clients are rows like any other | An info alert over the table: "{0} clients wait for approval." | Approval is what the page is visited for |
| B7 | Every row action is a button in the row | Approve… stays a button on a waiting row; the others are in a menu: Reject…, Change the role…, Revoke…, Remove… | One primary action a row; labels that ask end with "…" |
| B8 | Approve opens a dialog with a role | The same; Approve is off until a role is chosen | Save is off until something changes |
| B9 **Costly** | Change the role in a plain dialog | A danger dialog with today's text, which says that every token and consent of the client ends | It cannot be undone |
| B10 | Reject, Revoke, Remove in plain confirmations; Cancel answered "Nothing was changed." | Danger dialogs with today's texts; Cancel says nothing | The rule for confirmations |
| B11 | Gone and changed meanwhile were lines under the table | A warning alert in the card, with today's texts | A refusal shows where it happens |
| B12 | The service accounts note stood over the list | It is the footer of the card | It answers a question the list raises, after it |
| B13 | "Registration policy and limits" a link | A secondary button of the header, only with `settings.mcp.manage` on the instance | It is an action of the page |
| B14 **Costly** | Instructions: the guidelines card, then an inline editor for each type, each with Save and Remove | One table "What agents are told": the guidelines first, then each type, its text cut to a line, Changed, and a menu with Change… and Remove…; writing and changing are dialogs with a counter | A page of many open editors has many Save buttons; a table reads at a glance |
| B15 | Adding: a select of unwritten types and an editor in the page | "Write instructions" in the header opens a dialog with the type and the text; unwritten guidelines show "Write…" in their row | A short form is a dialog |
| B16 | A type out of the schema shows a sentence over its editor | A badge "Not in the schema" and today's sentence in the row; the menu has only Remove… | The same fact, in its row |
| B17 | "Saved." | "The instructions of {0} are saved." as a toast | A toast names what it is about |
| B18 **Costly** | Prompts: the form is a card under the list | A large drawer: name, title, description, the arguments in a card, the template; the list stays in view | The form is long; a drawer keeps the list as context and is full width at 320 |
| B19 | "Discard the changes" button in the form | Cancel in the drawer; closing with changes asks "Discard the changes?" | One way to leave, which asks only when it loses something |
| B20 | A refusal of a prompt is a line over the form | A summary alert with links to the fields, and today's error at each field | As the entry editor |
| B21 | Agent writes: Previous, "Page {0} of {1}", Next | The library's pagination, "Page {0} of {1}" as its range | As every list |
| B22 **Costly** | AI usage: four inputs in a row, a sentence of totals, two plain tables | A filter card, three stat tiles (Calls, Prompt tokens, Completion tokens), the two tables as cards | The totals are what is read first |
| B23 | The truncation note is a paragraph | An info alert in the card "By principal and action" | It belongs to that table |
| B24 **Costly** | The suggestion dialog is titled with the action and shows only the suggestion | Titled "{action}: {field}", it shows "Now" over "Suggested" | Accepting replaces the text; the editor sees what is replaced |
| B25 | Refusals and failures show the problem title and detail | The same, as an alert in the dialog, with "The field is unchanged."; over the budget, "See the AI usage" with `ai.usage.read` | A refusal shows where it happens; the link says where to look |
| B26 | The menus of S3 read "Rewrite", "Shorten" … | "Rewrite…", "Shorten…" …, since each opens the dialog before anything changes | A label whose action asks first ends with "…"; `entry.html` keeps S3's labels until the build |
| B27 | The latest uploads widget showed the name only | A thumbnail, or an icon for a file that is not an image or is private, the name, and "type · size"; no time | The read has no upload time; the S1 drawing showed one |
| B28 | The media cell drew the first image's thumbnail and "+{0} more" | The same, as a badge, and an icon for a private or non-image file | As the widget |
| B29 **Costly** | The starter's notes are a list with no way to add one; its settings save is on at all times and answers with a line | "Add a note" in the page header opens a dialog over today's `POST`; the notes are a table of the text and when it was added; Save is off until the value changes, and "The settings are saved." is a toast | The template is the example every plugin copies, so it shows the patterns of the admin; the endpoints are today's |

### The plugin template

The build changes views only, so neither the starter template nor the sample plugin gains API. The mockups show exactly what each has today.

- **The starter template** (`plugin-starter.html`, `plugin-starter-settings.html`) is the example a plugin author copies. Decided on 6 December 2026: its page gains "Add a note" as B29 draws it, over the `POST` its server already has, which does not change. It is a page that lists the site's notes in the order they were added, with loading, none and a failure that shows the server's detail or title; adding a note (1 to 500 characters), refused with today's 409 "Too many notes" when the site holds its most, the validation problem "A note has 1 to 500 characters." when the text is empty or too long, 503 "Notes busy" when the lock is held; a settings page with "Most notes a site keeps" (a whole number from 1 to 10000, checked on both sides, saved with its version); a small widget whose count links to the page and whose failure stays inside the tile.
- **The sample plugin** (`plugin-list.html`, `plugin-record.html`, `plugin-settings.html`, `plugin-parts.html`) is a test fixture of the admin's contribution points, not a model to copy. Its pages show only what its components hold: the count of approvals, the id of a review and when it was written in the user's time zone, a settings card with the word "Moderation", "New review" for a user with `reviews.notes.create`, a widget with its icon, a cell and an editor that print the value, a bulk action that asks first, and a field action (the entry action it had then is out of the contract since #3610). Nothing on them is searched, paged, edited, saved or deleted, because nothing behind them does it.
- The two do not map one to one: the starter has a list and settings, the sample has records, a field type and actions. Together they show every part a plugin can bring.

### Icon names

The doc comments of `AdminActions.Icon` and of the menu item's `Icon` in `FluentCMS.Admin.Abstractions` say "one of the names of the wrapped component set". Today the manifests use names of three sets: `comment` and `edit` (not Lucide), `document` (Fluent), `settings` and `image` (Lucide).

On the branch, `ShellNavigation.IconOf` gives fixed icons to Collections (FileText), Singletons (File), Administration (Shield) and Settings (Settings), and calls `Named` only for the items of Content and Media, falling back to FileText, or Image in Media. `Named` takes a member's name in PascalCase or in kebab case (it drops hyphens and compares in upper case) and knows sixteen members. The field action menu calls `Named` too and falls back to Sparkles; the icons of entry and bulk actions are not read.

Decided in the build (#3880): a plugin names an icon by a member of `FlIcons`, in PascalCase (`MessageSquare`) or kebab case (`message-square`), and the doc comments of `AdminActions.Icon`, of the menu item's `Icon` and of the manifest's `icon` say so with an example. `Named` finds every member of `FlIcons` by its name, case ignored and hyphens dropped. `IconOf` calls it for every section and falls back to the section's own icon (FileText, File, FileText for Content, Image, Shield, Settings), and the groups Administration and Settings keep theirs. The bulk actions of a half read `Icon` through `Named` and show none for a name the library does not have; the field actions fall back to Sparkles. A half has no entry actions since #3610, wave 3. The manifests of the sample and the template are fixed: `comment` to `message-square`, `edit` to `pencil`, `document` to `file-text`. Not the admin's own names: a second vocabulary would need a table of its own and would hide which icon a plugin gets.

### Stand-ins of S5

1. **`.admin-suggestion`** in `design.css`: the text now and the suggested text as quoted blocks in the dialog of an AI action. The library has no block of quoted text, and a read-only text area scrolls and reads as a field. Proposed issue: *"A quoted text block: a bordered, muted box that keeps line breaks, with a quiet variant."*
2. **A label over a block that is not a field** ("Now", "Suggested") is a `p.fl-field__label`. Works; listed so that the build gives it one part.
3. **The list of latest uploads** is a list of clusters with a small thumbnail; the library's timeline draws a marker, not a picture.
4. **The icons added** by hand from Lucide: `star`, `message-square`, `circle-stop`, `pencil`, `ban`, `user-round-check`. Check each against `FlIcons` in the build.

### New texts of S5

- MCP: "MCP" as the page title, "Clients", "Instructions", "Prompts" as tab labels, "{0} clients wait for approval.", "Role deleted", "Approve…", "Reject…", "Change the role…", "Revoke…", "Remove…", "Change…", "Write…", "Delete…", "What agents are told", "Instructions for", "Text", "Not written.", "Not in the schema", "Write instructions", "Change the instructions of {0}", "The instructions of {0} are saved.", "No argument.", "Discard the changes?", "The changes to the prompt {0} are not saved, and are lost.".
- AI: "The calls to the AI provider in this site, and the tokens they used.", "From and To are days in UTC, as the daily budget counts them." (in place of today's help), "Calls", "Prompt tokens", "Completion tokens" as tiles, "Clear filters", "{action}: {field}", "Now", "Suggested", "In {0}", "The field is unchanged.", "See the AI usage", "Accept saves the alt text on the asset, in every entry that uses it.", "Suggest", "Translate".
- Starter: "Add a note", "Add the note", "Note", "1 to 500 characters.", "Added", "The note is added.", "The note could not be added." (a refusal without a detail), "Cancel", "Loading the settings…".
- Sample: "Approved", "Id", "Written", "New review", "The sample's settings page has no setting yet.".

### Left open

- **One "MCP" entry in the sidebar** in place of three, now that the pages are tabs (B2).
- **The upload time of an asset.** The media read has `UpdatedAt` and no creation time, so the widget shows none and its order is the server's. A creation time in the read would let it say "25 min ago" as S1 drew.
- **The dialog title "{action}: {field}"** is new; whether the field is named by the form's label or the schema name is left to the build. Decided on 7 December 2026: the form's label of the field the action runs on, as built; the SEO example of `ai-suggestion.html` names the field (Title), not the type.
- **The starter's failed settings read** says "The settings could not be saved." today, since the page uses one text for both; a text of its own for the read would be a change of the template.
- The frame of the new pages is `records-users.html` as it stood on 6 December 2026; the Content section with "Reviews" or "Notes" exists only in the plugin pages.
- `ai-suggestion.html` is a cut of `entry.html`; the build changes the menus of `entry.html` as B26 says.

## The screens of the workflows half

The admin half of the workflows plugin (issue #4219, part of #4222), drawn on 22 December 2026 and revised on 23 December after a second review, for the maintainer's approval. It stands on the server side of [decision record 0014](../../docs/decisions/0014-approval-workflows.md) as it is in `src/plugins/FluentCMS.Plugins.Workflows`. Nothing of it exists in the admin yet, so every screen and every text is new. The screens show only what the plugin's API answers today, with two exceptions that are named where they are drawn: the place of the review panel, which asks a small change of the editor, and the workflows that no type uses, which the read of the workflows leaves out. Both are under [Left open in the workflows half](#left-open-in-the-workflows-half).

| File | Route | What it shows |
| --- | --- | --- |
| `workflows-entry.html` | `content/{type}/{id}` | The panel "Review", first in the side column of an entry, for who decides: in review and the caller's, in review with nobody assigned, assigned to somebody else, four eyes with and without an assignee, approved, an agent's draft, unsaved changes; the steps Approve and Reject with comment and assignees, the list of assignable people, a comment missing, a failed request; "Change" of the assignees; the whole history |
| `workflows-entry-author.html` | `content/{type}/{id}` | The same panel for an author who may not publish: not sent yet, in review with one assignee, with none and with two, sent back, edited after the approval, approved, approved and published; Submit with its search of people, nobody found, more than fifty, an assignee refused |
| `workflows-entry-states.html` | `content/{type}/{id}` | A type that uses no workflow (no panel); loading, failed; a step refused because the draft changed (FCMS1824), because somebody decided first (FCMS1823), because two moves met (FCMS1828); a workflow the host does not have (FCMS1829) |
| `workflows-entry-place.html`, `workflows-entry-place-author.html` | `content/{type}/{id}` | Where the editor puts the panel, for the maintainer's choice: after "Status and schedule" as the contract says today, and first in the side column with the whole panel before the form on a narrow screen. For a reviewer whose decision waits, and for an author whose entry was sent back |
| `workflows-queue.html` | `workflows` | The queue with its filters, filtered to the caller, every page loaded, a page that failed, a page that held no row; the notifications, all read, the caller's email off, the toast of "Mark all as read" |
| `workflows-queue-states.html` | `workflows` | Nothing waits, no row so far with more to look at, no match, loading, failed, no type with a workflow, a user with no step; no notification, none so far with older ones left, notifications loading and failed |
| `workflows-widget.html` | the home page | The widget "My reviews" small, medium and wide; nothing assigned, more than a page, nothing so far with more to look at, loading, failed |
| `workflows-settings.html` | `settings/workflows` | The workflow of each type for the site and for the instance, the email of reviews, the workflows of the host read only; own values changed, an unknown workflow, a save refused, no workflow defined, loading, failed, the reset, the toast |
| `workflows-narrow.html` | | The screens at 390 |

### Sample data of the workflows half

- The site Northwind Journal with the locales EN, FR and DE. Two workflows in the code of the host: Editorial review (`editorial`: Draft, In review, Approved; Submit, Approve with four eyes, Reject with a required comment; a draft an agent saves enters In review) on Article and Page, and Legal review (`legal`: Draft, Editorial check, Legal check, Cleared; `submit`, `pass-on`, `return`, `clear`, `send-back`) on no type. The instance adds Event to Editorial review.
- The entry is the article "What's new in the spring release" in English. In the reviewer's file its version 12 was approved and published, an agent (the client `mcp_7f3a9c2e41b8`) saved version 13, which entered In review, and Jonas Weber saved version 14 and moved it to In review ten minutes ago. In the author's file it is a first draft at version 3.
- Elena Marsh is an administrator who may approve, reject, submit, publish and bypass. Jonas Weber is an author: he may save and submit, and has no publish. Ada Lindqvist, Marco Rossi, Claire Dubois and Priya Nair take part; `lucia.moreno@northwind.example` is a user without a display name, as the API names such a user.
- The frame of a states file is one user's in every state.

### What feeds the workflows half

Every call is under `/api/management/v1/workflows`, with the site and the locale of the shell.

- The workflows: `GET` of the workflows, once per site and kept by the half; the queue page and the widget read them again when they open, since another administrator may have changed the settings. It gives each workflow a type of the site uses: its stages with `requiredForPublish`, its transitions with `commentRequired`, `fourEyes` and `allowAgents`, the stage of `onEdit`, and its types. The panel, the queue, the notifications and the settings all name stages and steps from it.
- The panel: `GET entries/{type}/{id}` (the workflow, the stage, `stale`, who moved the entry there and when, the assignees, the transitions the caller may take now, the newest 100 moves), read again when `Version` changes, after a step, and after a refusal. A step is `POST entries/{type}/{id}/transitions/{transition}` with the version the form holds, the comment and the assignees, and the panel raises `Changed` after it. "Change" is `PUT entries/{type}/{id}/assignees`, shown to a caller with `workflows.{workflow}.assign`. The list of people is `GET entries/{type}/{id}/assignable` with `transition` and `search`; it answers at most fifty by name and says whether there are more.
- The notice of the closed gate, the disabled Publish and "Publish without review" are core's (`publishGate` of the entry's read) and are drawn as the editor has them. The panel reads nothing of the gate; whether the caller may publish it asks `IAdminAccess`.
- The queue: `GET queue` with `stage`, `type`, `assignee` (`me`, `none` or a user's id), `locale`, `pageSize` and `cursor`. A page may hold fewer rows than asked, or none, and still have a next cursor, so "Load more" follows the cursor and never the count (W31).
- The notifications: `GET notifications` by cursor, `POST notifications/read` with ids or with all, `GET` and `PUT me/preferences` for the email switch. An item holds its kind, the type, the id, the locale and the label of the entry, the times it was made and read, and, when it tells of a move, the transition, the stages it joined and who took it. Nothing else is shown.
- The widget: `GET queue?assignee=me` for its rows and `GET queue?assignee=none` for the line about entries nobody has. It draws nothing for a user none of whose roles holds a step.
- The settings: `GET` and `PUT settings/workflows` for the site and for the instance with the version of the read (`types`: the name of a workflow or `none` for a type, a type left out to inherit; `email`: left out to inherit), and the workflows for the read-only cards. The page needs `settings.workflows.manage`; the queue and the panel need no permission of their own, since the transitions decide what a caller sees.
- Nothing polls (decision 16). The panel reads as said above. The queue page reads the first page of both tabs when it is opened and when the window comes back into view; rows that "Load more" added are dropped by that read, and the list stands at its start again. The count on the tab "Notifications" is the unread among the loaded ones, with "+" while a cursor is left and the oldest loaded one is unread.

## Decided in the workflows half

The points are named W1 to W36. W1, W2, W4, W7, W12, W14, W16, W19, W21, W23, W27 and W28 were changed by the second review, and W29 to W36 were added by it.

| # | Decided | Why |
| --- | --- | --- |
| W1 | The panel is a card "Review" with the stage as a badge beside its title. It is drawn as the first card of the side column, over "Status and schedule", which is a proposal to the editor: the contract puts a panel after that card today. The card is the same in either place, and the place is the maintainer's choice (Left open). | In today's place the decision of a reviewer starts below the first screen at every desktop size measured, and 2,000 pixels down on a phone. The review is the reason a reviewer opens the entry. |
| W2 | The first line of the panel is a sentence about the caller, not the name of the stage; W29 lists every case. Under it stands the move that brought the entry to its stage, in words with its time ("Jonas Weber moved version 14 to In review, 10 min ago."), and the comment of that move as a quoted block of at most eight lines. | An author wants to know where the entry stands and an editor whether it is theirs; the badge already names the stage. The comment of the last move is the message one person left for the next, so it is read before the buttons. |
| W3 | The steps stand right under that, the forward one as the primary button of the card, each ending in "…" because it opens a dialog. A muted line under them says what a save does ("Saving a change sends the entry back to Draft."). | The decision is the job of the panel; the facts and the history support it. |
| W4 | Nothing about the gate is said twice. The editor's notice says that the draft cannot be published and why, and holds "Publish without review". The panel never repeats that sentence and has no bypass of its own. A caller without Publish gets no notice from the editor, so only for them the panel adds, before the entry is at a stage a publish needs: "It can be published once it is at 'Approved'." With several such stages their names are joined by "or". | The notice is core's and reads the same for every gate; the panel is about the review. |
| W5 | With an unknown workflow (FCMS1829) the editor's notice carries the server's sentence, and the panel says only "The review is not available" with a link to the settings for who may manage them. | The server's sentence already shows twice in the editor (notice and schedule). |
| W6 | A step is taken on a saved version. With unsaved changes the buttons are off and a warning says "Save or discard your changes first", with what saving does when it moves the entry. | The server refuses a step for another version; saying it before is kinder than a refusal after. |
| W7 | Four eyes is an information, not an error: the forbidden step is not offered, an alert says "{Step} needs a second person" with "You wrote this version or moved it to this stage, so somebody else takes that step.", and the other steps stay. The first line then names who the entry waits for. | The caller did nothing wrong, and the server lists the step as not theirs. The alert names the step from the workflow, so it holds for any workflow. |
| W8 | A refusal that changes what the panel shows is told in the panel, not in a toast: after FCMS1824 and FCMS1823 the panel reads the entry again and an alert says what happened over the new stage, with the steps the caller holds there; after FCMS1828 it offers "Try again". A request the server did not answer keeps the dialog open with what was written. | The caller has to see the new state to decide again, and a toast is gone by then. |
| W9 | No toast after a step. The panel's first line changes and is a live region. | The change is in sight, and a toast would say it a second time. |
| W10 | A dialog per step: "{Step} version {n}", a sentence with the entry, its locale and the stages it moves between, the comment, and "Assign to". The comment shows as required where the transition says so, counts to 2,000, and is plain text. | The version in the title is what the approval is for; the sentence is the last check before a move that others are told about. |
| W11 | "Assign to" is a combobox of several people fed by the assignable read, with the search on the server. It is left out when the read answers nobody for the target stage (the last stage of the sample). With more than fifty, the help of the field says that the list has the first fifty. | The server offers only people who may take the entry further, so the field cannot produce a refusal in the usual case. |
| W12 | Under the facts the card shows "Earlier": the two moves before the one of the first line, a comment clipped to four lines. "Review history ({n} moves)" opens a drawer with every move the read holds, the comments in full, the step and the stage each came from, and full dates. The read holds the newest 100; with 100 the link reads "Review history (the newest 100 moves)" and the drawer ends with "Older moves are not shown." | A long history must not push the versions out of the side column, and the newest move is already the first line of the card. |
| W13 | A person's step reads "{Name} moved version {n} to {Stage}" with their avatar. The plugin's own move after an edit reads "{Name} saved version {n}, so the entry went back to {Stage}" with a pencil in place of an avatar. An agent's draft reads "{Agent} saved version {n}, which entered {Stage}" with the agent's avatar, the badge MCP and the client's id. | Three things happen to an entry: somebody decides, a save moves it, an agent's draft enters. A reader must tell them apart without reading a legend. |
| W14 | After an edit the first line is "The review starts again", with who saved which version and, when the version before was at a stage a publish needs, "Version {n} was approved, and an edited draft needs a new review." | The author must learn that the approval is gone before they ask why Publish is closed. |
| W15 | The queue is its own page "Review queue" in the sidebar, under a heading "Content", with two tabs: "Waiting" and "Notifications" with the count of the unread. The line under the title covers both: "Entries that wait for a step you may take, and what you were told about them." | The notifications are about the same entries and are few; a second page would hide them. |
| W16 | A row is the entry (title, type, locale), who it is assigned to, its stage, how long it waits and who moved it there. The stage is plain text. "You" is an accent badge and the only coloured thing of a row; other names are plain, "Nobody" is muted, and "You and Ada Lindqvist" is the badge with the words after it on one baseline. The title and the arrow of a row lead to the entry. The order is the server's: the longest waiting first. | A caller finds theirs without reading. A tinted stage in every row competed with the badge, and nearly every row is at the same stage. |
| W17 | The filters are four menus: "Assigned to" (Anyone, Me, Nobody, and the people seen in the rows), Stage, Type, Locale, with "Clear filters". | They are the four parameters of the read; a text search has no parameter. |
| W18 | The footer has "Load more" and "{n} entries shown, the longest waiting first", never a total. A short page adds its rows and keeps the button; the button goes when the cursor ends. | The read has a cursor and no total. |
| W19 | Below 40rem a row of the queue is a block: the entry first with the arrow at the end of its line, then "Assigned to" and the stage, the wait and who moved it, in two columns with their labels. The tables of the widget do the same. | Five columns do not fit a phone, and a table that scrolls sideways hides who an entry is assigned to. The arrow keeps the way in visible, since the title of a row is a quiet link. |
| W20 | A user with no step sees the page with one sentence that says why it is empty, not an error. Where no type the user can read uses a workflow, the sentence says that instead, with a button to the settings for who may change them. | The menu item cannot depend on the permissions of each workflow or on the settings, so the page may be reached. The reference host has a workflow that no type uses at first. |
| W21 | A notification is one line built from its kind and from nothing the item lacks: assigned ("{Name} moved {Entry} to {Stage} and assigned it to you", or "{Entry} was assigned to you" for an assignment without a move, which has no actor), moved ("{Name} moved {Entry} to {Stage}"), rejected ("{Name} sent {Entry} back to {Stage}"), waiting ("{Entry} waits at {Stage} with nobody assigned"). The second line is the type and the locale, then for a waiting one "moved there by {Name}", or "saved by {Name}" when the item has no transition, which only an agent's draft has; and for a rejected one whose transition requires a comment, "the reason is at the top of its review". Each kind has its icon; an unread one starts with the badge "New" and has an icon button "Mark as read" beside its time. Opening the entry from an unread one marks it read. | The four kinds ask different things of the reader; the icon and the verb say which. A line says nothing about the reader's own part in the entry, since the item does not hold it. |
| W22 | The caller's email switch is a card under the notifications, with the address the mail goes to. It saves on change. | It is the caller's choice about these very messages. |
| W23 | The widget is "My reviews": the entries assigned to the caller, the longest waiting first, with their count in the header, a plain line about entries that wait with nobody assigned, and one link to the queue. Small is the recommended size, first in the side column; medium and wide are tables with the stage as plain text. The count is "20+" when the first page is full. | The home page answers "what is mine today"; the rest of the queue is one click away, and two links to one page side by side read as two places. |
| W24 | The settings page has one select per type in a card "Workflow of each type", with the tabs "This site" and "Instance defaults" as the other settings pages have them. The first option of a select is what the type inherits, by name: "As the instance: Editorial review", "As the code: no workflow". | An inherited value shown by name answers "what happens if I leave it" without a second column. |
| W25 | A global type is shown and off in the site, with the reason. | It takes the instance's value, and leaving it out would look like a missing type. |
| W26 | A change that moves entries says so before the save: a warning names the types that change and what happens to their entries. | The entries of a type that gets another workflow start at its first stage; that is not visible from a select. |
| W27 | The workflows of the host are read-only cards under the settings. A card lists the stages in their order. A stage is its badge, as the panel shows it, with only what the read says of it: "The first stage.", "An edited draft returns here." (the stage of `onEdit`), "An entry is published from here." (`requiredForPublish`). Beside it stand the steps that leave it: the name, the stage it leads to, its rules as badges ("Four eyes", "Comment required", "Open to agents") and its permission; or "No step leaves it." A last row "At any stage" names the permissions to assign and to publish without review. The list puts the steps under their stage on a narrow screen. | An administrator chooses between workflows they did not write, and gives roles the permissions named here. A stage has a name and a flag, so a sentence about what a middle stage "means" would be invented; the steps that leave it say what happens there. |
| W28 | The email of reviews in the settings is a select with the inherited value by name, as the types have it: "As the instance: On", "On", "Off" for a site, and "On", "Off" for the instance, where a value left out is on. Its help says what Off means for the scope, and that each user has their own switch on the queue. | A switch cannot show a value that is inherited, and two settings with one word need to say which one wins. |
| W29 | The first line of the panel, by case. Never moved: "Not sent for review yet". After an edit (`stale`, or the newest move is the plugin's own): "The review starts again". At the first stage or the stage of `onEdit`, entered by a step from a later stage: "Sent back by {name}". At a stage a publish needs: "Version {n} is approved", with "Somebody who may publish can publish it now." for a caller without Publish, or "It is the published version." when the status is published. At any other stage, when the caller may take a step: "Waiting for your decision" if the entry is assigned to them, "Waiting for a decision" with "Nobody is assigned, so it is in the queue of everyone who may decide." if to nobody, and "Waiting for {names}" with "You may decide too." if to others. When the caller may take no step there: "Waiting for {name}", "Waiting for {A} and {B}" (three or more: "{A}, {B} and {n} more"), "Waiting for a decision" with the sentence about the queue when nobody is assigned, and under four eyes with nobody assigned "Waiting for a second person". An agent's draft that entered the stage by itself: "An agent's draft waits for a decision". | A plain Submit assigns nobody, so the default path of the default workflow must have a first line too. |
| W30 | For an entry of a type that uses no workflow in the site (FCMS1821) the panel draws nothing: no card and no skeleton. The skeleton shows only for a type that the workflows the half holds name; while that list is not read yet, the panel waits without drawing. The entry is always read, so a workflow the host does not have (FCMS1829) is still told. A read that fails draws the failed card only for a type known to have a workflow. | Most types of a site have no workflow, and a card that flashes on each of their entries would be noise. |
| W31 | A page without a row and with a next cursor is never the end. The first read follows the cursor up to three times under the skeleton. If it still has no row, the queue says "Nothing for you so far" with "Keep looking", the notifications "Nothing to show so far" with "Load older", the widget "Nothing of yours so far" with "Keep looking". "Load more" that brings no row keeps the rows and says "The next part of the queue holds none for you, and there is more of it." The texts of an empty queue ("Nothing waits for you") show only when no cursor is left. | A request looks at 500 states at most, so a caller with few rights in a busy site can get empty pages before their rows. |
| W32 | While the side column stands under the form, the panel says its first line in one row under the header of the entry: "Review", the first line, and an arrow. It moves the focus to the panel. The row is part of the proposal of W1. | On a phone the side column comes after the whole form, so without the row a reviewer would not learn that a decision waits. |
| W33 | A stage badge is neutral for the first stage, green for a stage a publish needs, and blue for every other. | The tone is taken from the read alone, so it holds for a workflow of any host. |
| W34 | The step a caller holds at the stage of a refusal is offered there: after FCMS1824 the administrator of the sample sees "Submit…" at Draft. | The panel shows what the read answers, whoever caused the refusal. |
| W35 | In the queue and the widget the column is "Moved by" in every size. A row whose mover the read does not give (the draft was saved since) shows a dash, read out as "Nobody". | One name for one fact; the read gives nobody for such a row. |
| W36 | The sample search of "Assign to" lists only names that hold what was typed. | A list that shows a name without the typed letters reads as a broken search. |

### Rules of the panel for the build

What the panel derives, since no read says it directly:

- **Four eyes.** The entry's read leaves out a transition the caller may not take, and names in `needsSecondPerson` those that only the four-eyes rule refuses. The alert of W7 shows for one of these, naming that step. A step that is left out for another reason, such as an entry the caller may not update or a grant limited to one site for a global type, is not explained by the alert.
- **Sent back.** The newest move has a transition, its target is the first stage or the stage of `onEdit`, and the target stands before the source in the order of the stages, which is how the server decides that a notification is `rejected`. The name is the actor of that move. A move back to a middle stage reads as any other move there.
- **After an edit.** The entry has an `enteredVersion`, and `stale` is true, or the newest move has no transition and is not an agent's draft. An agent's draft is a move without a transition whose origin is MCP and whose target is not the stage of `onEdit`. When `stale` is true and the history has no move for the save yet, the line under the first reads "The draft was saved since. An edited draft needs a new review." A move without a transition whose actor is the system and whose stage is no longer in the workflow is nobody's save: the line says "The stage '{stage}' is no longer in the workflow, so the entry went back to {stage}, {time}."
- **Who moved it.** `enteredBy` with `enteredAt` and the newest move give the line under the first; the caller reads as "You". With no `enteredBy` the line is left out.
- **Never moved.** `enteredVersion` is null, whatever the history holds. A type that got another workflow, or its former one back, keeps the moves of its entries, and each of these starts at the first stage of the workflow the type has now, where nobody has sent it. The moves then all stand under "Earlier", the newest too, and no comment stands under the first line. The plugin's own move after an edit gives the entry an `enteredVersion`, so it reads as an edit.
- **May publish.** The caller holds the publish permission of the type, as the header of the editor decides its Publish button.
- **The name of a step** is made from the name of its transition, which is lower kebab case: the hyphens become spaces and the first letter a capital (`pass-on` reads "Pass on"). A transition has no display name.
- **"Assigned to"** shows at every stage but one where nobody is assigned and the caller cannot assign. "Change" or "Assign" shows with `mayAssign` of the read.
- **The focus.** After a step, and after "Try again" of the failed panel, the focus goes to the first line of the panel. The row of W32 moves it to the title of the panel. In the queue and the notifications, when the button that was pressed goes, it goes to the link of the entry that was marked as read or of the first entry that was loaded, and to the list where there is none, as after "Mark all as read". On the settings page it goes to the sentence over the types.

### Stand-ins of the workflows half

1. **`.admin-comment`** in `design.css`: the comment of a move, a quoted block that keeps its line breaks, clipped to four lines in the history of the card and to eight under the first line. The library has no block of quoted text. It is the same need as `.admin-suggestion`; one issue covers both: *"A quoted text block: a bordered, muted box that keeps line breaks, with a quiet variant and a clipped one."*
2. **`.admin-queue`** in `design.css`: below 40rem the rows of a table become blocks, each cell with its label from `data-label` and the action at the end of the first line. The library's table only scrolls. Proposed issue: *"A table that stacks its rows on a narrow container: each row a block, each cell with its column's label."*
3. **`.admin-panel-lines` and `.admin-panel-line`** in `design.css`: the row of W32, one target with a name, a value and an arrow, shown while the side column is under the form. It is the editor's to draw, not the half's, if the maintainer takes the proposal. The library has a link and a button and no such row.
4. **`.admin-stage` and `.admin-steps`** in `design.css`: a term of the description list with a badge and a line under it, and a list of steps in its value. The description list itself is the library's.
5. **`.admin-notes`** in `design.css`: the time of a line of the timeline with a button beside it. The timeline's time is text alone.
6. **The history and the notifications** are the library's timeline (`fl-timeline`) with a block as the text of an item, which holds the comment. Works; listed so that the build checks it against the component.
7. **The assignees of the panel** are a row of the facts with an avatar and a link-styled button. The library's avatar group has no label for "You".
8. **A workflow is a list of stages**, not a drawing. The library has no stepper, and a workflow is a graph, not a line, so none was drawn.
9. **"The list has the first 50"** is said in the help of the field: the combobox has a status line only for a list with no option.
10. **The icons added** by hand from Lucide: `bell`, `user-check`. Check each against `FlIcons` in the build.
11. **`.mock-frame--phone`, `.mock-narrow-only` and `.mock-wide-only`** in `assets/mockups.css`: a frame of 390 CSS pixels for the narrow page, since the convention of 320 is narrower than this half was asked to be drawn at, and two classes that put the panel in another place on a narrow screen in `workflows-entry-place*.html`. No part of the admin.

A rule of `design.css` was mended on the way: `.admin-wrap-list` lacked its two closing braces, so every rule after it, `.admin-suggestion` among them, was nested inside it and did not apply. The rules of this half stand after it and need the mend. It also changes `ai-suggestion.html`, a slice that was approved as it rendered before: its quoted blocks now draw as its stand-in describes. The maintainer should look at that page once, or move the mend to an issue of its own.

### New texts of the workflows half

Every text of these screens is new. The ones a translation needs first:

- The panel: "Review", the first lines of W29 with their second sentences, "{Name} moved version {n} to {Stage}, {time}.", "Version {n}, from {Stage}, {time}.", "Saving a change sends the entry back to {stage}.", "Saving a change sends the entry back to {stage}, where it needs a new review.", "It can be published once it is at '{stage}'.", "Assigned to", "You", "Nobody", "Change", "Assign", "Workflow", "Earlier", "Review history ({n} moves)".
- The alerts: "{Step} needs a second person", "You wrote this version or moved it to this stage, so somebody else takes that step.", "Save or discard your changes first", "A step is taken on a saved version.", "Not approved: the draft changed", "Already decided", "Not approved yet", "The review could not be loaded", "The review is not available".
- The dialogs: "{Step} version {n}", "{title} ({locale}) moves from {stage} to {stage}.", "Comment", "Assign to", "They are told, and the entry shows as theirs in the review queue. Type to search by name.", "The list has the first 50 by name; type to find others.", "Nobody of that name may take this entry further.".
- The queue: "Review queue", "Entries that wait for a step you may take, and what you were told about them.", "Waiting", "Notifications", "Assigned to", "Stage", "Moved by", "Load more", "{n} entries shown, the longest waiting first", "Nothing waits for you", "Nothing for you so far", "Keep looking", "No entry matches these filters", "No step of a review is yours", "There is nothing to review", "Choose workflows".
- The notifications: "Your notifications" over the card, so that its region has another name than the one of the toasts, the sentences of W21, "New", "Mark as read", "Mark all as read", "Load older", "Nothing to show so far", "Send me these by email too".
- The widget: "My reviews", "{n} more wait with nobody assigned.", "Nothing is assigned to you", "Nothing of yours so far", "Open the review queue".
- The settings: "Workflow of each type", "As the instance: {value}", "As the code: {workflow}", "No workflow", "Email about reviews", "This host defines no workflow", "{types} change with this save", and the texts of W27.

### Left open in the workflows half

Two points of this list are settled in the build ([#4219](https://github.com/fluentcms/FluentCMS/issues/4219)). The panel stands where it is proposed, and gives its line with `EntryPanelBase.SummaryChanged`. `GET workflows/definitions` lists every workflow of the host for the settings page, with the types the code gives it and the stage of an agent's draft. One thing differs from the drawings: the widgets of the halves stand on the home page by the name of the plugin, so "My reviews" comes after the uploads of the media plugin and not first in its column.

**The place of the panel.** The contract of an entry panel puts it "between the status and schedule card and the versions" (`ContentForm` draws the status card, the panels, the versions). Measured on `workflows-entry-place.html` with the mockup's bar hidden, the card "Review" of a reviewer starts 850 pixels down in a window of 1280 by 800 and 831 down at 1440 by 900 and 1920 by 950, and "Approve…" stands at 1,058, 1,020 and 1,001: below the first screen each time. At 390 the side column is under the form, so the card starts 1,997 pixels down and "Approve…" 2,185; for the author whose entry was sent back, 1,568 and 1,794. Three ways are drawn, the card being the same in each:

- *Proposed, and drawn in every other file:* the editor draws entry panels over "Status and schedule", and while the side column is under the form each panel may say one line under the header (W32). "Approve…" then stands at 476, 457 and 438 on the three desktops, and on a phone the row is on the first screen at 233, with the card 1,471 down, right after the form. It needs the order of `ContentForm` changed and a way for a panel to give its line, such as a parameter of `EntryPanelBase`.
- *Also drawn* (`workflows-entry-place*.html#before-form`): the same on a desktop, and on a phone the whole panel before the form, with no row. "Approve…" is then at 560 on a phone, and an author scrolls past the card to write. It needs a panel to say where it stands when the columns fold.
- *Today's place* (`workflows-entry-place*.html`): nothing to change in the editor. The half can be built this way first and moved later, since it draws one card.

A panel that says its place would also let the sample's review panel stay where it is.

What the server lacks, each a small addition to the plugin's reads:

- **A display name of a transition.** A stage has one; a step is named from its code.
- **Every workflow of the host, with the types the code gives it.** `GET` of the workflows lists only those a type of the site uses. The settings page is drawn as if it listed all: without them it cannot offer a workflow that no type uses yet, cannot show the card of "Legal review", and cannot say "As the code: …" by name. The stage of an agent's draft is not in the read either; the page does not show it.
- **A count.** The queue and the notifications have no total and no count of the unread, so the tab, the widget and a badge in the sidebar count what is loaded ("20+").
- **The people of the filter.** No read lists who has entries assigned, so "Assigned to" offers the people of the rows loaded.
- **More in a notification.** It has the code of a stage and not the workflow it belongs to, so the half looks the display name up in the workflow of the entry's type. It has no comment, no actor for an assignment without a move, and nothing about the reader's part in the entry (that they submitted it, or were assigned to it), so the lines say none of these; the first pass drew them and they were taken out. The rejected one says where the reason is.
- **The name of an agent's client.** The history has its id.
- **Whether email is sent at all**, in the caller's preferences: the site may have it off, and the host may have no email sender. The caller's switch could then say that it has no effect.
- **A menu item that depends on the transitions of the caller.** Until then W20 holds.

Choices for the maintainer:

- **The place of the panel**, above.
- **The mend of `design.css`** and what it does to `ai-suggestion.html`, under the stand-ins.
- **The size of the widget.** Small is recommended (W23); medium and wide are drawn for the choice.
- **"Review queue" and "My reviews".** The page holds what the caller may act on, the widget what is assigned to them, so they are named differently.
- **The first stage "Draft"** of the sample reads like the status Draft of an entry. The names are the host's; the guide of the plugin could suggest "Writing".
- **The tasks of a stage** are not drawn: the plugin has one built-in kind, and the panel shows the assignees instead.
- **The stylesheet** of this folder was the library's 1.0.0 when the screens were drawn, and is the 1.2.0 the admin pins since issue #3986; no screen looks different.
