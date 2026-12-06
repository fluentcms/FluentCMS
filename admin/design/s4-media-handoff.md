# Hand-off of the media mockups of slice S4

For the lane that owns `README.md`, `index.html` and `design.css`. Each
section is ready to paste. `design-s4-media.css` is linked after `design.css`
in every `media-*.html` and folds into `design.css` with the slice.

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

## Decided in slice S4, media

Each line: what the mockup does, what today's admin does, and why.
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
  and a menu "Rename folder, Move folder, Delete folder" in its header.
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
- **Costly.** "Move" in the selection bar opens a small dialog for the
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
  at 320. Its actions are a row at its top: Download, Move, Replace the
  file, Delete. Today: the actions are steps inside the panel, under the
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

### Rules of `design-s4-media.css`

`.admin-media` and its parts (the layout, the fold, the tiles, the status
line, the drop place), `.admin-media-picker` and `.admin-media-picker__chosen`, `.admin-media-panel`,
`.admin-media__quiet`, `.admin-media__mark`, `.admin-media__entries`,
`.admin-media__skeleton`, `.admin-thumb--s`, `.admin-focal` and
`.admin-focal__sliders`, `.admin-media-details`, `.admin-media-row--open`,
`.admin-preset__size`. All read the library's tokens and use logical
properties; the focal point alone is left to right in a right-to-left page,
since it is counted from the left of the picture.

### Could not be settled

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

## Entries for `index.html`

A group "Media", in the format of the other groups:

