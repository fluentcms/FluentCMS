# 0015 Keep an autosave per user beside the entry

## Status

Accepted. It settles [#4276](https://github.com/fluentcms/FluentCMS/issues/4276), and is built for 1.4.0.

## Date

2026-12-29

## Context

Row 6.15 of the [specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/06-publishing-workflow-versioning.md) asks for debounced draft saves that make no full version until an explicit save, and that notice conflicts. Row 3.20 of the [admin UI](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/03-admin-ui.md) asks for the same in the editor, checked against the entry's version. Both are a Should. What exists to build on (section 4.5 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md), sections 2.4 and 4.5 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md), and the code):

- **A save.** `ContentService.SaveAsync` checks the permission and the row rule, compares `If-Match` with `cms_document.draft_version`, validates, runs the hooks, writes the draft rows and the references, adds 1 to `draft_version`, writes an immutable row of `cms_version`, and raises `EntryDraftSavedEvent`, which reaches the outbox, the webhooks, the search index and the activity log. It ends a pending scheduled publish of the locale (`FCMS2409`) and makes a workflow approval stale. A type keeps 50 versions by default.
- **The draft is shared.** Every editor of the entry, a preview token and the MCP tools read the same draft, and a publish copies it.
- **The entry form.** It keeps the fields the user changed since the read, tracks itself in `IFormDraftStore` while there are any, and sends the whole draft with `If-Match`. A 412 opens the conflict dialog: keep mine, take theirs, or choose per field.
- **What is kept today.** Only the end of a session, or a reload for another interface language, writes the unsaved changes, to `sessionStorage`. A closed tab, a crash or another device loses them.

## Decision

We will keep what a user has typed and not saved as an **autosave of that user**, in a system table of its own beside the entry. An autosave never changes the entry: the draft, its versions and everything that follows a save move only on an explicit save, which stays as it is today.

### 1. Where an autosave lives

| Option | For | Against |
| --- | --- | --- |
| A. In the entry's draft, without a new version | No new table; colleagues and the preview see the text at once | Half-typed text is in the shared draft, where another user's publish makes it public. Either `draft_version` stays, and `If-Match` no longer notices a change, or it moves, and every other open form gets a 412 every few seconds. The draft no longer equals its newest version. Validation and hooks run on unfinished text, or are skipped for the draft that is published |
| B. As versions marked as autosaves, collapsed at the next save | History shows them | All of A, and versions are no longer immutable, or push the real ones out of the cap |
| C. One working copy per entry and locale, shared by its editors | A colleague can take over unfinished work | Two people overwrite each other while typing, which needs a lock (row 6.14) or a merge (co-editing is a Won't) |
| D. One autosave per user, entry and locale | The entry, its versions and its readers are untouched; no user can overwrite another; it holds what the form already keeps | Nobody else sees unfinished work; a table, a retention job and six routes |
| E. In the browser only, in `localStorage` | No backend | Not on another device; unsaved content stays on a shared computer after sign-out; row 6.15 asks for the backend |

**We take D.** It is in core and not a plugin, since versioning is core (decision 47 of the [decisions log](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/12-decisions-log.md)).

### 2. What it holds

`cms_autosave`, one row per user, site, type, entry and locale:

| Column | Meaning |
| --- | --- |
| `id` | v7 primary key |
| `user_id` | the owner; the row goes with the user |
| `site_id` | the site of the request, also for a type every site shares; the row goes with the site |
| `type`, `entry_id`, `locale` | what the form edits. `entry_id` is the empty id for an entry not created yet, and `locale` is empty for a type that is not localized: never null, so that the unique key holds on every database |
| `base_version` | the draft version the form had read; 0 for a new entry or a new locale |
| `stamp` | a random value, new at every write and never reused, also after the row was removed; the `ETag` and the concurrency token |
| `fields` | JSON: the fields the user changed, under their API names, with their whole values |
| `updated_at` | when it was last written |

- **Only the changed fields**, as the form's own draft holds them. Restored over a newer read, they leave what others changed since as it is.
- **Not validated.** Unfinished text is what an autosave is for. The body is a JSON object within the request limit of 2 MB. A field the type does not have, or the caller may not write, is left out rather than refused, so that it does not stop the autosave of the others. Values are checked at the explicit save.
- **Read like a version.** A field renamed since is found under its former name, a field the type no longer has is dropped, and so are a field the caller may no longer read and a URL a write would refuse.
- **One per key.** A user has one autosave of a new entry per type, site and locale.

### 3. Who may use it

- An autosave belongs to a signed-in user. An API key or a service account gets the 403 that `/me/preferences` gives.
- Writing one needs what the save would need: `update` on the entry, its row rule and locale included, or `create` for a new entry. Reading needs the same, so a user who lost access to an entry no longer reads its fields here. Removing one's own needs nothing more.
- Nobody reads another user's autosave, an administrator included, and no endpoint says that one exists.

The rules are enforced in a service of core; the endpoints carry identity and intent only.

### 4. Endpoints

In the Management API, with the site and the locale of the request as on the other content routes:

| Route | Does |
| --- | --- |
| `GET /content/{type}/{id}/autosave` | the caller's autosave, with its `ETag`; 204 when there is none |
| `PUT /content/{type}/{id}/autosave` | writes it: `{ "baseVersion", "fields" }` |
| `DELETE /content/{type}/{id}/autosave` | removes it; 204 also when there is none |
| the same on `/content/{type}/autosave` | for an entry not created yet |

The answer of a `GET` and a `PUT` is `{ baseVersion, currentVersion, updatedAt, fields }`, the `PUT`'s without `fields`. `currentVersion` is the entry's draft version now.

### 5. Conflicts

- **Another editor saved.** The `PUT` still succeeds, since refusing it would lose typed text, and `currentVersion` differs from `baseVersion`. The form then says that the entry changed, while the user is still typing. The explicit save sends `If-Match` with the base version, and a 412 opens the conflict dialog, as today.
- **Two tabs of one user.** `PUT` and `DELETE` need `If-Match` with the `ETag` of the autosave, or `"0"` for none yet. Any other write since is a 412 with `FCMS3105`, and nothing is overwritten. The form then reads the autosave: it goes on if there is none, or if it holds what the form last sent, as after an answer that was lost. Otherwise it stops autosaving, says that the entry is open elsewhere, and keeps its changes as it does today.

### 6. What an autosave leaves alone

No version, status, `updated_at` or `updated_by` of the entry. No hook, event, activity row or webhook. No search index, reference, schedule or workflow stage. The Delivery API, preview tokens, GraphQL, MCP, the clients and transfer packages neither read nor write it, and a publish, a bulk action or a scheduled job goes on as if it were not there.

### 7. How long it is kept

- The form removes it after a save and when the user discards the changes. What was typed while the save ran replaces it instead, on the new version and, after a create, under the new entry.
- If the removal for an entry that exists is lost, the next load removes an autosave whose values the entry already has. One that still differs, such as where a hook changed a saved value or a block got its id, comes back as the user's changes on its old base version, so a save of it meets the conflict dialog and overwrites nothing unseen.
- Purging the entry removes it, in the same transaction. The trash keeps it for a restore, within the retention time.
- The daily job `content.autosave.prune` removes those not written for 30 days, which also covers a deactivated user. `FluentCms:Content:AutosaveRetention` changes the time.
- `FluentCms:Content:Autosave` set to `false` turns it off. The endpoints then answer 404 with a new code, `FCMS2415`, and the job goes on removing.

### 8. The admin

- **When it sends.** Two seconds after the last change, at least every ten seconds while the user types, and when the form is left or the tab is hidden. One request runs at a time, and a save waits for it. That is at most about 30 requests a minute, of the 300 a user has; a 429 makes the form wait.
- **What it shows.** A state beside Save that never reads as saved: "Unsaved changes, kept at 14:05". Save and Publish stay as they are.
- **Restoring.** Opening the entry puts the changes back over a fresh read, as a restored draft does today, with a notice that says when they were kept, and that the entry changed since if it did. The notice offers "Discard my changes".
- **A new entry** opens empty and offers the text kept for one, to continue or to discard, and writes no autosave until the user answers. It may be the text of an entry another tab is still creating, or of one that was created while the answer or the removal was lost, and put back unasked it would be saved twice.
- **Leaving.** With every change kept, leaving the form no longer asks. It asks as today while a change is not kept. Leaving, a site switch and a sign-out keep the autosave, also when the user confirms the question; only a save or a discard removes it.
- **Fallback.** With an older server, autosave off, or a request that fails, the form does what it does today: it asks before it is left, and the end of a session writes `sessionStorage`. When a draft there and the server's autosave both exist and differ, the notice asks which to keep, and nothing is written until then: the user may have gone on with the entry on another device since.
- **Not in** the panel that creates a related entry, nor the forms of the administration area, which may hold secrets.

### Left out of the first release

- Showing that a colleague has unsaved changes, and locks (row 6.14, a Should of its own).
- A preview of unsaved changes (row 3.23).
- A list of the user's unsaved work across entries.
- Autosave in the clients, GraphQL, MCP and the SDK, and a switch per content type.

## Consequences

- Typed work survives a closed tab, a crash and a change of device, and no reader or colleague meets unfinished text.
- The save path in core does not change. New are the table with a migration in each of the three providers, a service, six routes, a job, two options and one code. Nothing is added to the SDK, and no shipped contract changes.
- Unsaved text is now stored on the server for up to 30 days, which the 1.4.0 release notes and the [host configuration](../host-configuration.md) guide say, with how to turn it off.
- An upgrade on PostgreSQL and SQL Server needs `fluentcms migrate`, as a system migration does.
- An editor cannot see or take over a colleague's unsaved work. A later record can add that beside this one, with locks.

## Build issues

In order; each is one pull request with its documentation and tests.

1. **Add the autosave table, service and endpoints.** The table and its migrations, the service with its access rules and conflicts, the routes and their OpenAPI, the removal at a purge, the job and the options.
2. **Autosave in the entry form.** Sending, the state, restoring, discarding, leaving, the conflict notices and the fallback, with an end-to-end case for a closed tab and one for two editors. The drawing of the states goes first, in `admin/design`.
3. **Name autosave in the guides, the specifications, the roadmap and the 1.4.0 notes.** In the admin specification that is sections 2.4 (drafts, sign-out) and 4.5 (dirty guard), and in `admin/design/README.md` the row that leaves autosave out.
