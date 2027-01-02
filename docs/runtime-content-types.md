# Define content types in the admin

The content types plugin, `FluentCMS.Plugins.ContentTypes`, lets an administrator define content types while the host runs, with no build and no deployment. Such a type is called a runtime type here. A type that comes from the host's C# code or [schema file](host-configuration.md) is called a type of the host. A runtime type has endpoints, permissions and forms at once, and its entries have drafts, publishing, versions, scheduling, trash, locales and relations like those of any other type.

This guide is for someone who runs a FluentCMS host. Runtime types are made in the admin or over the Management API. The [README of the plugin](../src/plugins/FluentCMS.Plugins.ContentTypes/README.md) is the reference for every route, code and limit, and [decision record 0017](decisions/0017-runtime-content-types.md) says why it is built so.

## Code or admin

Both are supported ways to define a type, and one host can have both.

| Define a type in C# when | Define it in the admin when |
| --- | --- |
| the code works with it: `IContentService<T>`, hooks bound to the class, `IEntryValidator<T>`, row rules, the generated field builders or the analyzers | the people who run the site need it without a developer or a deployment |
| its definition is to be reviewed and versioned with the code | it is edited where it runs, in production too |
| it is large or queried heavily, and needs a table of its own | the entries can live as JSON documents in shared tables |

A runtime type lives in the database. No table is created or altered for it: its entries are JSON documents in tables that core's system migrations make. Editing is always allowed, in production too, and there is no setting that locks an environment. Each change is live in every site as soon as it is saved, and there is no draft of a definition and no undo.

The two kinds of type see each other in one direction:

- A runtime type can have a relation to a type of the host, and can use a component or a block of the host.
- A type of the host cannot name a runtime type as the target of a relation, and cannot use a runtime component or block.
- The admin and the API show a type of the host next to the runtime types, read-only. It changes in the code only (`FCMS1906`).

A runtime type cannot take the name of a type of the host. If a later deployment adds a C# type under the name of a runtime type, the host does not start (`FCMS1223`). It does not start either when the stored definitions no longer fit the types in code, such as when a type that a runtime relation targets was removed. `fluentcms doctor` names the type that does not fit.

## Add the plugin

The reference host and its image have the plugin already. To another host, add the package at the version of the host's FluentCMS packages:

```bash
dotnet add package FluentCMS.Plugins.ContentTypes --version <version>
```

and the plugin to the host:

```csharp
using FluentCMS.Plugins.ContentTypes;

builder.Services.AddFluentCms(cms =>
{
    cms.UseSqlite(builder.Configuration.GetConnectionString("FluentCms"));
    cms.AddPlugin<ContentTypesPlugin>();
});
```

In a project of `dotnet new fluentcms`, the call to `AddPlugin` goes into `CmsSetup.Configure`, beside the plugins that are there. The templates do not add it by themselves. The plugin has no tables of its own.

Removing the plugin from a host does not remove the types. Core loads the stored definitions at start with the plugin or without it, so the types and their entries go on being served. There is then no endpoint to change them, and the plugin's limit on the size of an entry ([`MaxEntryBytes`](#limits)) no longer applies.

## Permissions

No built-in role has a permission of the plugin; Super Admin has every permission. The types belong to the whole instance, so a role holds these for the instance and not for one site.

| Permission | Opens |
| --- | --- |
| `types.read` | the list of types, one type, its counts and the export |
| `types.manage` | create and change, see the plan of a change, retire and restore |
| `types.delete` | delete for good, and the list of deletions |
| `types.import` | import, and the plan of an import |

The last three need `types.read` beside them. A plan is the list of what a change would do, asked for before it is saved. To retire a type or field is to hide it and keep what it holds.

These permissions are about definitions. Entries need the content permissions of each type, such as `content.event.read`, which can be granted as soon as the type exists; wildcard grants cover a new type too. Nothing of a new type is public until a role allows it.

## In the admin

**Content types**, under **Administration** in the menu, lists the types, components and blocks of the instance (`/admin/types`). Types of the host are listed too and are shown read-only. The page opens with `types.read`; adding a field also needs `schema.read`, which the list of field types is read with. An action that needs a `types.*` permission the user does not have is not shown; without `schema.read` the page says that no field can be added.

