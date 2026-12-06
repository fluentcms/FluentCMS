# Slice S4, administration: hand-off

Ready to paste: parts 1 and 2 go into `README.md`, part 3 into `index.html`, part 4 becomes library issues, part 5 goes to the resource files of the build. No stylesheet was needed: `design-s4-administration.css` does not exist, and no page links one.

Two things asked for with this slice:

- **"Apply" in `records-jobs.html`.** It wrapped at every width, because the two inputs stood in one toolbar group whose width the browser works out before the inputs take theirs. Type and Queue now stand in a `fl-toolbar__search` each, which has a width of its own, and "Apply" in a group after them. One row at 1440 pixels; one control a row at 320.
- **The mixed state of the header checkbox (#3773).** No `records-*.html` has a selection column, so nothing changed. The record lists of administration have no bulk action today.

## 1. README: the screens of slice S4, administration

### The screens of slice S4, administration

The pages of administration: users and their invitations, roles and their grants, API keys, members and their groups, plugins, jobs and diagnostics. Each route is today's.

| File | Route | State |
| --- | --- | --- |
| `records-users.html` | `users` | Under the list: the pending invitations with "Revoke", and "Invite a user" |
| `records-users.html#revoke-dialog` | `users` | Confirming the revoke of an invitation |
| `records-users.html#sent-toast`, `#revoked-toast` | `users` | The results |
| `users-invitations.html#filled` | `users` | The invitation with an address, two roles chosen and a third in the select |
| `users-invitations.html#invalid` | `users` | The address is taken |
| `users-invitations.html#refused` | `users` | A role above the reach of the user: the send and a revoke refused |
| `users-invitations.html#loading`, `#none`, `#failed` | `users` | The invitations and the roles being read; no invitation; both reads failed |
| `users-user.html` | `users/{id}` | A user: the account with its actions beside the facts, the roles, the sessions, the external logins |
| `users-user.html#reset-dialog`, `#end-session-dialog`, `#remove-login-dialog` | `users/{id}` | The three confirmations |
| `users-states.html#above-reach` | `users/{id}` | A change refused: the user holds a role above the reach of the caller |
| `users-states.html#second-factor` | `users/{id}` | The reset refused: the caller has no second factor, with "Your account" and "Sign out" |
| `users-states.html#last-super-admin` | `users/{id}` | The last active Super Admin keeps the role |
| `users-states.html#deactivated` | `users/{id}` | A deactivated user: "Reactivate" |
| `users-states.html#locked-out` | `users/{id}` | A lockout, a password that must change, the last way in refused |
| `users-states.html#own` | `users/{id}` | The caller's own user: no "Deactivate", no reset |
| `users-states.html#parts` | `users/{id}` | No role; the sessions being read; the logins and the roles to add failed |
| `users-states.html#loading`, `#not-found`, `#failed` | `users/{id}` | The states of the whole page |
| `roles-list.html` | `roles` | The roles the user manages: name, site, kind, description; "New role" |
| `roles-role.html#role` | `roles/{id}` | A role of a site: its details, its seven grants with their limits, the pick of a grant; "Save" in the band |
| `roles-role.html#limits` | `roles/{id}` | The limits of a grant, open: locales, fields with one no longer offered, the row rule |
| `roles-role.html#invalid` | `roles/{id}` | A name that is taken; a grant the role already has |
| `roles-role.html#refused` | `roles/{id}` | The server refused a grant, a limit and a row rule |
| `roles-role.html#changed` | `roles/{id}` | Another saved meanwhile (FCMS3045): read again with the changes kept |
| `roles-role.html#above-reach`, `#in-use`, `#save-failed` | `roles/{id}` | The other refusals of a save and of a delete |
| `roles-role.html#delete-dialog`, `#leave-dialog` | `roles/{id}` | Confirming the delete; leaving with unsaved changes |
| `roles-new.html#new` | `roles/new` | A new role: the site is chosen, no grant yet |
| `roles-new.html#filled` | `roles/new` | A role of every site: the limit "Sites" of a grant |
| `roles-new.html#invalid`, `#refused` | `roles/new` | No name; above the reach of the user |
| `roles-states.html#super-admin` | `roles/{id}` | Super Admin: only the second factor changes; no grant is added or removed |
| `roles-states.html#last-super-admin` | `roles/{id}` | The change of a built-in role refused |
| `roles-states.html#public` | `roles/{id}` | The Public role of a site, with its notice |
| `roles-states.html#loading`, `#not-found`, `#not-managed`, `#gone`, `#failed` | `roles/{id}` | The states of the whole page |
| `roles-states.html#none` | `roles` | No role to manage in this site |
| `api-keys-new.html#new`, `#filled` | `api-keys/new` | The form: the key, what it reaches, its limits |
| `api-keys-new.html#invalid`, `#refused`, `#failed` | `api-keys/new` | Each field's error; the roles of the user do not allow the key; not created |
| `api-keys-key.html#key` | `api-keys/{id}` | A key: its facts, its addresses, rotate, expire, revoke |
| `api-keys-key.html#created` | `api-keys/{id}` | After the create: the secret, shown once, with "Copy the secret" |
| `api-keys-key.html#rotated` | `api-keys/{id}` | After a rotate: the new secret; the replaced one in its overlap |
| `api-keys-key.html#invalid`, `#refused`, `#changed` | `api-keys/{id}` | The errors of the three forms; above the reach of the user; changed meanwhile |
| `api-keys-key.html#expired`, `#revoked`, `#unknown` | `api-keys/{id}` | An expired key keeps "Revoke" and its addresses; a revoked key is read only; a role and a site the user may not read |
| `api-keys-key.html#k-rotate-dialog`, `#k-expire-dialog`, `#k-revoke-dialog`, `#leave-secret-dialog` | `api-keys/{id}` | The confirmations |
| `api-keys-states.html#loading`, `#not-found`, `#forbidden`, `#failed` | `api-keys/{id}` | The states of the whole page |
| `api-keys-states.html#new-roles-failed` | `api-keys/new` | The roles, sites and types could not be read |
| `members-list.html` | `members` | The members: search, the three filters, the list, "Member groups", "Add a member" |
| `members-member.html` | `members/{id}` | A member: the account, the display name, the groups, the sessions, the logins, "Delete…" |
| `members-member.html#delete-dialog`, `#end-session-dialog`, `#remove-login-dialog` | `members/{id}` | The confirmations |
| `members-states.html#deactivated`, `#not-verified`, `#above-reach`, `#changed`, `#parts` | `members/{id}` | The states of a member |
| `members-states.html#loading`, `#not-found`, `#failed` | `members/{id}` | The states of the whole page |
| `members-states.html#add-invalid`, `#add-refused`, `#none`, `#groups-failed` | `members` | The add refused; no member; the groups of the filter not read |
| `members-groups.html#g-groups` | `members/groups` | The groups, and "New group" beside them |
| `members-groups.html#change`, `#invalid`, `#refused` | `members/groups` | "Change the group"; a name that is not allowed; above the reach of the user |
| `members-groups.html#loading`, `#none`, `#failed` | `members/groups` | The states of the list |
| `members-groups.html#g-delete-group-dialog` | `members/groups` | Confirming the delete of a group |
| `plugins.html#plugins` | `plugins` | Each plugin: what it brings, its admin pages, a switch for each site |
| `plugins.html#refused`, `#not-answered`, `#no-sites` | `plugins` | A switch refused; no answer; no site to switch |
| `plugins.html#loading`, `#none`, `#failed` | `plugins` | The states of the whole page |
| `records-jobs.html` | `jobs` | Under the list: the dead-lettered jobs and the failed event deliveries, with the purge of a handler |
| `records-jobs.html#remove-delivery-dialog`, `#purge-dialog` | `jobs` | The two confirmations |
| `jobs-states.html#refused`, `#not-answered`, `#loading`, `#none`, `#failed` | `jobs` | The states of the two cards |
| `jobs-job.html#dead-lettered` | `jobs/{id}` | A dead-lettered job: its last error, its facts, its five attempts, "Retry" |
| `jobs-job.html#pending`, `#running`, `#succeeded` | `jobs/{id}` | "Cancel the job…"; the status followed; a job that ended |
| `jobs-job.html#not-cancelled`, `#not-retried`, `#not-answered` | `jobs/{id}` | The refusals |
| `jobs-job.html#p-cancel-dialog` | `jobs/{id}` | Confirming the cancel |
| `jobs-job.html#loading`, `#not-found`, `#gone`, `#failed` | `jobs/{id}` | The states of the whole page |
| `diagnostics.html#well` | `system/diagnostics` | Health and the startup report with nothing to act on |
| `diagnostics.html#problems` | `system/diagnostics` | Insecure defaults, pending migrations, a drifted schema, a degraded and an unhealthy check |
| `diagnostics.html#incomplete`, `#not-ready`, `#loading`, `#failed`, `#check-failed` | `system/diagnostics` | The states of the report and of the checks |

### Sample data of administration

It continues the data of the README. Elena Marsh is an Administrator and not a Super Admin, so grants and roles above her reach are real cases. Changed in `records-users.html`: omar.haddad holds Super Admin beside Developer, and Translator is a role of Northwind Journal. There are 14 roles, 214 members in 4 groups, 3 plugins (Comments, Newsletter, SEO), 4 dead-lettered jobs and 3 failed deliveries. `users-states.html#last-super-admin` is drawn on Omar's page although Elena would be refused there for being above her reach first; it shows the alert, not a path she can take.

### What feeds administration

Every part reads the Management API as today, through the calls of `IManagementApi` that today's pages make; none needs a new endpoint.

| Screen | Calls | Needs |
| --- | --- | --- |
| Invitations | `GetInvitations`, `GetRoles`, `Invite`, `RevokeInvitation` (`DELETE invitations/{id}`) | `users.manage` (instance) |
| User | `GetUser` (`users/{id}`), `GetRoles`, `GetSessions`, `GetLogins`; `Deactivate`, `Reactivate`, `ResetTwoFactor`, `SetMustChangePassword`, `AddRole`, `RemoveRole`, `RevokeSession`, `RemoveLogin` | `users.manage` (instance) |
| Roles | `GetRoles` answers every role the user may read; the page narrows it to those managed, searches and pages it in the browser | `roles.manage`, for the instance or in the site |
| Role | `GetRole` (`roles/{id}`), `GetPermissions`, `GetRowRules` (`permissions/row-rules`), `GetFolders` for the names of resources, the schema and the sites of the shell; `CreateRole`, `UpdateRole` (PUT, every grant), `DeleteRole` | the same |
| New key | `GetRoles`, the sites and the schema of the shell; `CreateApiKey` | `apikeys.manage` in each site of the key |
| Key | `GetApiKey` (`api-keys/{id}`), `GetRoles`; `RotateApiKey`, `SetApiKeyAddresses`, `ExpireApiKey`, `RevokeApiKey` | the same |
| Members | `GetMembers` with the search, the three filters and the page; `GetMemberGroups` for the filter; `CreateMember` | `members.manage` |
| Member | `GetMember` (`members/{id}`), `GetMemberGroups`, `GetMemberSessions`, `GetMemberLogins`; `RenameMember`, `DeactivateMember`, `ReactivateMember`, `DeleteMember`, `AddToGroup`, `RemoveFromGroup`, `RevokeMemberSession`, `RemoveMemberLogin` | the same |
| Member groups | `GetMemberGroups`, `GetMemberGroup` (`member-groups/{id}`) before a change, `GetRoles`; `CreateMemberGroup`, `UpdateMemberGroup`, `DeleteMemberGroup` | the same |
| Plugins | `GetPlugins`; `SetPluginEnabled` (`plugins/{name}/sites/{site}`); the admin pages come from what the shell loaded | `plugins.manage` in the site switched |
| Jobs, under the list | `GetDeadJobs` (`jobs/dead-letter?page=&pageSize=`), `RetryJob`; `GetFailedDeliveries` (`events/dead-letter?page=&pageSize=`), `RetryDelivery`, `RemoveDelivery`, `PurgeDeliveries` (`events/dead-letter?handler=`) | `jobs.manage` (instance) |
| Job | `GetJob` (`jobs/{id}`), read again every five seconds while pending or running; `CancelJob`, `RetryJob` | the same |
| Diagnostics | `GetStartupReport` (`system/diagnostics`), `GetHealth` (`system/health`) | `system.read` |

### What is left out of administration

| Part | Why |
| --- | --- |
| A picture of a user or a member | Neither read answers one |
| "Send a password reset" for a user, "Resend the invitation" | Today's pages have neither |
| Who holds a role, on the page of the role | No read answers it; the refusal "in use" says what to look at |
| A search of the permission to grant | The pick stays two selects, as today; the catalogue of a kind is short |
| A chart of jobs or of health over time | Nothing stores a history |
| Selection and bulk actions in the record lists | Today's lists have none |

### Kept as today, not drawn

- The lists of users, API keys and jobs themselves: slice S2 drew them. The lists of roles and members are that pattern.
- The states of a record list (loading, empty, no match, failed, refused): `records-states.html`.
- A site switch on a role with unsaved changes asks first, as "Leave with unsaved changes?".
- The page of a role reads the role again after FCMS3045 and puts the changes of the user back on it; the page of a job follows its status.
- The focus after an action, the announcements to a screen reader and the order of the alerts are today's.
- `system/plugins`, the admin parts that did not load: `state-plugin-problems.html` of slice S1.

## 2. README: decided in slice S4

Each point departs from today's admin. **Costly** marks one that is expensive to change after the build.

### One rule for confirmations

An action that cannot be undone from the same screen, or that takes access or data away, asks in the library's dialog and names what is affected. An action that is undone from the same screen acts at once and answers with a toast. No page asks inline any more.

| Action | Today | Now | Why |
| --- | --- | --- | --- |
| Revoke an invitation | At once | Dialog | The link is dead for good; a new invitation is a new mail |
| Remove a role from a user | At once | At once, toast | "Role to add" on the same card puts it back |
| End a session | At once | Dialog | The person is signed out and loses unsaved work; nothing undoes it |
| Remove an external login | At once | Dialog | Takes a way to sign in away, and ends sessions |
| Deactivate a user or a member | Inline question | At once, toast | "Reactivate" stands in the same place |
| Reset two-factor sign-in | Inline question | Dialog | The authenticator and the recovery codes are gone |
| Delete a role, a member, a member group | Inline question | Dialog | Cannot be undone |
| Take a member out of a group | At once | At once, toast | "Put in the group" on the same card |
| Remove a grant, change its limits | At once, in the draft | The same | Nothing is sent before "Save" |
| Rotate, expire, revoke an API key | Dialog | Dialog; expire and revoke with the danger button | As today |
| Switch a plugin in a site | At once | At once, toast | The switch turns back |
| Retry a dead-lettered job | At once | At once, toast | Nothing is lost; the job runs again |
| Retry a failed delivery | Dialog | At once, toast | The same action as the retry of a job, which never asked |
| Remove a failed delivery, purge a handler | Dialog | Dialog, danger button | The events are never delivered |
| Cancel a pending job | Dialog | Dialog, not a danger button | A retry brings it back but runs it at once, not at its time, so the cancel is not undone |

### The other points

1. **Results are toasts, refusals are alerts in their card.** As in S2 and S3. Today each part has a line of text under it for both. A refusal carries the server's reason and stays until the next action on that card.
2. **The invitations stand under the list in two columns**: the pending ones as a table (address, roles, sent, open until, "Revoke"), the form beside it. Today they are two blocks of text and a list.
3. **The roles of an invitation are tags** that are removed with their cross; today a list with a "Remove" button each.
4. **An action stands beside the fact it changes.** On a user and a member, "Deactivate" stands in the row "State", the reset in the row "Two-factor sign-in". Today the actions are a row of buttons under the facts.
5. **"Require a password change" is a switch** in the row "Password", on while the user must change it. Today one button whose label turns from "Require" to "Withdraw", and a note.
6. **The header of a user and a member shows the state only**: Active or Deactivated, and "Locked out". Two-factor, the verified address and the lockout's end are facts of the account card; the header has no room for them at 320 pixels.
7. **The role is one page with a band. Costly.** "Save" stands in the sticky band of the page header and in the bar below 768 pixels, as in the entry editor; "Delete the role…" is in the menu beside it. Today both are buttons at the foot of the form.
8. **A grant is a row of a list. Costly.** The permission in code, the marks "Plugin: …" and "Not among your permissions" as badges, what the catalogue says of it, its limits as tags ("Locales: de, fr"), and "Change the limits" as a disclosure in the row, open when the server refused a limit. Today the same as paragraphs, a definition list and a `details`. The note about grants not held is a warning alert under the list, shown while one is marked.
9. **The pick of a grant keeps two selects**, kind and permission, with "Add the grant" beside the second. A combobox over the whole catalogue was weighed and not taken: the text of an option says whether the user holds it, which a search would hide.
10. **The site of a role is a fact once the role exists**, beside the name; on a new role it is the select. As today.
11. **Super Admin and a Public role are the same page.** Super Admin has no pick, no removal and no limits; its note stands in the card. The notice of a Public role is an alert above the cards.
12. **A new API key is one page with a band**, in three cards: the key, what it reaches, its limits. "Create key" in the band; the back button replaces "Cancel".
13. **Expiry is one control**, the browser's date and time, with the time zone in its help. Today a date and a time field. As S3 decided for its date fields.
14. **The secret is shown on the page of the key, not in a dialog. Costly.** After a create or a rotate the page of the key opens with a card on top: the warning "Copy the secret now and keep it safe. It is not shown again.", the secret in a read-only field with a copy button, what a client does with it, "Copy the secret" and "Done". "Done" removes the card. Leaving while the card shows asks "Leave without the secret?". Today a dialog over the form; a dialog closes on Escape or a click beside it, and the secret is gone. The build keeps the secret in memory only and never in the address.
15. **The page of a key has two columns**: the facts and the addresses, and beside them rotate, expire and revoke, each a card with its field and its button. A revoked key shows the facts and its note only; an expired key keeps its addresses and "Revoke".
16. **The header of a key shows a short status** ("Secret replaced"); the row "Status" has the whole of it.
17. **Members: filters as menu buttons** in the toolbar, as S2 decided, and "Member groups" as a button of the page header. Today three selects and a link. "Add a member" stays a card under the list.
18. **"Delete…" of a member stands in the page header**; today under the account.
19. **Member groups: a table and the form beside it.** The description stands under the name. "Change" fills the form, whose title turns to "Change the group {0}", with "Cancel". Today a list and a form under it.
20. **A plugin is a card**: what it brings as facts, its endpoints in a disclosure, the switches of the sites beside them, and "Enabled in this site" or "Disabled in this site" as a badge in its header. Today a block of text with a fieldset.
21. **Dead-lettered jobs and failed deliveries are two cards with tables** under the list of jobs; the last error is cut at one line and whole on the page of the job. The purge of a handler is at the foot of the second card.
22. **The page of a job**: its last error as an alert on top, the facts in two columns, the attempts as a table of the whole width. "Retry" and "Cancel the job…" stand in the page header. The note that the status is followed is the footer of the facts.
23. **Diagnostics leads with health.** The checks and "Check again" are the first card; the startup report is the cards beside and under it. Insecure defaults also show as a warning on top of the page while there are any. Today the report comes first and health last. The changes of a drifted schema are a read-only text area; the assemblies are a disclosure.
24. **"Apply" stays** in the filters of the jobs: type and queue are exact names, not a search.

### Changed with the library's parts in administration

Nothing new: the pages use the parts of S1 to S3. The dialog of a confirmation is S3's trash dialog; the list of grants, roles, sessions and logins is the sortable list without handles, as S3's chosen entries.

## 3. Entries for `index.html`

```html
<li><a class="fl-link" href="records-users.html">records-users.html</a><span><code>users</code></span><span>Under the list: the pending invitations and “Invite a user”.</span></li>
<li><a class="fl-link" href="users-invitations.html#filled">users-invitations.html</a><span><code>users</code></span><span>The invitation: filled, invalid, refused, loading, none, read failed.</span></li>
<li><a class="fl-link" href="users-user.html">users-user.html</a><span><code>users/{id}</code></span><span>A user: account, roles, sessions, external logins.</span></li>
<li><a class="fl-link" href="users-states.html#above-reach">users-states.html</a><span><code>users/{id}</code></span><span>Refusals, a deactivated and a locked-out user, the own user, parts and page states.</span></li>
<li><a class="fl-link" href="roles-list.html">roles-list.html</a><span><code>roles</code></span><span>The roles the user manages.</span></li>
<li><a class="fl-link" href="roles-role.html#role">roles-role.html</a><span><code>roles/{id}</code></span><span>A role and its grants: limits open, invalid, refused, changed by another, in use.</span></li>
<li><a class="fl-link" href="roles-new.html#new">roles-new.html</a><span><code>roles/new</code></span><span>A new role: empty, a role of every site, invalid, refused.</span></li>
<li><a class="fl-link" href="roles-states.html#super-admin">roles-states.html</a><span><code>roles/{id}</code></span><span>Super Admin, a Public role and the page states.</span></li>
<li><a class="fl-link" href="api-keys-new.html#new">api-keys-new.html</a><span><code>api-keys/new</code></span><span>A new key: empty, filled, invalid, refused.</span></li>
<li><a class="fl-link" href="api-keys-key.html#key">api-keys-key.html</a><span><code>api-keys/{id}</code></span><span>A key: the secret shown once, rotate, expire, revoke, its states.</span></li>
<li><a class="fl-link" href="api-keys-states.html#loading">api-keys-states.html</a><span><code>api-keys/{id}</code></span><span>The page states of a key.</span></li>
<li><a class="fl-link" href="members-list.html">members-list.html</a><span><code>members</code></span><span>The members, their filters and “Add a member”.</span></li>
<li><a class="fl-link" href="members-member.html">members-member.html</a><span><code>members/{id}</code></span><span>A member: account, groups, sessions, external logins.</span></li>
<li><a class="fl-link" href="members-states.html#deactivated">members-states.html</a><span><code>members</code>, <code>members/{id}</code></span><span>The states of a member and of the list.</span></li>
<li><a class="fl-link" href="members-groups.html#g-groups">members-groups.html</a><span><code>members/groups</code></span><span>The member groups and their form, with their states.</span></li>
<li><a class="fl-link" href="plugins.html#plugins">plugins.html</a><span><code>plugins</code></span><span>The plugins and their switch for each site, with their states.</span></li>
<li><a class="fl-link" href="records-jobs.html">records-jobs.html</a><span><code>jobs</code></span><span>Under the list: dead-lettered jobs and failed event deliveries.</span></li>
<li><a class="fl-link" href="jobs-states.html#refused">jobs-states.html</a><span><code>jobs</code></span><span>The states of the dead letters.</span></li>
<li><a class="fl-link" href="jobs-job.html#dead-lettered">jobs-job.html</a><span><code>jobs/{id}</code></span><span>A job and its attempts, in each status, with its refusals.</span></li>
<li><a class="fl-link" href="diagnostics.html#well">diagnostics.html</a><span><code>system/diagnostics</code></span><span>Health and the startup report: all well, problems, the states.</span></li>
```

The two existing entries of `records-users.html` and `records-jobs.html` change their text as above; `records-api-keys.html` keeps its entry (its "New key" and its row "Website" now link to the new pages).

## 4. Stand-ins and proposed library issues

No rule was added to any stylesheet. These are places where a part of the library is used for something it was not named for, or where the pages do without a part.

1. **A list of rows with an action, without sorting.** Roles of a user, grants, groups of a member, sessions, logins: all on `fl-sortable-list` without handles, as S3's chosen entries. Proposed issue: *"A plain item list. The sortable list is used in five places of the admin for rows that are never sorted: a content, an action at the end, and for a tall row the action at the top. Offer the row as a part of its own (`fl-item-list`), or document the sortable list without handles as that part, with a modifier that puts the action at the top of a tall row."* Until then a grant puts its remove button in the first line of its content.
2. **Text in two lines** (a session and its sign-in time, a group and its description) uses `fl-avatar__text` without an avatar. Proposed issue: *"A two-line text (a title and a muted line under it) outside the avatar: the admin uses `fl-avatar__text` for it in lists and table cells."*
3. **A filter input in a toolbar.** Type and Queue of the jobs stand in `fl-toolbar__search`, which is the only child of the toolbar with a width of its own; in a `fl-toolbar__group` a text input makes the group wrap its last control. Proposed issue: *"A text input in a toolbar group: the group is sized before the input takes its width, so the control after it wraps at every width. Give the toolbar a child for a filter input, or let the search child be used twice by name."*
4. **A long badge in the page header** does not wrap and pushes the page wider than 320 pixels ("Locked out until 2 Dec 2026, 09:40"). The pages keep header badges short. Proposed issue: *"The state of a page header overflows at 320 pixels with two badges or a long one; let it wrap under the title."*
5. **A paragraph in a card body or in a row** keeps the browser's margins, as S2 noted for the dialog. The pages use a `div` for a sentence of help. Covered by the library's open point on text in a stack; no new issue.
6. **Muted help text outside a field** (the description of a grant, the intro of a card) has no part; it is plain text in the colour of the body. Proposed issue: *"A muted line of help outside a field."*
7. **A value with its action in a description list** ("Active" and "Deactivate") is a cluster inside the `dd`. Works without a rule; listed so that the build writes it once as a component of the admin.
8. **Code names** (permissions, prefixes, job types, handlers) are plain `code` elements, as in S2.

## 5. New texts

All other texts are today's, word for word.

- Confirmations: "Revoke the invitation?", "The invitation to {0} is revoked: its link no longer works, and the address gets none of its roles. To invite the address again, send a new invitation.", "Revoke"; "Reset two-factor sign-in?", "The authenticator and the recovery codes of {0} are removed and its sessions end; a role that requires two-factor sign-in asks it to enrol again.", "Reset two-factor sign-in…"; "End the session?", "The session of {0}, signed in {1}, ends at its next request. {2} signs in again to go on there.", "End the session"; "Remove the login?", "{0} can no longer sign in through {1}, and its sessions end. The server refuses to remove a user's last way to sign in.", "Remove the login"; "Delete the role?", "The role {0} of {1} is deleted, with its {2} grants. This cannot be undone. The server refuses it while users, API keys that are not revoked or member groups hold the role.", "Delete the role…"; "Delete the member?", "Delete…"; "Delete the group?", "The group {0} is deleted. Its {1} members leave it and lose what its role gives them. This cannot be undone."; in "Expire {0}?": "An expiry is only brought forward, so this cannot be undone."; in "Cancel the job?": "A retry runs it at once, not at the time it was set for."; "Cancel the job…", "Purge…".
- Toasts where today has a line only for a screen reader or none: "The role {0} was removed.", "The role was added.", "The user was deactivated.", "The user was reactivated.", "Its sessions ended, and it cannot sign in until it is reactivated.", "The two-factor sign-in of the user was reset.", "The user must change its password at its next sign-in.", "The invitation to {0} was revoked.", "It can be accepted until {0}.", "The secret was copied.".
- Users: "Roles of the new user", "Role", "Open until", "Sent", "Require a password change", "Must be changed at the next sign-in.", "Locked out", "The user has no role.", "No invitation is waiting to be accepted.", "User not found", "There is no user at this address.".
- Roles: "The roles you manage. A role gives its holders the permissions it grants, in its site or in every site.", "Not saved yet", "Unsaved changes", "More role actions", "Remove the grant {0}", "Someone deleted it while you had it open.", "Not deleted: " before the text of a role in use.
- API keys: "What the key reaches", "Limits", "Key", "Copy the secret now and keep it safe. It is not shown again.", "Copy the secret", "Done", "Leave without the secret?", "The secret of {0} is shown only on this page, only now. If you have not copied it, clients cannot use the key until you rotate it for a new secret.", "Stay", "Leave", "Secret replaced", "The key was not created. Check the fields marked.", "API key not found", "API keys are not yours to manage here", "The roles, sites and content types could not be read.", "A key needs a role, so the form is not shown.".
- Members: "The people who sign in to the sites, not to this admin.", "The members of a group hold its role. Row rules read the groups of a member by their names.", "There is no member at this address.".
- Plugins: "Enabled in this site", "Disabled in this site".
- Jobs: "Job not found", "The job no longer exists", "Last error" as the title of the alert.
- Diagnostics: "2 settings are ones that only suit a developer machine. They are listed under the startup report." ("{0} settings…"), "Changes".
- Sample only, not texts of the admin: the descriptions of roles, groups, permissions, health checks, and the errors of jobs.

## Unsettled

- The frame of the new pages is a copy of `records-users.html` as it stood on 6 December 2026. A later change of the frame must be made in these pages too.
- `roles-states.html` draws Super Admin and the Public role with the page header in the page, not in a sticky band, because a file with several states has one band; the build uses the band of `roles-role.html` for every role.
- The names of the permissions, row rules and health checks in the samples follow the code where it has them (`content.{type}.{action}`, `roles.manage`); the others are made up.
- The routes in "What feeds administration" are those found in the client of today's admin; where only the method of `IManagementApi` is named, the route was not looked up.
