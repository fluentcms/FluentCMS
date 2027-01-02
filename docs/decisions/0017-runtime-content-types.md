# 0017 Let a plugin define content types at run time, kept as JSON documents in shared tables

## Status

Accepted, 30 Dec 2026. It settles [#4301](https://github.com/fluentcms/FluentCMS/issues/4301). The [spike of build issue 1](#spike-outcome) confirmed the storage on the three providers and changed sections 5 to 7.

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
- **`data`** is a JSON object keyed by field id (7). Text, a whole number and a boolean are JSON scalars. A date is `yyyy-MM-dd` and a date and time `yyyy-MM-ddTHH:mm:ss.fffffffZ` in UTC, always with seven places, so that both sort as text. A decimal is text too, a [sort key](#shapes-for-the-build-issues) whose order as text is the order of the numbers, because no plain form of a decimal compares right on all three providers. A single component is an object keyed by its fields' ids, a repeatable component and blocks are arrays, rich text is its document. Relations and media stay in `cms_reference`, under the field's id path.
- **The columns, keys and indexes** of the four tables are in [the shapes for the build issues](#shapes-for-the-build-issues).
- **Everything else is unchanged**: `cms_document`, `cms_reference`, `cms_version`, `cms_schedule`, the draft row and the published row, the copy on publish. `EntryStore` reads and writes a document type through a second row codec, and nothing above it knows the difference.
- **Not covered by the content migration streams.** `fluentcms migrations add`, schema sync and `fluentcms schema apply` keep working on the types that have tables, and leave document types alone.

### 6. Filtering, sorting, indexed and unique

Every field that a type in code could filter or sort by can be filtered and sorted in a document type, with the same query grammar and operators (the maintainer's choice). How it is served depends on the field:

- **A field that is not indexed** is read from `data` through the dialect. `IJsonSqlDialect` gains one member that gives the typed value at a path of keys, on which the compiler builds every comparison and the sort key, where it builds them on a column today (`QueryExpressions.Column`). Such a filter scans the rows of the type and state, which takes seconds at a million entries.
- **A field marked `indexed`** has a row per entry, locale and state in `cms__entry_index (document_id, state, locale, field, type, site_id, has_value, text_value, number_value)`, written in the transaction that writes the entry. An entry with no value has its row too, with `has_value` 0, so that a sort finds every entry. `text_value` holds the first 450 characters of a text, or the sort key of a decimal; `number_value` holds a whole number, a boolean as 0 or 1, and a date or date and time as UTC ticks. A filter or sort on the field compiles to a seek of that table's two fixed indexes, one per value column. A comparison with a longer text, and a contains on a field that may hold one, reads `data`. A list, such as a multi select, has no index rows. No index is created at run time.
- **A field marked `unique`** has a row per published value in `cms__entry_unique`, whose fixed unique key over type, field, site, locale and value makes uniqueness a constraint of the database, as it is for a type in code. A text over 450 characters is held there by its beginning and its hash. A singleton is held to one entry per site by the same table, with a row written when its entry is created.
- **Marking a field that has entries** starts a job that fills the rows. Until it ends, the field is served from `data`, and a `unique` that the entries already break is refused by the plan, with the count.
- **Inside JSON**, a document type keeps today's limits: membership of a multi select, and one level into a `json` field. Filters on a block's fields are left out of the first release.

| Option for indexed fields | For | Against |
| --- | --- | --- |
| A. An expression index per field, created when the field is marked | One query path | DDL at run time; three dialects of index; SQL Server needs a computed column per field in a shared table, and refuses a write whose indexed value is over its key length |
| B. Index rows in a fixed table, kept by core | No DDL; plain SQL on every provider; the same shape as `cms_reference` | A second query path; more rows per write; a backfill job |

**We take B.** The [spike](#index-rows-against-expression-indexes) measured both on the three providers: B is as fast as A, while A takes up to 45 seconds of DDL per field at a million entries and refuses an entry with a long text on PostgreSQL and SQL Server. B costs more space and a little more per write.

### 7. Identity, and what may change

- **Ids.** Every runtime type and field has an `id` that core assigns when it is created, short, random, unique in the instance, kept for good and never reused. It is lower-case letters and digits and starts with a letter, eight characters in all, so that it can stand in a JSON path on every provider. It is unique in the instance and not only in its type because the entries of all types share a table: a query on PostgreSQL may read a value of another type's row before it tests the type, and fails if the same id holds text there. Stored values are keyed by it. Export carries it, and import matches by it.
- **Names.** A field's API name may change: the old name goes to `FormerNames`, as a rename in code does, so version snapshots read on. Nothing stored is rewritten. A type's name does not change once it has an entry, since `cms_document`, permissions, API keys, webhook subscriptions and workflow settings name it.
- **Free at any time**: labels, help, order, group, tab, width, editor settings, conditions, default value, a relaxed rule, `searchable`, `indexed`, a new field, a new type.
- **A tightened rule** (required, a shorter length, a pattern) applies to an entry at its next save or publish. Entries are not rewritten or unpublished. The plan counts what it can count cheaply: entries with no value for a newly required field, and duplicates for a new `unique`.
- **Refused once the type has an entry**, trash included: a change of a field's type, `multiple` or `localizable`, of a type's kind, `localized` or scope, and of an id. The way to change a field's type is a new field. While a type has no entry, anything may change. A component or a block counts as having entries when a type that uses it has.
- **A partial update never deletes.** A change that leaves a field or type out does not remove it; removal is its own request (8).

### 8. Deleting a field or a type

Two steps, as the maintainer chose.

- **Retire.** A retired field stays in the definition, marked `retired`. Core leaves it out of responses, forms, writes, validation, queries and introspection, and keeps its values. It can be restored, with its values as they were.
- **Delete for good.** Only a retired field can be deleted, by a caller with the permission to delete, after a confirmation that shows how many entries hold a value. The field leaves the definition, and a job removes its values from `data`, its index and unique rows and its references. Version snapshots keep theirs, as history.
- **A type** is retired and deleted the same way. Retired, it is not served and its entries stay. Deleting it purges its entries through the content service, as a job. A type that a type in code refers to cannot be retired.

### 9. One registry

- Runtime types and the host's types are in one model, with `SchemaType.Origin` (SDK) saying which. `/schema` answers it, and the admin shows a type of the host as read-only in the builder.
- **Relations cross one way.** A runtime type may target a type in code. A type in code cannot name a runtime type as a target in the first release: it is `FCMS1204`, as any target that does not exist, since the types in code are validated without the runtime types.
- **A name taken twice stops the host**, with a code that names both. A deployment that adds a C# type under the name of a runtime type is a developer's change, and it should fail where the developer sees it.
- **A runtime definition cannot add a field to a type in code**, and the builder cannot change or delete one.
- **Settled in [#4305](https://github.com/fluentcms/FluentCMS/issues/4305).** What is retired is left out of the snapshot and the schema hash too. Its name stays taken, it keeps its id, and nothing in use may refer to it. A type of the host cannot use a runtime component or block, since its own tables hold their values. No field type needs a class, so a runtime type may have a field of any. The registered field types are answered by the Management API only, as `/schema` is.
- **What a runtime type does not have**, because it needs a class: `IContentService<T>`, hooks bound to a class, `IEntryValidator<T>`, row rules (C# expressions until the JSON rules of decision 32), the generated field builders and the analyzers. Hooks on `ContentDocument`, field validators and every declarative rule apply.

### 10. The plugin

`FluentCMS.Plugins.ContentTypes`, plugin name `types`.

- **Management endpoints** under `/api/management/v1/types`, each checked in the plugin's service:
  - `GET /types` and `GET /types/{name}`: the definitions with ids, origin, retired fields and entry counts; `GET /types/{name}/detail` answers the same for a type in code whose name is that of an endpoint below;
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
- A relation of a type in code to a runtime type (9).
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
- A filter on a field that is not indexed costs a scan of the type's rows, and an indexed field costs rows on every write, and space. The limits of 10 bound both.
- A decimal in `data` is a sort key and not readable by eye; whoever reads the table directly decodes it.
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
2. **Indexed and unique** are rows in fixed tables that core keeps, not indexes created at run time (option B of 6), which the [spike](#spike-outcome) confirmed.
3. **Other instances** follow by a timer and on an unknown type, not by a read per request (option B of 12).
4. **A name taken by both** a type in code and a runtime type stops the host.
5. **A type's name** is fixed once it has an entry; a field's name may change.
6. **A tightened rule** waits for the next save or publish of each entry.
7. **Names:** package `FluentCMS.Plugins.ContentTypes`, plugin `types`, permissions `types.*`, codes `FCMS1900` to `FCMS1939`, tables `cms__entry*` and `cms__schema_source`.
8. **The admin** follows a change by a version header on Management responses.
9. **The release** this targets, and whether the templates add the plugin by default.

## Build issues

In order; each is one pull request with its documentation and tests.

1. **Spike the document storage on the three providers.** The dialect member for a typed value at a path, with every comparison and sort; index rows against expression indexes, at a million entries; the unique table under races; decimals and dates; the size of `data`. The result is in this record, under [Spike outcome](#spike-outcome). Depends on nothing.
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

## Spike outcome

Added for [#4303](https://github.com/fluentcms/FluentCMS/issues/4303), build issue 1, on 2026-12-30. Documents in shared tables work on SQLite, PostgreSQL and SQL Server, and so do both options for indexed fields. **We keep option B, index rows.** The result changed sections 5, 6 and 7, which already read as the spike leaves them; [what changed](#what-the-spike-changed) lists it.

The prototype is `spikes/DocumentStorage` on the branch [`4303-spike-prototype`](https://github.com/fluentcms/FluentCMS/tree/4303-spike-prototype), which is not merged. It ran EF Core 10.0.16 and Npgsql's provider 10.0.3 on SQLite 3.53.3, PostgreSQL 15.19, SQL Server 2025 CU10 and SQL Server 2019 CU32, the servers in containers on a development machine, SQL Server limited to 4 GB of memory. Times are medians, in milliseconds. A time over 8,000 is one run, and it may include reading from a cold cache. Read them as orders of magnitude.

### A typed value at a path

The prototype's dialect member translates inside a LINQ query on the three providers. Each operator (`=`, `<>`, `in`, `not in`, the four comparisons, contains, starts with, null and not null, sort in both directions) was run through EF Core and compared with the same operation in memory, over values that include a JSON null and a missing key, for a key of the entry and for a key inside a component (`c1.f2`). Both paths gave the same results.

What each provider emits, with `value` for the expression of the first line and `@p` for the operand as an escaped pattern:

| | SQLite | PostgreSQL | SQL Server |
| --- | --- | --- | --- |
| Text | `json_extract("c"."data", '$.c1.f2')` | `jsonb_extract_path_text(c.data, 'c1', 'f2') COLLATE "C"` | `JSON_VALUE([c].[data], N'$.c1.f2') COLLATE Latin1_General_100_BIN2` |
| `=`, and `<`, `<=`, `>`, `>=` | `value = @Value` | `value = @Value` | `value = @Value` |
| `<>` | `value <> @Value OR value IS NULL` | the same | the same |
| `in` | `value IN (@Value1, @Value2)` | `value = ANY (@Value)` | `value IN (@Value1, @Value2)` |
| Contains | `instr(value, @Value) > 0` | `value LIKE @p` | `value LIKE @p ESCAPE '\'` |
| Starts with | `value LIKE @p ESCAPE '\' AND instr(value, @Value) - 1 = 0` | `value LIKE @p AND strpos(value, @Value) - 1 = 0` | `value LIKE @p ESCAPE '\' AND CHARINDEX(@Value, value) - CASE WHEN @Value = '' THEN 0 ELSE 1 END = 0` |
| Null or missing | `value IS NULL` | `value IS NULL` | `value IS NULL` |
| Whole number | `json_extract(...)` | `jsonb_extract_path_text(...)::bigint` | `TRY_CONVERT(bigint, JSON_VALUE(...))` |
| Boolean | `json_extract(...)` | `jsonb_extract_path_text(...)::boolean` | `TRY_CONVERT(bit, JSON_VALUE(...))` |

A sort is `ORDER BY CASE WHEN value IS NULL THEN 0 ELSE 1 END, value, document_id` on all three. On SQL Server, text that may be longer than 4,000 characters is read by a scalar subquery instead, `(SELECT TOP(1) [value] FROM OPENJSON([c].[data], N'$.c1') WHERE [key] = N'f2')`, collated the same way, because `JSON_VALUE` gives null for it. What was built looks at the length of `data` first ([long texts](#long-texts-on-sql-server)).

Operations that gave the right rows in the right order, of those run:

| Value and its form in `data` | SQLite | PostgreSQL | SQL Server |
| --- | --- | --- | --- |
| Text | 84 of 84 | 84 of 84 | 78 of 84 |
| Text of 5,000 characters | 34 of 34 | 34 of 34 | `JSON_VALUE` 17 of 34, `OPENJSON` 32 of 34 |
| Whole number, as a JSON number, to both ends of a 64-bit integer | 44 of 44 | 44 of 44 | 44 of 44 |
| Decimal, as a JSON number | **23 of 52** | 52 of 52 | 52 of 52 |
| Decimal, as text (`"12.5"`) | **37 of 52** | 52 of 52 | 52 of 52 |
| Decimal, as text with at least one place (`"12.0"`) | 52 of 52 | 52 of 52 | 52 of 52 |
| Decimal, as text, 10^20 and over or smaller than 10^-18 | **29 of 36** | 36 of 36 | **3 of 36** |
| **Decimal, as a sort key** | 64 of 64 | 64 of 64 | 64 of 64 |
| Boolean | 12 of 12 | 12 of 12 | 12 of 12 |
| Date, `yyyy-MM-dd` | 12 of 12 | 12 of 12 | 12 of 12 |
| **Date and time, UTC, seven places** | 28 of 28 | 28 of 28 | 28 of 28 |
| Date and time, UTC, trailing zeros cut | **10 of 20** | **10 of 20** | **10 of 20** |

SQL Server 2019 and 2025 gave the same counts, except that the decimal with at least one place was not run on 2019.

- **Decimals as JSON numbers fail on SQLite**, which reads them as floating point. As text they need `ef_compare` and one written form for each value, since SQLite's `=` compares the text. On SQL Server `TRY_CONVERT(decimal(38,18), ...)` gives null for 10^20 and over, so a filter silently misses the row. The sort key is right on all three for every .NET decimal.
- **Dates and times need a fixed number of places.** With trailing zeros cut, `00:00:00Z` sorts after `00:00:00.5Z`, because `Z` sorts after `.`. The form that filters use on a `json` field today (`FFFFFFF` in `FilterCompiler`) has this fault, so it must not be taken over.
- **SQL Server's six misses on text** are one case: it pads the shorter text with spaces, so `a` followed by a line feed sorts before `a`. Its text columns do the same for types in code. The two misses of `OPENJSON` are a contains and a starts with whose operand is over 4,000 characters, which SQL Server refuses.
- **A cast sees rows of other types.** PostgreSQL's `::bigint` raises an error on text, and PostgreSQL does not promise to test `type` first. The prototype put text under the same key in another type and never saw the error, in either order of the predicates. A guard with `jsonb_typeof` is safe and doubles the cost of a scan (range 51 to 104 ms) or more (sort 3 to 9.5 s). Ids unique in the instance need no guard.
- **A path is a literal in the SQL**, and SQL Server refuses `$.1ab`, so an id starts with a letter.

Two traps for the dialect: the function expressions must say that null does not propagate from their arguments, or EF Core rewrites `value IS NULL` to `data IS NULL` and `<>` loses the entries with no value; and `has_value` must be a number compared with a constant, since EF Core writes a boolean column on SQLite as a bare `"has_value"`, which stops the index seek there.

### Index rows against expression indexes

1,000,000 entries of one type beside 100,000 of 50 other types, in one state, about 800 bytes of `data` each, five indexed fields (5,500,000 index rows). A page is 21 rows. "Scan" reads `data` with no index. "Rows" is option B, with the queries as [the compiler should write them](#shapes-for-the-build-issues). "Expression" is option A: an index on the expression of the dialect, through a computed column on SQL Server.

| Query, ms | SQLite scan | rows | expression | PostgreSQL scan | rows | expression | SQL Server 2025 scan | rows | expression |
| --- | --: | --: | --: | --: | --: | --: | --: | --: | --: |
| Equal, 1 entry matches | 4,594 | 1.0 | 0.7 | 698 | 3.2 | 4.0 | 815 | 3.5 | 4.0 |
| Equal, 1% match | 4,760 | 328 | 327 | 3.6 | 3.4 | 10.6 | 11,507 | 4.4 | 17.8 |
| Range, 450 entries match | 4,692 | 25 | 29 | 51 | 7.3 | 10.6 | 458 | 4.8 | 7.4 |
| Range, 45% match | 5,862 | 12,822 | 28,200 | 2.3 | 3.5 | 2.9 | 4.1 | 4.2 | 6.2 |
| Count of 1% | 4,725 | 317 | 318 | 279 | 91 | 130 | 10,394 | 76 | 119 |
| Contains, no match | 4,663 | 2,261 to 13,956 | – | 715 | 175 | – | 12,542 | 81 | – |
| Sort by number, page 1 | 6,244 | 1.0 | 1,658 | 2,992 | 2.9 | 3.6 | 53,249 | 3.3 | 38,518 |
| Sort by date, newest first, page 1 | 6,263 | 0.8 | 0.6 | 8,798 | 2.7 | 3.3 | 36,700 to 50,800 | 4.0 | 41,211 |
| The same, at offset 10,000 | 12,500 | 873 | 618 | 16,412 | 126 | 393 | – | 1,073 | – |
| The same, by a cursor in the middle | 6,053 | 1.2 | 0.6 | 858 | 2.9 | 3.7 | 31,620 | 3.8 | – |
| Filter 1%, sort by decimal | 4,799 | 226 | 348 | 283 | 30 | 155 | 12,991 | 12.6 | 109 |

A dash was not measured. SQL Server's expression index served the sort by number in 4.0 ms once `document_id` was a last column of it. Its scans of 10 seconds and over read the table from disk: "Equal, 1 entry" took 12,877 ms cold. SQL Server 2019 was run at 100,000 entries, on index rows only: the filters and sorts of a page took 2.9 to 5.2 ms, and the offset 581.

A scan is quick where many entries match, since it stops at the 21st. The index row queries under 10 ms are a seek of one of the two fixed indexes and then a seek of the entry for each row. PostgreSQL shows an index only scan of `ix_cms__entry_index_number` under a nested loop, SQL Server an index seek under nested loops, SQLite `SEARCH ... USING COVERING INDEX`.

How the query is written decides whether that plan is found:

| Written so | SQLite | PostgreSQL | SQL Server 2025 |
| --- | --: | --: | --: |
| Filter as `document_id IN (SELECT ...)` | 1.0 to 328 | 3.2 to 7.3 | 3.5 to 4.8 |
| Filter as `EXISTS (...)` | 15,000 to 65,000 | 2.8 to 7.0 | 4.2 to 5.5 |
| Sort by `has_value`, then the value | 1.0 | 2.9 | 3.3 |
| Sort by `CASE WHEN value IS NULL ...`, as today | 78,620 | 202 | 133 |
| Descending sort with `document_id` descending, 10,000 equal values | 0.9 | 2.7 | 3.4 |
| The same with `document_id` ascending, as today | 483 | 117 | 195 |
| Cursor with a plain bound beside its `OR` | 1.2 | 2.9 | 3.8 |
| Cursor with its `OR` alone, as today | 7,719 | 145 | 80 |

The filter lines cover the three filters that match one entry, 1% and 450 entries.

The cost of a write, create and then update of one entry in its own transaction:

| ms, create / update | No indexed field | 3, rows | 10, rows | 3, expression | 10, expression |
| --- | --: | --: | --: | --: | --: |
| SQLite | 0.95 / 0.68 | 2.3 / 1.6 | 3.6 / 2.5 | 1.5 / 0.9 | 2.5 / 2.3 |
| PostgreSQL | 4.3 / 3.3 | 5.6 / 5.0 | 6.8 / 6.0 | 4.3 / 3.4 | 5.2 / 4.8 |
| SQL Server 2025 | 10 to 12 / 4.5 | 17 to 20 / 11 to 12 | 19 to 22 / 15 to 16 | 15 / 9 | 23 to 28 / 17 to 19 |
| SQL Server 2019, 100,000 entries | 8.9 / 4.7 | 9.6 / 7.5 | 10.3 / 8.0 | – | – |

Space, with five indexed fields: on PostgreSQL the entries take 1,075 MB, the index rows 1,319 MB with their keys and indexes, and expression indexes 8 to 82 MB per field. On SQL Server the entries take 2,254 MB, the index rows 1,253 MB, and expression indexes 88 to 148 MB per field.

**Why option B:**

- It is as fast as option A, and both turn seconds into milliseconds.
- It needs no DDL at run time. An expression index took 8 to 13 s to build on SQLite, 4 to 20 s on PostgreSQL and 8 to 45 s on SQL Server, for each field and at this size.
- Option A refuses writes. PostgreSQL refused an entry whose indexed text gave an index row over 2,704 bytes, SQL Server one over 1,700 bytes. Index rows hold a prefix.
- What it costs: more space, and about 0.3 ms per field and write on SQLite and PostgreSQL and up to 2 ms on SQL Server.

What stays slow with either: SQLite sorts every match when a filter is wide and the order is not the field's (45% of a million entries, 13 s), and a deep offset reads all it skips. A sort on a field that is not indexed takes seconds at a million entries, and on SQL Server it can pass the default command timeout of 30 s. Reading the ids first and then the page brought that sort from 37 and 53 s down to 9 to 13 s there.

### The unique table

Eight writers claimed one value at once, 150 times. On all four servers exactly one won every round, and the others got `DbUpdateException` around the violation of `uq_cms__entry_unique_value`: SQLite 19 with extended code 2067, PostgreSQL 23505, SQL Server 2601. When the holder rolled back, the writer that waited won. These are the errors that `IsUniqueViolation` of the providers looks for.

When two entries swap their values, each in its own transaction, neither succeeds: each meets the unique key or is chosen as the victim of a deadlock (PostgreSQL 40P01, 43 of 300 writes; SQL Server 2019 1205, 78 of 300). EF Core wraps the deadlock in an `InvalidOperationException`, and `IsDeadlock` walks the inner exceptions, so the retry the content service has covers it.

### The size of `data`

| ms, create / update / read of one entry / scan per entry | 10 KB | 100 KB | 1 MB |
| --- | --: | --: | --: |
| SQLite | 0.7 / 0.6 / 0.4 / 0.02 | 1.3 / 2.1 / 1.0 / 0.28 | 10 / 14 / 3.0 / 3.5 |
| PostgreSQL | 11 / 3.9 / 1.9 / 0.08 | 18 / 20 / 2.1 / 0.21 | 103 / 109 / 10 / 1.7 |
| SQL Server 2025 | 8.7 / 6.9 / 2.4 / 0.18 | 36 / 10 / 4.1 / 0.90 | 50 / 56 / 22 / 7.3 |
| SQL Server 2019 | 28 / 7.1 / 2.9 / 0.19 | 31 / 11 / 4.3 / 1.2 | 48 / 62 / 22 / 11 |

"Scan per entry" is what a filter on a field that is not indexed costs for each entry it reads.

| Limit | SQLite | PostgreSQL | SQL Server |
| --- | --- | --- | --- |
| Size | 1,000,000,000 bytes | 268,435,455 bytes for one text and for the values of one object together | 2 GB, as documented; not tried |
| Nesting | 1,000 levels | 7,000 levels were accepted | 129 levels were accepted |
| Refused text | – | the character `\u0000` | – |

The size limits are far above any entry. The limit of section 10 on `data` is there for the cost, and 1 MB is a fair default. SQLite's two limits were tried on SQLite 3.50.4.

### Shapes for the build issues

The tables, for #4306 and #4307. `id`, `document_id` and `site_id` are the provider's GUID type, `state` and `has_value` a small integer, and `data` the JSON column that types in code use, with its check on SQLite and SQL Server. The text of `text_value` and `value` has the binary collation of content text columns.

| Table | Columns | Keys and indexes |
| --- | --- | --- |
| `cms__entry` | `id`, `document_id`, `site_id` (null for a global type), `type` (64), `state`, `data` | primary key `id`; unique `(document_id, state)`; index `(type, site_id, state, document_id)` |
| `cms__entry_i18n` | the same and `locale` (16) | primary key `id`; unique `(document_id, locale, state)`; index `(type, site_id, locale, state, document_id)` |
| `cms__entry_index` | `document_id`, `state`, `locale` (16), `field` (64), `type` (64), `site_id`, `has_value`, `text_value` (450, null), `number_value` (64-bit integer, null) | primary key `(document_id, state, locale, field)`; index `(type, field, site_id, locale, state, has_value, text_value, document_id)` where `text_value IS NOT NULL`; the same with `number_value` where `number_value IS NOT NULL` |
| `cms__entry_unique` | `document_id`, `locale` (16), `field` (64), `type` (64), `site_id`, `value` (450) | primary key `(document_id, locale, field)`; unique `(type, field, site_id, locale, value)` |

- `site_id` is never null in the last two: a global type has the empty GUID there, since a null defeats a unique key on SQLite and PostgreSQL. `locale` is `''` for a field that is not localized.
- `field` is the path of ids, such as `c1a2b3c4.f5d6e7f8` for a field of a single component. 64 is the length `cms_reference` has. The prototype measured with 16; the widest index row of SQL Server is 1,224 bytes with 64, under its 1,700, and that of PostgreSQL is under its 2,704.
- `cms__entry_i18n` was not in the prototype. It follows `cms__entry`.

A value becomes a row so:

| Field type | In `data` | In `cms__entry_index` |
| --- | --- | --- |
| Text, long text, slug, email, URL, single select | JSON text | `text_value`: the first 450 UTF-16 units, 449 where the cut would split a surrogate pair |
| Integer | JSON number | `number_value`: as it is |
| Boolean | JSON `true` or `false` | `number_value`: 0 or 1 |
| Decimal | JSON text: its sort key | `text_value`: the same sort key |
| Date | JSON text, `yyyy-MM-dd` | `number_value`: UTC ticks of its midnight |
| Date and time | JSON text, `yyyy-MM-ddTHH:mm:ss.fffffffZ` in UTC, cut to the microsecond as every stored time is | `number_value`: UTC ticks |
| No value | JSON null or no key | `has_value` 0, and `''` or 0 in the column of the field's type |

**The sort key of a decimal** is ASCII text whose byte order is the order of the numbers:

- Zero is `1`.
- A positive number is `2`, then its exponent plus 50 in two digits, then its significant digits with no zeros at either end. The exponent is the power of ten that puts the point before the first of those digits: 12.5 is 0.125 × 10², so `252125`.
- A negative number is `0`, then 99 less those two digits, then each digit taken from 9, then `~`. -12.5 is `047874~`.

It is at most 33 characters, holds every .NET decimal exactly, and reads back without loss except for trailing zeros, which columns do not keep as sent either. `DecimalKey` of the prototype is the code to start from. The cost is that a decimal in `data` is not readable by eye. A decimal inside a block or a repeatable component, which nothing compares, stays a JSON number.

**The dialect member**, for #4307:

```csharp
// The value at the path of keys as string?, long? or bool?, null for a JSON null and for a missing key.
// longText says that the text may be over 4,000 characters.
Expression Value(Expression json, IReadOnlyList<string> path, JsonScalarType type, bool longText = false);
```

`JsonScalarType.DecimalNumber` is not one of its types: the compiler turns the operand into a sort key and compares text, as it turns a date into its stored form. `longText` is false when the field has a maximum length of 4,000 or less, and only SQL Server reads it. There a filter through `OPENJSON` took 8,940 ms where `JSON_VALUE` took 815, so a maximum length on a text field that is filtered was worth setting. Since [#4331](https://github.com/fluentcms/FluentCMS/issues/4331) `longText` is also true for a field whose maximum length was lowered to 4,000 or less, since a longer text may be stored from before ([long texts](#long-texts-on-sql-server)).

**The compiler**, for a field with index rows:

- A filter is `document_id IN (SELECT document_id FROM cms__entry_index WHERE ...)`, with type, field, site, locale, state, `has_value`, the condition, and `text_value IS NOT NULL` or `number_value IS NOT NULL`, which lets the filtered index serve it.
- A sort joins the index rows of its first field and orders by `has_value`, the value and the `document_id` of the index row, all in one direction. A missing value sorts lowest, as today. Entries with an equal value then come in descending id order in a descending sort, where a type in code gives them in ascending order; the cursor carries it.
- A cursor keeps its `OR` and adds the bound on the first key alone, such as `has_value = 1 AND number_value <= @value`.
- Some conditions are read from `data` even for an indexed field: a text operand of 449 characters or more, and a contains on a field that may hold over 450. Order beyond the kept text falls to `document_id`.

**The rows:**

- Every field row of an entry has an index row per indexed field, with or without a value, so a sort through the index loses no entry. The rows are written in the transaction of the entry, for the draft and for the published state.
- `cms__entry_unique` has the published values only, and no row for a missing one. A text over 450 characters is kept as its first 385 (384 where the cut would split a surrogate pair), a `:` and the 64 hexadecimal digits of its SHA-256.
- A singleton has a row there with field `''` and value `''`, written when its entry is created and kept until the entry is purged, as the singleton index of a type in code holds it.
- An indexed multi select or other list has no index rows and is read from `data`.

### What the spike changed

| Section | Before | Now | Why |
| --- | --- | --- | --- |
| 5 | A scalar is a JSON scalar | A decimal is a sort key, as text | No plain form of a decimal compares right on all three |
| 5 | A date or date and time in one fixed UTC form | The form is named, with seven places | The form in use elsewhere cuts zeros and sorts wrong |
| 6 | Index row without a mark for a missing value | `has_value`, and a row for a missing value | A sort through the index must keep entries with no value |
| 6 | Numbers, booleans and dates as a number | Decimals go to `text_value`, the others to a 64-bit integer | No common number type holds every decimal, on SQLite above all |
| 6 | A filter on an indexed field is a seek | Except for long text, and lists | The kept text is a prefix |
| 6 | Option B "subject to the spike" | Option B | Measured above |
| 7 | An id is unique in its type | Unique in the instance, starting with a letter | A cast on PostgreSQL may see rows of another type; the path syntax of SQL Server |
| 7 | What is refused once a type has an entry | The same for a component that such a type uses | Its values are in the entries of the type |

### Not verified

- `cms__entry_i18n`, and a page that sorts by a localized field and filters by one that is not.
- Draft and published rows together, which double the index rows.
- The backfill job at a million entries, and writes while it runs.
- Managed servers. The times are of containers on one machine.

## Document tables as built

[#4306](https://github.com/fluentcms/FluentCMS/issues/4306) added the four tables and the second row codec. What it settled beyond the sections above:

- **One storage path.** `cms__entry` and `cms__entry_i18n` have the system columns of a content table, so the reads, the writes, the copy on publish, the holds and the purge are the same code for both storages. `DocumentCodec` turns the `data` of a row into the values the columns of a table would hold, and back. A query on them always names the type, and a type with tables never reaches them.
- **Keys.** A field without an id, which is one of a component or a block of the host, is keyed by its name, inside components, blocks and the inline blocks of rich text too. A reference is kept in `cms_reference` under the same path. `type` and `id` of a block stay as they are. The usage of an asset answers names, and leaves out a retired field.
- **What a write keeps.** The keys of `data` that no field has, at every depth, and the references of a retired field of the type or of a single component. Inside a list, a block is matched to what it was by its type and id, wherever it moved to within its top-level field, and an inline block of rich text too, also when it is sent without data. An item of a repeated component has no id, so it is matched by equal content, where a null is the same as no value. An item that changed keeps nothing of its retired fields, since a value kept with the wrong item is worse than one that is gone. Nor is a value kept for items that differ only in what the retired field holds, when one of them was removed or added. The values of an inline block without data are under its attribute `$data`, which only the store writes and reads: one that a client sends is dropped, and a field that is restored has its value from there.
- **What comes back.** A discard of the draft also looks in the published row, and the restore of a version in its snapshot and then in the published row, so a block or an item that the draft no longer has returns with the values of its retired fields. Any other write looks in the draft only: a block that was removed in one save and is sent again in a later one returns without them. So does one that only the published state or only the draft has when an import writes over the entry, since it writes the one and then the other.
- **What is not kept.** References of a retired relation inside a block or a repeated component, though the ids in `data` are. An export carries the visible fields only, so a package holds no value of a retired field.
- **A value of another kind.** A field of a component of the host may change its type, and its values, which are under its name, then have the wrong kind. Such a value reads as none, and the next write of the entry removes it. Kinds with the same form in JSON cannot be told apart, so a decimal that became a text reads as its sort key.
- **A required field without a value** reads as the placeholder that a new column would have, so a field added as required breaks no read of an older entry.
- **Decimals.** No column limits a decimal of a document type, so a field with no precision holds the same digits on the three providers, where a table on SQL Server holds two places. In a list a decimal is a JSON number, as in a table, since nothing compares it there.
- **Singletons.** The row of `cms__entry_unique` with no field and no value is written when the entry is created and removed by its purge, so an entry in the trash holds the place, as in a table.
- **Not there yet.** A filter or a sort on a field of a document type is refused as an error of the query, and so is a row rule that names one, until [#4307](https://github.com/fluentcms/FluentCMS/issues/4307); the system fields, the ids of relations, population and lists work. `unique` and `indexed` came with [#4309](https://github.com/fluentcms/FluentCMS/issues/4309), see [index and unique rows](#index-and-unique-rows-as-built).
- **A renamed field of the host's component** that a runtime type uses leaves its values under the old name, which the content migration of the host does not reach.

## The admin shell as built

[#4312](https://github.com/fluentcms/FluentCMS/issues/4312), build issue 9.

**The header.** `X-Cms-Schema` is on every response of a Management endpoint to a caller with the management scope, refusals and the routes of plugins included.

- Its value is the SHA-256, in lowercase hexadecimal, of the JSON that `/schema` gives a caller who may read all of it. It is computed once per model. It is the same on every instance that serves the same schema and for every caller, and it changes with a label or a help text too. A client compares it and reads nothing from it.
- It is neither `ISchemaAccessor.Version`, which counts the changes of one process, nor the hash of the canonical snapshot, which leaves out the origin, the storage and the reverse relations.
- A response carries the value of the model of its own request, which its body was made from. When a change falls into the request, the next answer tells of it, so `/schema` and `/me/access` never carry the value of a newer schema than they show.
- A 401 and a CORS preflight carry none: the admin does not need it there, and anyone could otherwise see when the schema changes and confirm a guess of it. An authenticated caller without `schema.read` still gets it. Its `/me/access` follows the schema too, and a value that depended on the permission would tell two callers of one schema apart. It learns that the schema changed, and not what changed.
- The OpenAPI document of the Management API has it under `components.headers`, and every response refers to it. CORS exposes it to the Management origins.

**The shell.** It keeps the value its `/schema` and its `/me/access` came with, and compares each later answer.

- When they differ it reads `/me`, `/me/access` and `/schema` once, whatever number of answers say so. Nothing polls, and a host whose schema stays gets no extra request.
- Two instances may answer with the old and the new schema in turn for some seconds. A version the shell has just read or just left is therefore not read again for ten seconds. Any other is read at once, but never within two seconds of the read before, so three versions in turn cause no read after read. A change that is taken back is seen after those ten seconds at the latest. A read that failed is tried again by the next answer after them.
- A server that sends no header leaves the shell as it was: it reads the schema once.

**The views.** The navigation and an open list follow. An open form does not redraw. It says whether its type has new fields, lost some, changed otherwise or was removed, and keeps what was typed. A change of a component or a block counts as one of the types that use it. A change of another type, or of what no form shows, such as the other side of a relation or an index, says nothing.

The server refuses a save that names a field the type does not have, so an open form leaves out the fields that are gone, inside components and blocks too, and does not check them. The notice says that what they hold is not saved. A renamed field is one of them. A block of a type that is gone is still sent, and the user can take it out.

A singleton's form and the panel of a list stay open when their type is retired.

**The origin** is `SchemaTypeDescription.Origin` in `FluentCMS.Admin.Abstractions`: `runtime`, or null for a type in code.

## Surfaces as built

What [section 11](#11-what-each-surface-does-when-a-type-changes) left open, as settled in [#4311](https://github.com/fluentcms/FluentCMS/issues/4311).

- **Permissions, API keys, preview tokens, webhooks, OpenAPI, output cache.** They already read the model of the request. A list of types is checked when it is saved, so a key or a webhook that names a type retired since keeps it, and must leave it out at its next save. The key reaches nothing of the type. An event of the type that was in the outbox before is still delivered to the webhook, since nothing checks the type at the delivery.
- **GraphQL.** `OnChange` asks for a new schema, which is built in the background and then takes the place of the old one. Until then requests are answered by the old one, and a request that began on it ends on it.
  - A runtime type whose names give a GraphQL name that is taken is left out, with an error in the log. Stopping the host, which two types of the host still do, would let a change in the admin keep an instance from starting.
  - A clash with a type that a plugin contributes is not found beforehand. The rebuild then fails, is logged, and the old schema stays. When it fails at a start, the error is logged and the schema is built once more without any runtime type; the host stops only when that fails too, as it would without runtime types. The service that applies a change (build issue 5) cannot know of it.
  - Each build has its own cache of documents. HotChocolate shares one and does not validate what it finds there, so a query of a retired type would skip the validation.
  - A contributor is called for each build, no longer once.
- **Search.** A change of the searchable fields of a type, its appearance and its restoration included, queues `search.rebuild` for it in each site where the plugin is enabled.
  - Every instance queues its own when the change reaches it, since a job may run on an instance that has not heard of the change. The last to hear queues one that every instance can run.
  - An instance that stops between the change and the queueing queues nothing. The rebuild by hand remains.
  - A retired type keeps its rows, and events of its entries and a full rebuild leave them alone. A full rebuild also keeps every row written since it began, which may be of a type that became searchable meanwhile.
  - A plugin could not list the sites without a caller, so the SDK has `ISiteDirectory`, which gives their ids.
- **Workflows.** `ForTypes` with a runtime type, retired or not, stops the host with `FCMS1804`. The stages of the entries of a type that is not in the model stay, whether it is retired or this instance does not know it: rows of a type removed from the code are less harm than stages lost.
- **MCP.** A name in `ExposedTypes` that the schema does not have no longer stops the host. It is left out, and named in the log once, until the type is there.
- **AI assist, multi-site, media.** Nothing to change: they read the model per request or not at all.
- **The model at start.** The applied definitions must be in the model before the hosted services of the plugins start. Otherwise each start would look like a change to search.
- **The rule on singletons.** `SchemaLifetimeTests` also makes every singleton that core and the plugins register, keyed ones and the validators and configuration of options included, and fails when one resolves `SchemaModel` meanwhile. It does not see a singleton that resolves the model in a method later and keeps it; what it resolves there is the model in force, so only keeping it is wrong.

## Queries on document types as built

[#4307](https://github.com/fluentcms/FluentCMS/issues/4307) filters and sorts a document type by its fields, with the grammar, the operators and the errors of a type with tables. It replaces the "Not there yet" of [the document tables](#document-tables-as-built). What it settled:

- **Every field is read from `data`.** Where a query names the column of a type with tables, it names the value at the field's path of ids for a document type, in `cms__entry` or, for a localized field, in `cms__entry_i18n`. The rest of the query is the same code, so the order of missing values, the ties by id and the cursor are those of a type with tables. Row rules go the same way. The fields that [index and unique rows](#index-and-unique-rows-as-built) serve are the exception.
- **The dialect has two new members, not one.** `Value` is the one of [the shapes](#shapes-for-the-build-issues). `Fragment` gives the object or the list at a path, which the JSON filters that types in code use take as their JSON: the membership of a multi select, a key of a `json` field, and a block of a list. They need JSON, and `Value` gives text. `IJsonSqlDialect` is public, so a data provider written outside this repository has to add both.
- **`otherKinds`, a third option of `Value`.** [The document tables](#document-tables-as-built) let a field of a component of the host change its type and leave values of another kind under its name. PostgreSQL would fail the whole query on the cast of one, and the other two would match it. For a field without an id the query tests the JSON type first, so such a value is none, as in a read. A field with an id cannot change its type and is read without the test. `Fragment` takes the kind it expects for the same reason, an object or a list, and `HasBlock` has `otherKinds` too, since a list of texts that became a block list holds items that are no JSON. The cost falls on the components of the host: about twice a scan on PostgreSQL, and on SQL Server a read through `OPENJSON`, about ten times `JSON_VALUE`.
- **A text of another form is not told apart.** When such a field changes between types that are both text in `data`, such as from text to date, a read gives none and a filter still sees the old text, until the next write of the entry. A `json` field takes any JSON, so what was there before is a value of it.
- **A required text without a value** is `''` in a filter and a sort, as a read gives it: `COALESCE(value, '')`. So `eq` with an empty text and `null` find it, `ne` with another text too, and it sorts first. The same holds for the empty list of a multi select or a block list and the empty document of rich text.
- **Operands** take the stored form: a decimal its sort key, a date its ten characters, a date and time UTC with seven places, cut to the microsecond as the stored one is. A cursor holds the stored form as well, and one with another text for a decimal, a date or a date and time is refused with `FCMS2206`. For a field without an id any text without a null character is taken, because the text that another type left is in the order and a page may end with it.
- **Inside a block**, a filter is refused with `FCMS2203`. `hasBlock` works, since it asks for the type of a block and not for a field.
- **Long text on SQL Server.** A text is read whole, also one that is longer than the maximum length its field has by now. Only a field that may hold a text over 4,000 characters is read through `OPENJSON`, and only where `data` has more than 4,000 characters ([long texts](#long-texts-on-sql-server)).

## The runtime schema service as built

[#4308](https://github.com/fluentcms/FluentCMS/issues/4308) added `cms__schema_source` and `IRuntimeSchema`, which the plugin will call. What it settled beyond the sections above:

### A change

- **Matching.** A type or field of a change is the one in force with its id, else with its name, else, for a field, with a name among its `formerNames`. What has no id and matches nothing is new. A type or field of the same name and another id is refused (`FCMS1221`), and so is an id that is not in use any more, because it was deleted for good or its field got a new one: the history knows it.
- **What is left out stays**: a type, a field, and `retired`, which changes only when the change says `true` or `false`. A field that is left out keeps its place behind the one it stood behind.
- **A name that is taken.** What is retired keeps its name, and a field its former names too, until it is deleted for good (`FCMS1233`). A rename that changes only the case of a field's name leaves no former name; an older version is then read without regard to case.
- **Fixed once there are entries** (`FCMS1226`), those in the trash included: the name, kind, `localized` and scope of a type, and the type, `multiple`, `localizable`, relation target and component of a field. A component or block has the entries of the types that use it, through other components and blocks too. A block that no field names any more has the entries that still hold one.
- **An entry that comes while such a change is applied.** The entries are counted again in the transaction that stores the change. Another instance, or a request under way, can still save on the older model for some seconds after it. So a field that changes its type, `multiple`, `localizable`, target or component gets a new id: a value saved under the old id is an unknown key, which is kept and never read as the new field, and deleting the old id for good removes it. An entry saved under the old name of a type that was renamed stays there unread; another type cannot take that name (`FCMS1235`), and naming the type so again shows the entry. After a change of the kind, `localized` or scope such an entry keeps its values and may not be shown. A block saved under the old name of its type is not guarded.
- **A type that something retired names** is not renamed (`FCMS1234`): a restore would miss its target.
- **Tightened rules** are applied. The plan counts the entries without a value for a newly required field, inside components and blocks too, and those that hold an option or a block that was removed. It gives no count for a length or a pattern. A restored type says how many of its trashed entries are past their retention, which the next purge of the trash deletes. An apply counts only what can refuse the change, since it holds the lock, so its changes carry no count.
- **A `unique`** that two entries of one site and locale already break, in the draft, the published state or the trash, is refused with the count (`FCMS1227`).
- **The answer.** A change has its kind, type, field, property, effect and count. The effects are: none, applied at the next save, hidden, shown, and fewer versions kept. The problems come all at once, each with its code. A refused change over HTTP is 409 when what is stored stands in the way, 404 for an unknown id, and else 400 with the code of the rule, also for a code that stops a host with 500. When the stored definitions do not fit this build, as in a rolling deployment, plan and apply answer `FCMS1236` (409).
- **A moved version** (`FCMS1225`) carries the definitions in force with who saved them and when.
- **A change that changes nothing** makes no version and no row of the history.
- **The name of a plugin's Delivery route** is refused as the name of a runtime type (`FCMS1230`), since the routes are mapped once.
- **The keys `id` and `retired`** of a field stand beside its settings, so a plugin's field type with a setting of that name stops the host (`FCMS1530`).

### What is in force

- **The order.** Under the lock, the new model is built with everything core keeps per model, so what the permission catalogue or the row rules refuse is refused as a whole. Then the definitions, the history row, the version and the jobs commit in one transaction, conditional on the version, and then the model is swapped. The lock is waited for ten seconds (`FCMS1229`). A listener of `OnChange` cannot apply a change.
- **The history.** A row for runtime definitions has `source` set, and what looks for the newest schema of the content tables skips it. The hash of a backup covers the types with tables only, so a restore into an empty database reports no difference.
- **The start.** The definitions are loaded after the migrations and before any other hosted service starts. This completes the first model: `ISchemaAccessor.Version` stays and no listener is called. If the definitions cannot be read, or no longer fit the types in code, the host does not start: on a model without the runtime types, plugins would take their entries for gone. The commands that work on entries or take the name of a type (`export`, `import`, `seed`, `jobs run`, `apikey create`) load them too, and ask for the migrations first when some are pending (`FCMS3303`). `doctor` tries to load them and names a type that does not fit as a reason why the host would not start.
- **The scope that applies a change** goes on with the new model for whatever it resolves afterwards. A service it had resolved before keeps the old one, as every other request that is under way does.
- **Other instances** read the version every five seconds. A request whose route names a type the instance does not know reads it before anything in the request takes the model, so all of that request sees the new one. A type named only in a GraphQL document or an MCP call waits for the timer. An instance that cannot take a version, because its build differs, logs an error once, keeps the model it has and refuses to write entries by it ([below](#an-instance-that-cannot-take-the-definitions)).

### Retire and restore

- **A type** that a type in use refers to cannot be retired (`FCMS1222`). The rule about a type in code falls away with the relation of 9.
- **A block of a retired type** is left out of the lists that hold it when they are read, and goes back behind the block it stood behind when they are written. In rich text its node is shown without its data, and a write that sends the node back keeps the data; a write that leaves the node out removes it, as for any node. A node of a retired block that the stored value of the field does not have is refused, also when it is a copy from another entry or locale.
- **Versions.** A version names the fields inside components and blocks that were retired when it was made. When a version or the published state is brought back, a block or item takes the values of its retired fields from the first place that has it: the draft, the version, the published row. A value that place lacks was removed, and an older place does not bring it back, unless the version says that it could not tell. A renamed field inside a runtime component or block is read under its former names.
- **A discard** gives the draft the data and the references of the published state, those of retired fields included, also when the visible values are already the same. The restore of a version leaves the draft's own values of the entry's retired fields, and a publish takes them along.
- **A restored field** has its references inside blocks and repeated components collected again and the status of its entries worked out again, by a job that runs at once and once more after a minute, for what an instance on the older model wrote in between.

### Delete for good

- **A field** leaves the definitions at once. A minute later, twelve times the timer, a job removes its values from the draft and the published rows, shared and per locale, inside components, blocks and the inline blocks of rich text, with its references, index rows and unique rows. Versions and autosaves keep theirs. The job holds the rows of an entry before it reads them, as a save does, and runs again until a pass finds nothing. A pass that takes longer than twenty minutes hands the rest to a new job, as the job of a restore does.
- **A type** stays in the definitions, retired and marked `purging`, until its job is done, so its name is not free while entries have it (`FCMS1231`). The entries are deleted and purged through the content service, with its hooks and events; a block is taken out of the entries that hold it; a component goes at once, since no field can name it any more. What a field names, a retired field included, is not deleted (`FCMS1234`).
- An entry that a hook does not let go is logged and passed over, and the job fails at the end while any is left. A deletion that takes several jobs goes over all entries again as long as it deletes some, and then fails too. It can be retried from the list of failed jobs, and starts at the first entry again.
- **A deletion whose job is lost** is started by asking for it again, for a type and for a field, whose id the history knows. While a job of it waits or runs, asking again answers the id of that job and queues nothing. Until the job is done, a type is in the definitions as `purging`, and any change to it, or a new type of its name, is refused with `FCMS1231`; a field is gone from the definitions, and its name is free.

### What stays open

- An entry that was trashed and brought back just before its type was retired can stay out of the search index after a restore of the type, until it is next edited or published. The index ignores a retired type, so it still holds the deletion as the newest word on the entry. Search over runtime types has to settle it.
- The number of uses of an asset or entry counts the references of retired fields, while the list of uses leaves them out. So an asset can say that it is used once and list nothing, and it cannot be deleted, which keeps the value whole for a restore. A retired field inside a block or a repeated component loses its reference rows at the next save of the entry; an asset that only such a value names can be deleted, and a restore then shows a missing asset.
- Role permissions, API keys and webhook subscriptions that name a deleted type stay, and hold for a new type of that name.
- `unique` is checked when it is set, and held from then on since [#4309](https://github.com/fluentcms/FluentCMS/issues/4309).

## The content types plugin as built

[#4310](https://github.com/fluentcms/FluentCMS/issues/4310) added `FluentCMS.Plugins.ContentTypes`, plugin `types`. It keeps no definitions and has no tables. What it settled beyond section 10:

### Requests

- **One save, one version.** `POST /types` and `PATCH /types/{name}` take `version` and `definitions`, the JSON of section 4 with one type in the list of its kind, and `POST /types/plan` takes the same body. `POST /types/{name}/fields` and `PATCH /types/{name}/fields/{id}` change one field through the same path. A plan also answers for a retire and a restore, with the counts. The answer of a write has none, because core counts there only what can refuse the change; a write does not plan first either.
- **What a write answers** is what is in force: the type, or for an import all the definitions. An id can change, so a client goes on from the answer.
- **Version.** It is the version of all definitions, in the body, or in the query of a `DELETE`. A missing one is refused and never read as "any". A moved one is refused before anything else about the change. The status is 409, as section 4 says, and not the 412 of `If-Match`. The refusal says who saved, as a read does.
- **`kind`.** A content type, a component and a block may share a name, so a name that stands for several needs `?kind=`. The last segments of the plugin's own routes and `new`, a route of the admin, are not names of types.
- **Ids.** A create takes none, and a change only those of the type it is for. Only an import may bring ids, since it matches by them; core refuses one that was deleted for good.
- **Requests of their own.** A create or a change that would retire or restore is refused. An import drops `retired` for what is in force, and keeps it for what is new. An export leaves out a type that is being deleted.
- **What a read adds** to the definition: the entries over all sites with the trash, and for the site and locale of the request the published, the unpublished and the trashed ones, if the caller may read the type; what refers to the type; the limits with how much is used. `updatedBy` has the id of a user, and a name unless it is an email address. A type of the host is given in the same form. The list counts the entries of all content types in one query. What holds a block is found by reading entries, so only the read of the block says how many there are.

### Permissions

- They are asked for in the instance, not in the site of the request, before anything is read. `types.manage`, `types.delete` and `types.import` each need `types.read` too, since their answers and refusals name types.

### Limits

- The defaults are 100 types, 100 fields and 20 indexed or unique fields in a type, 500 characters of a pattern and 1 MB of an entry. What is retired counts. A limit that was lowered refuses only what grows.
- The size of an entry is that of its fields in one locale, checked when a draft is saved, by a field validator, since a hook is not told the type of the entry. A hook gives the validator the draft as it was, so that an entry over the limit may be saved while it does not grow. A publish is not refused for it.
- A plan that breaks a limit of the types is answered with that alone, before core works on it.

### Deleting

- **Names that were used.** Permissions, API keys, webhook subscriptions and workflow settings that name a type stay when it is deleted or renamed. The plugin does not touch them, because they belong to other parts and may be meant to stay. It keeps the names of such content types in its plugin store and refuses a later type of that name (`FCMS1912`) until the request lists it in `reuseNames`. A name that another type gives up in the same import counts as used, two types that swap names included. The type that had the name last may take it back. A change made by host code through `IRuntimeSchema` is not seen by this.
- **The jobs.** `PurgeTypeAsync` and `PurgeFieldAsync` now return the id of the job. Asked for again while a job of the deletion waits or runs, they return that one and queue nothing, where the service first refused with `FCMS1231`. `ListPurgesAsync` says how each deletion stands, since a deletion may take several jobs one after another and the list of failed jobs does not say what a job was to delete.
- **How a deletion stands.** The plugin keeps in its store who asked for which deletion and when, with the names, and `GET /types/deletions` joins that with the state core gives: `waiting`, `running`, `failed` with an error, or `done`. The error of a job may name internals of the host, so only a caller with `jobs.manage` reads it. A deletion that has ended stays in the list for a day after it was first seen there as done, so that a read can be repeated. The retention of jobs removes the job of a deletion in the end. A type that is still in the definitions then is `failed`. A field has left the definitions whether its job ended or not, so what is left of its values decides once no job waits or runs, also when one has failed: `CountEntriesAsync` takes the id of a deleted field, and the deletion is `done` when it finds none. So a failed job that was retried from the list of jobs, one whose row was deleted by hand, and a deletion that lost a later one of its jobs are told right. One narrow case is accepted: no entry holds a value, the job is cancelled by hand and the end is stored, and then an instance that has not followed the retire yet, for 20 seconds at most, saves a value. The deletion stays `done`, the value stays hidden in the entry and the same `DELETE` finds no field; a retry of the cancelled job removes the value. What is `failed` can be asked for again, which does no harm.
- **The same `DELETE` again** starts a stopped deletion, answers the job of one under way without a second row in the activity log, also when two requests start it at once, and finds no field once its deletion has ended.

### Activity

- The event that makes the row is recorded in the transaction of the change, so a host that stops right after it still writes the row later ([record 0018](0018-stage-an-event-in-a-plugins-transaction.md#a-write-that-core-commits)). The schema history has the definitions and the time, and a read says who saved last.
- A rename has the former name in its row, and a name taken with `reuseNames` is there too. The log keeps 256 characters of a detail, so a longer list is a count with the version. The schema history has a row for each version, in order, with the rest.

### The header

- The answer of a change already names the new schema in `X-Cms-Schema`, since the scope of the request moves to the new model. The client that made the change therefore reads `/schema` again like every other.
- The header goes to a caller with the management scope alone, since anyone may be a member where registration is open. It holds a hash, which tells that the schema changed and not how.

### What the endpoints do not answer

- The split into published, unpublished and trashed is that of one site and locale.
- Whether the index of a field is still being built is answered since [#4309](https://github.com/fluentcms/FluentCMS/issues/4309), as `building`.

## Index and unique rows as built

What [#4309](https://github.com/fluentcms/FluentCMS/issues/4309) settled. The tables of 6 did the job, so there is no new migration.

### Which fields have rows

- **A field with an id that is `indexed` or `unique`** has index rows. A unique one has them because every save looks for its value among the drafts too, and a lookup by a slug is the most common filter there is.
- **A field of a component of the host** is always read from `data`, also when the host marks it `indexed`. It changes with the code of the host, which no version of the definitions tells, and an instance of the build before would leave entries without rows. When it is `unique` its published values have unique rows, and the check reads `data`.
- **`field`** is the path of ids. A path of runtime ids is at most 35 characters. One that ends in the names of a host's component can be longer than 64, and is then the ids in front, a dot and 16 hexadecimal digits of the SHA-256 of the path, so a deletion for good still finds it by the id.
- **A list has no rows**, and a value of another kind than the field is no value in a row, as in a read.

### What a row holds

- **A cut text** has 1 in `number_value`, or 2 when it was cut a character earlier to keep a surrogate pair whole. Texts of up to 450 characters have null there. The mark is what a sort looks at first.
- **A filter** goes by the rows unless an operand has 449 characters or more or the operator is `contains`; then it reads `data`. What negates (`ne`, `nin`, `null` on a text that is not required) is written as `NOT IN` or `IN` of the opposite rows, so an entry without a value matches as it does in `data`.
- **A sort** goes by the rows of its first field. With a cut text in the field, `data` decides between equal rows. With one cut at a surrogate pair, the sort reads `data`, since the shorter beginning can come before texts it belongs behind. What is cut is asked before the page is read, and a text may be saved in between. In the index that text is at the place of its id among those with its beginning, so it can be missing from the page that it belongs on, and the page does not show that. So the statement of the page also tells whether the field has a text cut otherwise than was known, and with one the page is read again, sorted by `data`. A list of every locale sorts by `data`, while its filters go by the rows of each locale. A read across sites sorts and filters by `data`.
- **Equal values.** A sort by one field of a document type, descending, has entries with an equal value in descending order of id, with or without the index, so an index changes no page. The key in the cursor is `-id`. A sort by more fields, and one by a system field, has them ascending, as a type with tables does.
- **A cursor** keeps the form of `data`. After a cursor in a descending order that ends with missing values, the page is read within the range of the index first, and without the range when that does not fill it. A cursor from a cut text goes on by `data` when no text of the field is cut as that one was any more.

### Unique values

- **The check** looks at drafts, published rows and the trash, by the index rows once they are whole and else, or for a value of 449 characters or more, by `data`. So it holds for entries written before, from the moment the change is in force.
- **The unique rows** hold published values and decide between two publishes at once: the one that loses runs again and is refused by the check with `FCMS2111`, as for a type with tables. A value of more than 450 characters is told apart by its hash.
- **Two texts are one value** when the database takes them for equal: on SQLite and PostgreSQL when they are the same text, on SQL Server also when they differ only by spaces (U+0020) at the end. There a unique row holds the text without those spaces, or its hash would tell them apart. A row that a build before wrote with them needs no migration: the check finds the value in `data`, and the next publish of the entry or fill of the type writes the row anew. The check by `data` reads a text of any length, also where the field has a shorter maximum length by now.
- **The message** says so when only entries in the trash have the value. The refusal of a change that sets `unique` says that the count includes the trash.
- A unique row that is left from a time when the field was unique before, and that no entry has the value of, is removed by the publish that meets it, which then makes the check once more, since the delete may have waited for a publish that wrote the row anew.
- **While the unique rows are being filled** the check by `data` has to find what no row says yet. On SQL Server it missed one value: a text of more than 4,000 characters in a field whose maximum length is shorter by now. An entry is published with `"a"` and 5,000 spaces; the field gets a maximum length and becomes `unique`; before the fill comes to that entry another one publishes `"a"`, which is the same value there. `JSON_VALUE` gives null for the long text, so nothing was found and both stayed published. When the fill had written the row of the first already, the check took it for one that is left from before and removed it. The fill then logged the second as a warning (9432) and the field counted as whole. Now the check reads a text of any length, [as a query does](#long-texts-on-sql-server). On SQLite and PostgreSQL the two texts are two values.
- **What that costs.** The check reads `data` only while the rows are being filled, for a value of 449 characters or more, and for a field of a component of the host. A look through the 47,600 entries of [the measurement](#measured-with-50000-entries) in `en` took 568 ms of CPU time with `OPENJSON` and 981 ms with `JSON_VALUE`, each with the plan SQL Server chose for it. What it costs with the form of a query is [below](#long-texts-on-sql-server). The indexes are as they were, and no statement was added.
- **The fill and a publish at the same moment** need nothing more. The publish sees the value in `data`, or its insert meets the row the fill has just written, and it runs again and is refused.
- **What is left.** An instance that has not followed the change yet, for 20 seconds at most, makes no check and writes no unique row. So it can store a value that another instance has published since the change, and the fill logs it (9432): the first keeps the row, and the next publish of either is refused. Two drafts saved at once can share a value too, as for a type with tables; only published values are held by the constraint.

### Building an index

- **What is whole** is kept in a second row of `cms__schema_source`, `indexes`: for each type the forms its fields ask for (path, type, `required`, `localized`), those whose rows are whole, and the version of the definitions since which it asks for them. It changes with the definitions in one transaction. The end of a job changes that row alone, so it makes no version, no row of the history and no conflict for whoever is editing.
- **A query uses the rows of a form that is whole** and reads `data` for any other. An instance puts this row in force before the model it belongs to. A query whose filter, sort or row rules, also those of a relation it filters by, go by the rows reads the version of this row, one seek, and is answered again by `data` when it is not the one the instance knows. It reads the version after its other statements: the version only grows, so one that still holds then held for each of them, and a change of the types while the query runs is noticed too. The check of unique values reads it first. So an instance that has not followed a change yet does not miss an entry that another one has stopped writing rows for.
- **Always by `data`:** the row rule of a relation target or of an entry a text or block refers to, when the read decides whether to show or populate it, and the row rule by which a permission on given entries is decided, such as that of a save. Each is limited to entries known by id. The entries that a bulk write selects by a filter are found by a query as above.
- **The job** `schema.index.fill` runs a minute after the change, holds the rows of an entry as a save does, and brings the entry's index and unique rows in line with `data`: it adds, corrects and removes. So one job covers marking a field, unmarking it, retiring it, restoring it and a change of `required`. A pass stops after twenty minutes and hands the rest on. The rows are whole when a pass changes nothing, so it takes at least two passes, a minute apart, on a type with entries.
- **A type that is new** has its indexes at once. A job that failed for good is made again by the next save of the types, one that changes nothing included, or can be retried from the list of failed jobs.
- **Two entries that already share a value**, which an instance on the older model can store, are logged as a warning (9432) and the first keeps the unique row. The next save or publish of either is refused.
- **`RuntimeSchemaState.Building`** has the ids of the fields whose rows are not whole. `GET /types/{name}` of the plugin gives those of the type as `building`.

### The cost

A type with nothing indexed runs no statement more than before. A create writes the rows with the entry; a save, a publish and an unpublish delete the rows of the entry in that state and locale and write them again, and a unique field adds the check and, on a publish, the unique row. Medians of 300 entries with ten text fields each, in milliseconds, through the whole service on one development machine:

| Indexed fields | SQLite: create, update, publish | PostgreSQL | SQL Server 2025 |
| --- | --- | --- | --- |
| 0 | 13.0, 13.8, 14.7 | 12.1, 18.2, 33.0 | 15.7, 21.9, 36.8 |
| 3 | 14.1, 14.9, 15.7 | 12.9, 20.2, 35.8 | 15.9, 24.8, 39.6 |
| 10 | 15.1, 15.6, 17.1 | 14.3, 21.7, 36.9 | 16.7, 25.7, 40.3 |

A query by the index costs one more seek, for the version above, as does a write of a type with a unique field, and a sort by an indexed text another, which looks for a cut text. On SQL Server a comparison with an indexed text looks for one too, and when the field has one, for one that equals the text asked for. Its count looks again once. A page sorted by an indexed text looks for a cut text again in its own statement, by the rows that are marked, of which there are none as a rule: once on SQLite and PostgreSQL, and on SQL Server as a rule once too, at 3 reads ([measured](#measured-with-50000-entries)). When such a page is empty and has no total, one more statement settles that it is. A page of a comparison on SQL Server looks again too, and while the field has no cut text SQL Server looks for each entry it considers, at 4 or 5 reads: each entry of the page when the order comes from an index, and each entry that the filter finds when it does not. On SQL Server 2025 a page of `ne`, which 50,000 entries meet, sorted by a field without an index takes 258,695 logical reads, and the same page without the filter 58,677.

An apply that may be made only without entries still counts them once more inside its transaction, and for a block or component it may read every row that can hold one. The index rows name fields, not blocks or components, so they do not make this cheaper.

### What stays open for the index

- **Spaces at the end on SQL Server.** Its `=` ignores them, so `"a"` and `"a "` are one value of a `unique` field, spaces alone are an empty one, and the plan counts them so. The beginning that a cut row has can equal a short text, and `data` then says whether the rest is spaces too. A condition on `data` makes SQL Server read every entry of the type, so a query with `eq`, `ne`, `in` or `nin` on an indexed text, or `null` on a required one, first asks whether a cut row equals an operand, and looks into `data` only then. Such a row can be saved after the question, so each statement without `data` looks for one itself: a count gives it beside the number, and a page finds nothing while one is there, so that one more statement has to settle an empty page. The index of the texts does not have the mark of a cut one, so the look goes by the rows with the text only while there are fewer than 17 of them, those of all compared fields and locales together. When there are more, and each compared field has at most 16 cut texts, it goes by those, and counts a seventeenth of a field as in the way. Otherwise it goes by the rows with the text, however many they are. With a row in the way the query runs again with `data`, for the order too. A statement reads one snapshot, so each count and each page is one that was true. Bulk by filter always looks into `data`, since it writes. The unique rows hold a text without the spaces at its end, so of two publishes at once of `"a"` and of `"a"` with spaces behind it one is refused.
- **A count visits every match**, and its cost depends on the plan. On SQL Server 2025 the count of an `eq` that 42,804 entries meet takes 5,186 logical reads when SQL Server reads each index once and merges or hashes them. With a plan of nested loops, as it makes for a filter that hardly an entry meets and then keeps for the others, a count takes about 13 reads for each match of a localized type and 10 for one that is not: 314,583 for 23,965 matches. The 320,426 reads for 49,997 matches that [#4366](https://github.com/fluentcms/FluentCMS/pull/4366) measured are in that order, but no plan of them was kept and they were not met again. [Below](#measured-with-50000-entries) are two other statements, which do not help, and two indexes, which halve the reads of the cheap plan. The look for the cut text is a few reads.
- **A page sorted by a text that is cut in some entries** is read up to the index place of the row after the page on SQL Server: 1,731 logical reads for a first page of 47,600 entries, of which 476 have a cut text, where sorting every match by `data` took 313,432 ([measured](#a-page-sorted-by-a-text-that-is-cut-in-some-entries)). The last page and a list shorter than a page still sort every match that is left. PostgreSQL keeps to the order of the index and takes 640 buffers. To read `data` for the cut rows alone, `CASE WHEN number_value IS NULL THEN NULL ELSE ... END` in the order, took 554,819 reads, so most of it is not the parsing but the row of each match.
- **A fill that failed for good** shows only as `building`.
- **Each entry of a fill is a write transaction of its own**, also in the pass that only checks. On SQLite a large type means many short write locks, at least twice over.

### Measured with 50,000 entries

On 1 January 2027, for [#4331](https://github.com/fluentcms/FluentCMS/issues/4331), with the code of `be7dc1651`.

- **The data.** One localized type with an indexed localized text (`title`), an indexed text with one value in nine of ten entries (`category`) and an indexed whole number from 0 to 99 (`rank`), and about 700 characters of other text. Site A has 50,000 entries in `en`, 47,589 of them not in the trash, and a fifth of them in `fr` too; site B has 5,000. All were created, published and trashed through the content service. Of the titles 304 are equal and the others nearly all different, and none is cut. A second copy has 476 titles over 450 characters, saved through the service, and one such `category`.
- **The servers.** SQL Server 2025 CU10 (17.0.5035.5) with at most 4 GB, and PostgreSQL 17.12, in Docker with 8 CPUs and 7.7 GB, on an Intel Core i7-6700 with 16 GB of memory.
- **The method.** The commands of the query engine were taken as EF Core sent them, for published entries of site A in `en`, and sent again with the same parameters. Each got a fresh plan, one run to warm up and three that count, of which the median is given. The reads are the logical reads of `SET STATISTICS IO`, those of large values and work tables included, or the shared buffers of `EXPLAIN (ANALYZE, BUFFERS)`. The actual plans were taken too, and read where a figure stood out. The statistics were updated first. Other work ran on the machine, so a time says little. The read of the version of the index rows is not in the figures.

#### The look for a cut text in a sorted page

A page of 50 sorted by `title`. The first number is the page as it is, the second the same statement without the look. "Middle" is the page after a cursor in the middle of the matches.

| SQL Server, logical reads | First, ascending | First, descending | Middle, ascending | Middle, descending |
| --- | --- | --- | --- | --- |
| No cut text, no filter | 1,052 / 1,049 | 1,066 / 1,063 | 984 / 981 | 985 / 982 |
| No cut text, `rank` = 42 (464 entries) | 6,306 / 6,303 | 6,305 / 6,302 | 4,632 / 4,629 | 1,771 / 1,618 |
| No cut text, `rank` >= 50 (23,965 entries) | 82,077 / 5,495 | 82,075 / 5,492 | 42,731 / 4,682 | 42,758 / 42,755 |
| The same before the statistics were updated | 5,498 / 5,495 | 5,495 / 5,492 | 4,685 / 4,682 | 4,706 / 4,703 |
| 476 cut texts, no filter | 774,124 / 774,103 | 772,152 / 772,116 | 364,454 / 364,430 | 563,941 / 563,917 |
| 476 cut texts, `rank` = 42 | 15,062 / 15,058 | 14,965 / 14,962 | 8,140 / 8,136 | 9,368 / 8,821 |
| 476 cut texts, `rank` >= 50 | 537,176 / 537,172 | 537,071 / 537,069 | 254,823 / 254,819 | 283,394 / 283,392 |

| PostgreSQL, buffers | First, ascending | First, descending | Middle, ascending | Middle, descending |
| --- | --- | --- | --- | --- |
| No cut text, no filter | 628 / 625 | 632 / 629 | 621 / 618 | 620 / 617 |
| No cut text, `rank` = 42 | 7,663 / 7,660 | 7,664 / 7,661 | 4,215 / 4,212 | 4,240 / 4,237 |
| No cut text, `rank` >= 50 | 2,261 / 2,259 | 3,300 / 3,300 | 146,794 / 146,791 | 146,473 / 146,470 |
| 476 cut texts, no filter | 640 / 637 | 644 / 641 | 645 / 642 | 645 / 642 |
| 476 cut texts, `rank` = 42 | 7,663 / 7,660 | 7,664 / 7,661 | 4,223 / 4,220 | 4,244 / 4,241 |
| 476 cut texts, `rank` >= 50 | 2,298 / 2,298 | 3,382 / 3,380 | 146,820 / 146,817 | 146,513 / 146,510 |

- **The look is one seek of 3 reads.** PostgreSQL asks once, before the page. SQL Server keeps the answer in a spool and seeks once, or once for each thread of a parallel plan (24 reads).
- **It asks for each row where it expects about one row**, since a spool does not pay then: 153 reads for the 51 rows of a page, and where `data` takes part in the order, 3 reads for each match. That was 546 reads of 9,368 for 182 matches. The most was met with a plan made for a filter that no entry meets and used for 23,965 entries: 820,315 reads with the look and 748,419 without, a tenth more.
- **The large differences of `rank` >= 50 are another plan and not the look.** SQL Server expects 320 rows where 23,965 come, and joins `cms__entry_i18n` by nested loops before the sort or after it, as its search for a plan ends. Of 24 first pages with `rank` at least 0 to 98, the plan was the same with and without the look in 12, worse with it in 10 (up to 121,666 reads and 126 ms more) and better in 2 (152,269 reads and 165 ms less). Before the statistics were updated, no plan in the table differed.
- **Another form was not taken.** `MAX(number_value)` in place of `EXISTS` takes 3 reads in every plan that was seen, but turned two pages filtered by `category` from 6,069 into 143,014 reads, by the same change of plan. `TOP(1)` asks for each row: 916,849 reads in place of 774,160. So the statement stays as it is.

#### The count

Logical reads on SQL Server, without a cut text. "From a narrow filter" is the count with the plan that was made for a filter that hardly an entry meets, or none; its second and third rows are from a copy whose statistics were not updated, where the first row was the same.

| Statement or index | `title` = a text of 304 entries | `category` = a text of 42,804 | `title` not that text (47,285) | `rank` >= 50 (23,965) | The same, from a narrow filter |
| --- | --- | --- | --- | --- | --- |
| As it is | 3,854 | 5,186 | 4,337 | 4,766 | 314,583 |
| With the type and the site on `cms_document` too | 3,854 | 5,186 | 4,337 | 4,766 | 314,583 |
| All matches less those in the trash | 4,988 | 18,861 | 4,726 | 11,945 | 476,595 |
| `deleted_at` included in `uq_cms_document_document_locale` | 2,912 | 2,918 | 2,069 | 2,498 | 232,692 |
| `document_id` and `locale` included in `ix_cms_document_type_site` | 3,854 | 3,132 | 2,283 | 2,712 | 309,858 |
| The same, with the type and the site on `cms_document` | 3,854 | 3,041 | 2,192 | 2,621 | 309,858 |

- **In the cheap plan** SQL Server reads the whole of `cms_document`, 2,737 pages, for `deleted_at`, and each index of the other tables once. With the first index it reads 469 pages instead. A count took 45 to 170 ms with or without an index, which on this machine shows no difference.
- **In the plan of nested loops** `cms_document` is half of the reads, and the first index takes away half of that. The entry and its locale are looked up all the same.
- **With the cut texts** the counts as they are take 4,795, 5,203, 5,320 and 4,776 reads, and the statements before them at most 118 more.
- **PostgreSQL** takes 3,152, 317,948, 2,704 and 145,820 buffers, in 4, 156, 48 and 131 ms. With the first index 2,779, 259,861, 2,703 and 219,849, in about the same times.

**The index that helps, if one is ever added**, is `uq_cms_document_document_locale (document_id, locale) INCLUDE (deleted_at)`. It is not built: it needs a migration, halves reads that are few already, and does not prevent the expensive plan. What it costs on SQL Server: 12 bytes for each row of `cms_document` (3,040 KB became 3,816 for 66,118 rows, both just built); nothing for a save; for each locale of an entry that goes to the trash or comes back, 15 reads in place of 11 and 961 bytes of log in place of 693. That write then also locks the key of this index, which has to be checked against the order of locks of [#3524](https://github.com/fluentcms/FluentCMS/issues/3524). SQLite has no included columns, and `deleted_at` as a third column of the key would allow an entry twice in a locale, so there it would be another index.

#### A plan made for another filter

SQL Server keeps the plan it made for the first value of a filter, and uses it for every other value. Measured on 1 January 2027 on a copy seeded anew by the same rules, with 50,000 entries of site A, 47,600 of them not in the trash, and statistics read in full. Each statement is sent as it is and with a hint. Logical reads, with the CPU time of the run in milliseconds in brackets; the median of three, warm.

| Statement | As it is | `OPTIMIZE FOR UNKNOWN` | `RECOMPILE` | Compile time of `RECOMPILE` |
| --- | --- | --- | --- | --- |
| Count, `rank` >= 50 (25,000), own plan | 4,942 (118) | 232,919 (410) | 4,942 (334) | 118 |
| The same after `rank` >= 99 (500) | 313,735 (268) | 232,951 (242) | 4,942 (112) | 70 |
| The same after `rank` >= 100 (none) | 301,239 (905) | 232,951 (767) | 4,942 (121) | 84 |
| Count, `rank` >= 99, own plan | 6,353 (21) | 5,499 (87) | 6,353 (22) | 315 |
| The same after `rank` >= 50 | 4,498 (347) | 5,499 (119) | 6,353 (35) | 309 |
| Count, a common `category` (42,850), own plan | 5,328 (597) | 278,077 (941) | 5,328 (236) | 134 |
| The same after one without entries | 529,310 (1,511) | 278,077 (1,089) | 5,328 (109) | 65 |
| Count, no filter | 3,273 (430) | 4,489 (135) | 3,273 (457) | 27 |
| Page by `title`, `rank` >= 50, own plan | 2,724 (82) | 230,824 (386) | 2,724 (95) | 138 |
| The same after `rank` >= 99 | 230,754 (560) | 230,824 (482) | 2,724 (114) | 180 |
| The same after `rank` >= 100 | 226,221 (466) | 230,824 (339) | 2,724 (53) | 107 |
| Page by `title`, `rank` >= 99, own plan | 6,294 (32) | 6,444 (48) | 2,190 (27) | 79 |
| The same after `rank` >= 50 | 2,286 (63) | 6,444 (62) | 2,190 (27) | 82 |
| Page by `title`, a common `category`, own plan | 1,422 (7) | 415,615 (894) | 1,370 (6) | 145 |
| The same after one without entries | 137,084 (202) | 415,615 (1,332) | 1,370 (16) | 550 |
| Page by `title`, no filter | 1,065 (16) | 628,237 (3,223) | 1,155 (13) | 88 |

- **Nothing was changed.** `OPTIMIZE FOR UNKNOWN` gives every wide filter the bad plan, also one that had a good plan of its own: a page without a filter goes from 1,065 reads to 628,237, and a count of half the entries from 4,942 to 232,919.
- **`RECOMPILE` always takes the good plan**, but makes one for each request. That took 23 to 550 ms of CPU time, where an ordinary page takes 6 to 30 ms and a count that finds little next to none. Every list would pay that to spare the few that follow a narrow filter a few hundred milliseconds. Other work ran on the machine, so the times are high and uneven; a second run of nine statements gave 51 to 429 ms. The last row of the table is of that run.
- **What would be needed** is a hint for only the statements whose plan depends on the value. Which those are is not known before they run. Query Store, with its correction of a plan that got worse, or a plan guide, is for the operator of the database.

#### A page sorted by a text that is cut in some entries

SQL Server sorts every match by `data` when an index leaves the order of equal rows to `data`, where PostgreSQL sorts each run of equal rows by itself and SQLite the right part of the order. Nothing was changed for those two. On SQL Server the page is now read in two statements where the field has a cut text:

1. The place in the index, `has_value` and `text_value`, of the row that follows the page in the order of the index alone.
2. The page as before, in its full order, among the rows up to that place.

**The order is that of `data`.** The full order begins with `has_value` and `text_value`, and `data` decides among rows that are equal in both. Every row that the second statement leaves out is behind the place in these two, so it comes behind every row that is kept, whatever `data` has. All rows at the place itself are kept, those with the same first 450 characters and a text that is equal to these included. The place is compared by the column and the collation that the order uses. So when the rows that are kept fill the page and one more, they are the page. When they do not, since an entry was saved between the two statements or the page is the last one, the whole set is read as before. A cursor limits both statements in the same way.

On a copy with 476 titles over 450 characters, logical reads of all statements of the page that read entries:

| Page of 50 by `title` | Before | Now |
| --- | --- | --- |
| No filter, first, ascending | 313,432 | 1,731 |
| No filter, first, descending | 313,456 | 1,809 |
| No filter, middle, ascending | 249,337 | 2,006 |
| No filter, middle, descending | 249,390 | 2,020 |
| No filter, page 100 | 314,128 | 45,505 |
| `rank` = 42, ascending | 9,872 | 9,629 |
| `rank` = 42, descending | 9,872 | 8,403 |
| `rank` >= 50, ascending | 169,618 | 3,906 |
| `rank` >= 50, descending | 321,014 | 5,120 |
| A common `category`, ascending | 412,510 | 2,615 |

The first page without a filter took 5.5 to 6 seconds of CPU time and takes 7 to 9 ms. "Before" is lower than the 774,124 reads above, which were met with the older copy and another plan. The last page of a list costs the first statement in addition, and so does a list shorter than a page. A page sorted by a field without a cut text is read by one statement, as it was. Many entries with the same first 450 characters are still sorted together when the page ends among them.

#### Long texts on SQL Server

`JSON_VALUE` gives null for a text over 4,000 characters. A query used it for a field with a maximum length of 4,000 or less, but the maximum length says nothing of a text that was stored before it was set. Such a text was missing for a filter, and a page that ended on it gave a cursor without a value, so the next page began at the first entry again.

A text over 4,000 characters has no room in `data` of 8,000 bytes or less. So the text of a field that may hold one is read by

```sql
CASE WHEN DATALENGTH(data) > 8000 THEN (SELECT TOP(1) value FROM OPENJSON(data, N'$') WHERE [key] = N'f2') ELSE JSON_VALUE(data, N'$.f2') END
```

and any other by `JSON_VALUE`. The two agree on every value: a list or an object under the key of a text is none for both.

- **Which field may hold one.** A field whose maximum length is none or over 4,000, a field that was so once, and a field of a type of a plugin. The second is noted in the stored definitions, as `"heldLongText": true` on the field, by the merge of a change into what is stored, which is where the two maximum lengths meet. It is set when the field was such a field before the change and is not by its maximum length after it. Once set it stays, through every later change, a rename, and a retire and restore, until the field is deleted for good or gets a new id because its form changes. A maximum length that is lowered before the type has an entry sets it too. A field made with a maximum length of 4,000 or less has no note, and neither has a slug, an email address or a url: these have a maximum length of their own.
- **Why a maximum length from the start is enough.** Every save, the restore of a version, what a hook changes and the import of a content package are validated against the maximum length in force, hidden fields and fields a condition hides included. So is a text of spaces or line breaks alone, which the other rules take for empty and which went past the maximum length before. A content migration is the migration of the tables of types in code and does not touch `cms__entry`. Not validated is SQL written by hand: a text over 4,000 characters that it puts under a field without the note is read as null.
- **A type of a plugin** is always read by the length of `data`. Validation counts the characters of a string, and such a type may give another value that is stored as text, such as a `Uri`. The types of core that are text in a query (`text`, `longText`, `slug`, `url`, `email`, `select`) give strings.
- **An instance that is behind reads by the maximum length it knows.** Where another instance has removed or raised a maximum length and saved a text over 4,000 characters, it takes that text for null, so a filter can miss the entry and pages sorted by the field can be wrong. This ends when it follows the change, as a rule within five seconds, or is replaced if it cannot.
- **Nobody else sees the note.** `IRuntimeSchema` answers the definitions without it, so the plugin, its export, the admin and the description of the schema do not have it. The schema hash leaves it out. A change that carries it has no effect, neither `true` nor `false`, as with the mark of a type that is being deleted. An import is a change like any other, compared with what is stored in that host. An empty host has no entries, so its types need no note.
- **A later build** may read it as a property of a field that 1.5.0 knows. It changes no row of the index, so [the rule for later builds](#an-instance-that-cannot-take-the-definitions) does not concern it. A setting of this name in a field type of a plugin is refused with `FCMS1530`, as `id` and `retired` are.
- **No backfill.** No release before 1.5.0 has types defined at run time. A development database whose maximum length was lowered by a build without the note gets it when the maximum length is removed or raised over 4,000 and then set again.

The cost of the form, for a text field with a maximum length of 1,000 from the start and for the same field after the maximum length was removed and set again. Measured on 2 January 2027 with [the 50,000 entries](#measured-with-50000-entries) seeded anew, seven times each on a warm cache, CPU time and elapsed time in milliseconds, medians. The machine was less busy than for the tables below, so compare within one table only:

| Statement, for 47,600 entries | 1,000 from the start | Once without |
| --- | --- | --- |
| Page sorted by a text of 700 characters | 2,745, 370 | 12,236, 1,632 |
| Count, `contains` | 1,435, 203 | 623, 626 |
| Count, `eq` that no entry meets | 1,102, 147 | 1,236, 162 |

So on a field that a list sorts or filters by `data`, a maximum length of 4,000 or less is best set when the field is made.

The forms were compared before that, when every text was read by the length of `data`. Measured on 2 January 2027 on a data set seeded anew by the same rules, each statement five times on a warm cache. CPU time and elapsed time in milliseconds, of which the median is given:

| Statement, for 47,600 entries | `JSON_VALUE` | `OPENJSON` | `COALESCE` of both | By the length |
| --- | --- | --- | --- | --- |
| Count, `eq` that no entry meets | 1,634, 268 | 2,592, 1,027 | 3,710, 487 | 2,126, 285 |
| Count, `contains` | 1,512, 223 | 2,039, 475 | 1,433, 1,438 | 659, 666 |
| Count, `eq` that 42,850 entries meet | 1,160, 177 | 1,086, 332 | 1,989, 262 | 1,529, 199 |
| Count, a field that no entry has | 916, 128 | 1,719, 394 | 2,828, 361 | 968, 130 |
| Page sorted by a text of 700 characters | 6,515, 906 | 18,043, 2,388 | 31,973, 4,201 | 15,324, 2,032 |
| Page sorted by a short text | 1,599, 235 | 3,241, 427 | 5,005, 646 | 3,742, 529 |

With 5,040 characters more in `data` of each entry, so that `OPENJSON` reads them all:

| Statement | `JSON_VALUE` | `OPENJSON` | `COALESCE` of both | By the length |
| --- | --- | --- | --- | --- |
| Count, `eq` that no entry meets | 1,973, 260 | 1,032, 1,037 | 5,472, 707 | 2,527, 323 |
| Count, `contains` | 1,960, 271 | 1,013, 1,017 | 1,574, 1,578 | 988, 992 |
| Count, `eq` that 42,850 entries meet | 1,321, 220 | 505, 526 | 2,554, 339 | 2,006, 259 |
| Page sorted by a text of 700 characters | 6,187, 868 | 30,934, 4,038 | 32,907, 4,415 | 20,155, 2,671 |
| Page sorted by a short text | 2,821, 385 | 4,621, 611 | 7,384, 945 | 5,516, 709 |

- **A filter** by the length takes up to half as much CPU time again as by `JSON_VALUE`, and up to a quarter longer. `contains` takes three to four times as long with less CPU time, since SQL Server chose a plan with one thread for it.
- **A sort of a field without an index** takes two to three times as long as by `JSON_VALUE`. For a field without a maximum length, which was read by `OPENJSON`, it is faster for long texts and about a fifth slower for short ones. The type of the key is `nvarchar(max)`, which SQL Server sorts at a higher cost than `nvarchar(4000)`, whatever the texts are. An indexed field is sorted by its rows and not by `data`.
- **Decimals, dates, numbers and booleans** go on by `JSON_VALUE`. They are never that long.
- **Which fields pay it.** Those without a maximum length, with one over 4,000, with the note, or of a type of a plugin.

Not measured: SQL Server 2019, more entries, drafts, and a type without locales through the service; the 10 reads for each match of such a type are from the same statement without `cms__entry_i18n`.

## An instance that cannot take the definitions

An older build in a rolling deployment may be unable to read what a newer one stored. It used to go on writing by its old model, so an entry it created had no index or unique rows of a field marked since, while the other instances took the index for whole: a sort left the entry out, `eq` missed it and `ne` found it wrongly. Since [#4331](https://github.com/fluentcms/FluentCMS/issues/4331) it refuses to write entries of types defined at run time, with `FCMS2416` (503 and `Retry-After`), until it is replaced. This needs no table and no signal between instances.

- **All of these types.** The definitions are read whole. When they do not parse or do not pass, nothing says which types changed or what the unknown part means, and components and blocks are shared between types.
- **Where.** The content service reads the version of the definitions in the transaction of each write of such an entry, before anything of it runs, and again after its last statement. It compares that with the version of the model the write works by, which is the one its scope began with and not the one in force: a job may hold a scope for minutes, over a change that its instance has long followed. Only a version above the one in force that this build has not composed yet costs more: the definitions are then read and composed once, and what came out is kept for that version. So an instance that is merely behind is told apart from one that cannot follow.
- **What counts as cannot.** Core refuses the definitions: they do not parse, do not validate, or break a rule of the host's configuration. That is logged once for a version, and the version is tried again at each poll all the same, since the permissions a plugin adds can break such a rule too. Any other exception comes from the code of a plugin and says nothing of the definitions. It is logged at most once a minute, and the instance counts as behind. What failed in a write is not composed again by the writes of the next five seconds, since a write holds its transaction meanwhile. The poll tries it all the same, so a recovery is not hidden.
- **Behind has an end.** No entry is written by a model for longer than 20 seconds after its version was last known to be the newest: at the start of the last poll that found it so, or when this instance replaced it. The first sight of the newer version would not do as the start, since an instance whose polls failed, or that was frozen, may see it just before the fill or after it. So such an instance refuses the first write that finds a newer version, and follows with its next poll. One that finds no newer version refuses nothing, however old its last poll is. The bound is a third of the minute after which the fill of an index starts (`RuntimeSchemaTimes.Behind` and `PurgeDelay`), so the fill finds what such a write left out. An instance that works follows within a poll of five seconds.
- **A scope on an older model is refused and not moved to the newer one.** The services of a scope are made with its model and hold what they made of it, and a caller may have read entries and made values by it. A job is put back and gets a new scope. The jobs that go over all entries of a type after a change may run for 20 minutes; they hand the rest to a new job instead, so that what they did is kept. A model whose version is not known, which nothing in core makes, writes only while no types are defined. The commands of the tool that read content run the same poll while they work, since their host does not start.
- **The rule for later builds.** A build that changes what the index or unique rows hold must also store definitions that 1.5.0 refuses, or 1.5.0 would write rows in the old form beside the new ones. Any property that 1.5.0 does not know does it, at the root of the document, such as `"format": 2`, or on a type, a component or a block. Two places do not: `$schema` at the root, which is ignored, and a **field**, where an unknown property is a setting of its field type. A field type that takes any setting (`IFieldType.AcceptsAnySetting`), which a plugin may have, then takes the marker too, and 1.5.0 would go on writing. So the marker stands at the root, or on the type.
- **What is left.** On SQLite nothing, since a write and a change of the definitions wait for each other. On PostgreSQL and SQL Server the newer version can commit between the second read and the commit of the write; for a write inside a caller's transaction, until that one commits. The fill of an index starts a minute after the change and finds such an entry, unless the transaction is open for longer. The clock is the monotonic one of the process, which on Linux stands still while the whole machine is suspended, so an instance on a machine that wakes up may save by the model of before until its first poll. A shared lock on the row of the version would close it, and was not taken: every save would hold it through its hooks, and a change of the definitions would wait for all of them.
- **Jobs** that write such entries are put back as a job of an unknown type is, with a wait that grows to five minutes, one attempt row and one line in the log, but without an end. A schedule is not marked as failed. A handler of the outbox uses its attempts.
- **Reads** go on by the old model. They need no change: the index state names the form of each field's rows, and a form this build does not compute is not used, so the filter reads `data`.
- **Readiness** stays as it is. Not ready would take every older instance out at once after one change in the builder, though each still serves all reads and the types in code.

## The builder's admin half as built

[#4314](https://github.com/fluentcms/FluentCMS/issues/4314) added `FluentCMS.Plugins.ContentTypes.Admin`, the pages under `/types`. The mockups and T1 to T25 are in [`admin/design/types-decisions.md`](https://github.com/fluentcms/FluentCMS/blob/main/admin/design/types-decisions.md). What it settled beyond them:

### Saving

- **A draft over the JSON.** The page keeps the definition as the server gave it and changes only what the user changes, so a setting that the page does not know is sent back as it was.
- **What counts as a change.** Each new or changed field, each changed setting of the type and a new order of the fields are one change each. A field that is renamed takes the settings that name it along: the source of a slug, the title field and the conditions.
- **Every save shows its plan first**, one that needs no confirmation too, since the plan is where the refusals are listed. After a write the page goes on from the answer.
- **A version that moved.** The page reads the type again. When it is as it was, because another type was saved, the plan is made for the new version without a word. Otherwise the plan names who saved, shows what they changed and adds the user's changes to it, by field, by setting and by the order of the fields; where both changed the same thing the user chooses. A type that was renamed meanwhile is found by its id, and the page moves to its new address with the changes. "Someone else" stands for a user whose name the server does not give.
- **Retire, restore and delete are saved at once**, as they are requests of their own. The changes not yet saved stay and are put on the new version. When someone else had changed or retired the same things before, the page asks what stays as a save does, and stays on the version the changes were made on until that is answered; it says "Someone else" there, since the newest version names the user. Retiring a type is off while there are any changes.
- **A page belongs to a name and a kind.** The way to a type of the same name in another kind asks before unsaved changes are lost. When the address of the open type only gets its kind, since its name is shared now, the page and its changes stay.
- **An open form of a field** counts when the page is left, and stays open while a retire or a restore asks, which says what would be lost.

### Rules the server keeps

- **What is fixed.** The name of a type, its kind, its scope, its versions by locale and what a field is stored as are off once there is an entry. For a component and a block the page asks how many entries hold it, and takes them as fixed when it cannot know. The type of a saved field is not changed in the builder at all: a new field takes its place.
- **A name that was used** is a warning in the plan with a box to tick, which says what still names it (`reuseNames`). An import has the same.
- **A block is not deleted with entries.** It is taken out of those that hold it, and the entries stay. The dialog says so and asks for its name as the server does.
- **What refuses a retire** is listed with a link to each type or field that is in the way, and with the way out.
- **Without `schema.read`** the list, a type and the export work. The builder says that no field can be added, since the field types come from the schema.
- **A deletion** is shown where the retired type or field is, as waiting, running or stopped. A stopped one has its error, "Start again" and, for a caller with `jobs.manage`, a link to the job. The list of deletions needs `types.delete`, so a caller without it sees only that a type is being deleted.

### Open forms

- **The first save after somebody changed the type** is sent once and not repeated. The refusal carries the new `X-Cms-Schema`, so the shell reads the schema, the form keeps what was typed and says that the type changed, and the next save leaves out what is gone. A retry behind the user's back would drop values they have not been told of.
- **A block whose type is gone** stays in the form and is named in a warning, since the server refuses the save until it is taken out.
- **The shell needs no extra read** after a save of the builder: the answer names the new schema, and the menu follows it.

### Not shown

- The entries of a type in code are "Not counted", and a block or component says in how many types it is and not in how many entries. The published entries of a retired type are left out, as the server does not answer them. Whether an index is being built (`building`) is not shown yet.
