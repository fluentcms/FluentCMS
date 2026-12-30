# 0017 Let a plugin define content types at run time, kept as JSON documents in shared tables

## Status

Proposed. It settles [#4301](https://github.com/fluentcms/FluentCMS/issues/4301).

## Date

2026-12-30

## Context

A host defines its content types in C#, or as data in a schema file that the fluent builder loads (question Q2 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md)). Either way a new type or field needs a build or a restart. The request is the feature most headless CMSs have: a user creates a type in the admin, adds fields and rules, and edits entries of it at once, with no build and no deployment.

The [specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/README.md) rules this out as written:

- Row 1.24 of [content modeling](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/01-content-modeling.md) is a Won't: "UI-only runtime schema builder: Schema lives in code; any designer must round-trip to C#". Its preamble says the schema "is C# code and the single source of truth", and row 1.1 says "No separate schema file to keep in sync".
- Row 11.25 of [developer experience](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/11-developer-experience-tooling.md) is a Won't: "Low-code or no-code builder as the primary path".
- Row 1.26 is a Won't: "Document/NoSQL storage: Relational via EF Core only", and decision 19 of the [decisions log](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/12-decisions-log.md) makes storage relational columns with JSON for blocks and rich text.
- Decision 55 lets nothing change a server database when a host starts unless `MigrateOnStartup` is set, and schema sync is SQLite's alone (`FCMS3154`).

The [README of this folder](README.md) asks for an issue, not a record, when the plan is thought wrong. This record follows that issue: the maintainer chose on 2026-12-30 to remove row 1.24, and the choices marked as the maintainer's under [Choices](#choices) were made the same day.

What exists to build on:

- **Types without a class.** `ISchemaBuilder.AddCollection`, `AddSingleton`, `AddComponent` and `AddBlock` take a name and a builder, `AddSchemaJson` and `LoadSchemaFile` read the JSON form (`SchemaJsonReader.cs`), `SchemaJsonWriter.cs` writes it, and `SchemaType.ClrType` is null for such a type. Every field option is data on `SchemaField`, and `SchemaValidator.cs` checks a schema given as data (`FCMS1201` to `FCMS1220`).
- **An untyped content pipeline.** `IContentService` takes a type name and a `ContentDocument`; `IContentService<T>` wraps it. Queries (`ContentQuery`), hooks on `ContentDocument` and events carry the type as a string.
- **Generic routes.** Delivery and Management map `{type}` and resolve it per request (`Api/Common/TypeAccess.cs`). The OpenAPI document and the Delivery output cache vary by the schema hash.
- **A schema-driven admin.** The list and the form render from `/schema`, and editors are looked up by field type name.
- **Shared system tables for what is common to every entry.** `cms_document` holds a row per entry and locale of any type, `cms_reference` every relation and media reference, `cms_version` a JSON snapshot per save, `cms_schedule` the schedules. Only the field values are in a table per type (`cms_{type}`, `cms_{type}_i18n`), mapped as property bags ([ADR 0001](0001-storage-spike-outcome.md)).
- **JSON filters on three providers.** `IJsonSqlDialect` already compiles equality, containment and list membership on a top-level key of a JSON column, on SQLite, PostgreSQL and SQL Server.

What stands in the way:

- **The model cannot change.** `SchemaModel` is immutable and registered once as a singleton (`FluentCmsServiceCollectionExtensions.cs`). About 110 source files name it, several of them singletons built from it: `PermissionCatalogue`, `RowRuleRegistry`, the OpenAPI transformers, the GraphQL schema ([ADR 0006](0006-one-graphql-schema-per-instance.md)).
- **A plugin cannot add a type.** `IPluginServiceBuilder` has no member for it, the constructors of `SchemaModel`, `SchemaType` and `SchemaField` are internal, `SchemaBuilder` is in core, and a plugin may not reference core.
- **Nothing tells another instance** that the schema changed, and the admin reads `/schema` once per session.

A review of thirty products, summarised in the issue, shaped the choices below. What it found that matters here: the products that change a model in production without losing data key stored values by an id that never changes and not by the field's name (Baserow, Craft 5, Webiny), refuse a change of a field's type (Squidex, Directus, Drupal), and delete in two steps (Contentful). The ones that write real tables while they run pay for it in dialect code and locks (NocoDB, Directus). The ones that keep JSON documents need a separate answer for filtering and sorting (Orchard Core's index tables, Squidex's JSON indexes).

## Decision

We will let a first-party plugin, **`FluentCMS.Plugins.ContentTypes`**, define collections, singletons, components and blocks at run time, on two things core gains: a **schema model that can be replaced while the host runs**, and a **document storage** that keeps the entries of such types as JSON in shared system tables, so that no table is created or altered at run time. Runtime types are content types like any other: they go through `IContentService`, and so get versions, draft and publish, scheduling, trash, localization, relations, permissions, events and every surface built on them. Rows 1.24 and 11.25 of the specification are removed and row 1.26 is narrowed. Each part is below, with the options weighed.

### 1. The specification

- **Row 1.24** is removed. A new row of content modeling, a Should, says: "Runtime content types: a first-party plugin lets a user define types in the admin, with no build or deployment; their entries have every feature of a type defined in code."
- **The preamble and row 1.1** say that a type is defined in C#, in a schema file, or at run time through the plugin, and that all three give the same model.
- **Row 11.25** is removed. Code and the builder are both supported ways to define a type; neither is called primary. The templates and the guides keep starting from C#, since that is what a developer who installs a template writes.
- **Row 1.26** becomes "Document database: Won't. Storage is relational through EF Core. Entries of runtime types are JSON documents in relational tables." Decision 19 gains the same sentence.
- **Rows 1.20 and 11.16**, the designer that writes C# files in development, stay as they are. Nothing here builds them.
- Decision 55 stands: this design issues no DDL at run time, on any provider.

### 2. Where it lives

| Option | For | Against |
| --- | --- | --- |
| A. A plugin alone, with its own tables, endpoints and entry screens | No change to core | Its entries are not content: no versions, draft and publish, scheduling, localization, relations, search, GraphQL, MCP tools, webhooks, workflows, preview, generated form or client methods; each would be rebuilt in the plugin |
| B. All in core | One place | Against decisions 13 and 47; every host carries a builder, used or not |
| C. Core gains a replaceable model and a document storage; the plugin holds the builder | Runtime types are content, with every feature; a host without the plugin has no endpoint that changes a type; the seam also serves content type packs (row 8.20) later | Core changes in its busiest code (`EntryStore.cs`, the query compiler); new public members of the SDK |

**We take C.**

### 3. A model that can be replaced

`SchemaModel` stays immutable. A change makes a new model, and a holder swaps it.

- **`ISchemaAccessor`** (SDK, `FluentCMS.Schema`): `Current`, the model now; `Version`, a number that rises with every swap; and `OnChange`, which registers a listener called on each instance after its swap. Core implements it.
- **Resolving `SchemaModel`** from the container keeps working and gives the current model. A service made per request or per operation therefore needs no change. A singleton keeps the model it was built with, so every singleton of core and of the first-party plugins that reads the schema takes `ISchemaAccessor` instead, and an architecture test refuses a singleton that takes `SchemaModel`. Confirmed on the container in [#4304](https://github.com/fluentcms/FluentCMS/issues/4304): the registration is transient, since a scoped one would refuse the root container, which commands and singletons resolve from. From the root it gives the model in force; in a scope, such as a request or a job, it gives the model in force when the scope first asked, and so does everything built from a model, so a request that a swap falls into ends on the model it began with. The model that a host registers before `AddFluentCms` is the one it starts with, and one registered after it stays in force and cannot be replaced.
- **What is built from a model** is kept per model, not once: `PermissionCatalogue`, the leaves of `FieldStorage`, the snapshot hash. Several of these already hang off the model instance in a `ConditionalWeakTable`; the rest follow.
- **An operation uses one model.** It resolves its type once, at its start, and passes the `SchemaType` on, as the endpoints do today through `TypeAccess`.
- **The EF model does not depend on runtime types**, since their tables are fixed (5). `CmsModelCacheKeyFactory` keys the EF model on the types that have tables of their own, so a change of a runtime type builds no new EF model.

### 4. Where the applied definitions are kept, and who applies a change

| Option | For | Against |
| --- | --- | --- |
| A. The plugin keeps the definitions in its own tables; core reads them through a source contract at start and when told | Core stores nothing new | The definition and the stamp that tells other instances commit in two transactions; core validates after the plugin has committed; core depends on plugin code to start |
| B. Core keeps the definitions as applied, in a system table, and applies a change in one transaction; the plugin submits changes through an SDK service | One transaction holds the check, the definition, the history row and the stamp; a host starts from its own tables | One more system table |

**We take B.** The plugin owns the editing surface, not the storage of what is in force.

- **`IRuntimeSchema`** (SDK, `FluentCMS.Schema`), implemented by core:
  - `PlanAsync(definitions)` validates, compares with what is in force, and answers the changes, the problems and the counts of entries a change touches. It changes nothing.
  - `ApplyAsync(definitions, expectedVersion)` does the same and, if nothing is refused, writes the definitions, a row of `cms_schema_history` and the new version, in one transaction under the lock `fluentcms:schema-sync`, then swaps the model. A version that moved is refused (409), so two editors cannot overwrite each other.
  - `ReadAsync()` answers the definitions in force with their version.
  - `PurgeFieldAsync` and `PurgeTypeAsync` start the jobs of 8.
- **The definitions** are the schema-file JSON that `SchemaJsonReader` already reads, with two additions: an `id` on every type and field, and `retired` (8). One document holds every runtime definition, in `cms__schema_source (name, definitions, version, updated_at, updated_by)`. The name is the plugin's; the first release has one source.
- **Core enforces the rules of change** (7), because they protect stored entries. The plugin enforces who may ask, the limits and the audit.

### 5. Storage: documents in shared tables

| Option | For | Against |
| --- | --- | --- |
| A. A table per type, as for types in code, changed by the running host | One storage; plain columns and indexes | DDL at run time on PostgreSQL and SQL Server, against decision 55; `ALTER TABLE` locks; SQLite rebuilds a table to drop or retype a column; a new EF model per change |
| B. Entries as JSON in shared tables, filtered through the JSON dialect, with index rows kept by core for fields marked indexed or unique | No DDL at run time, on any provider; a rename touches no data; one EF model | A second storage path under the content service; filters on fields that are not indexed scan the type's rows |

**We take B**, as the maintainer chose.

- **`SchemaType.Storage`** (SDK) is `Table` or `Document`. A type from a runtime source is always `Document`; a type of the host's code or schema file is always `Table`. Moving a type from one to the other is left out.
- **Tables**, added by a system migration in each of the three providers, with names a content type cannot take (a type name has no double hyphen, so no table of a type has a double underscore):
  - `cms__entry (id, document_id, site_id, type, state, data)`: the fields that are not localized, one row per entry and state, as `cms_{type}` holds them;
  - `cms__entry_i18n (id, document_id, site_id, type, locale, state, data)`: the localized fields, as `cms_{type}_i18n` does;
  - `cms__entry_index` and `cms__entry_unique` (6).
- **`data`** is a JSON object keyed by field id (7). A scalar is a JSON scalar, a date or date and time is text in one fixed UTC form that sorts as text, a single component is an object keyed by its fields' ids, a repeatable component and blocks are arrays, rich text is its document. Relations and media stay in `cms_reference`, under the field's id path.
- **Everything else is unchanged**: `cms_document`, `cms_reference`, `cms_version`, `cms_schedule`, the draft row and the published row, the copy on publish. `EntryStore` reads and writes a document type through a second row codec, and nothing above it knows the difference.
- **Not covered by the content migration streams.** `fluentcms migrations add`, schema sync and `fluentcms schema apply` keep working on the types that have tables, and leave document types alone.

### 6. Filtering, sorting, indexed and unique

Every field that a type in code could filter or sort by can be filtered and sorted in a document type, with the same query grammar and operators (the maintainer's choice). How it is served depends on the field:

- **A field that is not indexed** is read from `data` through the dialect. `IJsonSqlDialect` gains one member that gives the typed value at a path of keys, on which the compiler builds every comparison and the sort key, where it builds them on a column today (`QueryExpressions.Column`). Such a filter scans the rows of the type and state.
- **A field marked `indexed`** has a row per entry, locale and state in `cms__entry_index (type, field, site_id, locale, state, document_id, text_value, number_value)`, written in the transaction that writes the entry. Text is kept up to a fixed length, numbers, booleans and dates as a number. A filter or sort on the field compiles to a seek of that table's two fixed indexes. No index is created at run time.
- **A field marked `unique`** has a row per published value in `cms__entry_unique`, whose fixed unique key over type, field, site, locale and value makes uniqueness a constraint of the database, as it is for a type in code. A singleton is held to one entry per site by the same table.
- **Marking a field that has entries** starts a job that fills the rows. Until it ends, the field is served from `data`, and a `unique` that the entries already break is refused by the plan, with the count.
- **Inside JSON**, a document type keeps today's limits: membership of a multi select, and one level into a `json` field. Filters on a block's fields are left out of the first release.

| Option for indexed fields | For | Against |
| --- | --- | --- |
| A. An expression index per field, created when the field is marked | One query path | DDL at run time; three dialects of index; SQL Server needs a computed column per field in a shared table, and refuses a write whose indexed value is over its key length |
| B. Index rows in a fixed table, kept by core | No DDL; plain SQL on every provider; the same shape as `cms_reference` | A second query path; more rows per write; a backfill job |

**We take B**, subject to the spike of build issue 1, which measures both paths on the three providers.

### 7. Identity, and what may change

- **Ids.** Every runtime type and field has an `id` that core assigns when it is created, short, random and unique in its type, kept for good and never reused. Stored values are keyed by it. Export carries it, and import matches by it.
- **Names.** A field's API name may change: the old name goes to `FormerNames`, as a rename in code does, so version snapshots read on. Nothing stored is rewritten. A type's name does not change once it has an entry, since `cms_document`, permissions, API keys, webhook subscriptions and workflow settings name it.
- **Free at any time**: labels, help, order, group, tab, width, editor settings, conditions, default value, a relaxed rule, `searchable`, `indexed`, a new field, a new type.
- **A tightened rule** (required, a shorter length, a pattern) applies to an entry at its next save or publish. Entries are not rewritten or unpublished. The plan counts what it can count cheaply: entries with no value for a newly required field, and duplicates for a new `unique`.
- **Refused once the type has an entry**, trash included: a change of a field's type, `multiple` or `localizable`, of a type's kind, `localized` or scope, and of an id. The way to change a field's type is a new field. While a type has no entry, anything may change.
- **A partial update never deletes.** A change that leaves a field or type out does not remove it; removal is its own request (8).

### 8. Deleting a field or a type

Two steps, as the maintainer chose.

- **Retire.** A retired field stays in the definition, marked `retired`. Core leaves it out of responses, forms, writes, validation, queries and introspection, and keeps its values. It can be restored, with its values as they were.
- **Delete for good.** Only a retired field can be deleted, by a caller with the permission to delete, after a confirmation that shows how many entries hold a value. The field leaves the definition, and a job removes its values from `data`, its index and unique rows and its references. Version snapshots keep theirs, as history.
- **A type** is retired and deleted the same way. Retired, it is not served and its entries stay. Deleting it purges its entries through the content service, as a job. A type that a type in code refers to cannot be retired.

### 9. One registry

- Runtime types and the host's types are in one model, with `SchemaType.Origin` (SDK) saying which. `/schema` answers it, and the admin shows a type of the host as read-only in the builder.
- **Relations cross both ways.** A runtime type may target a type in code. A type in code may name a runtime type as a target; the composed model is what is validated.
- **A name taken twice stops the host**, with a code that names both. A deployment that adds a C# type under the name of a runtime type is a developer's change, and it should fail where the developer sees it.
- **A runtime definition cannot add a field to a type in code**, and the builder cannot change or delete one.
- **What a runtime type does not have**, because it needs a class: `IContentService<T>`, hooks bound to a class, `IEntryValidator<T>`, row rules (C# expressions until the JSON rules of decision 32), the generated field builders and the analyzers. Hooks on `ContentDocument`, field validators and every declarative rule apply.

### 10. The plugin

`FluentCMS.Plugins.ContentTypes`, plugin name `types`.

- **Management endpoints** under `/api/management/v1/types`, each checked in the plugin's service:
  - `GET /types` and `GET /types/{name}`: the definitions with ids, origin, retired fields and entry counts;
  - `POST /types`, `PATCH /types/{name}`: create a type, change its own settings;
  - `POST /types/{name}/fields`, `PATCH /types/{name}/fields/{id}`: add and change a field;
  - `POST .../retire`, `POST .../restore` and `DELETE`, on a field and on a type;
  - `POST /types/plan`: what a change would do, without doing it;
  - `GET /types/export` and `POST /types/import`: the definitions as one JSON document. Import merges: it adds and changes, and never retires or deletes.
  - Every write carries the version it was made against.
- **Core** adds `GET /schema/field-types` beside `/schema`: the registered field types with their setting descriptors (`FieldSettingDescriptor`), which the builder draws its palette and its settings form from.
- **Permissions**: `types.read`, `types.manage` (create, change, retire, restore), `types.delete` and `types.import`, given to no built-in role; Super Admin holds `*`.
- **Editing in production is always allowed** (the maintainer's choice). There is no setting that locks an environment.
- **Limits**, as options of the plugin with defaults: runtime types per instance, fields per type, indexed and unique fields per type, the size of one entry's `data`, the length of a pattern. A pattern is compiled when the type is saved and refused if it does not compile; it runs under the time limit the validator already has.
- **Audit.** Every change is an activity row with who, when and what, through `AddActivity`. `cms_schema_history` keeps each applied document.
- **Codes** `FCMS1900` to `FCMS1939` for the plugin, and codes of the schema block of core for a refused change.

### 11. What each surface does when a type changes

All see a new or changed type without a restart (the maintainer's choice).

| Surface | What changes |
| --- | --- |
| Delivery and Management REST | Nothing: the type is resolved per request from the current model |
| OpenAPI, output cache | Nothing: both vary by the schema hash; their singletons read the accessor |
| Permissions | The catalogue is per model, so `content.{type}.*` can be granted once the type exists; wildcard grants cover it; nothing is public by default |
| API keys, preview tokens | Type lists are checked against the current model |
| Webhooks | A subscription is checked against the current model; events already carry the type name |
| Search | The indexer reads the current model; a change of `searchable` starts a rebuild for the type |
| Workflows | A runtime type is attached to a workflow in the settings area; `ForTypes` in code may name only types of the host |
| MCP | Tools are already listed per request; the start-up check of exposed types becomes a check at use |
| GraphQL | The schema is rebuilt on a change, through `OnChange`. This replaces "when the host starts" of [ADR 0006](0006-one-graphql-schema-per-instance.md); its other choices stand |
| Admin | 13 |
| Clients | Calls by type name work as they are. `fluentcms generate` reads a running instance, so typed classes are a command away. A client generated earlier keeps working after an additive change |

### 12. Several instances

The instance that applies a change swaps at once. Every other instance reads the version of `cms__schema_source` on a short timer, and at once when a request names a type it does not know, then loads and swaps.

| Option | For | Against |
| --- | --- | --- |
| A. Read the version on every request | No window | A query on every request, cached Delivery responses included |
| B. A timer, and a reload on an unknown type | No cost per request | For a few seconds an instance may serve the model before the change |

**We take B.** The window is safe because a live change only adds or retires: an instance on the older model refuses a field it does not know, and may still write a retired field, whose values are kept. The purge job of 8 waits longer than the timer before it removes anything.

### 13. The admin

- **The shell.** Every Management response carries the schema version in a header. The admin compares it with the version of the `/schema` it holds and reads `/schema` again when they differ, so every open session follows a change without polling. This replaces "the schema changes only with a new server process" of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md).
- **The admin half** of the plugin, under `/types`: the list of types with their origin; the editor of one type, with its fields in order, a settings form per field drawn from the field type's descriptors, layout (group, tab, width), rules and conditions; the retire, restore and delete steps with their counts; export and import. Its screens are designed as mockups before they are built.
- **Entries** of a runtime type are edited in core's own list and form, which already render from `/schema`. The palette is the field types whose editors are compiled into the admin (rows 8.25 and 3.34 stand).

### Left out of the first release

- A lock that makes the model read-only in an environment, forked environments, and draft and published states of a definition.
- Changing a field's type by conversion, undo, and a history screen with diffs.
- Shared field sets, taxonomies, tree and manually ordered collections, relations to one of several types (row 1.14), the extra field types of row 1.17.
- Filters on the fields of a block, cross-field rules, composite uniqueness, validation by script.
- Row rules for runtime types, until the JSON rules of decision 32.
- Adding fields to a type in code, and moving a type between `Table` and `Document` storage, export to a C# class included.
- Commands of the `fluentcms` tool for export and import; the endpoints serve until then.

## Not taken

- **A plugin with its own tables** (option A of 2): its entries would have none of what makes an entry content.
- **Tables changed by the running host** (option A of 5): the engine exists for it (`ContentSchemaDiff`, `ApplyContentSchemaAsync`), but it needs decision 55 and `FCMS3154` to yield on server databases and a new EF model per change.
- **An entity-attribute-value table** as the storage: a row per value makes an entry a join per field, which Drupal's field tables show the cost of.
- **Values keyed by field name**: a rename would need every stored document rewritten, or every read and filter to try the former names.
- **A restart on change**, as Strapi does: it is a deployment in all but name, and other instances would still serve the old model.

## Consequences

- A new first-party plugin with an admin half, packed and released with the others, with its architecture rule.
- New system tables, `cms__schema_source`, `cms__entry`, `cms__entry_i18n`, `cms__entry_index` and `cms__entry_unique`, with a migration in each of `FluentCMS.Data.Sqlite`, `.PostgreSql` and `.SqlServer`.
- New public members of `FluentCMS.Sdk`, in `PublicAPI.Unshipped.txt`: `ISchemaAccessor`, `IRuntimeSchema` and its records, `SchemaType.Origin`, `Storage` and `Id`, `SchemaField.Id` and `Retired`, and the matching members of the introspection records. All additive.
- Core has two storage paths under one content service. Every test of content behaviour should run for both; the document path is new code in `EntryStore`, the query compiler and the three dialects.
- A singleton that takes `SchemaModel` keeps the model of its construction. Core and the first-party plugins are moved; a host's or a third party's singleton keeps working and sees the types the host started with, which the release notes say.
- A filter on a field that is not indexed costs a scan of the type's rows, and an indexed field costs rows on every write. The limits of 10 bound both.
- The database is a second place where types are defined. A team that wants its types reviewed and versioned exports them, or keeps defining them in code; the two live side by side.
- The specification rows of 1, decision 19, question Q2 and sections 4.2 to 4.4 of the backend specification, the admin specification's schema caching, decision 47's plugin list and the roadmap change in the build issues that make them true. [ADR 0006](0006-one-graphql-schema-per-instance.md) gets a status line that points here for when the GraphQL schema is built.

## Choices

Made by the maintainer on 2026-12-30:

1. **Row 1.24:** removed, not narrowed; the builder is an equal way to define a type.
2. **Where it lives:** a change in core and a plugin for the builder.
3. **Storage:** shared tables with JSON, not a table per type.
4. **Filtering and sorting:** every field; `indexed` makes a field fast.
5. **Production:** editing is always allowed, with no lock.
6. **Changes with entries present:** add and rename freely; a field's type cannot change; delete in two steps.
7. **With types in code:** one list, relations both ways, types in code read-only in the builder, no added fields on them.
8. **First release:** collections, singletons, every current field type, rules, relations, components and blocks, export and import.
9. **Other plugins:** GraphQL, search, webhooks, workflows and MCP follow a change without a restart.

Proposed here, for the review of this record:

1. **The applied definitions** are kept and applied by core, in one transaction (option B of 4); the plugin submits changes.
2. **Indexed and unique** are rows in fixed tables that core keeps, not indexes created at run time (option B of 6), subject to the spike.
3. **Other instances** follow by a timer and on an unknown type, not by a read per request (option B of 12).
4. **A name taken by both** a type in code and a runtime type stops the host.
5. **A type's name** is fixed once it has an entry; a field's name may change.
6. **A tightened rule** waits for the next save or publish of each entry.
7. **Names:** package `FluentCMS.Plugins.ContentTypes`, plugin `types`, permissions `types.*`, codes `FCMS1900` to `FCMS1939`, tables `cms__entry*` and `cms__schema_source`.
8. **The admin** follows a change by a version header on Management responses.
9. **The release** this targets, and whether the templates add the plugin by default.

## Build issues

In order; each is one pull request with its documentation and tests.

1. **Spike the document storage on the three providers.** The dialect member for a typed value at a path, with every comparison and sort; index rows against expression indexes, at a million entries; the unique table under races; decimals and dates; the size of `data`. The result goes into this record, as [ADR 0001](0001-storage-spike-outcome.md) holds its spike's. Depends on nothing.
2. **Make the schema model replaceable.** `ISchemaAccessor`, the registration, every singleton of core and the plugins moved to it, what is built from a model kept per model, the architecture test, and the EF model keyed on table types only. No change of behaviour. Depends on nothing.
3. **Add origin, storage, ids and retired to the model.** The SDK members, the schema JSON reader and writer, the validator's rules for them, introspection, `GET /schema/field-types`. Depends on 2.
4. **Add the document tables and the row codec.** The system migrations for the three providers, `EntryStore`'s second codec, and the content tests run for a document type: create, update, draft and publish, versions, restore, trash, localization, relations, references. Depends on 1 and 3.
5. **Query document types.** The dialect member on the three providers, filters, sorts, pagination and population, the index and unique rows with their job, and the query tests run for a document type. Depends on 4.
6. **Add the runtime schema service.** `cms__schema_source`, `IRuntimeSchema` with the plan, the rules of change, the lock, the history row and the swap; the version timer for other instances; the purge jobs for a field and a type. Depends on 3 and 4.
7. **Add the content types plugin.** The project, endpoints, permissions, limits, activity rows, export and import, and its codes. Depends on 6.
8. **Have every surface follow a change.** Permissions, API keys, webhooks, search, workflows, MCP and the GraphQL rebuild, each with a test that adds a type to a running test host. Depends on 6.
9. **Follow a change in the admin shell.** The version header, the reload of `/schema`, the origin of a type. Depends on 6.
10. **Design the builder screens.** Mockups of the list, the type editor, the field form and the delete steps. Depends on nothing.
11. **Write the builder's admin half.** Depends on 7, 9 and 10.
12. **Write the guide.** `docs/runtime-content-types.md` and its place in the table of contents, the plugin's README, the specification rows and sections of 1 and of Consequences, the reference host, the clients' notes on types by name, and the release notes. Depends on 1 to 11.