```html
<li><a class="fl-link" href="media.html">media.html</a><span><code>media</code></span><span>The library: the folders, the open folder, search, Type, Tag, the files as tiles.</span></li>
<li><a class="fl-link" href="media.html#delete-folder-dialog">media.html#delete-folder-dialog</a><span><code>media</code></span><span>Deleting a folder, and the refusal of one that is not empty.</span></li>
<li><a class="fl-link" href="media.html#new-folder-taken-dialog">media.html#new-folder-taken-dialog</a><span><code>media</code></span><span>A new folder whose name is taken.</span></li>
<li><a class="fl-link" href="media.html#move-folder-dialog">media.html#move-folder-dialog</a><span><code>media</code></span><span>Moving a folder.</span></li>
<li><a class="fl-link" href="media.html#rename-folder-taken-dialog">media.html#rename-folder-taken-dialog</a><span><code>media</code></span><span>A rename to a name that is taken.</span></li>
<li><a class="fl-link" href="media.html#rename-folder-gone-dialog">media.html#rename-folder-gone-dialog</a><span><code>media</code></span><span>A rename of a folder that is gone.</span></li>
<li><a class="fl-link" href="media.html#move-folder-cycle-dialog">media.html#move-folder-cycle-dialog</a><span><code>media</code></span><span>A folder moved into itself.</span></li>
<li><a class="fl-link" href="media.html#move-folder-forbidden-dialog">media.html#move-folder-forbidden-dialog</a><span><code>media</code></span><span>A folder change the user may not make.</span></li>
<li><a class="fl-link" href="media.html#new-folder-failed-dialog">media.html#new-folder-failed-dialog</a><span><code>media</code></span><span>A folder change that failed.</span></li>
<li><a class="fl-link" href="media-list.html">media-list.html</a><span><code>media</code></span><span>The files as a table, with a search and two filters applied.</span></li>
<li><a class="fl-link" href="media-selection.html">media-selection.html</a><span><code>media</code></span><span>Files selected: the bar and “Move”.</span></li>
<li><a class="fl-link" href="media-selection.html#move-choose-dialog">media-selection.html#move-choose-dialog</a><span><code>media</code></span><span>The move of the selected files, no folder chosen yet: “Move” is off.</span></li>
<li><a class="fl-link" href="media-selection.html#move-dialog">media-selection.html#move-dialog</a><span><code>media</code></span><span>The move of the selected files, the folder chosen.</span></li>
<li><a class="fl-link" href="media-selection.html#move-progress">media-selection.html#move-progress</a><span><code>media</code></span><span>The move running.</span></li>
<li><a class="fl-link" href="media-selection.html#move-done">media-selection.html#move-done</a><span><code>media</code></span><span>The result of a move, file by file, two failed.</span></li>
<li><a class="fl-link" href="media-upload.html#queue">media-upload.html#queue</a><span><code>media</code></span><span>An upload: each file waiting, uploading, done, refused or failed, with its reason.</span></li>
<li><a class="fl-link" href="media-upload.html#finished">media-upload.html#finished</a><span><code>media</code></span><span>The upload finished: “Clear finished”.</span></li>
<li><a class="fl-link" href="media-upload.html#drop">media-upload.html#drop</a><span><code>media</code></span><span>Files held over the page.</span></li>
<li><a class="fl-link" href="media-upload.html#pasted">media-upload.html#pasted</a><span><code>media</code></span><span>A pasted image.</span></li>
<li><a class="fl-link" href="media-states.html#loading">media-states.html#loading</a><span><code>media</code></span><span>The files are being read.</span></li>
<li><a class="fl-link" href="media-states.html#empty-library">media-states.html#empty-library</a><span><code>media</code></span><span>A library with no file and no folder.</span></li>
<li><a class="fl-link" href="media-states.html#empty-folder">media-states.html#empty-folder</a><span><code>media</code></span><span>An empty folder.</span></li>
<li><a class="fl-link" href="media-states.html#no-match">media-states.html#no-match</a><span><code>media</code></span><span>No file matches the search and the filters.</span></li>
<li><a class="fl-link" href="media-states.html#failed">media-states.html#failed</a><span><code>media</code></span><span>The read failed.</span></li>
<li><a class="fl-link" href="media-states.html#folder-gone">media-states.html#folder-gone</a><span><code>media</code></span><span>The folder of the address no longer exists.</span></li>
<li><a class="fl-link" href="media-states.html#no-access">media-states.html#no-access</a><span><code>media</code></span><span>A folder the user may not see.</span></li>
<li><a class="fl-link" href="media-states.html#folders-failed">media-states.html#folders-failed</a><span><code>media</code></span><span>The folders could not be read; the files could.</span></li>
<li><a class="fl-link" href="media-read-only.html">media-read-only.html</a><span><code>media</code></span><span>The library for a user who may only read.</span></li>
<li><a class="fl-link" href="media-read-only.html#asset-panel">media-read-only.html#asset-panel</a><span><code>media</code></span><span>The panel of a file, read-only.</span></li>
<li><a class="fl-link" href="media-access.html#upload-only">media-access.html#upload-only</a><span><code>media</code></span><span>A user who may upload and not change: no check boxes.</span></li>
<li><a class="fl-link" href="media-access.html#upload-only-panel">media-access.html#upload-only-panel</a><span><code>media</code></span><span>The panel for that user: Download alone.</span></li>
<li><a class="fl-link" href="media-access.html#no-delete">media-access.html#no-delete</a><span><code>media</code></span><span>A user who may change and not delete.</span></li>
<li><a class="fl-link" href="media-access.html#no-delete-panel">media-access.html#no-delete-panel</a><span><code>media</code></span><span>The panel for that user: Move and Replace, no Delete.</span></li>
<li><a class="fl-link" href="media-asset.html#asset-panel">media-asset.html#asset-panel</a><span><code>media</code></span><span>The panel of an image: focal point, alt text, details, facts, “Used in”, actions.</span></li>
<li><a class="fl-link" href="media-asset.html#asset-panel-move-dialog">media-asset.html#asset-panel-move-dialog</a><span><code>media</code></span><span>Moving a file.</span></li>
<li><a class="fl-link" href="media-asset.html#asset-panel-replace-dialog">media-asset.html#asset-panel-replace-dialog</a><span><code>media</code></span><span>Replacing the file: the entries that use it, and the new file to choose.</span></li>
<li><a class="fl-link" href="media-asset.html#asset-panel-replace-chosen-dialog">media-asset.html#asset-panel-replace-chosen-dialog</a><span><code>media</code></span><span>Replacing the file, the new one chosen.</span></li>
<li><a class="fl-link" href="media-asset.html#asset-panel-delete-dialog">media-asset.html#asset-panel-delete-dialog</a><span><code>media</code></span><span>Deleting a file that entries use.</span></li>
<li><a class="fl-link" href="media-asset-states.html#loading-panel">media-asset-states.html#loading-panel</a><span><code>media</code></span><span>The panel loading.</span></li>
<li><a class="fl-link" href="media-asset-states.html#failed-panel">media-asset-states.html#failed-panel</a><span><code>media</code></span><span>The file could not be read.</span></li>
<li><a class="fl-link" href="media-asset-states.html#gone-panel">media-asset-states.html#gone-panel</a><span><code>media</code></span><span>The file was deleted elsewhere.</span></li>
<li><a class="fl-link" href="media-asset-states.html#unsaved-panel">media-asset-states.html#unsaved-panel</a><span><code>media</code></span><span>Details changed and not saved.</span></li>
<li><a class="fl-link" href="media-asset-states.html#unsaved-panel-leave-dialog">media-asset-states.html#unsaved-panel-leave-dialog</a><span><code>media</code></span><span>Closing the panel with unsaved changes.</span></li>
<li><a class="fl-link" href="media-asset-states.html#unsaved-panel-locale-dialog">media-asset-states.html#unsaved-panel-locale-dialog</a><span><code>media</code></span><span>Switching the locale with unsaved changes.</span></li>
<li><a class="fl-link" href="media-asset-states.html#conflict-panel">media-asset-states.html#conflict-panel</a><span><code>media</code></span><span>Changed elsewhere: the notice at the image part and at the form.</span></li>
<li><a class="fl-link" href="media-asset-states.html#refused-panel">media-asset-states.html#refused-panel</a><span><code>media</code></span><span>A save the server refused.</span></li>
<li><a class="fl-link" href="media-asset-states.html#french-panel">media-asset-states.html#french-panel</a><span><code>media</code></span><span>Another locale with no alt text or caption yet; “Used in” being read.</span></li>
<li><a class="fl-link" href="media-asset-states.html#french-panel-delete-reading-dialog">media-asset-states.html#french-panel-delete-reading-dialog</a><span><code>media</code></span><span>Deleting while “Used in” is read.</span></li>
<li><a class="fl-link" href="media-asset-states.html#document-panel">media-asset-states.html#document-panel</a><span><code>media</code></span><span>A private PDF that no entry uses.</span></li>
<li><a class="fl-link" href="media-asset-states.html#document-panel-delete-dialog">media-asset-states.html#document-panel-delete-dialog</a><span><code>media</code></span><span>Deleting a file no entry uses.</span></li>
<li><a class="fl-link" href="media-asset-states.html#video-panel">media-asset-states.html#video-panel</a><span><code>media</code></span><span>A video.</span></li>
<li><a class="fl-link" href="media-asset-states.html#video-panel-replace-refused-dialog">media-asset-states.html#video-panel-replace-refused-dialog</a><span><code>media</code></span><span>A new file the server refused.</span></li>
<li><a class="fl-link" href="media-asset-states.html#video-panel-move-refused-dialog">media-asset-states.html#video-panel-move-refused-dialog</a><span><code>media</code></span><span>A move the server refused.</span></li>
<li><a class="fl-link" href="media-asset-states.html#document-panel-delete-refused-dialog">media-asset-states.html#document-panel-delete-refused-dialog</a><span><code>media</code></span><span>A delete refused: entries the user cannot see use the file.</span></li>
<li><a class="fl-link" href="media-asset-states.html#usage-failed-panel">media-asset-states.html#usage-failed-panel</a><span><code>media</code></span><span>“Used in” could not be read.</span></li>
<li><a class="fl-link" href="media-presets.html">media-presets.html</a><span><code>media/presets</code></span><span>The image presets.</span></li>
<li><a class="fl-link" href="media-presets.html#new-preset-dialog">media-presets.html#new-preset-dialog</a><span><code>media/presets</code></span><span>A new preset.</span></li>
<li><a class="fl-link" href="media-presets.html#taken-preset-dialog">media-presets.html#taken-preset-dialog</a><span><code>media/presets</code></span><span>A new preset whose name is taken.</span></li>
<li><a class="fl-link" href="media-presets.html#change-preset-dialog">media-presets.html#change-preset-dialog</a><span><code>media/presets</code></span><span>Changing a preset.</span></li>
<li><a class="fl-link" href="media-presets.html#refused-preset-dialog">media-presets.html#refused-preset-dialog</a><span><code>media/presets</code></span><span>A value the server refused, at its field.</span></li>
<li><a class="fl-link" href="media-presets.html#forbidden-preset-dialog">media-presets.html#forbidden-preset-dialog</a><span><code>media/presets</code></span><span>A save the user may not make.</span></li>
<li><a class="fl-link" href="media-presets.html#delete-preset-refused-dialog">media-presets.html#delete-preset-refused-dialog</a><span><code>media/presets</code></span><span>A delete the server refused.</span></li>
<li><a class="fl-link" href="media-presets.html#delete-preset-dialog">media-presets.html#delete-preset-dialog</a><span><code>media/presets</code></span><span>Deleting a preset.</span></li>
<li><a class="fl-link" href="media-presets.html#loading">media-presets.html#loading</a><span><code>media/presets</code></span><span>The presets are being read.</span></li>
<li><a class="fl-link" href="media-presets.html#empty">media-presets.html#empty</a><span><code>media/presets</code></span><span>No preset yet.</span></li>
<li><a class="fl-link" href="media-presets.html#failed">media-presets.html#failed</a><span><code>media/presets</code></span><span>The read failed.</span></li>
<li><a class="fl-link" href="media-presets.html#no-access">media-presets.html#no-access</a><span><code>media/presets</code></span><span>A user who may not manage the presets: the shell’s “No access”.</span></li>
<li><a class="fl-link" href="media-picker.html#picker-one">media-picker.html#picker-one</a><span><code>content/{type}/{id}</code></span><span>The picker for one image.</span></li>
<li><a class="fl-link" href="media-picker.html#picker-many">media-picker.html#picker-many</a><span><code>content/{type}/{id}</code></span><span>The picker for several images or videos.</span></li>
<li><a class="fl-link" href="media-picker.html#picker-upload">media-picker.html#picker-upload</a><span><code>content/{type}/{id}</code></span><span>An upload inside the picker, with a file the field does not take.</span></li>
<li><a class="fl-link" href="media-picker.html#picker-uploaded">media-picker.html#picker-uploaded</a><span><code>content/{type}/{id}</code></span><span>After the upload: the new files first.</span></li>
<li><a class="fl-link" href="media-picker-states.html#picker-loading">media-picker-states.html#picker-loading</a><span><code>content/{type}/{id}</code></span><span>The picker loading.</span></li>
<li><a class="fl-link" href="media-picker-states.html#picker-empty">media-picker-states.html#picker-empty</a><span><code>content/{type}/{id}</code></span><span>A folder with no file of the accepted type.</span></li>
<li><a class="fl-link" href="media-picker-states.html#picker-no-match">media-picker-states.html#picker-no-match</a><span><code>content/{type}/{id}</code></span><span>No match in the picker.</span></li>
<li><a class="fl-link" href="media-picker-states.html#picker-failed">media-picker-states.html#picker-failed</a><span><code>content/{type}/{id}</code></span><span>The read failed in the picker.</span></li>
<li><a class="fl-link" href="media-picker-states.html#picker-folders-failed">media-picker-states.html#picker-folders-failed</a><span><code>content/{type}/{id}</code></span><span>The folders could not be read in the picker.</span></li>
<li><a class="fl-link" href="media-picker-states.html#picker-choose-failed">media-picker-states.html#picker-choose-failed</a><span><code>content/{type}/{id}</code></span><span>The chosen assets could not be read; the dialog stays open.</span></li>
<li><a class="fl-link" href="media-field.html#closed">media-field.html#closed</a><span><code>content/{type}/{id}</code></span><span>The media fields of an entry, “Details” on each image.</span></li>
<li><a class="fl-link" href="media-field.html#open">media-field.html#open</a><span><code>content/{type}/{id}</code></span><span>The details of a chosen image: alt text and focal point at the field.</span></li>
<li><a class="fl-link" href="media-field.html#conflict">media-field.html#conflict</a><span><code>content/{type}/{id}</code></span><span>The details changed elsewhere.</span></li>
<li><a class="fl-link" href="media-field.html#read-only">media-field.html#read-only</a><span><code>content/{type}/{id}</code></span><span>The details for a user who may not change the file.</span></li>
<li><a class="fl-link" href="media-field.html#none">media-field.html#none</a><span><code>content/{type}/{id}</code></span><span>No asset chosen, the picker that could not be opened, and a chosen file that cannot be read.</span></li>
<li><a class="fl-link" href="media-narrow.html">media-narrow.html</a><span><code>—</code></span><span>The media screens at 320 and at 768.</span></li>
```

