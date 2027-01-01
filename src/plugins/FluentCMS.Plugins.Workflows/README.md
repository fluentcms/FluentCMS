# FluentCMS.Plugins.Workflows

Approval workflows: an entry goes through the stages of a workflow, and is published only once its draft is at the required one. The workflows are defined in code, and a setting says which one a content type uses in a site. This page is the reference. The [guide](../../../docs/workflows.md) goes from the smallest workflow to a review with several people, for developers, administrators, editors and the authors of clients and agents, and [ADR 0014](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0014-approval-workflows.md) has the full design.

The plugin is named `workflows`. It has definitions, state, transitions, assignees, a review queue, notifications, the gate of a publish and the Management endpoints below. Its [pages in the admin](#in-the-admin) are a package of their own. The reference host adds the plugin with one workflow, `editorial`, that no content type uses until an administrator turns it on in the settings.

```csharp
builder.Services.AddFluentCms(cms =>
{
    cms.UsePostgreSql(builder.Configuration.GetConnectionString("cms"));
    cms.AddPlugin<WorkflowsPlugin>(workflows => workflows.Add("editorial", "Editorial review", workflow => workflow
        .Stage("draft", "Draft")
        .Stage("review", "In review")
        .Stage("approved", "Approved", stage => stage.RequiredForPublish())
        .Transition("submit", "draft", "review", transition => transition.ForAuthors().AllowAgents())
        .Transition("approve", "review", "approved")
        .Transition("reject", "review", "draft", transition => transition.CommentRequired())
        .ForTypes("article", "page")));
});
```

## Defining a workflow

- The first stage is where an entry starts. `RequiredForPublish()` marks the one stage a draft is published from; a workflow without it gates nothing.
- `OnEdit("draft")` names the stage an entry goes to when its draft changes, the first stage by default.
- `AgentDraftStage("review")` names the stage a draft goes to when an agent saves it ([Agents](#agents)). Without it an agent's save is treated as anybody's.
- `FormerNames("in-review")` on a stage keeps the entries of a stage that was renamed. An entry at a stage the workflow no longer has, under any name, starts at the first stage.
- A transition is given to `Editor` by default, and with `ForAuthors()` to `Author` too. `AllowAgents()` lets an agent take it through MCP. `CommentRequired()` asks for a comment. `FourEyes()` asks for a second person, and is on for a transition into the required stage unless `FourEyes(false)` turns it off.
- `ForTypes` names the content types that use the workflow where no setting says otherwise. It names types of the host only: a type defined at run time gets its workflow in the [settings](#which-types-use-it).

A definition that breaks a rule stops the host:

| Code | Rule |
| --- | --- |
| `FCMS1800` | the name of a workflow, stage or transition is lower kebab case, of at most 64 characters, and the permission of a transition has at most 128 |
| `FCMS1801` | names are unique, the former names of stages included |
| `FCMS1802` | `OnEdit`, `AgentDraftStage` and both ends of a transition are stages |
| `FCMS1803` | at most one stage is required for publish; it is not the first stage or that of `OnEdit` or `AgentDraftStage`, and a transition leads to it |
| `FCMS1804` | the types are in the schema, and defined by the host and not at run time |
| `FCMS1805` | no type is in two workflows |
| `FCMS1806` | no transition is named `assign` or `bypass`, and no workflow `none` |
| `FCMS1807` | a workflow has a stage, a transition goes to another stage, and none into the required stage allows agents |

## Which types use it

The settings area `workflows` (`settings.workflows.manage`) gives a type a workflow by name, or `none`, for a site (`PUT /api/management/v1/settings/workflows`) or the instance (`/settings/workflows/defaults`):

```json
{ "types": { "article": "editorial", "page": "none" } }
```

A type that a site leaves out takes the instance's setting, and then `ForTypes`. A global type takes the instance's alone, since every site shares its entries. A name that the host has no workflow for closes the gate of the type with `FCMS1829`, rather than let it be published without a review. In a site where the plugin is disabled the gate is not asked, for the entries of a global type either.

Adding the plugin or a workflow unpublishes nothing: every entry is at the first stage, and its next publish needs the review. A workflow taken off a type gates nothing, and keeps the history of the entries; put back, every entry starts at the first stage. A type that is retired keeps the stages of its entries for when it is restored, and so does any other type that the schema of the host does not have, such as one removed from the code.

## Stages and versions

Each locale of an entry has a stage of its own, and an entry of a type that is not localized has one. A stage is entered with one version of the draft. When the draft moves on, by a save, a discard, a restore of a version, a change of a shared field in another locale or a locale added to the entry, the entry is at the stage of `OnEdit` again and has to be approved again. The gate compares the versions itself, so this holds at once, whether or not the events of the change were delivered. A publish, an unpublish and the trash leave the stage as it is.

A publish, a bulk publish and a schedule of a publish are refused with `FCMS2413` while the gate is closed, with the plugin's `FCMS1820` in `errors`. `bypassGate=true` publishes past it with the permission `workflows.{workflow}.bypass`, and the activity log says so.

## Permissions

| Permission | Lets a role | By default |
| --- | --- | --- |
| `workflows.{workflow}.{transition}` | take the transition | `Editor`, and `Author` with `ForAuthors()` |
| `workflows.{workflow}.assign` | assign an entry to users | `Editor` |
| `workflows.{workflow}.bypass` | publish past the closed gate | none |

A transition needs its permission in the site and a content permission on the entry in the locale: `content.{type}.update` to leave the first stage, and `content.{type}.read` for any other. The row rule and the locales of those grants hold. A global type is shared by every site, so a transition of its entries needs a grant of the transition with no site limit, and so do an assignment and a bypass of its gate. Reading the workflow of an entry needs `content.{type}.read` and a user or key that may manage; a Preview key may not.

**Four eyes.** A transition that asks for a second person is refused with `FCMS1827` to whoever moved this version of the draft into its stage, now or before it was moved back, and to its author. An author is whoever saved the version, or one of the caller's own last 20 versions that hold the same content, so a save without a change or a restore by a colleague does not free the first author. An API key counts as the person that made it. Code that runs as the system is not refused.

## Assignees and the queue

An entry is assigned to admin users in a locale while it is at its stage, at most 20: with `assignees` on a transition, which are of the stage it leads to and need no other permission, or with `PUT .../assignees`, which needs `workflows.{workflow}.assign`. An assignee is an active admin user who holds a transition out of the stage in the site of the entry, and may read the entry in its locale, and update it too at the first stage, with the row rules of those grants. The permissions are asked again on every read, so a user who is deactivated or loses the role is an assignee no longer. A row rule is asked when the entry is assigned: one that later lets the entry through no more leaves the user named, but the entry is not in that user's queue. When the stage changes, by a transition or an edit, the assignment ends.

`GET .../assignable` lists who may be assigned, by the same rules, so whoever it lists is accepted: at the stage the entry is at, or with `transition` at the one that transition leads to; an empty `transition` is as none. It gives ids and names, the user name, which is often an email address, so it is only for a caller who may read the entry and holds `workflows.{workflow}.assign` or, with `transition`, may take that transition now. The entry has to be at the stage the transition leaves. It lists at most 50 by name, and `search` narrows it to names that hold a text; `hasMore` says that there may be others. It looks at the 5,000 oldest users who hold a permission at most, and `search` finds nobody beyond them, so `hasMore` is true too whenever that many were found.

The queue holds the entries that wait for a transition the caller may take, those longest at their stage first, assigned to the caller, to others or to nobody. It has only entries whose draft the caller may read, and takes the draft as it is: one that was edited is not at the stage it left. An edited entry is at its new stage in the queue once the events of the edit are delivered. An entry that never moved nor was assigned is at the first stage of its workflow without a row, and is not in the queue.

**Types that are not localized.** Such an entry has one stage and an empty `locale`, and core reads and moves it in whichever locale of the site a request names, by the grants in that locale. So it is in the queue, a user may be assigned it and is notified of it when there is one locale of the site in which that user may do what the stage asks, and a user whose grants are limited to a locale names that one to open it. `readLocale` of an item of the queue and of a notification says which: in the queue a locale in which the caller may take the entry further, and in a notification the first in which the user may read it. The link of an email names that one too, but for an assignment the first in which the user may update the entry, when there is one. For an entry of a localized type it is the `locale`. `GET /queue?locale=fr` holds the entries in French and those of such types that the caller may take in French.

## Notifications and email

A user is notified in the admin when

- an entry is assigned to them (`assigned`);
- an entry they are assigned to, or submitted for the review it is in, takes a transition (`moved`), or an entry they submitted goes back to an earlier stage (`rejected`);
- an entry enters a stage with no assignee and they may take it further (`waiting`), for at most 50 users of a transition. A user whose newest unread `waiting` of the entry in that locale is of that stage, under its name or a former one, is not told so again, so an agent that saves a draft in review many times tells each reviewer once; the history has every move.

Nobody is notified of what they did themselves, or did with an API key they made, and a move the plugin makes after an edit notifies nobody, with one exception: the draft of an agent that enters the `AgentDraftStage` waits there for a review, so those who may take it further are told, less the user of the agent. That user is not told when the draft is approved or sent back: the move into that stage is no transition, so nobody submitted the entry. A user whose agent took a transition out of the first stage with `workflow_transition` did submit it, and is told. A notification is written with the move, in one transaction. It is shown only while the user may read the entry.

All but `waiting` are sent by email too, by a job on the `mail` queue through the host's `IEmailSender`. An event staged with the notification queues the job, so a stop of the host right after the move loses no email. Before it sends, the job looks at what holds then: the user is active, has not turned email off, and may read the entry, and an assignment still stands. The email is plain text and names the entry by its type, its label and a link into the admin, and quotes neither another field nor the comment. A send that fails is tried again as any job is; one that was cut off is not, since it may have gone out. A host without an email sender logs event 9335 and sends nothing.

A user turns the email off with `PUT /me/preferences`. The settings area turns it off for a site or the instance:

```json
{ "email": false }
```

| Option of `FluentCms:Workflows` | Default | Meaning |
| --- | --- | --- |
| `NotificationRetention` | `90.00:00:00` | how long a notification is kept, read or not; the job `workflows.retention` removes older ones daily |
| `AdminUrl` | none | the address the links in emails begin with, such as `https://cms.example.com/admin`; without it the links use `/admin` at `FluentCms:PublicOrigin`, under `FluentCms:ReverseProxy:PathBase`, and without that an email has no link |

## Agents

An agent that works through the [MCP plugin](https://github.com/fluentcms/FluentCMS/blob/main/src/plugins/FluentCMS.Plugins.Mcp/README.md) meets the same gate as a person, and its `publish` tool cannot bypass it. Where a host has that plugin, this one adds two tools to it:

- `workflow_state` takes `type`, `id` and `locale`. It answers the stage, the version of the draft, the transitions the agent may take now, the names of those the entry is assigned to, whether the draft may be published and if not why, what to do next in a sentence, and the newest 20 moves with their comments, each with the workflow it was made in. A person whose user name is an email address, an assignee or whoever made a move, is `a user without a name`. It is listed for a caller who may read a type with a workflow in some locale of the site. A call in a locale in which the caller may not read the type, such as that of the connection when `locale` is left out, is refused with `FCMS2202`, and the message names the locales in which the caller may read it. `workflow_transition` is refused the same way; for a transition out of the first stage the message names the locales in which a grant lets the caller update the type, which it needs, or says that there is none.
- `workflow_transition` takes `type`, `id`, `transition`, `expectedVersion`, `comment` and `locale`, and answers as `workflow_state` does. It is listed for a caller who holds the permission of a transition marked `AllowAgents()`, and names those alone. Any other transition is refused with `FCMS1831`, whatever the permissions of the agent's user.

`FluentCms:Mcp:ExposedTypes` does not limit the two: they reach every type with a workflow that the caller may read.

The rules of a transition hold for an agent as they do on the Management API: the permission, the content permission, four eyes and `expectedVersion`. An agent counts as the user or key it signed in as, so a person cannot approve what their own agent wrote.

With `AgentDraftStage`, the plugin moves the version an agent saved into that stage as the event of the save is delivered, in the name of the agent's user. The history has the origin `mcp` and the client beside the move, and an approval or an assignment the entry had ends as with any edit. Those who may take the entry further are notified (`waiting`), the agent's user excepted. It does not move a draft that a person saved again in the meantime. A discard or a restore by an agent goes to the stage of `OnEdit`, also when it is made before the event of the save is delivered. The versions name the origin and the client too, and have no message of the agent, since no save takes one, nor has the move into this stage a comment. An agent that takes a transition itself tells the reviewers something with the `comment` of `workflow_transition`. The prompt the agent was given is nowhere, since the host never receives it.

- **Other locales.** An agent that adds a locale or changes a shared field moves the drafts of the other locales on. Such a draft goes to the `AgentDraftStage` too when agents alone made every version of it, or every version since the one that was at that stage or that the event is of. Any other goes to the stage of `OnEdit`, so an agent that translates what a person is writing never sends it to a review. So does a draft of an agent that a person was given: one that is no longer at the `AgentDraftStage`, and that a person took out of it with the last transition, an approval included, or that is assigned to somebody. It keeps its assignees where it is at the stage of `OnEdit` already. A draft that is still at the `AgentDraftStage` stays there with its assignees, and nobody is notified again. A save by the agent in that very locale sends it to the `AgentDraftStage` all the same. That is also where an agent's rewrite of a person's draft goes when it was approved or sent back before the agent changed another locale: a version does not say whether the agent wrote it or only moved it on.
- **At the stage already.** Where the stage of `OnEdit` or the first one is the `AgentDraftStage` as well, a save of an entry at that stage moves nothing: the history has no row for it, nobody is notified, and the version alone names the client.

## Management API

Under `/api/management/v1/workflows`:

| Request | Answer |
| --- | --- |
| `GET /` | in `items` the workflows that the types the caller may read, in whichever locale of the site, use there, and in `unknown` those of these types whose setting names a workflow the host does not have, each with `type` and `workflow` |
| `GET /definitions` | every workflow the host defines, also one that no type uses, each with its `agentDraftStage` (null for none) and with `types` as `ForTypes` gives them, whatever the settings say; for a caller with `settings.workflows.manage` |
| `GET /entries/{type}/{id}?locale=` | the stage, its version, whether it is stale, the transitions the caller may take now, `needsSecondPerson` with the names of those that only the four-eyes rule keeps from the caller, `mayAssign`, the assignees, the newest 100 moves with their comments and the `workflow` each was made in, and the gate |
| `POST /entries/{type}/{id}/transitions/{transition}?locale=` | takes the transition, and answers as the read does |
| `PUT /entries/{type}/{id}/assignees?locale=` | assigns the entry to exactly the users of `{ "assignees": [id] }`, nobody with an empty list, and answers as the read does |
| `GET /entries/{type}/{id}/assignable?locale=&transition=&search=` | who may be assigned the entry, as `items` with `id` and `name`, and `hasMore` |
| `GET /queue?stage=&type=&assignee=&locale=` | the entries that wait for the caller; `assignee` is `me`, `none` or the id of a user |
| `GET /notifications` | the notifications of the caller in the site, the newest first |
| `POST /notifications/read` | marks those of `{ "ids": [id] }`, or all with `{ "all": true }`, and answers 204 |
| `GET /me/preferences`, `PUT /me/preferences` | whether the caller gets email, `{ "email": true }` |

The `gate` of an entry says whether the draft may be published. Whether the caller may publish past a closed one is `publishGate.canBypass` of the entry's own read, since that takes the permission to publish the entry too.

The queue and the notifications are paged with `pageSize`, 20 by default and at most 100, and `cursor`, the `nextCursor` of the page before. A page may hold fewer items than asked for, or none, and still have a `nextCursor`, since a request looks at 500 rows at most; the last page has none. Notifications and preferences belong to an admin user, so an API key has none.

```http
POST /api/management/v1/workflows/entries/article/{id}/transitions/reject?locale=en
Content-Type: application/json

{ "expectedVersion": 7, "comment": "The second paragraph needs a source." }
```

`expectedVersion` is the version of the draft the caller read, and is required. `assignees` names users by id, and may be left out. A comment is plain text of at most 2,000 characters. Two transitions at once on one entry let one win.

| Code | Status | Meaning |
| --- | --- | --- |
| `FCMS1820` | 409 | the draft is not at the required stage |
| `FCMS1821` | 404 | the type uses no workflow in the site |
| `FCMS1822` | 404 | the workflow has no such transition |
| `FCMS1823` | 409 | the entry is not at the stage the transition leaves |
| `FCMS1824` | 409 | the draft moved since `expectedVersion` |
| `FCMS1825` | 422 | the transition needs a comment |
| `FCMS1826` | 422 | the comment is too long, or not text |
| `FCMS1827` | 403 | somebody else has to take the transition |
| `FCMS1828` | 409 | others kept moving the entry; retry |
| `FCMS1829` | 409 | the settings name a workflow the host does not have |
| `FCMS1830` | 422 | something of the request is missing or not valid, such as `expectedVersion`, a cursor, or the locale `all` |
| `FCMS1831` | 403 | the transition is not for an agent |
| `FCMS1832` | 422 | an assignee is no active admin user who may take the entry further, or there are more than 20 |
| `FCMS1833` | 403 | notifications and preferences are an admin user's, and the caller is none |

Host code does the same through `IWorkflowService`, which checks the caller of the current operation.

## In the admin

`FluentCMS.Plugins.Workflows.Admin` is the admin half of the plugin, which the admin of the reference host and of the templates has. In a site where the plugin is enabled it adds:

- the panel "Review" beside the form of an entry whose type uses a workflow: the stage, what the entry waits for, the transitions the user may take, the assignees and the history. It is the first card beside the form, and where the cards go under the form a row under the header says what the entry waits for and leads to it;
- the page "Review queue" (`/admin/workflows`): the queue with its filters, the notifications, and the user's choice to get them by email;
- the widget "My reviews" on the home page: the entries assigned to the user;
- the settings page of the area `workflows`: the workflow of each type and the email, for the site and for the instance, and the workflows of the host with their stages, transitions and permissions.

## Events and data

A move raises `EntryStageChangedEvent`, staged in the transaction of the move and delivered once that is committed, and the activity log has it as `workflows.stage_changed`, without the comment. Its `Transition` is null where the plugin moved the entry, after an edit or because its stage is gone. An assignment raises `EntryAssignedEvent` with the ids of all assignees, and is `workflows.assigned` in the activity log.

The [webhooks plugin](https://github.com/fluentcms/FluentCMS/blob/main/src/plugins/FluentCMS.Plugins.Webhooks/README.md#the-body) delivers the two events as `content.stage_changed` and `content.assigned`.

The tables `cms_workflows_state`, `cms_workflows_task`, `cms_workflows_transition`, `cms_workflows_assignee`, `cms_workflows_notification` and `cms_workflows_preference` are the stream `cms_workflows__migrations`, in a set per provider. A purge removes the rows of an entry, and the deletion of a site those of the site. The deactivation of a user removes the user's assignments and notifications, and keeps whether the user gets email, so that a user who turned it off still gets none once reactivated. An entry purged while the plugin is disabled in its site keeps its rows until the site is deleted, since a disabled plugin hears nothing. Nothing shows them, unless a transfer package creates an entry under the same id again: its stage counts once more if the version of the draft is the same.
