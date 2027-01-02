# FluentCMS.Plugins.ContentTypes

Content types, components and blocks that are defined while the host runs, over the Management API. A new type has its Delivery and Management endpoints, permissions and forms at once, on every instance and with no restart. [Decision record 0017](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0017-runtime-content-types.md) has the full design, and the [guide](../../../docs/runtime-content-types.md) takes you through using it.

The plugin is named `types`. Core keeps the definitions and puts them in force; the plugin says who may change them, holds them to limits and records each change.

```csharp
builder.Services.AddFluentCms(cms =>
{
    cms.UsePostgreSql(builder.Configuration.GetConnectionString("cms"));
    cms.AddPlugin<ContentTypesPlugin>();
});
```

A type of the host's code is listed and read here too, and is changed only in the code (`FCMS1906`).

## Permissions

No built-in role has any of them; Super Admin has every permission. The types are those of the instance, so a role holds them for every site and not for one.

| Permission | Opens |
| --- | --- |
| `types.read` | the list, a type, its counts and the export |
| `types.manage` | create, change, plan, retire and restore |
| `types.delete` | delete a retired type or field for good, and the list of deletions |
| `types.import` | import, and the plan of an import |

Each of the last three needs `types.read` beside it. A caller without `types.read` is refused before anything is read, so the refusal says nothing about which types there are.

## Endpoints

Under `/api/management/v1/types`:

| Endpoint | Does |
| --- | --- |
| `GET /types` | the types with their origin, the entries of each content type and the limits; `?retired=true` adds the retired ones |
| `GET /types/{name}` | one type with its definition, its entries, what refers to it and how much of the limits it uses; `?retired=true` for a retired type and retired fields |
| `GET /types/{name}/detail` | the same, for every name: a type of the host's code named `deletions` or `export` is read here only, since `GET /types/deletions` and `GET /types/export` are endpoints of their own |
| `GET /types/{name}/entries` | how many entries a delete for good would take |
| `GET /types/{name}/fields/{id}/entries` | how many entries hold a value of the field |
| `POST /types` | create a type with its fields |
| `PATCH /types/{name}` | change a type and its fields in one save |
| `POST /types/{name}/fields`, `PATCH /types/{name}/fields/{id}` | add or change one field |
| `POST /types/plan` | what a save or an import would do, without doing it |
| `POST /types/{name}/retire`, `POST /types/{name}/restore` | hide a type and keep its entries, and bring it back |
| `POST /types/{name}/fields/{id}/retire`, `.../restore` | the same for a field and its values |
| `DELETE /types/{name}?version=&confirm=` | delete a retired type and every entry of it for good |
| `DELETE /types/{name}/fields/{id}?version=` | delete a retired field and its values for good |
| `GET /types/deletions` | the deletions for good, with how each stands |
| `GET /types/export`, `POST /types/import` | the definitions as one document |

A content type, a component and a block may have the same name. `?kind=` (`collection`, `singleton`, `component`, `block`) says which is meant; without it such a name is refused with `FCMS1903`.

## A definition

Definitions are the JSON of a [schema file](../../../docs/host-configuration.md), where each type and field also has an `id` and, once it is retired, `retired`. A create takes one type in the list of its kind: `collections`, `singletons`, `components` or `blocks`.

```http
POST /api/management/v1/types
Content-Type: application/json

{
  "version": 0,
  "definitions": {
    "collections": [
      {
        "name": "event",
        "displayName": "Events",
        "fields": [
          { "name": "title", "type": "text", "required": true },
          { "name": "place", "type": "text", "indexed": true }
        ]
      }
    ]
  }
}
```

- **`version`** is that of all the definitions, from the read the change is based on. A change of anybody in between is answered with `409` and `FCMS1225`, which says who saved and when: read again. A write without it is `FCMS1901`.
- **One change at a time.** While another change is applied, a write can be answered with `409` and `FCMS1229`. That takes longest for one that sets `unique` on a type with many entries, since every value is compared first. Nothing was changed: send it again in a moment.
- **A type or a field that is sent replaces the one in force** with everything it says, so send all its settings. **What is left out stays**: a field that a change does not name is neither changed nor removed.
- **Ids** are given by the server. A create takes none (`FCMS1909`). In a change, an `id` says which field is meant, so a field keeps its values when its name changes.
- **`retired`** is not changed by a save (`FCMS1910`); retire and restore are requests of their own.

