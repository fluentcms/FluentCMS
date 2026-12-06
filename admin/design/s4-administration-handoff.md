# Slice S4, administration: hand-off

Ready to paste: parts 1 and 2 go into `README.md`, part 3 into `index.html`, part 4 becomes library issues, part 5 goes to the resource files of the build. No stylesheet was needed: `design-s4-administration.css` does not exist, and no page links one.

The screens are designed anew, not carried over from today's admin: today's pages were read for what they do (each action, field, state, refusal and access rule is in the mockups), not for how they look. Every route and every call of the Management API is today's.

Two things asked for with this slice:

- **"Apply" in `records-jobs.html`.** It wrapped at every width, because the two inputs stood in one toolbar group whose width the browser works out before the inputs take theirs. Type and Queue now stand in a `fl-toolbar__search` each, which has a width of its own, and "Apply" in a group after them. One row at 1440 pixels; one control a row at 320.
- **The mixed state of the header checkbox (#3773).** No `records-*.html` has a selection column, so nothing changed. The record lists of administration have no bulk action today.

## 1. README: the screens of slice S4, administration

### The screens of slice S4, administration

The pages of administration: users and their invitations, roles and their permissions, API keys, members and their groups, plugins, jobs and diagnostics. Each route is today's.

| File | Route | State |
| --- | --- | --- |
| `records-users.html` | `users` | The tab "Users" of the page; "Invite a user" in the page header |
| `records-users.html#invite-dialog` | `users` | The invitation, empty |
| `users-invitations.html#invitations` | `users` | The tab "Invitations": address, roles, sent, open until, "Revoke" |
| `users-invitations.html#invite-filled`, `#invite-open` | `users` | The invitation with two roles chosen; the list of roles open |
| `users-invitations.html#invite-invalid`, `#invite-refused`, `#invite-roles-failed` | `users` | The address is taken; a role above the reach of the user; the roles not read |
| `users-invitations.html#refused` | `users` | A revoke refused |
| `users-invitations.html#loading`, `#none`, `#failed` | `users` | The states of the list |
| `users-invitations.html#revoke-dialog` | `users` | Confirming the revoke |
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
| `roles-role.html#role` | `roles/{id}` | A role of a site: its details, the permissions as a grid of content types and actions, the limits in force; "Save" in the band |
| `roles-role.html#tab-core`, `#tab-plugins` | `roles/{id}` | The other tabs of the permissions: check lists, those of plugins grouped by plugin |
| `roles-role.html#limits-drawer` | `roles/{id}` | The limits of one permission in a drawer: locales, fields with one no longer offered, the row rule |
| `roles-role.html#media-limits-drawer`, `#new-limits-drawer` | `roles/{id}` | The limits of a permission with resources; of one just ticked, with none yet |
| `roles-role.html#invalid` | `roles/{id}` | A name that is taken |
| `roles-role.html#refused`, `#r-limits-drawer`, `#refused-plugins` | `roles/{id}` | The server refused a permission, a limit and a row rule: the cell is marked and the drawer says why |
| `roles-role.html#changed` | `roles/{id}` | Another saved meanwhile (FCMS3045): read again with the changes kept |
| `roles-role.html#above-reach`, `#in-use`, `#save-failed` | `roles/{id}` | The other refusals of a save and of a delete |
| `roles-role.html#delete-dialog`, `#leave-dialog` | `roles/{id}` | Confirming the delete; leaving with unsaved changes |
| `roles-new.html#new` | `roles/new` | A new role: the site is chosen, nothing ticked |
| `roles-new.html#filled`, `#f-limits-drawer` | `roles/new` | A role of every site; the limit "Sites" in the drawer |
| `roles-new.html#invalid`, `#refused` | `roles/new` | No name; above the reach of the user |
| `roles-states.html#super-admin` | `roles/{id}` | Super Admin: every permission, said in one line; only the second factor changes |
| `roles-states.html#fixed`, `#last-super-admin` | `roles/{id}` | A built-in role whose permissions are read only; its change refused |
| `roles-states.html#public` | `roles/{id}` | The Public role of a site, with its notice |
| `roles-states.html#loading`, `#not-found`, `#not-managed`, `#gone`, `#failed` | `roles/{id}` | The states of the whole page |
| `roles-states.html#none` | `roles` | No role to manage in this site |
| `api-keys-new.html#new`, `#filled` | `api-keys/new` | The form: the key with its class as radio buttons, what it reaches, its limits |
| `api-keys-new.html#invalid`, `#refused`, `#failed` | `api-keys/new` | Each field's error; the roles of the user do not allow the key; not created |
| `api-keys-key.html#key` | `api-keys/{id}` | A key: its facts, its allowed addresses; "Rotate…" and the menu with "Expire…" and "Revoke…" in the page header |
| `api-keys-key.html#created`, `#rotated` | `api-keys/{id}` | The secret, shown once, in a card on top; after a rotate the replaced one in its overlap |
| `api-keys-key.html#k-rotate-dialog`, `#k-expire-dialog`, `#k-revoke-dialog` | `api-keys/{id}` | The three dialogs; rotate holds the overlap, expire the date and time |
| `api-keys-key.html#rotate-invalid`, `#expire-invalid`, `#addresses-invalid` | `api-keys/{id}` | The errors of the three fields |
| `api-keys-key.html#refused`, `#changed`, `#not-answered` | `api-keys/{id}` | Above the reach of the user; changed meanwhile; no answer |
| `api-keys-key.html#expired`, `#revoked`, `#unknown` | `api-keys/{id}` | An expired key keeps "Revoke…" and its addresses; a revoked key is read only; a role and a site the user may not read |
| `api-keys-key.html#leave-secret-dialog` | `api-keys/{id}` | Leaving while the secret shows |
| `api-keys-states.html#loading`, `#not-found`, `#forbidden`, `#failed` | `api-keys/{id}` | The states of the whole page |
| `api-keys-states.html#new-roles-failed` | `api-keys/new` | The roles, sites and types could not be read |
| `members-list.html#members` | `members` | The tab "Members": search, the three filters, the list; "Add a member" in the page header |
| `members-list.html#add-dialog`, `#add-filled`, `#add-invalid`, `#add-refused` | `members` | The dialog that adds a member, and its refusals |
| `members-list.html#none`, `#groups-failed` | `members` | No member; the groups of the filter not read |
| `members-groups.html#groups` | `members/groups` | The tab "Groups": name, description, role, members, "Change", "Delete…"; "New group" in the page header |
| `members-groups.html#group-dialog`, `#group-change` | `members/groups` | The dialog of a new group; of a group being changed |
| `members-groups.html#group-invalid`, `#group-refused`, `#group-roles-failed` | `members/groups` | A name that is not allowed; above the reach of the user; the roles not read |
| `members-groups.html#refused`, `#loading`, `#none`, `#failed` | `members/groups` | A delete refused; the states of the list |
| `members-groups.html#delete-group-dialog` | `members/groups` | Confirming the delete of a group |
| `members-member.html` | `members/{id}` | A member: the account, the groups with "Add to a group", the sessions, the logins, "Delete…" |
| `members-member.html#name-dialog`, `#name-invalid` | `members/{id}` | Changing the display name |
| `members-member.html#delete-dialog`, `#end-session-dialog`, `#remove-login-dialog` | `members/{id}` | The confirmations |
| `members-states.html#deactivated`, `#not-verified`, `#above-reach`, `#changed`, `#parts` | `members/{id}` | The states of a member |
| `members-states.html#loading`, `#not-found`, `#failed` | `members/{id}` | The states of the whole page |
| `plugins.html#plugins` | `plugins` | Each plugin: what it brings, its admin pages, a switch for each site |
| `plugins.html#refused`, `#not-answered`, `#no-sites` | `plugins` | A switch refused; no answer; no site to switch |
| `plugins.html#loading`, `#none`, `#failed` | `plugins` | The states of the whole page |
| `records-jobs.html` | `jobs` | The tab "Jobs" of the page |
| `jobs-dead-letters.html#dead-letters` | `jobs` | The tab "Dead-lettered": the jobs with "Retry" and "More" |
| `jobs-dead-letters.html#refused`, `#not-answered`, `#loading`, `#none`, `#failed` | `jobs` | Its states |
| `jobs-deliveries.html#deliveries` | `jobs` | The tab "Failed deliveries": "Retry", "Remove…", and "Purge a handler…" in the page header |
| `jobs-deliveries.html#purge-dialog`, `#purge-chosen`, `#purge-not-answered` | `jobs` | The purge: the handler is chosen in the dialog |
| `jobs-deliveries.html#remove-delivery-dialog` | `jobs` | Confirming the remove |
| `jobs-deliveries.html#refused`, `#not-answered`, `#loading`, `#none`, `#failed` | `jobs` | Its states |
| `jobs-job.html#dead-lettered` | `jobs/{id}` | A dead-lettered job: its last error, its facts, its five attempts, "Retry" |
| `jobs-job.html#pending`, `#running`, `#succeeded` | `jobs/{id}` | "Cancel the job…"; the status followed; a job that ended |
| `jobs-job.html#not-cancelled`, `#not-retried`, `#not-answered` | `jobs/{id}` | The refusals |
| `jobs-job.html#p-cancel-dialog` | `jobs/{id}` | Confirming the cancel |
| `jobs-job.html#loading`, `#not-found`, `#gone`, `#failed` | `jobs/{id}` | The states of the whole page |
| `diagnostics.html#well` | `system/diagnostics` | Four tiles (health, pending migrations, schema, insecure defaults), the health checks, the startup report: nothing to act on |
| `diagnostics.html#problems` | `system/diagnostics` | The tiles and their cards with insecure defaults, pending migrations, a drifted schema, a degraded and an unhealthy check |
| `diagnostics.html#incomplete`, `#not-ready`, `#loading`, `#failed`, `#check-failed` | `system/diagnostics` | The states of the report and of the checks |

`jobs-states.html` is gone: its states are those of the two new pages.

### Sample data of administration

It continues the data of the README. Elena Marsh is an Administrator and not a Super Admin, so permissions and roles above her reach are real cases. Changed in `records-users.html`: omar.haddad holds Super Admin beside Developer, and Translator is a role of Northwind Journal. There are 14 roles, 12 users and 4 invitations, 214 members in 4 groups, 3 plugins (Comments, Newsletter, SEO), 1,284 jobs, 4 dead-lettered jobs and 3 failed deliveries. `users-states.html#last-super-admin` is drawn on Omar's page although Elena would be refused there for being above her reach first; it shows the alert, not a path she can take.

### What feeds administration

Every part reads the Management API as today, through the calls of `IManagementApi` that today's pages make; none needs a new endpoint. The counts in the tabs are the totals of the same reads.

| Screen | Calls | Needs |
| --- | --- | --- |
| Invitations | `GetInvitations`, `GetRoles`, `Invite`, `RevokeInvitation` (`DELETE invitations/{id}`) | `users.manage` (instance) |
| User | `GetUser` (`users/{id}`), `GetRoles`, `GetSessions`, `GetLogins`; `Deactivate`, `Reactivate`, `ResetTwoFactor`, `SetMustChangePassword`, `AddRole`, `RemoveRole`, `RevokeSession`, `RemoveLogin` | `users.manage` (instance) |
| Roles | `GetRoles` answers every role the user may read; the page narrows it to those managed, searches and pages it in the browser | `roles.manage`, for the instance or in the site |
| Role | `GetRole` (`roles/{id}`), `GetPermissions`, `GetRowRules` (`permissions/row-rules`), `GetFolders` for the names of resources, the schema and the sites of the shell; `CreateRole`, `UpdateRole` (PUT, every grant), `DeleteRole` | the same |
| New key | `GetRoles`, the sites and the schema of the shell; `CreateApiKey` | `apikeys.manage` in each site of the key |
| Key | `GetApiKey` (`api-keys/{id}`), `GetRoles`; `RotateApiKey`, `SetApiKeyAddresses`, `ExpireApiKey`, `RevokeApiKey` | the same |
| Members | `GetMembers` with the search, the three filters and the page; `GetMemberGroups` for the filter and the count of the tab; `CreateMember` | `members.manage` |
| Member | `GetMember` (`members/{id}`), `GetMemberGroups`, `GetMemberSessions`, `GetMemberLogins`; `RenameMember`, `DeactivateMember`, `ReactivateMember`, `DeleteMember`, `AddToGroup`, `RemoveFromGroup`, `RevokeMemberSession`, `RemoveMemberLogin` | the same |
| Member groups | `GetMemberGroups`, `GetMemberGroup` (`member-groups/{id}`) before a change, `GetRoles`; `CreateMemberGroup`, `UpdateMemberGroup`, `DeleteMemberGroup` | the same |
| Plugins | `GetPlugins`; `SetPluginEnabled` (`plugins/{name}/sites/{site}`); the admin pages come from what the shell loaded | `plugins.manage` in the site switched |
| Dead-lettered jobs | `GetDeadJobs` (`jobs/dead-letter?page=&pageSize=`), `RetryJob` | `jobs.manage` (instance) |
| Failed deliveries | `GetFailedDeliveries` (`events/dead-letter?page=&pageSize=`), `RetryDelivery`, `RemoveDelivery`, `PurgeDeliveries` (`events/dead-letter?handler=`) | the same |
| Job | `GetJob` (`jobs/{id}`), read again every five seconds while pending or running; `CancelJob`, `RetryJob` | the same |
| Diagnostics | `GetStartupReport` (`system/diagnostics`), `GetHealth` (`system/health`); the four tiles are worked out from the two answers | `system.read` |

How the grid of a role maps to what is sent: a ticked cell is the grant `content.{type}.{action}`; the row "Every content type" and the column "Every action" are the patterns the catalogue offers (`content.*.{action}`, `content.{type}.*`), and a cell a pattern covers is shown ticked and cannot be changed. The limits of the drawer are the limits of that one grant, as today. A grant of the role that the catalogue does not offer is kept and listed in the tab "Not in the catalogue".

### What is left out of administration

| Part | Why |
| --- | --- |
| A picture of a user or a member | Neither read answers one |
| "Send a password reset" for a user, "Resend the invitation" | Today's pages have neither |
| Who holds a role, on the page of the role | No read answers it; the refusal "in use" says what to look at |
| A search of the permissions | The tabs and the grid show a whole kind at once; the catalogue of a kind is short |
| Copying a role, comparing two roles | No call makes a copy; the grid makes a role quick to fill |
| A chart of jobs or of health over time | Nothing stores a history |
| Selection and bulk actions in the record lists | Today's lists have none |

### Kept as today, not drawn

- The lists of users, API keys and jobs themselves: slice S2 drew them. The lists of roles and members are that pattern.
- The states of a record list (loading, empty, no match, failed, refused): `records-states.html`.
- A site switch on a role with unsaved changes asks first, as "Leave with unsaved changes?".
- The page of a role reads the role again after FCMS3045 and puts the changes of the user back on it; the page of a job follows its status.
- The focus after an action, the announcements to a screen reader and the order of the alerts are today's. A dialog that the server refuses stays open with the reason in it; one that succeeds closes and answers with a toast.
- `system/plugins`, the admin parts that did not load: `state-plugin-problems.html` of slice S1.

## 2. README: decided in slice S4

Each point departs from today's admin. **Costly** marks one that is expensive to change after the build.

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
| Untick a permission, change its limits | At once, in the draft | The same | Nothing is sent before "Save" |
| Rotate, expire, revoke an API key | Dialog | Dialog; expire and revoke with the danger button | As today; rotate and expire now hold their field |
| Switch a plugin in a site | At once | At once, toast | The switch turns back |
| Retry a dead-lettered job | At once | At once, toast | Nothing is lost; the job runs again |
| Retry a failed delivery | Dialog | At once, toast | The same action as the retry of a job, which never asked |
| Remove a failed delivery, purge a handler | Dialog | Dialog, danger button | The events are never delivered |
| Cancel a pending job | Dialog | Dialog, not a danger button | A retry brings it back but runs it at once, not at its time, so the cancel is not undone |

### The shape of the pages

1. **A page with two or three lists has tabs, each a page of its own. Costly.** Users: "Users" and "Invitations". Members: "Members" and "Groups". Jobs: "Jobs", "Dead-lettered" and "Failed deliveries". Each tab shows its count. The tabs are links, so a tab has an address, the back button works and a list has the whole width; `members/groups` keeps its route, the other tabs need a route or a query of their own (see "Unsettled"). Today users and jobs put the second and third list under the first, where a long first list hides them, and the member groups are a link away.
2. **A short form is a dialog, opened from the primary button of the page header.** "Invite a user", "Add a member", "New group" and "Change" of a group, "Change…" of a member's display name. The list stays in view behind it and gets the whole width. A refusal of the server shows in the dialog, which stays open. Today each form is a block under or beside its list. A long form (a role, a new API key) stays a page with a band.
3. **Results are toasts, refusals are alerts in the card or dialog they belong to.** As in S2 and S3. A refusal carries the server's reason and stays until the next action there.
4. **An action stands beside the fact it changes.** On a user and a member, "Deactivate" stands in the row "State", the reset in the row "Two-factor sign-in", "Change…" in the row "Display name". Today the actions are a row of buttons under the facts.
5. **Adding to a short list is a menu button in the header of its card**: "Add a role" on a user, "Add to a group" on a member. The menu lists what is not yet held, each with its site or its role, and a pick acts at once. Today a select and a button under the list.
6. **The header of a user and a member shows the state only**: Active or Deactivated, and "Locked out". Two-factor, the verified address and the lockout's end are facts of the account card; the header has no room for them at 320 pixels.

### Users

7. **The roles of an invitation are one combobox** that takes several: the chosen roles are tags in the box, the list shows each role with its site. Today a select, an "Add" button and a list with "Remove" buttons.
8. **An invitation that ends within a day is marked** "Tomorrow" beside its date.
9. **"Require a password change" is a switch** in the row "Password", on while the user must change it. Today one button whose label turns from "Require" to "Withdraw", and a note.

### Roles

10. **The permissions of content are a grid. Costly.** One row for each content type and one for "Every content type", one column for each action and one for "Every action". A role is read and filled at a glance, and a whole row or column is one tick. Today each grant is a paragraph in a list, added one at a time through two selects, so a role for five types and four actions takes twenty rounds. The grid scrolls sideways in its card at narrow widths, as every table does.
11. **The other permissions are check lists in tabs**: "Core", "Plugins" (grouped by plugin) and "Settings", each permission with what the catalogue says of it and its name in code. Each tab shows how many are ticked. A fifth tab, "Not in the catalogue", lists grants the role holds that the catalogue no longer offers, each with a remove button; it shows only while there are any.
12. **The limits of a permission open in a drawer. Costly.** A ticked permission gets a button beside it: an icon while it has no limit, "Limited" once it has one. The drawer holds what today's `details` holds (sites for a role of every site, locales, fields with those no longer offered, the row rule, the note on resources), "Remove the limits" and "Done". It changes the draft only; "Save" of the page sends it.
13. **A card "Limits" lists every limited permission** of the role with its limits as tags and "Change", under the permissions. A limit narrows what a tick gives, so it must not hide in a grid cell.
14. **A permission the user does not hold stays tickable and is marked** with a lock ("Not among your permissions"), and the warning under the tabs says that the server refuses the save while one is ticked. As today, where the option text says so. Disabling the box would hide why.
15. **A refusal of the server marks the cell or the box** as invalid, opens on the tab that holds it, and says the reason in the alert of the card and in the drawer for a limit.
16. **The role is one page with a band. Costly.** "Save" stands in the sticky band of the page header and in the bar below 768 pixels, as in the entry editor; "Delete the role…" is in the menu beside it. Today both are buttons at the foot of the form.
17. **Super Admin is said in one line**, "Every permission, also those of plugins and content types added later.", with no grid; a built-in role with fixed permissions shows them read only. The notice of a Public role is an alert above the cards.
18. **The list of roles marks "Built in" and "Public" as badges** beside the name and has a column for the second factor.

### API keys

19. **The class of a key is three radio buttons with what each class may do**; today a select.
20. **Expiry is one control**, the browser's date and time, with the time zone in its help. Today a date and a time field. As S3 decided for its date fields.
21. **The secret is shown on the page of the key, not in a dialog. Costly.** After a create or a rotate the page of the key opens with a card on top: the warning "Copy the secret now and keep it safe. It is not shown again.", the secret in a read-only field with a copy button, what a client does with it, "Copy the secret" and "Done". "Done" removes the card. Leaving while the card shows asks "Leave without the secret?". Today a dialog over the form; a dialog closes on Escape or a click beside it, and the secret is gone. The build keeps the secret in memory only and never in the address.
22. **The actions of a key stand in its page header**: "Rotate…" and a menu with "Expire…" and "Revoke…". Each dialog explains the action and holds its field: the overlap for a rotate, the date and time for an expire. Today three forms stand open on the page, each with a field and a button, and then ask again. The page keeps the facts and the one thing edited in place, the allowed addresses.
23. **The header of a key shows a short status** ("Secret replaced"); the row "Status" has the whole of it. A revoked key shows the facts and its note only; an expired key keeps its addresses and "Revoke…".

### Members

24. **A member shows as its name with the address under it** in the list; one without a name shows the address. Today two columns.
25. **The groups are a table of the whole width** with the description as a column. "Change" opens the dialog filled. Today a list and a form under it.
26. **"Delete…" of a member stands in the page header**; today under the account.

### Plugins, jobs, diagnostics

27. **A plugin is a card**: what it brings as facts, its endpoints in a disclosure, the switches of the sites beside them, and "Enabled in this site" or "Disabled in this site" as a badge in its header. Today a block of text with a fieldset.
28. **The purge of a handler is a button of the page header** on the tab of the failed deliveries; the handler is chosen in its dialog, which says what a purge does. Today a select and a button under the list, then a question.
29. **The last error of a dead letter is cut at one line** in the tables and whole on the page of the job.
30. **The page of a job**: its last error as an alert on top, the facts in two columns, the attempts as a table of the whole width. "Retry" and "Cancel the job…" stand in the page header. The note that the status is followed is the footer of the facts.
31. **Diagnostics opens with four tiles**: health, pending migrations, schema, insecure defaults, each with its value and one line of why, each a link to its card. Whether the instance needs attention is read in a second; today the page is one long report with health at its end. Under the tiles the health checks come first, then the report. The tiles are left out while the report or the checks are not there, where the cards say why.
32. **The changes of a drifted schema are a read-only text area; the assemblies are a disclosure.**
33. **"Apply" stays** in the filters of the jobs: type and queue are exact names, not a search.

### Changed with the library's parts in administration

The pages use the parts of S1 to S3 and five the admin had not used before: tabs (as links and, in a card, as tabs), the drawer, the combobox with several values, the radio group and the stat tile. The dialog of a confirmation is S3's trash dialog.

## 3. Entries for `index.html`

```html
<li><a class="fl-link" href="records-users.html">records-users.html</a><span><code>users</code></span><span>The tab “Users”, with “Invite a user”.</span></li>
<li><a class="fl-link" href="users-invitations.html#invitations">users-invitations.html</a><span><code>users</code></span><span>The tab “Invitations” and the invitation dialog: filled, invalid, refused, loading, none, read failed.</span></li>
<li><a class="fl-link" href="users-user.html">users-user.html</a><span><code>users/{id}</code></span><span>A user: account, roles, sessions, external logins.</span></li>
<li><a class="fl-link" href="users-states.html#above-reach">users-states.html</a><span><code>users/{id}</code></span><span>Refusals, a deactivated and a locked-out user, the own user, parts and page states.</span></li>
<li><a class="fl-link" href="roles-list.html">roles-list.html</a><span><code>roles</code></span><span>The roles the user manages.</span></li>
<li><a class="fl-link" href="roles-role.html#role">roles-role.html</a><span><code>roles/{id}</code></span><span>A role: the grid of permissions, the limits in a drawer, invalid, refused, changed by another, in use.</span></li>
<li><a class="fl-link" href="roles-new.html#new">roles-new.html</a><span><code>roles/new</code></span><span>A new role: empty, a role of every site, invalid, refused.</span></li>
<li><a class="fl-link" href="roles-states.html#super-admin">roles-states.html</a><span><code>roles/{id}</code></span><span>Super Admin, a built-in role, a Public role and the page states.</span></li>
<li><a class="fl-link" href="api-keys-new.html#new">api-keys-new.html</a><span><code>api-keys/new</code></span><span>A new key: empty, filled, invalid, refused.</span></li>
<li><a class="fl-link" href="api-keys-key.html#key">api-keys-key.html</a><span><code>api-keys/{id}</code></span><span>A key: the secret shown once, rotate, expire, revoke, its states.</span></li>
<li><a class="fl-link" href="api-keys-states.html#loading">api-keys-states.html</a><span><code>api-keys/{id}</code></span><span>The page states of a key.</span></li>
<li><a class="fl-link" href="members-list.html#members">members-list.html</a><span><code>members</code></span><span>The tab “Members”, its filters and the dialog “Add a member”.</span></li>
<li><a class="fl-link" href="members-groups.html#groups">members-groups.html</a><span><code>members/groups</code></span><span>The tab “Groups” and the dialog of a group, with their states.</span></li>
<li><a class="fl-link" href="members-member.html">members-member.html</a><span><code>members/{id}</code></span><span>A member: account, groups, sessions, external logins.</span></li>
<li><a class="fl-link" href="members-states.html#deactivated">members-states.html</a><span><code>members/{id}</code></span><span>The states of a member.</span></li>
<li><a class="fl-link" href="plugins.html#plugins">plugins.html</a><span><code>plugins</code></span><span>The plugins and their switch for each site, with their states.</span></li>
<li><a class="fl-link" href="records-jobs.html">records-jobs.html</a><span><code>jobs</code></span><span>The tab “Jobs”.</span></li>
<li><a class="fl-link" href="jobs-dead-letters.html#dead-letters">jobs-dead-letters.html</a><span><code>jobs</code></span><span>The tab “Dead-lettered”, with its states.</span></li>
<li><a class="fl-link" href="jobs-deliveries.html#deliveries">jobs-deliveries.html</a><span><code>jobs</code></span><span>The tab “Failed deliveries” and the purge of a handler, with their states.</span></li>
<li><a class="fl-link" href="jobs-job.html#dead-lettered">jobs-job.html</a><span><code>jobs/{id}</code></span><span>A job and its attempts, in each status, with its refusals.</span></li>
<li><a class="fl-link" href="diagnostics.html#well">diagnostics.html</a><span><code>system/diagnostics</code></span><span>The four tiles, health and the startup report: all well, problems, the states.</span></li>
```

The two existing entries of `records-users.html` and `records-jobs.html` change their text as above; `records-api-keys.html` keeps its entry (its "New key" and its row "Website" now link to the new pages).

## 4. Stand-ins and proposed library issues

No rule was added to any stylesheet. These are places where a part of the library is used for something it was not named for, where the markup was written from the stylesheet alone, or where the pages do without a part.

1. **Tabs that are links, under a page header.** `fl-tabs` with `a` elements and `aria-current="page"` in a `nav`, between the page header and the list. It works, but the list of tabs and the card under it are two things; S1's band has no place for tabs. Proposed issue: *"Page tabs: a page with two or three lists shows them as tabs under the page header, each a link with a count. Document the tabs as links (`nav`, `aria-current`), and give the page header or the band a place for them so that they stay with a sticky header."*
2. **The combobox with several values** was written from the stylesheet (`fl-combobox__values`, `__tag`, `__remove`, `__option-note`, `__check`); the library has no reference page for it in this copy. Proposed issue: *"A reference page and a Blazor part for the combobox with several values and a note on each option; say how the popover is placed inside a dialog."* In `#invite-open` the list is drawn in the flow of the dialog, because a mockup cannot open a popover by its address.
3. **A checkbox with a button beside it in a table cell** (the grid of a role: the tick and "Limits of …"). A cluster in the cell; the cell has no name for it. Proposed issue: *"A permission grid: a table of checkboxes with a row and a column that tick all, a first column that stays in view when the table scrolls sideways, a mark on a cell and a small action beside a ticked box. The admin builds it from the table, the checkbox and a subtle icon button."*
4. **The mark "Not among your permissions"** is a lock icon with hidden text and a title; no part says "you may not give this". Proposed issue: *"A mark for an option the user may see but not grant, with its text for a screen reader."*
5. **A check list with a description and a code name** uses `fl-checkbox__description` for both, the name in a `code`.
6. **A list of rows with an action, without sorting.** Roles of a user, groups of a member, limited permissions, sessions, logins: all on `fl-sortable-list` without handles, as S3's chosen entries. Proposed issue: *"A plain item list. The sortable list is used in five places of the admin for rows that are never sorted: a content, an action at the end. Offer the row as a part of its own (`fl-item-list`), or document the sortable list without handles as that part."*
7. **Text in two lines** (a member and its address, a session and its sign-in time, a group and its role) uses `fl-avatar__text` without an avatar. Proposed issue: *"A two-line text (a title and a muted line under it) outside the avatar: the admin uses `fl-avatar__text` for it in lists and table cells."*
8. **A stat tile as a link** to a card of the same page: an `a` with the class of the tile. It has no hover or focus look of its own beyond the browser's. Proposed issue: *"A stat tile that is a link: its hover and focus look, and a tone (good, warning, bad) for its value; diagnostics shows 'Unhealthy' and 'Healthy' in the same colour."*
9. **A filter input in a toolbar.** Type and Queue of the jobs stand in `fl-toolbar__search`, which is the only child of the toolbar with a width of its own; in a `fl-toolbar__group` a text input makes the group wrap its last control. Proposed issue: *"A text input in a toolbar group: the group is sized before the input takes its width, so the control after it wraps at every width. Give the toolbar a child for a filter input, or let the search child be used twice by name."*
10. **A long badge in the page header** does not wrap and pushes the page wider than 320 pixels. The pages keep header badges short. Proposed issue: *"The state of a page header overflows at 320 pixels with two badges or a long one; let it wrap under the title."*
11. **A sentence between the tabs and a card, and in a card body or a dialog**, is a `div`: a paragraph keeps the browser's margins, as S2 noted. There is no part for a muted line of help outside a field. Proposed issue: *"A muted line of help outside a field."*
12. **A value with its action in a description list** ("Active" and "Deactivate") is a cluster inside the `dd`. Works without a rule; listed so that the build writes it once as a component of the admin.
13. **A dialog with a form** uses the confirmation dialog with fields in its body. Nothing was missing; the build needs the focus to go to the first field and back to the button that opened it.
14. **Code names** (permissions, prefixes, job types, handlers) are plain `code` elements, as in S2.

## 5. New texts

All other texts are today's, word for word.

- Tabs: "Users", "Invitations", "Members", "Groups", "Jobs", "Dead-lettered", "Failed deliveries"; in a role: "Content types", "Core", "Plugins", "Settings", "Not in the catalogue".
- Page headers: "The people who sign in to this admin.", "The people who sign in to the sites, not to this admin.", "The work the host does in the background, and the events it delivers to handlers.", "The roles you manage. A role gives its holders the permissions it grants, in its site or in every site.".
- Confirmations: "Revoke the invitation?", "The invitation to {0} is revoked: its link no longer works, and the address gets none of its roles. To invite the address again, send a new invitation.", "Revoke"; "Reset two-factor sign-in?", "The authenticator and the recovery codes of {0} are removed and its sessions end; a role that requires two-factor sign-in asks it to enrol again.", "Reset…"; "End the session?", "The session of {0}, signed in {1}, ends at its next request. {2} signs in again to go on there.", "End the session"; "Remove the login?", "{0} can no longer sign in through {1}, and its sessions end. The server refuses to remove a user's last way to sign in.", "Remove the login"; "Delete the role?", "The role {0} of {1} is deleted, with its {2} grants. This cannot be undone. The server refuses it while users, API keys that are not revoked or member groups hold the role.", "Delete the role…"; "Delete the member?", "Delete…"; "Delete the group?", "The group {0} is deleted. Its {1} members leave it and lose what its role gives them. This cannot be undone."; "Cancel the job…", "A retry runs it at once, not at the time it was set for.".
- Toasts where today has a line only for a screen reader or none: "The role {0} was removed.", "The role was added.", "The user was deactivated.", "The user was reactivated.", "Its sessions ended, and it cannot sign in until it is reactivated.", "The two-factor sign-in of the user was reset.", "The user must change its password at its next sign-in.", "The invitation to {0} was revoked.", "It can be accepted until {0}.", "The secret was copied.", "The display name was saved.", "The grant {0} was removed.", "Save the role to keep the change.".
- Users: "Invite a user" as the title of the dialog, "The address gets a mail with a link to make its account.", "Roles", "Choose roles", "No role chosen: the new user gets no role until one is added.", "Show the list", "Remove {0}", "Open until", "Sent", "Tomorrow", "Add a role", "Role to add", "Require a password change", "Must be changed at the next sign-in.", "Locked out", "The user has no role.", "No invitation is waiting to be accepted.", "User not found", "There is no user at this address.".
- Roles: "Built in", "Public", "Second factor", "Its holders sign in with a second factor", "Permissions", "Every content type", "Every action", "Limits", "Limited", "Limits of {0}", "Change", "Not among your permissions", "Remove the limits", "Done", "No grant of this role is limited.", "Every permission, also those of plugins and content types added later.", "Not saved yet", "Unsaved changes", "More role actions", "Remove the grant {0}", "Someone deleted it while you had it open.", "Not deleted: " before the text of a role in use.
- API keys: "What the key reaches", "Limits", "Key", "Reads published content.", "Reads published content and drafts.", "Calls the Management API.", "Rotate…", "Expire…", "Revoke…", "More key actions", "Rotate {0}?", "A new secret replaces the key's secret, and clients must change to it. The replaced one is still accepted for the overlap, so that clients can change over.", "Expire {0}?", "Clients are refused from the time you set. An expiry is only brought forward, so this cannot be undone.", "Revoke {0}?", "Allowed addresses", "Addresses the key is accepted from", "Save addresses", "Copy the new key", "Copy the new secret", "Copy the secret now and keep it safe. It is not shown again.", "Copy the secret", "Done", "Leave without the secret?", "The secret of {0} is shown only on this page, only now. If you have not copied it, clients cannot use the key until you rotate it for a new secret.", "Stay", "Leave", "Secret replaced", "The key was not created. Check the fields marked.", "API key not found", "API keys are not yours to manage here", "The roles, sites and content types could not be read.", "A key needs a role, so the form is not shown.".
- Members: "Add a member" as the title of the dialog, "A member signs up on a site, or you add one here.", "Member", "Not verified", "Verified", "Change…", "Change the display name", "Save the name", "Add to a group", "Group to put the member in", "Take the member out of the group {0}", "A group gives its members a role.", "New group", "Change the group {0}", "Create the group", "Save the group", "The members of a group hold its role. Row rules read the groups of a member by their names.", "There is no member at this address.".
- Plugins: "Enabled in this site", "Disabled in this site".
- Jobs: "Purge a handler…", "Purge a handler", "A purge removes every failed delivery of the handler, those not shown too, and none of them is delivered. It suits a handler that no longer exists, such as one of a plugin that was removed. This cannot be undone.", "Handler", "The handlers of the deliveries shown.", "Purge", "Remove…", "A job that uses all its attempts, or is cancelled, is listed here.", "An event that a handler cannot take within its attempts is listed here.", "Job not found", "The job no longer exists", "Last error" as the title of the alert.
- Diagnostics: the labels of the tiles "Health", "Pending migrations", "Schema", "Insecure defaults"; their values "Healthy", "Unhealthy", "Degraded", "In step", "Differs"; their notes "{0} checks in {1} ms", "{0} check unhealthy, {1} degraded, of {2}", "The database is up to date", "In {0} streams", "The code is what the database has", "The code differs from the database", "No setting of a developer machine", "Settings that only suit a developer machine"; "Health checks", "Changes".
- Sample only, not texts of the admin: the descriptions of roles, groups, permissions, health checks, and the errors of jobs.

## Unsettled

- **The address of a tab.** `members/groups` exists. The tab "Invitations" of `users`, and the tabs "Dead-lettered" and "Failed deliveries" of `jobs`, need an address: a query (`users?tab=invitations`) keeps the routes as they are and is what the mockups assume; a route of its own (`users/invitations`) reads better. The build decides with the owner of the routes.
- **The count of a tab** is read with the list of the other tab, one more call on each page of users, members and jobs. If that is not wanted, the count is left out; the tabs do not depend on it.
- The frame of the new pages is a copy of `records-users.html` as it stood on 6 December 2026. A later change of the frame must be made in these pages too.
- `roles-states.html` draws its roles with the page header in the page, not in a sticky band, because a file with several states has one band; the build uses the band of `roles-role.html` for every role.
- The names of the permissions, row rules and health checks in the samples follow the code where it has them (`content.{type}.{action}`, `roles.manage`); the others are made up. Whether the catalogue answers the patterns `content.*.{action}` and `content.{type}.*` as the grid assumes was read from today's pick, which offers them; the build checks it against `GetPermissions`.
- The routes in "What feeds administration" are those found in the client of today's admin; where only the method of `IManagementApi` is named, the route was not looked up.