## Stand-ins and proposed library issues

Stand-ins in the mockups, each with what the build should use:

| Stand-in | Where | In the build |
| --- | --- | --- |
| "Upload files" is a plain button; nothing opens the file chooser | `media*.html`, `media-picker.html` | The library's drop zone has no trigger that is a button alone: issue 1 below. Until then, a hidden file input the button opens. |
| The sliders of the focal point are the browser's `input type="range"` with `accent-color` | the panel, the field | Issue 2 below, or keep the native control. |
| The folded tree is a `details` with the library's disclosure classes holding a second copy of the tree | `media*.html` narrow, the picker | One tree, in `FlDisclosure` or under a button with a region; the admin's own. |
| "Loading…" is a cluster with a spinning icon | the panel, "Used in", the delete dialog | The inline busy part of the library (issue 230 of the other lane). |
| A line of plain text in a card is a `div.admin-media__quiet` | the panel, the field, the picker | The card paragraph the other lane proposed (`.admin-text`). |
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

## New texts of the media screens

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

## Changes wanted in existing mockups

- `entry.html`, the field "Cover": add the "Details" button to the row of
  the chosen image, before "Remove", as `media-field.html#closed` has it:
  `<button class="fl-button fl-button--subtle fl-button--s" type="button"
  aria-expanded="false" aria-controls="cover-details">Details<span
  class="fl-visually-hidden"> of spring-release-hero.jpg: alt text and focal
  point</span></button>`, and point "Choose an asset" at
  `media-picker.html#picker-one`.
- Every page with the frame: the navigation links "Media" and "Image
  presets" have `href="#"`; point them at `media.html` and
  `media-presets.html`.
- `README.md`, "What is in the folder": name `design-s4-media.css` until it
  is folded into `design.css`, and `s4-media-handoff.md` until it is pasted.
- `design.css`: when folding, `.admin-media__quiet` can give way to the
  `.admin-text` rule of the other lane of S4.