A write answers the type as it now is, with its retired fields, the new `version` and the `changes`; an import answers `definitions`, all the types as an export has them. **Replace your copy with the answer after every write**, and do not go on from what you sent: the server gives the ids, and the id of a field can change, as when its type changes while the content type has no entries. The old id is refused from then on. The entries that hold a block are counted by `GET /types/{name}` and not in the list or the answer of a write. Its `X-Cms-Schema` header has the schema it made. A change that changes nothing makes no version.

**An index is built by a job.** A field that is set to `indexed` or `unique` while the type has entries is in `building`, a list of ids in the answer of a write and of `GET /types/{name}`, until the job is done, which starts about a minute later. Filters and sorts on the field give the same entries meanwhile, only slower, and a `unique` value is held from the start by every instance that has the change; one that has not followed it yet can let [a duplicate](../../../docs/runtime-content-types.md#a-duplicate-from-an-instance-that-was-behind) through, for 20 seconds at most. When the job fails for good, the field stays in `building`: retry the job, or send the type again as it is with a `PATCH`.

## The plan

`POST /types/plan` takes the body of the save and answers `version`, `changes` and `problems`. With `"name"` (and `"kind"`) it plans a change of that type, with `"import": true` an import, and otherwise a create. With `"name"` and `"retired": true` or `false`, and no definitions, it plans a retire or a restore of the type, or of the field in `"fieldId"`; the plan of a restore also counts in `trashedPastRetention` the trashed entries that the next purge of the trash deletes. Each change has its effect (`none`, `atNextSave`, `hidden`, `shown`, `keptShorter`) and, where it can be counted, how many entries it touches; the `changes` of a save have no counts. The problems are the codes a save would be refused with, all at once; when one of them is a [limit](#limits), the change is not worked through and `changes` is empty.

What is fixed once a type has an entry, such as the type of a field, is in the [decision record](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0017-runtime-content-types.md).

## Retire and delete

Nothing is deleted in one step. A retired field or type is hidden everywhere and keeps its values and entries; a restore brings them back. A type that something in use refers to cannot be retired, and the refusal names every use (`FCMS1222`).

Only what is retired can be deleted for good. A delete of a type with entries needs its name in `confirm` (`FCMS1913`). It answers `202` with the `jobId`, and a job then deletes the entries or removes the values, which starts about a minute later. **This cannot be undone.** Versions of an entry keep the values of a deleted field.

`GET /types/deletions` lists the deletions with the type, the field if it is one, who asked and when, the job and the `state`: `waiting`, `running`, `failed` with an `error`, or `done`. The error of the job is shown to a caller with `jobs.manage`; anyone else reads that an attempt failed. A field is `done` only when no entry holds a value of it. When its job has ended, has failed or is gone and values are left, it is `failed`. Each call counts the values of such a field again, which reads entries of the types that may hold them. Once none is left, the end is stored and the counting stops. One that is done stays in the list for a day after it was first listed as done, so a deletion that is not listed any more has ended. A deletion may take several jobs, one after another, and `jobId` is then that of the one that waits or runs, else of the one that ended last.

A hook that refuses the delete of an entry stops the job after its attempts, and the deletion is `failed`. Send the delete again with the current `version` to start it again, or retry the job. While a job waits or runs, such a delete answers that job and queues none. A field whose deletion has ended is not there any more (`FCMS1905`).

**The name of a type that was deleted or renamed** is not free at once. Role permissions, API keys, webhooks and workflow settings name a type and stay when it goes, so they would hold for a new type of that name. Such a name is refused with `FCMS1912`, in the plan too, until the request lists it in `"reuseNames": ["event"]`. Look through the roles, keys and webhooks first. The type that gave a name up may take it back without this. This holds inside one import too, for a type that takes the name another one gives up there, and for two types that swap names.

A name under which entries of another type are still stored is refused by core (`FCMS1235`), and `reuseNames` does not change that. To free it, give the name back to the renamed type, or, for a type removed from code, put the type back and delete its entries.

## Export and import

The export holds every type defined at run time, the retired ones included and those being deleted for good left out, with their ids, and no entries. An import merges: it adds and changes types, and never retires, restores or deletes. What the file marks as retired stays as it is here, and is retired only when it is new. The import is taken whole or not at all, and is held to the same rules, limits and version as a create.

A type is matched by its id and then by its name. A file from an instance where a type of the same name was made separately has another id, and is refused (`FCMS1221`); take the ids out of the file to merge by name.

## Limits

The options are in `FluentCms:Types`. What is over a limit that was lowered stays, and may change as long as it does not grow.

| Key | Default | Meaning |
| --- | --- | --- |
| `MaxTypes` | `100` | Types, components and blocks defined at run time, the retired ones included (`FCMS1920`). |
| `MaxFieldsPerType` | `100` | Fields of a type, the retired ones included (`FCMS1921`). |
| `MaxIndexedFieldsPerType` | `20` | Fields of a type that are indexed or unique (`FCMS1922`). |
| `MaxPatternLength` | `500` | Characters of a field's pattern (`FCMS1923`). |
| `MaxEntryBytes` | `1048576` | The fields of an entry in one locale as JSON, checked when a draft is saved (`FCMS1924`). |

`MaxEntryBytes` holds for every write of a draft: a create, a change, an import of entries, the restore of a version and a discard. An entry that is over it already may be saved as long as it does not grow, compared with its draft before the write. A publish is not held to it, since it writes what the draft holds, and neither are the types of the host's code.

## In the admin

`FluentCMS.Plugins.ContentTypes.Admin` is the admin half of the plugin, which the admin of the reference host and of the templates has. For a user who holds `types.read` in the instance it adds the page "Content types" (`/admin/types`):

- the list of the types, components and blocks, those of the code and the retired ones too, with the export;
- a type with its fields and settings. The changes are made in the page and saved together, after their plan was shown; when somebody else saved the type meanwhile, the changes of both are put together, and where both changed the same thing the user chooses;
- retire, restore and delete for good, of a type and of a field, with how each deletion stands and a way to start a stopped one again;
- the import of an export, with what it does shown first.

An action that needs a [permission](#permissions) of the plugin that the user does not have is not shown. A user with `types.manage` needs `schema.read` too, which the field types to choose from are read with; without it the builder says that no field can be added. Entries of the types are edited like those of any other type.

## Activity

Every change is a row of the activity log with who made it, the type and the version of the definitions: `type.created`, `type.changed`, `type.retired`, `type.restored`, `type.deleted`, `type.field_retired`, `type.field_restored`, `type.field_deleted` and `type.imported`. A rename has the former name, and `reusedNames` the names that the request took with `reuseNames`. A detail that is too long for the log is a count with the version. The schema history (`cms_schema_history`) has the definitions of every version, a row for each, in order.

Each row comes from an event of the plugin, such as `ContentTypeCreatedEvent`, which host code may handle too. The event is recorded in the transaction of the change, so a host that stops right after it loses none. A save that changes nothing and a deletion that is under way already raise none. An in-process handler runs before the request is answered, on the new types. An outbox handler may run on another instance, which may still have the old ones: for up to five seconds, or until it is replaced when its build is too old to take the change.

## Error codes

A refusal of core keeps its own code (`FCMS1201` to `FCMS1236`).

| Code | Status | Meaning |
| --- | --- | --- |
| `FCMS1900` | 400 | the definitions have the wrong shape |
| `FCMS1901` | 400 | the version is missing |
| `FCMS1902` | 400 | a create or a change holds no type or several |
| `FCMS1903` | 400 | the name is that of several kinds of type; send `kind` |
| `FCMS1904` | 404 | no such type |
| `FCMS1905` | 404 | no such field |
| `FCMS1906` | 409 | the type is defined in code |
| `FCMS1907` | 409 | the name is taken |
| `FCMS1908` | 400 | the name is reserved for a type defined at run time: `deletions`, `export`, `import`, `new`, `plan`. A type in code may have it |
| `FCMS1909` | 400 | an id that the server did not give |
| `FCMS1910` | 400 | a save that would retire or restore |
| `FCMS1911` | 409 | the type is retired |
| `FCMS1912` | 409 | another type, deleted or renamed, had the name |
| `FCMS1913` | 409 | the name is missing in `confirm` |
| `FCMS1914` | 400 | an unknown `kind` |
| `FCMS1920` to `FCMS1924` | 422 | a [limit](#limits) |
