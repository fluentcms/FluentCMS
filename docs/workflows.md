# Review entries before they are published

The workflows plugin, `FluentCMS.Plugins.Workflows`, takes an entry through stages such as Draft, In review and Approved, and core publishes its draft only from the stage the workflow requires. This guide takes you from the smallest workflow to a review with several people and agents. It has a part for [.NET developers](#define-a-workflow), [administrators](#run-it-administrators), [editors](#review-an-entry-editors) and [authors of clients and agents](#call-it-clients-and-agents). The [README of the plugin](../src/plugins/FluentCMS.Plugins.Workflows/README.md) is the reference for every rule, route, option and code, and [decision record 0014](decisions/0014-approval-workflows.md) says why it is built so.

## The smallest workflow

Add the package at the version of the host's FluentCMS packages:

```bash
dotnet add package FluentCMS.Plugins.Workflows --version <version>
```

A content type:

```csharp
using FluentCMS.Schema;

[Collection("article")]
public sealed class Article : ContentItem
{
    [Text, Required]
    public string Title { get; set; } = "";
}
```

A host whose articles need the approval of a second person. It reads its database from the connection string `FluentCms`, such as `ConnectionStrings:FluentCms` set to `Data Source=fluentcms.db` in `appsettings.json`:

```csharp
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Schema;
using FluentCMS.Data.Sqlite;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Schema;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(services =>
    new SchemaBuilder(services.GetRequiredService<IFieldTypeRegistry>()).AddContentType<Article>().Build());
builder.Services.AddFluentCms(cms =>
{
    cms.UseSqlite(builder.Configuration.GetConnectionString("FluentCms"));
    cms.AddPlugin<WorkflowsPlugin>(workflows => workflows.Add("editorial", "Editorial review", workflow => workflow
        .Stage("draft", "Draft")
        .Stage("approved", "Approved", stage => stage.RequiredForPublish())
        .Transition("approve", "draft", "approved")
        .ForTypes("article")));
});

await using var app = builder.Build();
app.UseFluentCms();
app.MapFluentCms();
await app.RunAsync();
```

In a project of `dotnet new fluentcms`, the call to `AddPlugin` goes into `CmsSetup.Configure`, beside the plugins that are there. Such a project has what this host leaves out, the admin and the commands that make its users among them.

The plugin has tables of its own. On SQLite the host creates them at start. On PostgreSQL and SQL Server `fluentcms migrate` does, unless `FluentCms:Database:MigrateOnStartup` is on. An editor who creates an article and publishes it is now refused (the answer also has a `traceId`):

```json
{
  "type": "urn:fluentcms:error:FCMS2413",
  "title": "Publishing needs a review",
  "status": 409,
  "detail": "The draft is at the stage 'Draft' of the workflow 'Editorial review', and is published from 'Approved'.",
  "code": "FCMS2413",
  "errors": [{ "path": "", "code": "FCMS1820", "message": "The draft is at the stage 'Draft' of the workflow 'Editorial review', and is published from 'Approved'." }]
}
```

Another editor approves it, in the admin or with `POST /api/management/v1/workflows/entries/article/{id}/transitions/approve` and the version they read, `{ "expectedVersion": 1 }`, and then either of them publishes it. An approval publishes nothing by itself.

## What the gate stops

Core asks the plugin before it publishes, so the rule holds on every way to publish: the admin, the Management API, GraphQL, MCP and `IContentService` in the code of the host.

| Stopped until the draft is approved | Not stopped |
| --- | --- |
| a publish, and each entry of a bulk publish | unpublish, discard, restore of a version, trash and delete |
| making or moving the schedule of a publish | an import of a package, which keeps the states of its entries |
| a scheduled publish, asked again at its time | code that runs as the system, such as a seeder or a job of a plugin |

- **What is published stays.** Adding the plugin, or giving a type a workflow, unpublishes nothing and changes no read of the Delivery API. Every entry starts at the first stage, and its next publish needs the review.
- **A schedule made before the workflow fails at its time**, with `FCMS2413`, unless its draft was approved by then. The entry stays as it was. The activity log has it as `content.schedule_refused`, in the name of whoever scheduled it, with the codes of the refusal and no field, and the home page of the admin shows it under "Recent activity" to whoever may read that log. The entry itself says so too, in its status card, to everyone who may update it: when it was refused, what did not happen and the codes, until the entry is scheduled again, published or unpublished. The log of the host has event 9412. A schedule that uses its last attempt on a failure that is not a refusal, such as a hook that times out, writes no such row.
- **An approval is of one version of the draft.** Any later save needs a new one ([Stages and versions](#stages-and-versions)).
- **A publish of the system is recorded.** It passes the closed gate, and the activity log has it as `content.publish_gate_bypassed`, as it has a bypass by a person.
- **A gate decides about the publish only.** Who may read, edit or publish an entry is still decided by the permissions of a role. An approval gives nobody the permission to publish.

[Limits](#limits) names the cases that a review does not cover.

## Define a workflow

Most sites have a reviewer who is not the author, so a stage between the two others. It is also what fills the review queue, which leaves out an entry that never moved:

```csharp
using FluentCMS.Plugins.Workflows;

public static class Editorial
{
    public static void Define(WorkflowsPlugin workflows) => workflows
        .Add("editorial", "Editorial review", workflow => workflow
            .Stage("draft", "Draft")
            .Stage("review", "In review")
            .Stage("approved", "Approved", stage => stage.RequiredForPublish())
            .Transition("submit", "draft", "review", transition => transition.ForAuthors().AllowAgents())
            .Transition("approve", "review", "approved")
            .Transition("reject", "review", "draft", transition => transition.CommentRequired())
            .AgentDraftStage("review")
            .ForTypes("article"));
}
```

Pass it with `cms.AddPlugin<WorkflowsPlugin>(Editorial.Define)`. A host may define several workflows, and a type uses one at most. A definition with a mistake, such as a transition from a stage that does not exist, stops the host at start with a code of `FCMS1800` to `FCMS1807` ([the rules](../src/plugins/FluentCMS.Plugins.Workflows/README.md#defining-a-workflow)).

### Stages and versions

The first stage is where every entry starts. `RequiredForPublish()` marks the stage a draft is published from. A workflow without such a stage gates nothing: it only shows where an entry is.

A stage is entered with one version of the draft. When the draft changes, the entry goes back to the first stage, or to the one `OnEdit` names, and its approval no longer counts. This holds at once, since the gate compares the versions itself. A publish does not change the draft, so the approved version may be published again.

A type that is localized has a stage for each locale of an entry: French can be in review while English is published. A change of a field that the locales share changes the draft of each of them, so each needs a new review.

### Transitions and who may take them

A transition is a step from one stage to another, and a permission of its own, `workflows.{workflow}.{transition}`:

| In the definition | Means |
| --- | --- |
| nothing | `Editor` gets the permission by default |
| `ForAuthors()` | `Author` gets it too |
| `CommentRequired()` | the step is refused without a comment |
| `FourEyes()`, `FourEyes(false)` | whether a second person has to take the step; it is on for a step into the required stage |
| `AllowAgents()` | an agent may take the step over MCP |

The defaults are given once, when the host first starts with the transition. After that the roles page of the admin decides. A role whose grants of the plugin were limited before gets no default.

The permission is not enough alone: the caller also needs `content.{type}.update` on the entry to take it out of the first stage, and `content.{type}.read` from any other. An `Author` may update only their own entries, so an author submits only those.

Two more permissions belong to each workflow: `workflows.{workflow}.assign`, for `Editor`, and `workflows.{workflow}.bypass`, to publish without the review, which no built-in role has but Super Admin, who holds every permission.

### Four eyes

With four eyes, the person who wrote the version, or moved it into the stage it is at, does not take the step. Writing the same text again, or having a colleague save it unchanged, does not get around the rule, and an API key counts as the person who made it. Four eyes needs two people: on an instance with one user, turn it off with `FourEyes(false)`, or nothing is ever approved.

### Which types use it

`ForTypes` gives a type the workflow in every site. An administrator can change that for the instance or for a site in the settings, without a deployment ([below](#turn-a-workflow-on)). Leave `ForTypes` out to define a workflow that no type uses until an administrator says so. The reference host does that with its workflow `editorial`.

### Change a workflow later

- **Rename a stage** with its old name kept, `.Stage("review", "In review", stage => stage.FormerNames("in-review"))`, so that its entries stay at it. The entries of a stage that is gone start at the first one again.
- **Rename a transition** and its permission is a new one: a grant of the old name does nothing any more, and the default roles are given the new one at the next start.
- **Take the workflow off a type** and its entries are published without a review. Their history stays. Put back, every entry starts at the first stage.

## Read and move entries from code

`IWorkflowService` is what the endpoints call too. It acts as the caller of the current operation, with every check above, so code that serves a request can use it directly:

```csharp
using FluentCMS.Plugins.Workflows;

public sealed class Reviews(IWorkflowService workflows)
{
    public async Task SendBackAsync(Guid id, string comment, CancellationToken cancellationToken)
    {
        var entry = await workflows.GetAsync("article", id, cancellationToken: cancellationToken);
        if (entry.Transitions.Any(transition => transition.Name == "reject"))
        {
            await workflows.TransitionAsync("article", id, "reject", new WorkflowTransitionRequest(entry.Version, comment), cancellationToken: cancellationToken);
        }
    }
}
```

`Transitions` holds the steps the caller may take now. The version goes with the step, so that nobody approves a text they did not read: a draft that changed since is refused with `FCMS1824`.

Code without a caller, such as a background service, runs as the system, and names the site:

```csharp
using FluentCMS.Content;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Sites;

public sealed class QueueReport(IWorkflowService workflows, IOperationContextAccessor operations, TimeProvider time)
{
    public async Task<int> WaitingAsync(SiteId site, CancellationToken cancellationToken)
    {
        using var system = SystemOperation.Begin(operations, time, Origin.Job, site);
        var page = await workflows.QueueAsync(new WorkflowQueueQuery { Stage = "review", PageSize = 100 }, cancellationToken);
        return page.Items.Count;
    }
}
```

The system passes every permission and four eyes, so take steps as the system only where no person has to decide. `IWorkflowService` is a scoped service, as `IContentService` is.

### Events

Each move raises `EntryStageChangedEvent`, and each assignment `EntryAssignedEvent`, both in `FluentCMS.Events` of the SDK. A handler in the host:

```csharp
using FluentCMS.Events;

public sealed class ApprovedHandler(ILogger<ApprovedHandler> logger) : IEventHandler<EntryStageChangedEvent>
{
    public ValueTask HandleAsync(EntryStageChangedEvent message, CancellationToken cancellationToken)
    {
        if (message.ToStage == "approved")
        {
            logger.LogInformation("{Type} {EntryId} may be published at version {Version}.", message.Type, message.EntryId, message.Version);
        }

        return ValueTask.CompletedTask;
    }
}
```

Register it with `cms.Events.AddHandler<EntryStageChangedEvent, ApprovedHandler>()`. `Transition` is null where nobody took a step: the draft changed, an agent saved it, or its stage is gone. Neither event holds the comment.

Both are written with the move or the assignment, in one transaction, so a host that stops right after it still writes the activity log, calls the webhooks and sends the emails once it runs again. An `IEventHandler<T>` such as the one above is not called again after a stop. What must not be missed goes into an `IOutboxEventHandler<T>`, registered with `cms.Events.AddOutboxHandler` under a name of its own, which may get the event more than once.

### Test a workflow

`FluentCmsTestHost` of [`FluentCMS.Testing`](../src/FluentCMS.Testing/README.md) runs a workflow on SQLite, with a user for each role:

```csharp
using FluentCMS.Plugins.Workflows;
using FluentCMS.Publishing;
using FluentCMS.Testing;
using Xunit;

public sealed class EditorialTests
{
    [Fact]
    public async Task AnArticleIsPublishedOnceItIsApproved()
    {
        await using var cms = new FluentCmsTestHost()
            .WithContentTypes<Article>()
            .Configure(host => host.AddPlugin<WorkflowsPlugin>(Editorial.Define));
        var author = cms.As(await cms.CreateUserAsync("Author"));
        var editor = cms.As(await cms.CreateUserAsync("Editor"));

        var article = await author.Content<Article>().CreateAsync(new Article { Title = "First post" });

        var refused = await Assert.ThrowsAsync<PublishGateClosedException>(() => editor.Content<Article>().PublishAsync(article.Id));
        Assert.Equal("FCMS1820", refused.GateCode);

        await TakeAsync(author, article.Id, "submit");
        await TakeAsync(editor, article.Id, "approve");
        await editor.Content<Article>().PublishAsync(article.Id);
    }

    private static Task<EntryWorkflow> TakeAsync(TestActor actor, Guid id, string transition) =>
        actor.RunAsync<IWorkflowService, EntryWorkflow>(async workflows =>
        {
            var entry = await workflows.GetAsync("article", id);
            return await workflows.TransitionAsync("article", id, transition, new WorkflowTransitionRequest(entry.Version));
        });
}
```

The clock of the test host stands still. Move it with `cms.Time.Advance` between two steps when a test reads the order of the history.

## Run it (administrators)

### Turn a workflow on

A developer writes the workflows of a host. The reference host has one, "Editorial review", which no type uses until you turn it on. An author or an agent submits a draft, and an editor approves it or sends it back with a comment. A draft that an agent saves goes to In review by itself.

1. Open Settings, then Workflows. It needs the permissions `settings.workflows.manage` and `schema.read`; the page names the one that is missing.
2. Choose "This site", or "Instance defaults" for every site that says nothing itself.
3. Give a type its workflow under "Workflow of each type", and save.

A script does the same with `PUT /api/management/v1/settings/workflows` for the site, or `/settings/workflows/defaults` for the instance. It needs `If-Match` with the `ETag` that a `GET` of the same address answers:

```http
PUT /api/management/v1/settings/workflows
If-Match: "0"
Content-Type: application/json

{ "types": { "article": "editorial" } }
```

From then on the entries of that type start at the first stage, and their next publish needs the review. Look at the pending schedules of the type first. One whose draft is not approved by its time fails: the entry is not published, and nobody is notified. "Recent activity" on the home page says so to whoever has `activity.read` ([what the gate stops](#what-the-gate-stops)). "No workflow" turns the review off again.

Until a type of the site uses a workflow, the review queue says that there is nothing to review, with a button to these settings for whoever may change them.

Under the settings, the page shows each workflow of the host with its stages, its steps and the permission of each.

A type whose settings name a workflow that the host no longer has cannot be published, by anybody but the system, until the setting is corrected (`FCMS1829`). Whether the host has the workflow is not checked when the setting is written over the API. The settings page says which type it is, also on a host that has no workflow left. So does the review queue while no type of the site uses a workflow the host has.

### Give people their steps

The steps are permissions of roles, on the roles page. By default an Editor may take every step and assign entries, and an Author may take the steps the workflow opens to authors. For a team where only some may approve, make a role with `workflows.editorial.approve`, and take that permission from Editor.

A user who approves also needs to read the entries of the type, and a user who publishes needs the permission to publish. Give `workflows.editorial.bypass` to few: who holds it and may publish can publish without a review. Each bypass is a row of the activity log, `content.publish_gate_bypassed`, with the user, the version and the gate.

### Email

An email goes to a user when an entry is assigned to them, and when an entry that is assigned to them, or that they submitted, is moved or sent back. An entry that waits with nobody assigned is told in the admin only.

- The host needs an email sender, such as SMTP ([host configuration](host-configuration.md#email)). Without one nothing is sent, and the log has event 9335. In Development the log has each email instead.
- The link in an email comes from `FluentCms:PublicOrigin`, or from `FluentCms:Workflows:AdminUrl` where the admin has another address. Without either an email has no link. For a type that is not localized the link names a locale the user may read, and for an assignment one they may update, when there is one.
- "Email about reviews" on the settings page turns email off for a site or the instance. A user turns their own off on the review queue.

The options of the host are under [`FluentCms:Workflows`](host-configuration.md#workflows). Notifications are kept for 90 days unless `NotificationRetention` says otherwise. The history of an entry is kept as long as the entry.

### Several sites

A site may use another workflow for a type, or none. The types that are global are shared by every site, so they take what the instance defaults say, and a step of their entries needs a role that is not limited to a site. The same holds for a bypass.

### Turn the plugin off

The plugin can be disabled for a site, on the plugins page. The gate, the review panel and the queue are then gone there, and everything is published without a review, the entries of global types included. Stages and history stay in the database. After the plugin is enabled again, an entry whose draft changed in the meantime needs a new review.

## Review an entry (editors)

### The review panel

An entry whose type has a workflow shows the panel "Review" beside its form: the stage it is at, what it waits for, the steps you may take, who it is assigned to and the review history.

1. Write and save the entry. A step is taken on a saved version, so save or discard your changes first.
2. Take the step, such as "Submit…". A comment for the reviewer is optional, unless the step asks for one. You may assign the entry to up to 20 people who can take it further.
3. A reviewer opens the entry, reads it, and approves it or sends it back with a comment.
4. Once it is at the required stage, publish it or schedule it. Approving does not publish.

- **A saved change sends the entry back**, to Draft in most workflows, and it needs a new review. The panel says so before you save. A save also ends a pending schedule of the publish. What is published stays as it is until the next publish.
- **"needs a second person"** beside a step means that you wrote this version or moved it to this stage, so somebody else takes that step.
- **Another language** of the entry has a review of its own.

### Publish without a review

While the draft is not approved, the form says "This draft cannot be published yet" and Publish is disabled. If you may skip the review, "Publish without review" is beside that message. It asks for a confirmation, and the activity log records that you skipped the review. In the admin a schedule cannot skip the review.

### A refused schedule

A schedule can be refused at its time: the gate is closed, the draft is not valid, or whoever scheduled it may no longer publish. The entry then stays as it was, and its status card says when that was, what did not happen and the codes of the refusal, to everyone who may update the entry in that locale. To publish after all, take the step that is missing and publish or schedule the entry again.

Nobody has to dismiss the note. It ends, and does not come back:

- once the entry is published or unpublished in that locale
- once the locale is scheduled again, also when that schedule is cancelled later
- once another schedule of the locale has run

Where the history of the entry cannot tell whether the refusal is over, there is no note, since a missing one is better than a wrong one. So it is not shown for:

- **A version that was published and withdrawn before**, from the next change of the entry.
- **A draft over a published version**, once that version is withdrawn. When it was withdrawn already as the publish was scheduled, from the next change of the entry.
- **A draft over a published version, when another locale was published or unpublished after the refusal**, from the next edit of the draft. The publish of another locale takes the shared fields along and may have made the refused draft live. Until that edit the note is right: it is there only while the draft is not live. An edit of a shared field in another locale edits this draft too. A locale that was published once and is not now counts as well, whenever it was withdrawn, and so does one published up to a minute before the refusal.
- **A version that is no longer kept.** The versions beyond `MaxVersions`, 50 unless the type says otherwise, are removed as the entry is saved.
- **An unpublish**, when the entry was last published less than a minute before the refusal or after it.
- **A draft that was discarded**, until the next edit, which brings the note back unless another locale was published since: the refused draft was never published.
- **The older of two refusals**, when a publish and an unpublish of one locale were both refused.
- **A schedule refused before 1.5.0.**

The note can be wrong in one case: a publish after the refusal has the time at which its request began, and that was more than a minute before the refusal. A bulk publish gives every entry the time at which it began, so a long one can do this, and so can a very long import, seed or job of a plugin, or a host whose clock is that far behind. The note then stays, or comes back, for:

- an entry whose unpublish was refused and that was unpublished in between
- a draft that differed only in shared fields, went live with that publish of another locale and was edited since

### The review queue

"Review queue" in the sidebar lists the entries that wait for a step you may take, those that wait longest first, with filters for the person, stage, type and locale. "Notifications" beside it lists what was assigned to you, moved or sent back, and what waits for anybody who may take it further. "Send me these by email too" is on the same tab. "My reviews" on the home page shows the entries assigned to you.

The queue and the notifications are read when you open the page or come back to its window. They do not refresh while you look at them. An entry that was never submitted or assigned is not in the queue.

## Call it (clients and agents)

### Over HTTP

A client that publishes meets the gate as any other caller. It can look before it tries: the Management read of one draft has `publishGate`, which says whether the draft may be published now, why not, and whether the caller may bypass.

```http
GET /api/management/v1/content/article/{id}
```

```json
{
  "id": "01a2a219-8448-7e95-9e3e-52f5471be0e8",
  "version": 1,
  "title": "First post",
  "publishGate": {
    "open": false,
    "code": "FCMS1820",
    "message": "The draft is at the stage 'Draft' of the workflow 'Editorial review', and is published from 'Approved'.",
    "canBypass": false
  }
}
```

(Some fields are left out here.) A list does not have it, nor does a read of the published version, of every locale, or with `fields`.

When the last schedule of the entry was refused at its time, the same read has `refusedSchedule`, for a caller who may update the entry in that locale. Without a refusal the member is not there:

```json
"refusedSchedule": {
  "action": "publish",
  "at": "2027-01-04T08:00:05+00:00",
  "codes": ["FCMS2413", "FCMS1820"]
}
```

The codes are those of the refusal and name no field. Each locale has its own. [A refused schedule](#a-refused-schedule) says when the member goes away, and when it is left out though the schedule was refused.

The stage and the steps are the plugin's own endpoints, under `/api/management/v1/workflows`:

```http
POST /api/management/v1/workflows/entries/article/{id}/transitions/submit
Content-Type: application/json

{ "expectedVersion": 1, "comment": "Ready for a look." }
```

The answer has the new stage, the transitions the caller may take now, the assignees, the history and the gate. Read the entry with `GET .../entries/article/{id}`, and what waits for the caller with `GET .../queue`. The README lists [every endpoint](../src/plugins/FluentCMS.Plugins.Workflows/README.md#management-api).

| Code | Status | What to do |
| --- | --- | --- |
| `FCMS2413` | 409 | the publish needs a review; `errors` has the code of the gate |
| `FCMS1823`, `FCMS1824` | 409 | the entry or its draft moved; read it again, and decide again |
| `FCMS1828` | 409 | others kept moving the entry; send the same request again |
| `FCMS1825` | 422 | the step needs a comment |
| `FCMS1827` | 403 | somebody else has to take the step |

To publish past the gate, a caller who may do so asks for it: `bypassGate=true` in the query of a publish, or `"bypassGate": true` in the body of a schedule or a bulk publish. A scheduled bypass is checked again at its time, with the permissions the scheduler has then.

The [C# client](../src/FluentCMS.Client/README.md) and the [TypeScript client](../clients/typescript/README.md) read `publishGate` and `refusedSchedule` with `GetDraftAsync` and `getDraft`, and publish with `bypassGate`. They have no calls for the stages and steps, which are plain requests as above.

### Webhooks

The [webhooks plugin](../src/plugins/FluentCMS.Plugins.Webhooks/README.md#the-body) delivers a move as `content.stage_changed` and an assignment as `content.assigned`. Neither holds the comment or an email address, and neither says that something was published: that is still `content.published`.

### Agents

An agent on the [MCP plugin](../src/plugins/FluentCMS.Plugins.Mcp/README.md) drafts as before, and its `publish` tool is refused as a person's publish is, with no way to bypass. The plugin adds two tools:

- `workflow_state` reads where an entry is, what may be done next, and the comments of the reviewers.
- `workflow_transition` takes a step that the workflow opens with `AllowAgents()`, for the user or key the agent signed in as, and only one. No step into the required stage can be opened to agents, so an agent never approves over MCP.

Both take a `locale`, and use that of the connection when it is left out. An agent that may not read the type in that locale is refused with `FCMS2202`, and the message names the locales to call with: those it may read, or for a step out of the first stage those it may update. When it may update it in none, the message says that this permission is missing. Both work with `expectedVersion`, as the endpoint does. On `FCMS1822`, `FCMS1823` or `FCMS1824` an agent calls `workflow_state` again.

With `AgentDraftStage("review")`, a draft that an agent saves goes to that stage by itself, and those who may take it further are notified. The history shows the client the agent used. It does not show the prompt, which the host never receives. An agent that submits a draft itself, such as one a person saved, tells the reviewers something with the `comment` of `workflow_transition`; the move into this stage by itself has no comment. The person whose agent wrote the draft cannot approve it, since the agent counts as that person.

`FluentCms:Mcp:ExposedTypes` limits the content tools of the MCP plugin, not these two: they reach every type with a workflow that the caller may read.

## Limits

- **A global type and a site without the plugin.** An entry of a global type can be published from every site. In a site where the plugin is disabled no gate is asked, so whoever may publish it there needs no review. Keep the plugin enabled in every site when a global type has a workflow.
- **An agent with a key of its own on the Management API** is a caller like any other there. `AllowAgents()` and `AgentDraftStage` are about MCP. Four eyes still counts the key as the person who made it.
- **`OnEdit` on a stage of the review.** With `OnEdit("review")`, a save of an entry in review keeps it there and starts no new round. Whoever submitted the version before may then approve the text that somebody else saved over it. Leave `OnEdit` at the first stage where that matters.
- **Stages are not in transfer packages.** An imported entry keeps the states of its package and starts at the first stage. One exception: an entry that was purged while the plugin was disabled leaves its rows behind, and an import that creates it again under the same id finds them. It has its old stage back if the version of the draft is the same too.
- **Former workflows.** A move or a notification from a workflow that a type no longer uses shows the stage by its name in the code, such as `review`. In the review history such a move also names the workflow, and one that the system made does not say why, since a save and a stage that is gone cannot be told apart there.
- **What it does not have.** Approval by a group, an external check, a stage that waits for a time, due dates and roles as assignees are not in this version. Other kinds of tasks come later (row 6.13 of the [specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/06-publishing-workflow-versioning.md)).
