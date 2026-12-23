# FluentCMS.Plugins.Workflows

Approval workflows: an entry goes through the stages of a workflow, and is published only once its draft is at the required one. The workflows are defined in code, and a setting says which one a content type uses in a site. [ADR 0014](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0014-approval-workflows.md) has the full design.

The plugin is named `workflows`. It has definitions, state, transitions, the gate of a publish and the Management endpoints below. Assignees, a review queue, notifications and pages in the admin are not in it yet.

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
- `ForTypes` names the content types that use the workflow where no setting says otherwise.

A definition that breaks a rule stops the host:

| Code | Rule |
| --- | --- |
| `FCMS1800` | the name of a workflow, stage or transition is lower kebab case, of at most 64 characters, and the permission of a transition has at most 128 |
| `FCMS1801` | names are unique, the former names of stages included |
| `FCMS1802` | `OnEdit`, `AgentDraftStage` and both ends of a transition are stages |
| `FCMS1803` | at most one stage is required for publish; it is not the first stage or that of `OnEdit` or `AgentDraftStage`, and a transition leads to it |
| `FCMS1804` | the types are in the schema |
| `FCMS1805` | no type is in two workflows |
| `FCMS1806` | no transition is named `assign` or `bypass`, and no workflow `none` |
| `FCMS1807` | a workflow has a stage, a transition goes to another stage, and none into the required stage allows agents |

## Which types use it

The settings area `workflows` (`settings.workflows.manage`) gives a type a workflow by name, or `none`, for the instance or a site:

```json
{ "types": { "article": "editorial", "page": "none" } }
```

A type that a site leaves out takes the instance's setting, and then `ForTypes`. A global type takes the instance's alone, since every site shares its entries. A name that the host has no workflow for closes the gate of the type with `FCMS1829`, rather than let it be published without a review.

Adding the plugin or a workflow unpublishes nothing: every entry is at the first stage, and its next publish needs the review. A workflow taken off a type gates nothing, and keeps the history of the entries; put back, every entry starts at the first stage.

## Stages and versions

Each locale of an entry has a stage of its own, and an entry of a type that is not localized has one. A stage is entered with one version of the draft. When the draft moves on, by a save, a discard, a restore of a version, a change of a shared field in another locale or a locale added to the entry, the entry is at the stage of `OnEdit` again and has to be approved again. The gate compares the versions itself, so this holds at once, whether or not the events of the change were delivered. A publish, an unpublish and the trash leave the stage as it is.

A publish, a bulk publish and a schedule of a publish are refused with `FCMS2413` while the gate is closed, with the plugin's `FCMS1820` in `errors`. `bypassGate=true` publishes past it with the permission `workflows.{workflow}.bypass`, and the activity log says so.

## Permissions

| Permission | Lets a role | By default |
| --- | --- | --- |
| `workflows.{workflow}.{transition}` | take the transition | `Editor`, and `Author` with `ForAuthors()` |
| `workflows.{workflow}.assign` | nothing yet; kept for assignees | `Editor` |
| `workflows.{workflow}.bypass` | publish past the closed gate | none |

A transition needs its permission in the site and a content permission on the entry in the locale: `content.{type}.update` to leave the first stage, and `content.{type}.read` for any other. The row rule and the locales of those grants hold. A global type is shared by every site, so a transition of its entries needs a grant of the transition with no site limit, and so does a bypass of its gate. Reading the workflow of an entry needs `content.{type}.read` and a user or key that may manage; a Preview key may not.

**Four eyes.** A transition that asks for a second person is refused with `FCMS1827` to whoever moved this version of the draft into its stage, now or before it was moved back, and to its author. An author is whoever saved the version, or one of the caller's own last 20 versions that hold the same content, so a save without a change or a restore by a colleague does not free the first author. An API key counts as the person that made it. Code that runs as the system is not refused.

## Agents

An agent that works through the [MCP plugin](https://github.com/fluentcms/FluentCMS/blob/main/src/plugins/FluentCMS.Plugins.Mcp/README.md) meets the same gate as a person, and its `publish` tool cannot bypass it. Where a host has that plugin, this one adds two tools to it:

- `workflow_state` takes `type`, `id` and `locale`. It answers the stage, the version of the draft, the transitions the agent may take now, whether the draft may be published and if not why, what to do next in a sentence, and the newest 20 moves with their comments. It is listed for a caller who may read a type with a workflow.
- `workflow_transition` takes `type`, `id`, `transition`, `expectedVersion`, `comment` and `locale`, and answers as `workflow_state` does. It is listed for a caller who holds the permission of a transition marked `AllowAgents()`, and names those alone. Any other transition is refused with `FCMS1831`, whatever the permissions of the agent's user.

The rules of a transition hold for an agent as they do on the Management API: the permission, the content permission, four eyes and `expectedVersion`. An agent counts as the user or key it signed in as, so a person cannot approve what their own agent wrote.

With `AgentDraftStage`, the plugin moves the version an agent saved into that stage as the event of the save is delivered, in the name of the agent's user. The history has the origin `mcp` and the client beside the move, and an approval the entry had ends as with any edit. It does not move a draft that somebody saved again in the meantime. A discard or a restore by an agent goes to the stage of `OnEdit`. Reviewers find the message the agent wrote on the version. The prompt it was given is nowhere, since the host never receives it.

## Management API

Under `/api/management/v1/workflows`:

| Request | Answer |
| --- | --- |
| `GET /` | the workflows that the types the caller may read use in the site |
| `GET /entries/{type}/{id}?locale=` | the stage, its version, whether it is stale, the transitions the caller may take now, the newest 100 moves with their comments, and the gate |
| `POST /entries/{type}/{id}/transitions/{transition}?locale=` | takes the transition, and answers as the read does |

```http
POST /api/management/v1/workflows/entries/article/{id}/transitions/reject?locale=en
Content-Type: application/json

{ "expectedVersion": 7, "comment": "The second paragraph needs a source." }
```

`expectedVersion` is the version of the draft the caller read, and is required. A comment is plain text of at most 2,000 characters. Two transitions at once on one entry let one win.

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
| `FCMS1830` | 422 | `expectedVersion` is missing, or the locale is `all` |
| `FCMS1831` | 403 | the transition is not for an agent |

Host code does the same through `IWorkflowService`, which checks the caller of the current operation.

## Events and data

A move raises `EntryStageChangedEvent` once it is committed, and the activity log has it as `workflows.stage_changed`, without the comment. Its `Transition` is null where the plugin moved the entry, after an edit or because its stage is gone.

The tables `cms_workflows_state`, `cms_workflows_task` and `cms_workflows_transition` are the stream `cms_workflows__migrations`, in a set per provider. A purge removes the rows of an entry, and the deletion of a site those of the site. An entry purged while the plugin is disabled in its site keeps its rows until the site is deleted, since a disabled plugin hears nothing; nothing shows them.

The [webhooks plugin](https://github.com/fluentcms/FluentCMS/blob/main/src/plugins/FluentCMS.Plugins.Webhooks/README.md#the-body) delivers the event as `content.stage_changed`.
