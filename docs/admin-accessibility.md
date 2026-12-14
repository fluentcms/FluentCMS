# Accessibility of the admin

The admin targets WCAG 2.2 at level AA (section 4.18 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md#418-accessibility-baseline)). The view layer was rebuilt on [FluentCMS.Components](https://github.com/fluentcms/FluentCMS.Components), and the accessibility gates of the admin before it are not rebuilt ([#3743](https://github.com/fluentcms/FluentCMS/issues/3743)).

## What CI checks

The component tests of the admin (`AccessibilityTests` of `admin/tests/FluentCMS.Admin.Tests`) check, on rendered markup and without a browser, that a change of page moves focus to its heading, that the skip link comes first and names the main region, that an announcement reaches the polite or the assertive live region, and that the admin's focus service gives focus back to what opened a dialog.

## What is not checked

- No axe-core sweep of the views, in any theme or direction.
- No check of the criteria axe-core does not decide: target size, reduced motion, reflow at 320 pixels, and focus hidden under a sticky part.
- No run of the daily loop by the keyboard alone, and no browser case for the ways without dragging (WCAG 2.5.7).

## The screen reader pass

The pass is optional, and it has not been run with a screen reader so far. Its steps were written for the admin before the rebuild; on 14 Dec 2026 the names, roles, states and live regions of steps 1 to 9, 12 to 14, 19 and 21 to 23 were read from Chromium's accessibility tree on the rebuilt admin, without hearing them, and steps 8, 13 and 21 were corrected to it. Of steps 10, 11 and 15 to 17 only the buttons that open them were read, of step 20 nothing, and step 18 needs a preview origin. Where a step still does not match what is on screen, correct the step. Whoever runs it goes through the loop below with either pair of screen reader and browser, hears each step, and fills in the table. What the pass finds is filed as a bug with the label `area:admin`.

### Set-up

| | NVDA with Firefox | VoiceOver with Safari |
| --- | --- | --- |
| System | Windows 11 | macOS, the latest release |
| Screen reader | NVDA, the latest release, default settings | VoiceOver, default settings; the VoiceOver key (VO) is Control with Option |
| Browser | Firefox, the latest release | Safari, the latest release, with *Settings > Advanced > Press Tab to highlight each item on a webpage* on |
| Moving by control | Tab and Shift+Tab; NVDA switches to focus mode in a field on its own | Tab and Shift+Tab; VO with the arrows to read what is between |

Run the reference host in Development with the Blog sample, as the [admin README](../admin/README.md) says (`dotnet run --project src/FluentCMS.Host`, the admin at `https://localhost:5001/admin/`), and make an editor of the built-in role Editor with the host's `user create` command. Put an image file at hand for the upload. Use the keyboard alone: a step that needs the mouse is a finding.

### What to listen for

At each step the screen reader should say the control's **name**, its **role** and its **state** (checked, expanded, pressed, selected, required, invalid), and a result the admin announces should be read **once**, from the shell's polite region for a success and from its assertive region for an error. A screen reader words roles in its own way: NVDA says "edit" where VoiceOver says "text field", and "combo box" where VoiceOver says "pop-up button". A different word for the same role is no finding; a missing name, a wrong role or state, a result read twice or not at all, or focus that lands where nothing is said, is.

### The steps

| Step | Do | Hear |
| --- | --- | --- |
| 1. Sign in | Open the admin; on the hosted page Tab to the fields, type, press Enter | "User name or email, edit", "Password, edit, protected", "Sign in, button"; then the admin's home page |
| 2. Skip link | Press Tab once on the home page, then Enter | "Skip to main content, link"; focus moves to the main content |
| 3. Navigate | Tab to "Article" in the sidebar, press Enter | "Article, link" with "current page" once it is the page; then "Article, heading level 1" |
| 4. Search | Tab to the search box, type a word of a title, press Enter | "Search, search edit"; the table "Article" with its rows, each row's checkbox "Select {title}" |
| 5. Filter | Tab to "Add filter", press Enter; choose Title, "starts with", type a value, Tab to "Apply filter", Enter; then Tab to the filter's button in the toolbar, Enter; Tab to "Remove filter", Enter | "Add a filter, dialog" with focus inside; "Field, combo box", "Condition, combo box", "Value, edit"; back on the list, the button of the filter, with the field and the condition; in its dialog, "Remove filter, button" |
| 6. Open | Tab to a row's title, the link of its first cell, press Enter | The entry's title as "heading level 1" |
| 7. Text | Tab to Title, type | "Title, edit, required", its value; an error, when there is one, read with the field |
| 8. Date and time | Tab to "Published on", type a date and a time in its one field | "Published on, edit", with the time zone |
| 9. Select | Tab to Category, press the arrows | "Category, combo box", each option as it changes |
| 10. Relation | Tab to "Choose an entry", Enter; Tab to a row's radio button, Space; Tab to "Choose", Enter | "Choose an entry: Author, dialog"; "Choose {name}, radio button, not checked", then "checked"; back on "Choose an entry, button", the chosen entry read |
| 11. Image | Tab to "Choose an asset", Enter; type in the search, Enter; Tab to a tile, Enter | The picker as a dialog with its name; each tile by its file name; back on "Choose an asset, button" |
| 12. Rich text | Tab into Body, type; press Alt+F10, the arrows, Enter | "Body, edit, multi line"; "Formatting of Body, toolbar", "Bold, B, toggle button, not pressed"; after Enter, back in the text |
| 13. Blocks | Tab to "Add a block", Enter; arrow to Quote, Enter; with two blocks, Tab to "Actions for {block}" of the second, Enter; arrow to "Move {block} up", Enter | "Add a block, menu button"; focus on the new block's "Actions for Quote 2, menu button", and "Quote 2 added."; after the move, "{block} moved to position 1 of 2." read once, with the block named by its new position |
| 14. Save | Tab to Save, press Enter | "Saved." read once, politely; focus stays on "Save, button" |
| 15. Conflict | Save the same entry in a second tab first, then save here | "Someone saved this entry first, dialog" with its text; "Keep mine, button"; back on Save after it |
| 16. Publish | Tab to Publish, Enter | "Published." read once |
| 17. Schedule | Tab to "Schedule", Enter; choose the action where it is offered, type a date and a time, Tab to Schedule, Enter | "Schedule a publish or an unpublish, dialog"; "Action, combo box" for a user who may also unpublish, "Date, edit, required", "Time, edit, required", the time zone; "Publish scheduled for …" read once |
| 18. Preview | Open an entry of a type with a preview template in the preview settings; Tab to Preview, Enter; Tab to Width, choose Tablet | Focus on the preview pane, read with its name; "Width, combo box" |
| 19. Bulk | On the list, Tab to "Select all rows on this page", Space; Tab to Publish in the selection's toolbar, Enter; confirm | "Select all rows on this page, checkbox"; "{n} selected."; "Publish, button"; the confirmation dialog with Cancel focused first; the progress "{n} of {total} done, {failed} failed." and the result "Done: {n} succeeded, {failed} failed." |
| 20. Upload | Tab to Media in the sidebar, Enter; Tab to "Upload files", Space; choose the file | "Upload files, button"; "Uploading", then "1 uploaded." |
| 21. Theme | Tab to the user menu, Enter; arrow to "Dark theme", Enter; Escape | "{your name}, {your role}. Open the user menu, menu button, collapsed"; "System theme, radio menu item, checked"; "Dark theme, radio menu item, checked" after Enter; back on the menu button, and the theme stays dark |
| 22. Drawer | Open `webhooks` under the admin's address; Tab to "New webhook", Enter; Tab to the drawer's close button, Enter | The drawer as a dialog named "New webhook", focus inside it; focus back on "New webhook, button" |
| 23. Sign out | Open the user menu, arrow to "Sign out", Enter; on the hosted page Tab to "Sign out", Enter | "Sign out, menu item"; the hosted page asks; then its sign-in page |

A speech recognition user, such as Voice Control on macOS, may also check step 12: "Click Heading 1" and "Click H1" both reach the toolbar's button, since the letters it shows are in its name.

### The result

Copy this table into an issue with the label `area:admin`, with the versions used and the date. Write **pass**, or **fail** with the number of the bug filed; leave a step that was not run as **not run**, with the reason.

Versions: NVDA … with Firefox …; VoiceOver of macOS … with Safari …. Date: ….

| Step | NVDA with Firefox | VoiceOver with Safari | Notes |
| --- | --- | --- | --- |
| 1. Sign in | not run | not run | |
| 2. Skip link | not run | not run | |
| 3. Navigate | not run | not run | |
| 4. Search | not run | not run | |
| 5. Filter | not run | not run | |
| 6. Open | not run | not run | |
| 7. Text | not run | not run | |
| 8. Date and time | not run | not run | |
| 9. Select | not run | not run | |
| 10. Relation | not run | not run | |
| 11. Image | not run | not run | |
| 12. Rich text | not run | not run | |
| 13. Blocks | not run | not run | |
| 14. Save | not run | not run | |
| 15. Conflict | not run | not run | |
| 16. Publish | not run | not run | |
| 17. Schedule | not run | not run | |
| 18. Preview | not run | not run | |
| 19. Bulk | not run | not run | |
| 20. Upload | not run | not run | |
| 21. Theme | not run | not run | |
| 22. Drawer | not run | not run | |
| 23. Sign out | not run | not run | |