- **A new type** takes two steps. Under **New type**, choose the kind, the names, the locales and who shares the entries, and go on with **Add the fields**. **Review and create** then shows what will be created, and **Create the type** creates it, fields included. Nothing is saved before that.
- **A change** to the fields and settings of a type is kept in the page until **Review and save**. It shows the plan, with anything that would be refused, and saves all the changes together. Every save shows its plan first.
- **The form of a field** has an address, `/admin/types/{name}?field={field}`, which the links to the places a type is used at lead to. Back closes the form, and closing it takes `field` out of the address without a new entry in the history. Back leaves a form with something typed in it open, as Escape does. A name that no saved field in use has opens the type alone.
- **Someone else's change** made meanwhile is put together with yours, field by field and setting by setting. Where both changed the same thing, you choose. The same happens when you retire, restore or delete something while you have changes not saved.
- **The kind of a saved type and the type of a saved field** cannot be changed here. The API allows both while the type has no entries.
- **Retire and restore** are saved at once. **Retire the type** is off while there are changes not saved. Retired fields have a tab of their own on the page of the type.
- **Delete for good** asks you to type the name of a type that has entries. A block is taken out of the entries that hold it, and the entries stay. A type that a field still names, a retired one too, is not deleted: the question names those fields, to be deleted first. The deletion starts about a minute later and shows as waiting, running or stopped. **Look again** reads how far it is, and **Start again** starts a stopped one again.
- **A name that was used before** is a warning in the plan, with the box **Use the name again, with what still names it** ([names](#names-that-were-used-before)).
- **Export** downloads the types as a file, and **Import** shows what a file would do before anything changes ([move types](#move-types-between-hosts)).

A content type, a component and a block may share a name, and the address of the page then carries `?kind=`. While the index of a field is being built, the page of the type names the field, and **Look again** reads whether it is done ([indexed fields](#indexed-and-unique-fields)).

## Kinds and names

There are four kinds:

| Kind | List in `definitions` | What it is |
| --- | --- | --- |
| collection | `collections` | many entries |
| singleton | `singletons` | one entry per site |
| component | `components` | a group of fields that a field of another type holds, once or repeated |
| block | `blocks` | a group of fields that a blocks field holds in a list, mixed with other blocks |

A type name is lower-case words joined by hyphens, such as `press-release`. A field name starts with a lower-case letter and has letters and digits only, such as `startsAt`. The names `deletions`, `export`, `import`, `new` and `plan` are reserved for types defined at run time (`FCMS1908`), and the name of a Delivery route of a plugin is refused (`FCMS1230`). A type of the host's code may have one of the five and opens in the admin like any other. Over the API, read one named `deletions` or `export` at `GET /types/{name}/detail` of the Management API, which takes every name: `/types/export` is the export. The build warns of these two names; the rule [`FCMS0024`](analyzers.md#fcms0024) says how to turn it off for a class.

## Make a type over the API

The routes are under `/api/management/v1/types`; the [README of the plugin](../src/plugins/FluentCMS.Plugins.ContentTypes/README.md#endpoints) has each one and its error codes. Every change is a row of the activity log.

One request creates one type with its fields. The examples use a management API key whose role has `types.read` and `types.manage`:

```bash
export CMS=http://localhost:5080/api/management/v1
export KEY='<the key>'
```

Every write names the `version` of the definitions it is based on. The version is one number for all runtime types; `GET $CMS/types` answers it, and it is `0` before the first type. A body is `version` and `definitions`, which has the form of a [schema file](host-configuration.md) with one type in the list of its kind. A collection or a singleton is localized with `"localized": true`, and belongs to the whole instance instead of one site with `"scope": "global"`.

A collection:

```bash
curl -X POST "$CMS/types" -H "Authorization: ApiKey $KEY" -H "Content-Type: application/json" -d '{
  "version": 0,
  "definitions": {
    "collections": [
      {
        "name": "speaker",
        "displayName": "Speakers",
        "fields": [
          { "name": "name", "type": "text", "required": true, "searchable": true }
        ]
      }
    ]
  }
}'
```

### Components and blocks

Define a component or a block before the type that uses it:

```bash
curl -X POST "$CMS/types" -H "Authorization: ApiKey $KEY" -H "Content-Type: application/json" -d '{
  "version": 1,
  "definitions": {
    "components": [
      {
        "name": "venue",
        "fields": [
          { "name": "name", "type": "text", "required": true },
          { "name": "city", "type": "text" }
        ]
      }
    ]
  }
}'
curl -X POST "$CMS/types" -H "Authorization: ApiKey $KEY" -H "Content-Type: application/json" -d '{
  "version": 2,
  "definitions": {
    "blocks": [
      {
        "name": "quote",
        "fields": [
          { "name": "text", "type": "longText", "required": true },
          { "name": "author", "type": "text" }
        ]
      }
    ]
  }
}'
```

Components and blocks nest at most three levels below a content type. A content type, a component and a block may have the same name; `?kind=collection` (or `singleton`, `component`, `block`) then says which one a request means.

### Fields, validations and relations

A collection that uses a relation, a component and a block list:

```bash
curl -X POST "$CMS/types" -H "Authorization: ApiKey $KEY" -H "Content-Type: application/json" -d '{
  "version": 3,
  "definitions": {
    "collections": [
      {
        "name": "event",
        "displayName": "Events",
        "titleField": "title",
        "fields": [
          { "name": "title", "type": "text", "required": true, "maxLength": 200, "searchable": true },
          { "name": "slug", "type": "slug", "source": "title", "unique": true },
          { "name": "startsAt", "type": "dateTime", "required": true, "indexed": true },
          { "name": "seats", "type": "integer", "minimum": 1 },
          { "name": "level", "type": "select", "options": ["beginner", "advanced"] },
          { "name": "speakers", "type": "relation", "target": "speaker", "multiple": true },
          { "name": "venue", "type": "component", "component": "venue" },
          { "name": "body", "type": "blocks", "blocks": ["quote"] }
        ]
      }
    ]
  }
}'
```

The answer has the type as it now is, with the `id` the server gave the type and each field, and the new `version`. Keep your copy from the answer and not from what you sent.

The field types are those the host registers: `text`, `longText`, `richText`, `integer`, `decimal`, `boolean`, `date`, `dateTime`, `email`, `url`, `slug`, `select`, `json`, `relation`, `component`, `blocks`, `media` with the media plugin, and any that another plugin adds. `GET $CMS/schema/field-types` lists them with their settings and, for a field with a single value, what the value is stored as (`storage`), its kind in JSON (`valueKind`: `string`, `integer`, `decimal`, `boolean`, or null for any other) and whether the type supports `unique`, `indexed` and a length. A type of a plugin that fails to say this is listed with null there, and the host logs a warning (event id 9310) once for each such type.

The rules of a field are those of a field in code: `required`, `unique`, `minLength` and `maxLength`, `minimum` and `maximum`, `pattern`, the `options` of a select, `defaultValue`, and the conditions `visibleWhen` and `requiredWhen`. A pattern that does not compile is refused when the type is saved. `display` holds `label`, `help`, `placeholder`, `group`, `tab` and `width`. A field of a localized type that sets `localizable` has a value per locale.

Entries are then written and read like any other, such as `POST $CMS/content/event` and, once published and allowed by a role, `GET /api/delivery/v1/event`.

## Change a type

`PATCH $CMS/types/{name}` changes a type and its fields in one save, and `POST $CMS/types/{name}/fields` and `PATCH $CMS/types/{name}/fields/{id}` change one field.

- **What is sent replaces what is in force.** A type or a field in the body has everything it says, so send all its settings.
- **What is left out stays.** A field the body does not name is neither changed nor removed.
- **A field keeps its values when it is renamed**, if the change names its `id`. The old name is remembered in `formerNames`.
- **Someone else's change is not overwritten.** A `version` that has moved is refused with `409` and `FCMS1225`, which says who saved and when. Read again and repeat the change.
- **One change is applied at a time.** A write that comes while another is applied can be answered with `409` and `FCMS1229`. Nothing was changed: send it again in a moment.

### See the plan first

`POST $CMS/types/plan` takes the same body as the save and changes nothing. It answers the `changes` with their effect, and every reason a save would be refused in `problems`. To plan a change of an existing type, name it:

```bash
curl -X POST "$CMS/types/plan" -H "Authorization: ApiKey $KEY" -H "Content-Type: application/json" -d '{
  "name": "speaker",
  "kind": "collection",
  "definitions": {
    "collections": [
      {
        "name": "speaker",
        "displayName": "Speakers",
        "fields": [
          { "name": "company", "type": "text", "required": true }
        ]
      }
    ]
  }
}'
```

The effect of a change is `none`, `atNextSave`, `hidden`, `shown` or `keptShorter` (fewer versions are kept). Where it can be counted, a change says how many entries it touches.

### What can change once a type has entries

The server applies the same rules to the admin and the API. The admin is stricter in one thing: it never changes the kind of a saved type or the type of a saved field.

While a type has no entry, anything may change. An entry in the trash counts as an entry. A component or a block has entries when a type that uses it has.

| Change | With entries |
| --- | --- |
| labels, help, order, group, tab, width, editor settings, conditions, default value, `searchable`, `indexed`, a new field | allowed |
| a relaxed rule | allowed |
| a tightened rule, such as `required`, a shorter `maxLength` or a removed option | allowed, and held against an entry at its next save or publish |
| the name of a field | allowed |
| the name, kind, `localized` or `scope` of a type | refused (`FCMS1226`) |
| the type of a field, `multiple`, `localizable`, the target of a relation, the component of a component field | refused (`FCMS1226`) |
| `unique` on values that two entries already share, those in the trash included | refused (`FCMS1227`) |

A tightened rule changes and unpublishes no entry. The plan counts the entries without a value for a newly required field, and those that hold a removed option or block; it gives no count for a new length or pattern.

To change the type of a field, add a new field with another name and retire the old one. The new field needs another name because a retired field keeps its own until it is deleted for good.

## Indexed and unique fields

Every field that a type in code could filter or sort by can be filtered and sorted in a runtime type, with the same query syntax and the same limit: `contains` and `startsWith` take a text of at most 4,000 characters (`FCMS2207`), and no value may hold the character U+0000 (`FCMS2204`). By default the value is read from the JSON document, so the query reads every entry of the type. Such a filter scans the rows of the type and state, which takes seconds at a million entries. A sort on a field that is not indexed takes seconds there too, and on SQL Server it can pass the default command timeout of 30 seconds.

- **`indexed`** (in the admin, **Fast filters and sorting**) keeps the values of a field in a table with fixed indexes, written with the entry. Set it on the fields your lists filter and sort by. Filters use it, and so does the first field of a sort. The query still reads the documents for `contains`, for a comparison with a text of 449 characters or more, for a sort of a list of every locale, and for a read across sites. A list, such as a multi select, has no index, and a field inside a component of the host is always read from the document.
- **`unique`** allows a value once per site and locale, as for a type in code. A save or a publish is refused with `FCMS2111` when another entry has the value, in its draft, its published state or the trash, and the message says so when only the trash holds it. A unique field is indexed too.

**The maximum length counts too.** Set it when you make the field:

- With a `maxLength` of 4,000 or less from the start, SQL Server sorts and filters by a text that is not indexed the fastest. In a test with 50,000 entries, a sort took more than four times as long on a field that was once without a maximum length. Lowering the maximum length later does not help, even before the type has an entry: only a new field does. A `slug`, an `email` and a `url` have a maximum length of their own.
- With a `maxLength` of 450 or less from the start, the index holds every text of an indexed field whole. It cuts a longer one after 450 characters, and a sort or a comparison then has to look into the documents.
- A sort by a text of thousands of characters can make the cursor of the next page [too long for a request](host-configuration.md#security-headers-and-request-limits).

Both may be set on a field that already has entries. A job (`schema.index.fill`) then fills the index, starting about a minute later. Until it ends, queries read the documents, so they give the same entries, only slower, and `unique` is held from the start by every instance that has the change. `GET $CMS/types/{name}` lists the ids of the fields being built in `building`.

Each indexed or unique field adds work to every write, which is why a type may have only so many of them ([limits](#limits)). [Record 0017](decisions/0017-runtime-content-types.md#the-cost) measured a create, save or publish with ten indexed text fields at 1 to 4 ms more than with none, on one development machine.

### A duplicate from an instance that was behind

An instance that has not [followed](#how-the-rest-of-fluentcms-follows) the change that made a field `unique` does not check it, for 20 seconds at most. If it publishes a value in that time that another entry has published too, both stay published. The job that fills the index then logs a warning, event id 9432, for the one of the two that it leaves without a hold on the value, and may log it more than once. It names the type, the id of that entry and the id of the field, as in `GET $CMS/types/{name}`. For a field inside a component that is a path of ids with dots between them, from the component field to the field itself; a field in a component of the host has its name there. The line has neither the value, the locale nor the other entry. To find that one, read the field in the entry that is named, and filter the type by this value. For a localizable field, do so in each locale of the entry.

Nothing is changed by itself, and a save or a publish of either entry with that value is refused with `FCMS2111`. Give one of them another value and publish it.

## Retire, restore and delete for good

Nothing is deleted in one step.

**Retire** hides a field or a type and keeps what it holds. A retired field is left out of responses, forms, writes, validation and queries. A retired type is not served, and its entries stay. A type that something in use refers to cannot be retired, and the refusal names each use (`FCMS1222`).

A retired type or field keeps its name, and a field its former names too, until it is deleted for good; another cannot take it meanwhile (`FCMS1233`).

**Restore** brings it back with its values. One thing can be lost: entries of a restored collection or singleton that have been in the trash longer than the retention of the type are deleted by the next purge of the trash. The plan of the restore counts them in `trashedPastRetention`.

```bash
curl -X POST "$CMS/types/event/retire" -H "Authorization: ApiKey $KEY" -H "Content-Type: application/json" -d '{ "version": 4 }'
curl -X POST "$CMS/types/event/restore" -H "Authorization: ApiKey $KEY" -H "Content-Type: application/json" -d '{ "version": 5 }'
```

A retire of `speaker` would be refused here, since `event` refers to it: retire the `speakers` field of `event` first. A field has the same two requests at `$CMS/types/{name}/fields/{id}/retire` and `.../restore`.

**Delete for good** works on a retired field or type only, and needs `types.delete`. **This cannot be undone.** `GET $CMS/types/{name}/entries`, or `.../fields/{id}/entries` for a field, says first how many entries it touches.

```text
DELETE /api/management/v1/types/{name}?version=<version>&confirm=<name>
DELETE /api/management/v1/types/{name}/fields/{id}?version=<version>
```

A type that any field still names, a retired field included, is refused with `FCMS1234`: delete that field for good first. In the example above, `speaker` can be retired once the `speakers` field of `event` is retired, and deleted only once that field is deleted for good.

A type with entries needs its name in `confirm`. The answer is `202`, and a job does the work, starting about a minute later:

- **A field** leaves the definition at once, and the job removes its values from the entries. Versions and autosaves keep theirs, as history.
- **A type** stays, marked as being deleted, until the job is done, and its name is not free until then. The job deletes and purges its entries through the content service, so hooks run and events are sent. A block is taken out of the entries that hold it. A component is gone at once.

`GET $CMS/types/deletions` says how each deletion stands: `waiting`, `running`, `failed` with an `error`, or `done`. The error of the job itself is shown to a caller with `jobs.manage`. A hook that refuses the delete of an entry makes the deletion fail. Send the `DELETE` again with the current `version`, or retry the job.

## Names that were used before

Role permissions, API keys, webhooks and workflow settings name a collection or a singleton. They stay when the type is renamed or deleted, and would then apply to a new type of that name. So the name of a collection or singleton that was renamed or deleted is refused with `FCMS1912`, in the plan too. Look through your roles, keys and webhooks, then repeat the request with `"reuseNames": ["event"]` beside `version`. The type that gave a name up may take it back without this. The names of components and blocks are not remembered.

This is not remembered for a type that was removed from the host's code, or renamed or removed by host code through `IRuntimeSchema`. A name under which entries of another type are still stored is refused with `FCMS1235`, which `reuseNames` does not change.

## Move types between hosts

`GET $CMS/types/export` answers all runtime types, the retired ones included and those being deleted for good left out, as one document with their ids and no entries. `POST $CMS/types/import` takes it on another host:

```bash
curl "$CMS/types/export" -H "Authorization: ApiKey $KEY" -o types.json
```

The body of the import is the `version` of the target host and, as `definitions`, the contents of `types.json`:

```json
{ "version": 0, "definitions": { "collections": [ { "name": "speaker", "fields": [ { "name": "name", "type": "text" } ] } ] } }
```

An import merges. It adds and changes types, and never retires, restores or deletes a type or field that the host has. A new type or field that the file has as retired arrives retired. It is taken whole or not at all, and is held to the same rules, limits and version check as a create. `POST $CMS/types/plan` with `"import": true` in the body shows first what it would do.

A type is matched by its id and then by its name. If the two hosts each made a type of the same name, their ids differ and the import is refused (`FCMS1221`); remove the ids from the file to merge by name.

The export of the types holds no entries. To move content, import the types first, and then a [content package](../src/FluentCMS.Cli/README.md), which needs the types to be there.

## How the rest of FluentCMS follows

The instance that applies a change uses it at once. Other instances of the same host read the version of the definitions every five seconds, and at once when a REST request names a type they do not know. The five seconds are not a setting. Until an instance has followed, it may serve the types as they were; a GraphQL query or an MCP call for a new type is answered there as for a type that does not exist.

### During a rolling deployment

An instance of an older build may not be able to take definitions that a newer build saved. It logs an error once for each such version (event id 9318) and, until it is replaced or a later version is one it can take:

- **It refuses to save entries of runtime types**, all of them, since it cannot tell which ones changed. Create, update, autosave, publish, unpublish, schedule, trash, restore, delete for good, bulk actions and the writes of plugins are refused with `FCMS2416`. A refused save changes nothing, and the same request works on an instance of the newer build. A bulk request is refused whole when it comes after the change. One that was running already keeps the entries it has saved, and its answer has `FCMS2416` for each of the rest. In the admin the form keeps what was typed and can be saved again. Plan and apply answer `FCMS1236` there.
  - The Management API answers 503 with `Retry-After`. GraphQL answers an error with the code and `status: 503`, and MCP a tool error with the code; neither names a time to try again.
  - The import of a [content package](../src/FluentCMS.Cli/README.md) goes on: its report has `FCMS2416` for each entry of a runtime type, while its settings, its roles and the entries of types in code are imported. Import the package again on a newer instance. A package with a type that the instance does not know is refused whole with 409 (`FCMS3202`).
- **It goes on reading**, with the types as it knows them: a field added since is missing and a type added since answers 404.
- **Types in code are not affected.**
- **Jobs wait.** A job that saves such an entry, such as a scheduled publish, a job of a plugin or one that follows a change of a type, is put back for an instance that can run it, without using up an attempt. It is tried again after five seconds at first and after five minutes at most, for as long as it takes, and event 9524 names it once. So a schedule can be up to five minutes late once the older instances are gone. A job starts from the beginning each time, so one of a plugin that acts outside before it saves, such as one that sends a mail or calls another service, does that again. Let it save first, or make what it does outside safe to repeat. What it saved before the refusal stays, so a job that creates several entries creates the first ones again when it runs again: look an entry up before creating it. The same holds for a job that runs for longer than 20 seconds while a type changes ([below](#how-long-a-save-may-use-the-types-of-before)), where a new scope for each entry avoids the refusal as well. The daily purge of the trash empties the other types first and is then put back for these.
- **Event handlers in the outbox use their attempts.** A handler that saves such an entry fails there and is tried again like after any failure: eight times by default, 30 seconds after the first and twice as long after each, about an hour in all. Then the delivery is listed as failed and can be retried.

It stays ready for the load balancer (`/health/ready`), because it still serves everything else. This ends when the last older instance is gone. To avoid it, do not change content types while a deployment is rolling out.

### How long a save may use the types of before

On any instance, an entry of a runtime type may be saved by definitions that are no longer the newest for 20 seconds, counted from when the instance last saw that they were. After that the save is refused with `FCMS2416`, as above, and so is each entry that is left of a bulk request that takes longer. While nothing changed, nothing is refused, however long ago the instance looked. Three cases follow from it:

- **An instance of the same build** follows a change within five seconds, so it refuses nothing. One that cannot follow, because of an error, refuses such saves until it does, and logs event 9327. Events 9319 and 9326 give the error.
- **An instance that could not ask for 20 seconds**, such as one that was paused or lost the database, refuses the first save that finds newer definitions, and saves again once it has followed, as a rule within five seconds.
- **A scope keeps the types it began with**, as a request does. A job that runs while the types change, and saves later than that, is put back and runs again from the beginning in a new scope, without using up an attempt (event 9524). Code of a host or a plugin that keeps one scope for long, such as a background service, has to make a new scope for each piece of work, or its saves are refused from the first change on.
  - **A Blazor Server circuit** is the common case: its scope lasts as long as the page is open. Make a scope for each operation there.
  - **The commands of the tool** that run in the host's project follow a change as an instance does. `import` makes a scope for each entry, so a long one goes on. The seeders of one `seed` share a scope, so one that saves an entry of a runtime type more than 20 seconds after a change is refused and ends the command. It is not marked as applied; run `fluentcms seed` again, or let a long seeder make scopes of its own.

**Reads** on SQL Server have a case of their own. After a maximum length is removed or raised over 4,000, an instance that is behind can miss a new text over 4,000 characters in a filter or give wrong pages of a list sorted by that field. This ends once the instance follows the change, as a rule within five seconds, or is replaced if it cannot.

### What follows

| Part | With a new or changed runtime type |
| --- | --- |
| Delivery and Management API | the type has its routes at once; the OpenAPI document and the Delivery output cache follow |
| Permissions, API keys, preview tokens | the type can be named once it exists. A key or a webhook that names a type retired since must leave it out at its next save |
| GraphQL | the schema is built again in the background; requests use the old one until it is ready. A type whose GraphQL name is taken is left out, with an error in the log |
| MCP | tools are listed per request. A name in `ExposedTypes` that does not exist is left out and logged |
| Search | a change of the searchable fields queues a rebuild of the type ([details](../src/plugins/FluentCMS.Plugins.Search/README.md)) |
| Webhooks | a subscription may name the type; events carry its name |
| Workflows | give the type a workflow in the settings; `ForTypes` in code names types of the host only (`FCMS1804`) |
| Admin | the menu follows a save, and other open sessions read the schema again after their next request. An open entry form keeps what was typed and says that the type changed; a save that the change refuses is not repeated by itself |
| Clients | calls by type name work at once; `fluentcms generate` against a running instance writes typed classes |

Every Management response to a caller with the management scope names the schema the host serves in the header `X-Cms-Schema`, so a client can tell that its copy of `/schema` is old.

## What a runtime type does not have

Some features need a C# class, and a runtime type has none:

- `IContentService<T>` (use `IContentService` with the name of the type) and hooks bound to a class (hooks on `ContentDocument` apply);
- `IEntryValidator<T>` (field validators and the declarative rules apply);
- row rules, the generated field builders and the analyzers.

Its tables are not part of content migrations: `fluentcms migrations add`, schema sync and `fluentcms schema apply` leave runtime types alone. A [backup](backups.md) of the database holds the definitions and the entries.

## Limits

The options are in `FluentCms:Types`, such as `FluentCms__Types__MaxTypes=200` in the environment. A value that is not valid stops the host.

| Key | Default | Meaning |
| --- | --- | --- |
| `MaxTypes` | `100` | Runtime types, components and blocks, the retired ones included (`FCMS1920`). |
| `MaxFieldsPerType` | `100` | Fields of a type, the retired ones included (`FCMS1921`). |
| `MaxIndexedFieldsPerType` | `20` | Fields of a type that are indexed or unique (`FCMS1922`). |
| `MaxPatternLength` | `500` | Characters of a field's pattern (`FCMS1923`). |
| `MaxEntryBytes` | `1048576` | The fields of an entry in one locale as JSON, checked when a draft is saved (`FCMS1924`). A request body is held to `FluentCms:Limits:MaxBodySize` first. |

What is over a limit that was lowered stays, and may change as long as it does not grow.

## Known limits

Not in this release:

- A lock that makes the definitions read-only in an environment, a draft of a definition, undo, and a history screen.
- Changing the type of a field by converting its values.
- Filters on the fields of a block (`FCMS2203`); `hasBlock` works. Rules across fields, uniqueness over several fields and validation by script.
- Row rules for runtime types.
- A relation from a type of the host to a runtime type, fields added to a type of the host, and moving a type between code and the admin.
- Commands of the `fluentcms` tool for export and import of types.

Cases to know about:

- **Old versions.** Versions keep values by the name of a field. A new field that takes the name of a field deleted for good, or lists it in `formerNames`, can receive the old value when an old version is restored. A field that was renamed and then retired inside a block or a component is not found in an old version.
- **Components of the host.** Renaming a field of a component of the host leaves the values of runtime types under the old name. When its type changes to another that is also stored as text, a filter still sees the old text until the entry is saved again. A change to a type of another form, such as after a mistaken deployment, makes the value read as none, and the next save of the entry removes it.
- **Texts longer than the maximum length.** When a maximum length is set on a text field that already holds longer texts, filters and sorts go on reading these whole, on every database. The next save of the entry is refused until the text is short enough.
- **A failed index job** shows only as a field that stays in `building`. Retry the failed job, or send the type again as it is with a `PATCH`, which starts another.
- **Filling an index on SQLite.** The job writes each entry in a transaction of its own, at least twice over, so a large type means many short write locks.
- **Empty values of a `unique` field.** Any number of drafts can have an empty text, but only one published entry. The plan of a change that marks a field `unique` does not count them, so where several published entries have one, none of these can be published again with it while another has it.
- **Spaces at the end on SQL Server.** SQL Server ignores them in a comparison, so two values of a `unique` field that differ only by spaces at the end are the same value there, and spaces alone are an empty value. The plan counts them as such. A filter that compares an indexed text (`eq`, `ne`, `in`, `nin`, or `null` on a required field) reads every entry of the type when a stored text longer than 450 characters starts with the text it asks for and has only spaces after that, up to its 450th character. A bulk operation by such a filter always reads them all. When a field that such a filter compares has more than 16 texts longer than 450 characters, a filter for a text that many entries have reads the index row of each of those entries, for a page of them too. `READ_COMMITTED_SNAPSHOT` [has to stay on](host-configuration.md#sql-server).
- **Totals on SQL Server.** An index finds the entries of a page, but a total has to visit every entry that the filter finds, and so does a page sorted by the text that the filter compares. For a filter that 24,000 entries meet, the total read 5,000 database pages, or 315,000 when SQL Server went on with a plan it had made for a filter with hardly a match. A page sorted by a field in which some texts are longer than 450 characters is read up to its last entry: 1,700 pages for the first page of 47,600 entries, where it read 1,100 without such a text, and 45,500 for page 100. The last page visits every entry that is left, and so does a list shorter than a page. Send `withTotal=false` where a list needs no total; the Delivery API counts only on `withTotal=true`.
- **Assets.** An asset that only a retired value inside a block or a repeated component names can be deleted, and a restore then shows a missing asset. A retired field elsewhere still counts as a use, so an asset can say that it is used and list no use, and cannot be deleted.
- **Search.** An entry that was brought back from the trash just before its type was retired can stay out of search after the type is restored, until it is edited or published.
- **Several instances.** After a change of the kind, `localized` or `scope` of a type, an entry written at that moment by an instance that was behind may not be shown.
- **GraphQL.** If the GraphQL schema cannot be built again after a change, an error is logged (event 9323) and the schema before it is served until the next change. If it cannot be built with the runtime types at start, the host starts with a GraphQL schema without them, logs an error, and tries again at the next change of the content types.
- **Names.** The names of a type removed from the host's code are not remembered, so its old role grants, API keys and webhook subscriptions apply to a runtime type of that name. A grant limited to fields applies to a field name that is used again.
- **Activity and events.** The event of a change is saved with the change, so a host that stops right after it loses neither the activity row nor what other handlers do with the event. An outbox handler (`IOutboxEventHandler<T>`) may run on another instance, and a handler may tell a system that then reads the type from one. Either can get the type as it was, for up to the five seconds in which that instance [follows](#how-the-rest-of-fluentcms-follows), and from an instance of an older build [until it is replaced](#during-a-rolling-deployment).
