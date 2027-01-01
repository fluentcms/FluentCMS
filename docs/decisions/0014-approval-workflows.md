# 0014 Build approval workflows as a first-party plugin on a publish gate in core

## Status

Accepted. It settles [#4206](https://github.com/fluentcms/FluentCMS/issues/4206), and is built for 1.3.0. [As built](#as-built) names where the code differs from the sections below; the choices stand.

## Date

2026-12-19

## Context

Approval workflows are the next item of "After 1.0.0" in the [roadmap](https://github.com/fluentcms/FluentCMS/blob/main/ROADMAP.md), after the rendering plugin of 1.2.0. Row 6.12 of the [specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/06-publishing-workflow-versioning.md) is a Should: configurable stages per type (Draft, In review, Approved), per-role transitions, assignees, comments on transitions, a required stage before publish, and notifications by email and in the admin. Row 6.13, also a Should, is a workflow engine extension point: task types such as group approval, an external check or a timed wait, which plugins add without forking the engine. Row 9.19 of [AI and agents](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/09-ai-agents.md) asks that agent drafts land in a review stage when workflows are on, and row 6.26 that none of it is gated behind a tier. The category's preamble says workflows are "built on the same state machine" as publishing. Decisions 13 and 47 of the [decisions log](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/12-decisions-log.md) keep core to schema, storage, REST, identity, versioning, the admin shell, the job runner and the event bus, with first-party features as plugins on the public SDK; decision 31 makes permissions role-based and additive; decision 16 has the admin poll until a SignalR channel comes.

What exists to build on (section 4.5 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md) and the code):

- **Publishing.** Status is per `(document, locale)` on `cms_document`: `Draft`, `Published`, `Modified`, `Unpublished` (`EntryStatus`). `IContentService.PublishAsync` copies the draft rows to the published rows under `content.{type}.publish`, reads the draft again before it copies and refuses a draft that moved (412). Every save, discard and version restore writes a version and moves `draft_version`; a save that changes a shared field also moves the draft version of every other locale of the entry, and raises no event for them (#3265). The code is in `src/FluentCMS.Core/Content/ContentService.Publishing.cs`, `ContentService.Bulk.cs` and `EntryStore.cs`.
- **Scheduling.** `cms_schedule` holds a pending publish or unpublish per locale with the draft version it was made for. The jobs `content.schedule.publish` and `.unpublish` (`ScheduledJobs.cs`) run as the system principal with the scheduler as `OperationContext.Actor`, read the scheduler's roles again and apply the checks of a schedule in full; a refusal fails the schedule for good. A save of the draft ends a pending scheduled publish of its locale with `FCMS2409`.
- **Hooks.** `IBeforePublishHook<T>` can cancel a publish with a code (`HookContext.Cancel`), answered 422 unless the code is catalogued. There is no hook on scheduling. In a scheduled job the hook's principal is the system; the scheduler is there as `Operation.Actor`, but built from its id alone, without claims (`JobExecutor.cs`), so a hook cannot check the scheduler's permissions.
- **Events.** The entry events of `FluentCMS.Sdk/Events/EntryEvent.cs`, dispatched after commit, in process and through `cms_outbox`. The activity log writes a row per event through `AddActivity`, which a plugin calls for its own events. The webhooks plugin maps a fixed list of event types to names in the pattern `content.*` (`WebhookEvents.cs`), so it can deliver only events whose types it can reference, which are the SDK's.
- **Authorization.** `IAuthorizationEvaluator` in `src/FluentCMS.Core/Authorization` is the one reader of `cms_role_permission`. A plugin declares permissions through `IPermissionProvider`, may name `Editor` or `Author` as default holders, and checks them with `IPermissionChecker.AllowsAsync(permission, site)`, which takes a site and no locale. A grant's row rule applies to content permissions only.
- **Agent-safe publishing (row 6.11).** Nothing in core treats `Origin.Mcp` differently: the MCP plugin exposes publish as a separate tool, and the origin is on every version and activity row.
- **Plugins.** A plugin references `FluentCMS.Sdk` and `FluentCMS.Plugins.Abstractions` only, keeps its tables under `cms_{plugin}_` in a `PluginDbContext<T>` with a migration set per provider, adds Management endpoints with `MapManagement`, jobs, outbox handlers, settings areas, MCP tools (`IMcpToolProvider`) and transfer sections (`ITransferContributor`), and is enabled or disabled per site (`cms_plugin_site`). `IEmailSender` is an SDK slot. The SDK has no way to read users: no name, email or role membership of a user id.
- **The admin.** An admin half contributes pages, menu items, a settings page, field editors, list cells, bulk and field actions, dashboard widgets and services ([writing an admin half](../admin-plugins.md)). Nothing contributes to the editor of one entry: the action on one entry was taken out of the contract before 1.0.0 (#3610). The editor's publish and schedule controls are core's.

## Decision

We will build approval workflows as **`FluentCMS.Plugins.Workflows`**, a first-party plugin, on three small seams that core and the SDK gain: a **publish gate** that core asks wherever an entry can be published, a read-only **user directory**, and the **entry panel** of the admin. Rules stay enforced once, in core's content service and the plugin's own service; the HTTP, MCP and GraphQL layers carry identity and intent only. Each part is below, with the options weighed; the choices as settled are listed at the end.

### 1. Where workflow state lives

| Option | For | Against |
| --- | --- | --- |
| A. In core: system tables, `IContentService` members, core endpoints and admin pages | No seam; publishing and stages in one transaction | Against decisions 13 and 47; a migration of system tables in each of the three providers; every host carries it, used or not; a second engine to keep beside publishing in the busiest code of core (`ContentService.Publishing.cs`) |
| B. A plugin on today's SDK only, gating with `IBeforePublishHook` | No change to core | A schedule cannot be refused when it is made, only failed when it runs; in the scheduled job the hook sees the scheduler only as an actor without claims, so a bypass cannot be checked against the scheduler's permissions; the admin and clients learn of the gate only by a refused publish; the plugin cannot read a user's email to notify, nor reach the entry editor |
| C. A plugin, on a publish gate, a user directory and an entry panel added to the SDK and the admin contract | Matches the core split; core keeps one rule (a closed gate refuses a publish) and enforces it on every path, the scheduled job included; the seams are generic, so another plugin (a legal check, a release) can use the gate | Three additive public surfaces, frozen once shipped |

**We take C.**

### 2. The publish gate (core and SDK)

`IPublishGate` (SDK, `FluentCMS.Publishing`), registered by a plugin as a service and owned by the plugin whose assembly defines it, as a hook is (4.13):

```csharp
public interface IPublishGate
{
    ValueTask<PublishGateResult> CheckAsync(PublishGateContext context, CancellationToken cancellationToken);
}
// PublishGateContext: type, entry id, locale, site, the draft version to publish, the operation
// (Publish, Schedule, ScheduledRun, Bulk) and the OperationContext.
// PublishGateResult: Open, or Closed(code, message, bypassPermission).
```

- **Where core asks it.** In `PublishAsync`, after the permission check and before the before-publish hooks; per item of a bulk publish; when a publish is scheduled or rescheduled (`ScheduleAsync`), so that a schedule that would fail is refused at once; and in the job `content.schedule.publish`, for the version the schedule holds. Not on unpublish, discard, restore or trash, and not on an import (`Origin.Import` keeps the states of its package), so nothing that withdraws content waits for a review.
- **What core does with a closed gate.** It refuses with a new code, `FCMS2413` (409, `Publishing needs a review`), carrying the gate's own code and message, unless the principal holds the gate's bypass permission in the site and asked to bypass (choice 6). A bypassed schedule keeps the bypass in its job's payload (12); in the scheduled job core checks the bypass permission against the scheduler's roles as they are now, as it already does for `content.{type}.publish`, so a bypass cannot outlive the role that gave it. The system principal, outside a scheduled job, bypasses, and the bypass is recorded.
- **Per-site enablement.** A gate of a plugin disabled in the operation's site is not asked, as its hooks are skipped (4.13).
- **Version, not flag.** A gate answers about the draft version it is given. A publish refuses a draft that another request moved since it was read, and a scheduled publish publishes only its version, so a gate that opens for version `n` does not let another writer's version `n + 1` through. One path does publish `n + 1`: a before-publish hook that changes the entry, which the publish writes over the draft and publishes (`ContentService.Publishing.cs`). The gate is not asked again for it, since a hook is code the host installed; the state is stale right after, so the next publish of that locale needs a new review.
- **Reads.** The Management read of one entry answers `publishGate` (`{ open, code, message, canBypass }`) for the caller and the locale read, so the admin and a client know before they try; a list does not, to keep a read of a page of entries free of a call per entry (choice 12).

### 3. The user directory (SDK)

`IUserDirectory` (SDK, `FluentCMS.Authorization`), implemented by core over `cms_user` and `cms_user_role`, read-only: `FindAsync(ids)` gives each active admin user's id, display name and email; `HoldersAsync(permission, site, locale)` lists the active users whose roles hold a permission there, at most a given number. It answers for admin users only, never members, API keys or service accounts. It is how the plugin checks an assignee and addresses a notification; no plugin may write a user through it. It checks no permission of its own, as `IJobDeadLetters` does not, so a plugin's endpoint that shows a user decides first that its caller may see one (here: holding `content.{type}.read` on the entry).

### 4. Definitions, and how a type gets one

| Option | For | Against |
| --- | --- | --- |
| A. In C# only, like content types | Versioned and reviewed with the code; the permissions of transitions are known at startup; testable in `FluentCmsTestHost` | An editor-in-chief cannot change who reviews without a deployment |
| B. In the admin only, as data | Changed at run time | Permissions that appear and vanish at run time, which `IPermissionProvider` and the default grants assume they do not; entries in flight move whenever someone saves a definition; another editor to build |
| C. Stages and transitions in C#; which workflow a type uses, per site, in a settings area of the admin | The shape is code, the attachment is data a site can change | Two places to look |

**We take C.** The host defines workflows when it adds the plugin:

```csharp
cms.AddPlugin<WorkflowsPlugin>(w =>
{
    w.Add("editorial", "Editorial review", wf => wf
        .Stage("draft", "Draft")
        .Stage("review", "In review")
        .Stage("approved", "Approved", s => s.RequiredForPublish())
        .Transition("submit", "draft", "review", t => t.ForAuthors().AllowAgents())
        .Transition("approve", "review", "approved", t => t.FourEyes())
        .Transition("reject", "review", "draft", t => t.CommentRequired())
        .OnEdit("draft")
        .ForTypes("article", "page"));
});
```

- **Rules checked at startup** (`FCMS18xx`, stopping the host as a bad schema does): names are lower kebab case, stage and transition names unique, one stage `RequiredForPublish` at most, `OnEdit` and every transition's ends are stages, the types exist, no type is in two workflows, and no transition is named `assign` or `bypass`, which are kept for the permissions of 6.
- **Attachment per site.** The settings area `workflows` (`settings.workflows.manage`) holds, per type, the workflow it uses in a site or `none`, with the code's `ForTypes` as the instance default. A type of `ContentScope.Global` takes the instance's value, since every site shares its entries.
- **Entries in flight when a definition changes.** A stage keeps its former names (`.Stage("review", "In review", s => s.FormerNames("in-review"))`), as a field does; a state that names a stage the workflow no longer has, under any name, is read as the workflow's first stage and rewritten so the first time it is read, with an activity row. An approval is never carried into a stage it was not given in. A workflow taken off a type in a site leaves its rows as history and gates nothing; put back, every entry starts at the first stage.

### 5. State, approvals and the state machine

- **Per locale.** State is kept per `(document, locale)`, as `cms_document` keeps status, so French can be in review while English is published; a type that is not localized has the one locale `""`. Fields shared by every locale are reviewed in whichever locale publishes them, which is how they are published today (4.5, "Shared fields").
- **A stage holds the version it was entered at.** Approval is of a draft version. A state whose version is not the entry's current draft version is stale: it reads as the workflow's `OnEdit` stage (the first by default), and the gate is closed. This covers a save, a discard, a version restore, the shared-field change through another locale that moves the version without an event, and a before-publish hook that changed what it published (2). The plugin also rewrites the state when it hears `EntryDraftSavedEvent`, `EntryDraftDiscardedEvent` or `EntryVersionRestoredEvent`, so that queues filtered by stage stay right, but the gate never depends on that handler having run.
- **Publishing does not move the stage.** After a publish, the approved version is what is published; the next save makes it stale and the entry starts again. An entry whose state is at the required stage for the current draft version may be published again, or scheduled, without a new review.
- **No state is the first stage.** An entry that has never moved is at the first stage, with no row. That is also the upgrade path: adding the plugin or attaching a workflow unpublishes nothing and changes no read of the Delivery API; the next publish of each entry needs the review.
- **Transitions** are explicit and named. A transition carries the draft version the caller acted on (`expectedVersion`) and is refused with `FCMS18xx` (409) when the draft moved, so a reviewer approves the text they read. A transition into the stage the entry is in is refused. An unpublish, a trash or a purge does not move the stage; a purge deletes the entry's rows, and a site's deletion its site's rows.

### 6. Transitions, roles and permissions

| Option | For | Against |
| --- | --- | --- |
| A. A transition names roles | Reads like the specification ("per-role transitions") | Roles are data, per site, renamed and deleted at run time; a second permission model beside grants |
| B. A transition is a permission, granted to roles as any other | Additive grants as decision 31 says; site limits, default roles and the roles editor work as they do; the permission is known at startup because definitions are code | One permission per transition in the roles editor |

**We take B.** Each workflow declares `workflows.{workflow}.{transition}` and `workflows.{workflow}.assign`, with `Author` given the transitions marked `ForAuthors()` and `Editor` all of them by default, and `workflows.{workflow}.bypass`, given to no built-in role (Super Admin holds `*`). A transition also needs a content permission on the entry, checked by reading or writing it through `IContentService` as the caller: `content.{type}.update` to leave the first stage and `content.{type}.read` for any other, so the row rule and the locale limit of the caller's content grant decide which entries and locales it may move. `FourEyes()` refuses the transition to the principal that made the transition into the current stage and to the author of the current draft version, the last to save it; it is on by default for a transition into the required stage.

**Who may skip a stage.** A definition may have a transition that skips one (`draft` to `approved`), given to whom the host wants. Publishing past a closed gate needs `workflows.{workflow}.bypass` and an explicit request: `BypassGate` on `PublishOptions`, `ScheduleRequest` and `BulkRequest` in the SDK, and `bypassGate=true` on the REST publish, bulk publish and schedule (choice 6). The bypass is an activity row and a field of `EntryPublishedEvent`'s activity details, never silent.

**Scheduled publishing.** A schedule of a publish is refused while the gate is closed for the draft version, unless bypassed as above; at its time the job asks the gate again for that version, with the scheduler's permissions. A schedule pending when a workflow is attached to its type therefore fails at its time with `FCMS2413`, which the activity log and the admin's failed schedules show.

### 7. Assignees, comments and notifications

- **Assignees.** Admin users only, per `(document, locale)`, set on a transition or with `workflows.{workflow}.assign`. An assignee must hold the permission of a transition out of the stage in the entry's site and locale, checked through `IUserDirectory`. An entry with no assignee is in the queue of everyone who holds such a transition. Assignment is kept until the stage changes. Roles as assignees are left out: "anyone who may approve" is what the unassigned queue already is.
- **Comments.** A transition may carry a comment, plain text of at most 2000 characters, required when the transition says so. Comments are in the transition history, shown to whoever may read the entry in that locale; they are not content, not in versions, and not in transfer packages.
- **In the admin.** `cms_workflows_notification` holds a row per recipient: an assignment, a transition of an entry the user is assigned to or submitted, and a rejection of a user's submission. The admin half shows a dashboard widget, "My reviews", with the count of what waits for the user, and a page with the queue and the notifications, which mark read. The admin polls, as decision 16 says, when the widget or the page is shown.
- **Email.** By default email goes only to assignees and to the submitter of the entry's current review. A job of the plugin on the `mail` queue sends one message per such notification through `IEmailSender`, naming the entry by its type, its label and a link to it in the admin, and never quoting its fields beyond the label. A user turns email off for themselves on the plugin's page; the settings area `workflows` turns it off for a site. With no assignee, the holders of a transition out of the stage get an in-admin notification, at most 50 per transition, and no email; the queue shows the entry to all of them.

### 8. Events, webhooks and the activity log

The plugin raises, through `IEventBus`, events whose types are in the SDK (`FluentCMS.Events`), so that the webhooks plugin, which cannot reference another plugin, can deliver them, and so that a host or another plugin can handle them:

- `EntryStageChangedEvent(Type, EntryId, Locale, Version, Workflow, Transition, FromStage, ToStage)`, webhook name `content.stage_changed`;
- `EntryAssignedEvent(Type, EntryId, Locale, Version, Workflow, AssigneeIds)`, webhook name `content.assigned`.

Neither carries the comment or an email address. The plugin adds `workflows.stage_changed` and `workflows.assigned` with `AddActivity`, which names their outbox handlers `activity.workflows.*`, and core writes the bypass of a gate as `content.publish_gate_bypassed`.

### 9. APIs

- **Management endpoints of the plugin**, under `/api/management/v1/workflows` (`MapManagement`), each checked in the plugin's `WorkflowService`, never in the endpoint:
  - `GET /workflows`: the workflows in the site and the types that use them, for a caller who may read one of those types;
  - `GET /workflows/entries/{type}/{id}?locale=`: the stage, its version, whether it is stale, the transitions the caller may take, the assignees, the history with comments, and the gate;
  - `POST /workflows/entries/{type}/{id}/transitions/{transition}` with `expectedVersion`, `comment` and optional `assignees`;
  - `PUT /workflows/entries/{type}/{id}/assignees`;
  - `GET /workflows/queue?stage=&type=&assignee=me|none|{id}&locale=`: entries waiting for a transition the caller may take, paged by cursor;
  - `GET /workflows/notifications` and `POST /workflows/notifications/read`;
  - `PUT /workflows/me/preferences` for the email opt-out.
- **Core**: `FCMS2413`, `bypassGate` on publish, bulk publish and schedule, and `publishGate` on the read of one entry.
- **Publish options.** `LocaleWriteOptions` is shared by publish, discard and version restore, so publish gets a type of its own: `PublishOptions` (`Locale`, `ExpectedVersion`, `BypassGate`), taken by a new overload of `PublishAsync` on `IContentService` and `IContentService<T>`. The overload is a member with a default implementation, which calls the existing one and refuses `BypassGate`, so the shipped interfaces stay compatible; core implements it. `ScheduleRequest` and `BulkRequest` gain `BypassGate` as an init-only property.
- **SDK**: `IPublishGate` and its records, `PublishOptions` and the `PublishAsync` overloads, `BypassGate` on `ScheduleRequest` and `BulkRequest`, `IUserDirectory`, the two events, and their public API entries. `IContentService` gains no workflow member: transitions are the plugin's service, which host code resolves as `IWorkflowService` from the plugin's package.
- **MCP.** The plugin adds tools through `IMcpToolProvider`: `workflow_state` to read an entry's stage and history, and `workflow_transition` limited to transitions marked `AllowAgents()`, which by default no transition into the required stage may be. The MCP `publish` tool goes through `PublishAsync`, so the gate holds for agents with no change to the MCP plugin. Row 9.19: a workflow may name `AgentDraftStage`, into which a draft saved with `Origin.Mcp` is moved by the plugin's handler, its history naming the agent's client and origin. Reviewers see what the versions already hold: the origin, the client and whom the agent acted for, beside the comment of a transition the agent took itself. (Corrected in [#4220](https://github.com/fluentcms/FluentCMS/issues/4220): this said that they see the message the agent wrote, but no save takes one, over MCP or REST. The message of a version is a note of core's, on a discard, a restore or a change made through another locale.) The prompt the agent was given is left out on purpose: it is typed into the agent's own client, and the host never receives it.
- **GraphQL.** Publishing through a mutation meets the gate, since it calls the content service. No workflow queries or mutations in the first release ([ADR 0006](0006-one-graphql-schema-per-instance.md) keeps one schema per instance, and the GraphQL plugin cannot reference this one).
- **Clients.** `FluentCMS.Client` and `@fluentcms/client` need nothing to see `FCMS2413`, which they surface as any problem; they gain `bypassGate` on publish and the `publishGate` of a read, additive members. Workflow calls stay out of both clients in the first release, since what calls them is the admin and the tool.

### 10. The admin

- **The entry panel**, a new contribution kind of `FluentCMS.Admin.Abstractions`: `[EntryPanel(name)]` on a component deriving from `EntryPanelBase`, listed as `entryPanels` in the manifest, for content types the attribute names or all, with a permission. The editor draws it beside versions and schedules, with the type, id, locale, draft version and status, and a `Changed` callback that makes the editor read the entry again. It is the slot #3610 removed for actions on one entry, shaped as a panel so that it can hold a form.
- **The editor** reads `publishGate` from the entry it shows: a closed gate disables publish and schedule with its message, and shows "Publish without review" to a caller with `canBypass`, behind a confirmation.
- **The admin half of the plugin** has the entry panel (stage, transitions with a comment and assignees, history), the queue page `/workflows` with filters, the "My reviews" widget, and the settings page of the area `workflows` (which type uses which workflow in the site, email on or off).
- A stage column in the core lists of entries is left out: the queue page is the list by stage.

### 11. The extension point (row 6.13)

| Option | For | Against |
| --- | --- | --- |
| A. With the first release: a public task-type contract in the SDK | One release | The contract would be frozen before one real task type outside the plugin tried it; the first release grows by half |
| B. Later, with the data shaped for it now | The first release stays small; the contract is designed against the built-in approval | A second minor release before a plugin can add a task |

**We take B**, for 1.4.0 or later. What is shaped now so that it is additive then: a stage holds a list of tasks, and the first release's only task type is the built-in `approval` (one transition by one holder of its permission); `cms_workflows_task` has a row per task of the current stage with its type, status and `data` json; the read of an entry answers `tasks[]`; and a transition out of a stage is allowed when its tasks are done, which for `approval` is the transition itself. A later `IWorkflowTaskType` in the SDK (group approval with a quorum, an external check answered by a callback or a job, a timed wait) then adds types without a migration of the existing rows.

### 12. Storage, migrations and transfer

- **Tables of the plugin**, `cms_workflows_` on every provider, in the plugin's `PluginDbContext`, with an `Initial` migration in each of `Migrations/Sqlite`, `PostgreSql` and `SqlServer` ([plugin migrations](../plugin-migrations.md)):
  - `cms_workflows_state (document_id, locale, site_id, type, workflow, stage, version, entered_at, entered_by_kind, entered_by_id, entered_by_name)`, keyed by document and locale;
  - `cms_workflows_task (document_id, locale, task, type, status, data, updated_at)`;
  - `cms_workflows_assignee (document_id, locale, user_id, assigned_at, assigned_by_id)`;
  - `cms_workflows_transition (id, document_id, locale, site_id, workflow, transition, from_stage, to_stage, version, actor_kind, actor_id, actor_name, origin, client_id, comment, occurred_at)`, the history, kept with the entry and removed by its purge;
  - `cms_workflows_notification (id, user_id, site_id, kind, document_id, locale, transition_id, created_at, read_at, emailed_at)`, with a retention job (90 days by default);
  - `cms_workflows_preference (user_id, email)`.
- **No system table changes.** Core gains code (the gate's calls, `FCMS2413`, `publishGate`, `IUserDirectory`) and no migration. A bypassed schedule must remember the bypass for its run, and `cms_schedule` has no column for it, so it goes into the payload of its job: `ScheduledPayload`, internal to core and stored as JSON in `cms_job.payload`, gains `BypassGate`. The schedule and its job are written in one transaction, a reschedule writes a new job from its own request, and the job reads the schedule and its payload together, so the bypass is always that of the request that set the time. A job adapter that keeps jobs elsewhere keeps the payload with them.
- **Purge, trash and sites.** The plugin removes an entry's rows on `EntryPurgedEvent` and a site's rows on `SiteDeletedEvent`, taking `HoldSiteAsync` where it adds rows. Trash keeps them, so a restored entry is where it was.
- **Transfer.** Left out of the first release, as plugin data of the other first-party plugins is (the roadmap's P11 item): an imported entry keeps the states of its package and starts at the first stage of its workflow. An `ITransferContributor` for state and history can follow without a change to the SDK.

### Left out of the first release

- Workflows defined in the admin (option B of 4), and a stage column in core's lists.
- The public task-type contract of row 6.13, and the task types it names.
- A transition that publishes when it enters a stage ("approve and publish"); the publish stays its own step, behind the gate.
- Workflow state in transfer packages, workflow queries and mutations in GraphQL, workflow calls in the clients, and commands of the `fluentcms` tool.
- Roles or groups as assignees, due dates and reminders on a stage (row 6.22 is a Could), mentions and threaded comments (row 3.29 is a Could).
- Live updates of the queue over SignalR (decision 16).
- Gating unpublish, and approval for permission changes (row 4.26, a Could).
- The prompt an agent was given, which row 9.19 asks reviewers to see: the host never receives it (9).
- Email to everyone who may act on an unassigned entry; they get the in-admin notification.

## Not taken

- **Approval as a fifth `EntryStatus`.** Status describes what is published; a review stage is orthogonal to it (a `Modified` entry can be in review), and widening a shipped enum of the SDK would be a break for every client that switches on it.
- **Gating by a before-publish hook alone** (option B of 1): it cannot refuse a schedule when it is made, nor check a bypass against the scheduler in the job.
- **Workflow definitions in the content type's attributes** (`[Workflow("editorial")]`): the attribute would put a plugin's concept into the schema and its snapshot, and a type could not use another workflow in another site.
- **Notifications through a new core notification centre.** Nothing else needs one yet; the plugin's table and widget are enough until comments and mentions (row 3.29) or locks (row 6.14) do.

## Consequences

- A new first-party plugin, `FluentCMS.Plugins.Workflows`, with an admin half, packed and released with the others and added to the reference host, with an architecture rule like the other plugins'.
- Core asks every registered gate on every publish path, scheduled runs included; a host without a gate pays one empty loop. The single-entry read pays one call per gate.
- Three additive public surfaces: `IPublishGate`, `IUserDirectory` and the workflow events in `FluentCMS.Sdk`, `PublishOptions` and `BypassGate` on `ScheduleRequest` and `BulkRequest` beside them, and the entry panel in `FluentCMS.Admin.Abstractions`, each in its `PublicAPI.Unshipped.txt` and under semantic versioning once 1.3.0 ships. The clients gain two additive members.
- New codes: `FCMS2413` in core and a range `FCMS1800` to `FCMS1839` for the plugin, in `ErrorCodeRegistry`.
- The webhooks plugin gains two event names. The MCP plugin needs no change.
- Rows 6.12 and 9.19 of the specification, section 4.5 and the plugin list of the backend specification, the admin specification's contribution kinds, decision 47's plugin list and the roadmap name the plugin, in the guide's build issue. A guide, `docs/workflows.md`, goes into `docs/guides/toc.yml`, and the 1.3.0 release notes name the plugin and the new SDK members.

## Decisions

The fifteen choices were settled in the review of [#4207](https://github.com/fluentcms/FluentCMS/pull/4207) on 2026-12-19, each as recommended, four with a change that the sections above include.

1. **Where it lives:** a first-party plugin on three seams: a publish gate in core, a user directory in the SDK and an entry panel in the admin contract.
2. **Names:** package `FluentCMS.Plugins.Workflows`, plugin `workflows`, tables `cms_workflows_`, permissions `workflows.{workflow}.{transition}`, `.assign` and `.bypass`, settings area `workflows`, codes `FCMS1800` to `FCMS1839` and core's `FCMS2413`. `assign` and `bypass` are kept: no transition may take either name.
3. **How a workflow is defined:** stages and transitions in C#; which workflow a type uses is set per site in the settings area.
4. **State:** per locale, as status is.
5. **What an approval holds:** the draft version it was given for; any change of the draft makes it stale.
6. **Bypassing the gate:** the bypass permission and an explicit `bypassGate` on the request, recorded in the activity log.
7. **Transitions and roles:** a permission per transition, granted through roles, with the content permission on the entry also required. The four-eyes rule, on by default into the required stage, refuses both the principal that made the transition into the stage and the author of the current draft version.
8. **Scheduled publishing:** a schedule is refused while the gate is closed, and the gate is asked again at the run with the scheduler's permissions; a schedule made before a workflow was attached fails at its run.
9. **Assignees and notifications:** users only; the unassigned queue for everyone who may act, with in-admin notifications to them; email by default only to assignees and submitters, with a per-user and a per-site opt-out; the admin polls.
10. **Events:** event types in the SDK, delivered by the webhooks plugin as `content.stage_changed` and `content.assigned`.
11. **The admin:** a new entry panel contribution kind, and an editor that reads the gate.
12. **The gate on reads:** `publishGate` on the single-entry Management read, not on lists.
13. **Surfaces in the first release:** MCP tools for state and agent-allowed transitions, and `AgentDraftStage` for row 9.19; reviewers see an agent draft's origin and client, and the comment of a transition the agent took, and not the prompt, which the host never receives. No GraphQL, client or tool calls for workflows.
14. **Row 6.13:** later, in 1.4.0 or after, with tasks shaped in the data now.
15. **Transfer:** workflow state and history in packages later, with the other plugins' data.

## As built

What the build issues found, by section. Where this record and the code differ, the code is what ships, and the [guide](../workflows.md), the [plugin's README](../../src/plugins/FluentCMS.Plugins.Workflows/README.md) and the "as built" parts of the [backend](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md) and [admin](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md) technical specifications describe it.

- **Bypass of a global type (2, 6).** The bypass permission is checked in the site, but every site shares an entry of a global type, so there it has to come from a grant with no site limit. So do a transition and an assignment of such an entry ([#4214](https://github.com/fluentcms/FluentCMS/issues/4214), [#4217](https://github.com/fluentcms/FluentCMS/issues/4217)).
- **A gate of a disabled plugin (2)** is not asked, and that holds for an entry of a global type too: it can be published without a review through a site where the plugin is disabled.
- **A gate that cannot be asked (2)** closes the `publishGate` of a read with `FCMS2414` instead of failing it, and fails a publish as a hook does. `canBypass` also needs the permission to publish the entry ([#4216](https://github.com/fluentcms/FluentCMS/issues/4216)).
- **The user directory (3).** `HoldersAsync` takes a `limit`, and `among`, the ids it is asked about. `KeyMakersAsync` names the person who made an API key, for the four-eyes rule ([#4217](https://github.com/fluentcms/FluentCMS/issues/4217), [#4218](https://github.com/fluentcms/FluentCMS/issues/4218)).
- **Definitions and settings (4).** No workflow is named `none`, which the settings use for no workflow, and a transition into the required stage may not allow agents. A setting that names a workflow the host does not have closes the gate with `FCMS1829`, which only the system passes. The settings name types for a site or for the instance, so there are two levels over `ForTypes`.
- **Four eyes (6)** is wider than the two principals named: it also refuses whoever wrote one of their own last 20 versions with the same content, and whoever moved this version into the stage before it was moved back, and counts an API key as the person who made it.
- **A refused schedule (6)** is a `content.schedule_refused` row of the activity log since 1.5.0, which the home page of the admin shows under "Recent activity" ([#4261](https://github.com/fluentcms/FluentCMS/issues/4261)). It is `failed` in `cms_schedule` with the code, and the log of the host has event 9412. The entry tells whoever may update it with `refusedSchedule` on its read, which the status card of the form shows. The admin has no list of failed schedules.
- **Notifications (7).** A user whose newest unread notice that an entry waits is of the same stage is not told so again. The notifications go when their user is deactivated; the choice about email stays.
- **Endpoints (9).** The plugin has three more: `GET /workflows/definitions` for the settings page, `GET .../assignable` for who may be assigned, and `GET /workflows/me/preferences`. The read of an entry also answers `needsSecondPerson` and `mayAssign`, and an item of the queue and of the notifications `readLocale`. The SDK gained `ILocaleResolver.ListAsync` for entries of types that are not localized ([#4218](https://github.com/fluentcms/FluentCMS/issues/4218), [#4219](https://github.com/fluentcms/FluentCMS/issues/4219)).
- **The clients (9)** gained a read of one draft too, `GetDraftAsync` and `getDraft`, since `publishGate` is on that read alone ([#4220](https://github.com/fluentcms/FluentCMS/issues/4220)).
- **The entry panel (10)** is at the top of the side column, over the status and the schedule, not beside them, and tells the form one line for a narrow screen with `SummaryChanged` ([#4219](https://github.com/fluentcms/FluentCMS/issues/4219)).
- **The schema (12).** `cms_workflows_state` also has `revision`, its concurrency token, and `cms_workflows_notification` has `type`. The plugin has a second migration, `AddAssigneesAndNotifications`, beside `Initial`.
- **The reference host (Consequences)** has the plugin with one workflow, `editorial`, that no content type uses until an administrator turns it on, so an upgrade stops no publish ([#4221](https://github.com/fluentcms/FluentCMS/issues/4221)).

## Build issues

In order; each is one pull request with its documentation and tests. All target **1.3.0** but the last, whose release is decided with row 6.13.

1. **Add the publish gate.** `IPublishGate` and its records, `PublishOptions` with the `PublishAsync` overloads, and `BypassGate` on `ScheduleRequest` and `BulkRequest` in the SDK; core asks the gates in publish, bulk publish, schedule and the scheduled job (with the scheduler's permissions, and the bypass kept in the job's payload), refuses with `FCMS2413`, records a bypass, answers `publishGate` on the read of one entry, and takes `bypassGate` on REST; tests with a gate in the test host on SQLite, and the scheduled path on the three providers. Depends on nothing.
2. **Add the user directory.** `IUserDirectory` in the SDK and core's implementation over `cms_user` and `cms_user_role`, with tests of deactivated users, site-scoped roles and locale limits. Depends on nothing.
3. **Add the entry panel to the admin contract.** `[EntryPanel]`, `EntryPanelBase`, `entryPanels` in the manifest and its check, the editor's slot, and the editor's use of `publishGate` (disabled controls, message, bypass with confirmation); an entry of the sample half. Depends on 1.
4. **Add the workflows plugin with definitions and state.** The project, `WorkflowsPlugin` and its builder, startup validation, the settings area, permissions with default roles, the tables and `Initial` migrations for the three providers, the gate, transitions with `expectedVersion`, the kept names `assign` and `bypass`, the four-eyes rule, stale state, former stage names, purge and site deletion, the Management endpoints for definitions, an entry's state and transitions, and the SDK events with their activity rows. Depends on 1.
5. **Add assignees, the queue and notifications.** Assignees and their checks, the queue endpoint, `cms_workflows_notification` and its retention, the email job to assignees and submitters, and preferences. Depends on 2 and 4.
6. **Write the workflows admin half.** The entry panel, the queue page, the "My reviews" widget and the settings page. Depends on 3, 4 and 5.
7. **Connect agents and webhooks.** The MCP tools of the plugin and `AgentDraftStage` (row 9.19); the two event names in the webhooks plugin; `bypassGate` and `publishGate` in both clients. Depends on 4.
8. **Write the workflows guide.** `docs/workflows.md` and its place in the table of contents, the plugin's README, the specification rows and sections this record changes, the reference host, and the 1.3.0 release notes. Depends on 1 to 7.
9. **Open task types (row 6.13).** `IWorkflowTaskType` in the SDK over `cms_workflows_task`, with group approval as its first type outside `approval`. Depends on the release of 1 to 8; its own decision record first.
