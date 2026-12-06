# Slice S4, administration: hand-off

Ready to paste: parts 1 and 2 go into `README.md`, part 3 into `index.html`, part 4 becomes library issues, part 5 goes to the resource files of the build. No stylesheet was needed: `design-s4-administration.css` does not exist, and no page links one.

The screens are designed anew, not carried over from today's admin: today's pages were read for what they do, not for how they look. Every route and every call of the Management API is today's. The decisions of this slice are named A1 to A34, so that they do not clash with the numbers the README already uses.

Two things asked for with this slice:

- **"Apply" in `records-jobs.html`.** It wrapped at every width, because the two inputs stood in one toolbar group whose width the browser works out before the inputs take theirs. Type and Queue now stand in a `fl-toolbar__search` each, which has a width of its own, and "Apply" in a group after them. One row at 1440 pixels; one control a row at 320.
- **The mixed state of the header checkbox (#3773).** No `records-*.html` has a selection column, so nothing changed. The record lists of administration have no bulk action today.

## 1. README: the screens of slice S4, administration

### The screens of slice S4, administration

The pages of administration: users and their invitations, roles and their grants, API keys, members and their groups, plugins, jobs and diagnostics. Each route is today's; a tab is a query on its route (A1).

| File | Route | State |
| --- | --- | --- |
| `records-users.html` | `users` | The tab "Users" of the page; "Invite a user" in the page header |
| `records-users.html#invite-dialog` | `users` | The invitation, empty |
| `users-invitations.html#invitations` | `users?tab=invitations` | The tab "Invitations": address, roles, sent, open until, "Revoke" |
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
| `members-groups.html#groups` | `members/groups` | The tab "Groups": name, description, role, members, "Change", "Delete…"; "New group" in the page header |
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

### Kept as today, not drawn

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
- **A3. A short form is a dialog, opened from the primary button of the page header.** "Invite a user", "Add a member", "New group" and "Change" of a group, "Change…" of a member's display name. The list stays in view behind it and gets the whole width. A refusal of the server shows in the dialog, which stays open. Today the invitation and the new member are a block under their list, the group form stands under the list of groups, and the display name is a form inside the account card.
- **A4. These four dialogs have no question before unsaved input is dropped.** Decided: a modal dialog holds the page, so there is no way to leave the page with it open; "Cancel" and Escape close it and drop what was typed, without a question. Today the four forms are part of their page, and the page asks "Leave with unsaved changes?" before a route change while one of them is filled. The long forms (a role, a new API key) keep that guard.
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
- **A19. A permission the user does not hold stays tickable and is marked** with a lock ("Not among your permissions"), and the warning above the tabs says that the server refuses the save while one is granted. As today, where the option text says so. Disabling the box would hide why.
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
- **A28. The groups are a table of the whole width** with the description as a column. "Change" opens the dialog filled. Today a list and a form under it.
- **A29. "Delete…" of a member stands in the page header**; today under the account.

### Plugins, jobs, diagnostics

- **A30. A plugin keeps today's card** (what it brings as a description list, the switches of the sites as a group). New: "Enabled in this site" or "Disabled in this site" as a badge in the header of the card, the endpoints in a disclosure, and the answer of a switch as a toast.
- **A31. The purge of a handler is a button of the page header** on the tab of the failed deliveries; the handler is chosen in its dialog, which says what a purge does. Today a select and a button under the list, then a question.
- **A32. The page of a job**: its last error as an alert on top (today a row of the facts), the facts in two columns, the attempts as a table of the whole width. "Retry" and "Cancel the job…" stand in the page header. The note that the status is followed is the footer of the facts, shown while the job is running, or pending and due, as today. A change of the status while it is followed is a toast; today it is only announced to a screen reader. The last error of a dead letter is cut at one line in the tables and whole on this page.
- **A33. Diagnostics opens with four tiles**: health, pending migrations, schema, insecure defaults, each with its value and one line of why, each a link to its card. Whether the instance needs attention is read in a second; today the page is one long report with health at its end. Under the tiles the health checks come first, then the report. The tiles are left out while the report or the checks are not there, where the cards say why. The changes of a drifted schema are a read-only text area.
- **A34. "Apply" stays** in the filters of the jobs: type and queue are exact names, not a search.

### Changed with the library's parts in administration

The pages use the parts of S1 to S3 and five the admin had not used before: tabs (as links and, in a card, as tabs), the drawer, the combobox with several values, the radio group and the stat tile. The dialog of a confirmation is S3's trash dialog.

## 3. Entries for `index.html`

```html
<li><a class="fl-link" href="records-users.html">records-users.html</a><span><code>users</code></span><span>The tab “Users”, with “Invite a user”.</span></li>
<li><a class="fl-link" href="users-invitations.html#invitations">users-invitations.html</a><span><code>users?tab=invitations</code></span><span>The tab “Invitations” and the invitation dialog, with their refusals and states.</span></li>
<li><a class="fl-link" href="users-user.html">users-user.html</a><span><code>users/{id}</code></span><span>A user: account, roles, sessions, external logins.</span></li>
<li><a class="fl-link" href="users-states.html#above-reach">users-states.html</a><span><code>users/{id}</code></span><span>Refusals, a deactivated and a locked-out user, the own user, parts and page states.</span></li>
<li><a class="fl-link" href="roles-list.html">roles-list.html</a><span><code>roles</code></span><span>The roles the user manages.</span></li>
<li><a class="fl-link" href="roles-role.html#role">roles-role.html</a><span><code>roles/{id}</code></span><span>A role: the grid of grants, all grants as a list, the limits in a drawer, invalid, refused, changed by another, in use.</span></li>
<li><a class="fl-link" href="roles-new.html#new">roles-new.html</a><span><code>roles/new</code></span><span>A new role: empty, a role of every site, invalid, refused.</span></li>
<li><a class="fl-link" href="roles-states.html#super-admin">roles-states.html</a><span><code>roles/{id}</code></span><span>Super Admin, a built-in role, the Public roles and the page states.</span></li>
<li><a class="fl-link" href="api-keys-new.html#new">api-keys-new.html</a><span><code>api-keys/new</code></span><span>A new key: empty, filled, invalid, the roles not read, refused.</span></li>
<li><a class="fl-link" href="api-keys-key.html#key">api-keys-key.html</a><span><code>api-keys/{id}</code></span><span>A key: the secret shown once, rotate, expire, revoke, its states.</span></li>
<li><a class="fl-link" href="api-keys-states.html#loading">api-keys-states.html</a><span><code>api-keys/{id}</code></span><span>The page states of a key.</span></li>
<li><a class="fl-link" href="members-list.html#members">members-list.html</a><span><code>members</code></span><span>The tab “Members”, its filters and the dialog “Add a member”.</span></li>
<li><a class="fl-link" href="members-groups.html#groups">members-groups.html</a><span><code>members/groups</code></span><span>The tab “Groups” and the dialog of a group, with their states.</span></li>
<li><a class="fl-link" href="members-member.html">members-member.html</a><span><code>members/{id}</code></span><span>A member: account, groups, sessions, external logins.</span></li>
<li><a class="fl-link" href="members-states.html#added">members-states.html</a><span><code>members/{id}</code></span><span>A member just added, and the states of a member.</span></li>
<li><a class="fl-link" href="plugins.html#plugins">plugins.html</a><span><code>plugins</code></span><span>The plugins and their switch for each site, with their states.</span></li>
<li><a class="fl-link" href="records-jobs.html">records-jobs.html</a><span><code>jobs</code></span><span>The tab “Jobs”.</span></li>
<li><a class="fl-link" href="jobs-dead-letters.html#dead-letters">jobs-dead-letters.html</a><span><code>jobs?tab=dead-letters</code></span><span>The tab “Dead-lettered”, with its states.</span></li>
<li><a class="fl-link" href="jobs-deliveries.html#deliveries">jobs-deliveries.html</a><span><code>jobs?tab=deliveries</code></span><span>The tab “Failed deliveries” and the purge of a handler, with their states.</span></li>
<li><a class="fl-link" href="jobs-job.html#dead-lettered">jobs-job.html</a><span><code>jobs/{id}</code></span><span>A job and its attempts, in each status, with its refusals.</span></li>
<li><a class="fl-link" href="diagnostics.html#well">diagnostics.html</a><span><code>system/diagnostics</code></span><span>The four tiles, health and the startup report: all well, problems, the states.</span></li>
```

The two existing entries of `records-users.html` and `records-jobs.html` change their text as above; `records-api-keys.html` keeps its entry (its "New key" and its row "Website" now link to the new pages).

## 4. Stand-ins and proposed library issues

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

## 5. New texts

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

## Unsettled

- The frame of the new pages is a copy of `records-users.html` as it stood on 6 December 2026. A later change of the frame must be made in these pages too.
- `roles-states.html` draws its roles with the page header in the page, not in a sticky band, because a file with several states has one band; the build uses the band of `roles-role.html` for every role.
- The drawer of "2 grants" lists the grants; "Change" of one opens the limits drawer for it. Whether that is a second drawer over the first or the same drawer turning is left to the build.
- How the `origin` of a job reads on the wire (`admin`, `job`, …) was taken from the enum `Origin`; the samples write it in lower case.
- The permissions of the plugins in the samples are made up, except that Media is a plugin.
- The routes in "What feeds administration" are those found in the client of today's admin; where only the method of `IManagementApi` is named, the route was not looked up.
