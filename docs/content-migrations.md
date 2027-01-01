# Content migrations

Three streams of migrations share one database, each with its own history table. The migration runner applies them in this order:

| Stream | Owner | History table |
| --- | --- | --- |
| System tables | the data provider package; see [system migrations](system-migrations.md) | `cms__migrations` |
| Plugin tables | each plugin, once the plugin host exists | `cms_{plugin}__migrations` |
| Content tables | the host project | `cms_content__migrations` |

## Adding a content migration

`fluentcms migrations add` reads the schema and the provider from a factory in the host project. It never opens the database named there.

```csharp
public sealed class CmsContextFactory : IDesignTimeDbContextFactory<CmsDbContext>
{
    public CmsDbContext CreateDbContext(string[] args) =>
        ContentMigrations.CreateContext(new SqliteDataProvider("Data Source=:memory:"), MySchema.Build(), typeof(CmsContextFactory).Assembly);
}
```

Then, in the host project:

```bash
fluentcms migrations add AddSubtitle
```

This builds the project and writes the migration to `Migrations/Content`. `migrations add` and `migrations remove` run in the tool's own process, because they need EF Core's design-time package, which a host does not get: the tool loads the host beside its own FluentCMS.Core and EF Core, so a host built against another version stops with both versions named, such as `MyHost could not be used by this fluentcms, which has FluentCMS.Core 1.2.0; the host has 1.3.0, so use fluentcms 1.3.0`. The other commands run inside the host and have no such limit. The runner looks for content migrations in the entry assembly; call `cms.UseContentMigrations(assembly)` inside `AddFluentCms` if they live elsewhere.

Before it writes, `migrations add` prints what the migration changes in the schema, in the words of `fluentcms schema diff` below, from the schema the newest migration was generated from, which every content model snapshot carries, to the host's. It refuses with `FCMS3327`, and writes nothing, when the change loses data: a type or a field removed, a field whose type, `multiple` or `localizable` changed, a type whose kind, `localized` or scope changed, or a renamed field whose values are kept in JSON (below). A field removed beside a field added of the same kind is reported as a possible rename with the attribute to add:

```text
field 'article.summary' added
field 'article.subtitle' removed [destructive]
possible rename: field 'article.subtitle' to 'summary'; add [FormerNames("subtitle")] to 'summary' to make it one
FCMS3327: the migration loses data: field 'article.subtitle' removed; nothing was written. Pass --allow-destructive to generate it.
```

Without the attribute the migration drops `subtitle` and adds `summary`, so `--allow-destructive` generates exactly that; a column is never taken for another by its type alone. With `[FormerNames("subtitle")]` on `Summary` the change is reported as `field 'article.subtitle' renamed to 'summary'`, and the migration is generated without `--allow-destructive`: it renames the column `subtitle` to `summary`, which keeps its values, and what is named after it.

- The indexes of the column take the new name (`ix_cms_article_summary`, `ux_cms_article_summary`). An index whose filter names the column, which a `[Unique]` index on a nullable column has, is dropped and made again, since it holds no data. A JSON column's check constraint is dropped and added under the new name.
- A localizable field's column is renamed in the `_i18n` table.
- A single component's columns follow both its field and the fields inside it: `meta` renamed to `seo` and the component's `metaTitle` to `pageTitle` turn `meta_meta_title` into `seo_page_title`.
- `cms_reference` keeps the references of a relation or media field under its path, and those that a rich text, blocks or repeated component field holds under that field's path. The migration moves them to the new path for the type, as `UPDATE cms_reference SET field = 'author' WHERE source_type = 'article' AND field = 'writer'`, and its `Down` moves them back.

A field of a block, or of a component that is repeated or sits in a block, keeps its values under its name in the JSON of the field that holds it, which a migration does not rewrite. Such a rename is refused, with the field named:

```text
FCMS3327: the migration loses data: field 'block hero.heading' renamed to 'title', whose values are kept in JSON under 'heading', which the migration does not rename; nothing was written. Pass --allow-destructive to generate it.
```

The versions in `cms_version` keep the values of a renamed field under its former name, and reading, diffing or restoring a version finds them there: a field missing under its name is read under each of its former names in order, at the top level and in a single component. A field kept in JSON keeps its former name in a version as in the entry. A role whose grant allows a list of fields still names the former one, so the renamed field drops out of that list until the role is changed.

A former name must not be the name of another field of the type, component or block: the migration would leave the values under that field, while a version read would move them to the renamed one. Nor may two fields list the same former name, since a version would give its values to the first of them declared. Schema validation refuses each, and a swap of two names, with `FCMS1219`:

```text
FCMS1219: former name 'subtitle' of article.summary is the name of field article.subtitle; a former name must not be the name of another field of collection 'article'
FCMS1219: former name 'subtitle' of article.teaser is also a former name of article.summary; a former name must belong to one field of collection 'article'
```

A model snapshot generated before the snapshot carried the schema cannot be compared, so the next migration is refused with `FCMS3328` until `--allow-destructive` is given once.

`fluentcms migrations remove` deletes the newest content migration and writes the snapshot back as the migration before it left it. It first asks the host, with `fluentcms migrations list`, whether its database has the migration, and refuses with `FCMS3314` when it has: add a migration that undoes it instead. `--force` removes the files without asking, and leaves the database as it is.

The migrations are for the provider the factory names, and they carry its column types. Startup and `MigrationRunner.MigrateAsync` refuse a content or plugin set scaffolded for another provider with `FCMS1306`, before anything is applied:

```text
FCMS1306: stream content was scaffolded for SQLite; this host runs PostgreSQL, and a migration set applies only to the provider it was scaffolded for
```

Moving an existing database to another provider is not supported. For another provider, scaffold a new content set with a factory for that provider and start from a new database. Schema sync skips the content stream, so a host can sync on SQLite in Development while its content migrations are for its server provider.

## Settings

| Setting | Values | Default |
| --- | --- | --- |
| `FluentCms:Database:MigrateOnStartup` | `true`, `false` | `true` on SQLite, `false` otherwise |
| `FluentCms:Database:SchemaSync` | `Auto`, `Off` | `Auto` in Development on SQLite, `Off` otherwise |

`Auto` anywhere other than Development on SQLite logs a warning and acts as `Off`, unless the host calls `cms.AllowSchemaSyncOutsideDevelopment()` inside `AddFluentCms`: then the default is `Auto` on SQLite in every environment, and `Off` still turns it off. It is for a host whose types have no compiled migrations, such as the [Docker image](docker.md) with a schema file; it cannot be set from configuration, a provider other than SQLite refuses it with `FCMS3154`, and the startup report lists it as `schema-sync-outside-development`. An invalid value stops startup with `FCMS1304`.

With `MigrateOnStartup` set to `false`, startup changes nothing in the database, including schema sync. Apply what is pending with `fluentcms migrate`, below, or start one instance with `MigrateOnStartup` set to `true`.

## Applying migrations

The commands below run inside the host, so they use its configuration, its provider and its plugins. In the project directory, the tool builds the project and starts it with `fluentcms <command>`; `--project` names another directory, `--no-build` runs the last build, `--assembly` names a built host and `--environment` the environment it runs in. The host must call the command entry point in `Program.cs` after `MapFluentCmsOpenApi`, so that `openapi document`, which `fluentcms generate openapi` runs in a project, sees the API, and before `MapFluentCmsAdmin`, which checks the admin's files that a build run outside Development does not have, and `Run()`:

```csharp
var app = builder.Build();
app.UseFluentCms();
app.MapFluentCms();
app.MapFluentCmsOpenApi();
if (await app.RunFluentCmsCommandAsync(args) is { } exitCode)
{
    return exitCode;
}

app.MapFluentCmsAdmin(); // with the admin, from FluentCMS.Admin.Hosting
await app.RunAsync();
return 0;
```

A command runs before any hosted service starts, so nothing migrates on start, listens, runs jobs or seeds, and the process ends with the command's exit code: 0, 1 for a failure, 2 for bad usage. A host started with `fluentcms` arguments that does not call the entry point stops before it changes anything, with `FCMS3301` and the line to add. A built host runs the same commands without the tool, as `dotnet MyHost.dll fluentcms migrate`, which is how the [Docker image](docker.md#migrate-before-the-host-starts) runs them in an init container.

| Command | Does |
| --- | --- |
| `fluentcms migrate` | Applies the pending migrations of every stream in the order system, plugins, content, lists them under their stream, and records the schema in the schema history when the host has content migrations; for one without, `fluentcms schema apply` records it. Instances that migrate one database at once apply each migration once; on SQL Server, a run that waits while another turns `READ_COMMITTED_SNAPSHOT` on is disconnected and succeeds when run again ([ADR 0005](decisions/0005-sql-server-read-committed-snapshot.md)). |
| `fluentcms migrate --check` | Lists the pending migrations of every stream and exits with 1 when any is pending (`FCMS3303`), and with 0 when none is. |
| `fluentcms migrations list [--json]` | Every stream with its applied and pending migrations. |
| `fluentcms migrations script [--stream <name>] [--from <id>] [--to <id>] [--idempotent] [--output <file>]` | The SQL of the host's provider, for a database that only an administrator may change. Without `--stream`, every stream in order; `--from` and `--to` need `--stream`, and `0` is before the first migration. `--idempotent` checks each migration against the history, on PostgreSQL and SQL Server only (`FCMS3306` on SQLite). It opens no database, and records no schema history, which the next `fluentcms migrate` or a start with `MigrateOnStartup` does for a host with content migrations. |
| `fluentcms schema snapshot [--output <file>]` | The canonical snapshot of the host's schema, whose SHA-256 is the schema hash. |
| `fluentcms schema validate [--schema <file>]` | Builds the host's schema, or a schema file, and prints every `FCMS12xx` error; exits with 1 when there is one (`FCMS3320`). A schema file is checked by the tool without a host, with core's field types, unless `--project` or `--assembly` is given. |
| `fluentcms schema diff --applied \| --schema <file> [--json]` | What differs from the schema in the newest row of the schema history, or from a schema file, to the host's schema, and from the history to a file with both. Destructive changes are marked and possible renames suggested; exits with 1 when anything differs (`FCMS3322`), so CI can gate a deploy. |
| `fluentcms schema apply [--script [--output <file>]] [--dry-run] [--allow-destructive]` | For a host whose types are data and so have no content migrations, such as the [Docker image](docker.md#apply-a-schema-file) with a schema file: compares the schema with the content tables, applies the difference in one transaction (on SQLite, committed in parts around a table rebuild) and records the schema in the schema history, on every provider. A renamed field with `formerNames` keeps its values and its references, as in a content migration, and a rename whose values are kept in JSON counts as lost; a change that loses data is refused (`FCMS3337`) unless `--allow-destructive` is given. The tables of a plugin the host does not add, whose history table the database has, are left alone and listed, and so is a content text column whose collation is not the model's (`C` on PostgreSQL, `Latin1_General_100_BIN2` on SQL Server), such as one of a table made before `1.0.0-preview.2` on PostgreSQL: its sort follows the collation it has until it is altered by hand. An index of expressions made by hand on a content table is left alone too, but on SQLite a run that rebuilds the table, which `--script` shows as `CREATE TABLE "ef_temp_..."`, makes it again from the model, so the index is lost: make it again after the run. `--dry-run` prints the operations, and `--script` writes their SQL, applying nothing. It refuses a host with content migrations (`FCMS3335`) and runs after `fluentcms migrate` (`FCMS3336`). |
| `fluentcms doctor [--json]` | The startup report without starting the host: providers, plugins, assemblies, pending migrations, schema drift and insecure defaults. Exits with 1 when the host would not start (`FCMS3325`) or a migration is pending (`FCMS3303`). |

`schema snapshot`, `schema diff` and `doctor` also take `--url <url>` with a management API key in `--token` or `FLUENTCMS_TOKEN`: the snapshot and the diagnostics of a running instance, and the diff from that instance to the host's schema, or to a schema file with `--schema`. The key needs `schema.read` for the schema and `system.read` for `doctor`.

The tool sends the host's console logs to standard error, so that standard output holds only what the command writes. Neither `migrate` nor the other commands need `MigrateOnStartup`.

### The migrations lock on SQLite

EF Core holds a lock while it applies migrations, and on SQLite that lock is a row in the table `__EFMigrationsLock`, which EF deletes when it is done. A process killed while it applies migrations leaves the row behind ([#3177](https://github.com/fluentcms/FluentCMS/issues/3177)). A start with `MigrateOnStartup` and `fluentcms migrate` take the lock only for a stream that has a pending migration, so a start with nothing pending is not held up by the row. One that has something to apply waits for the row to go. After 30 seconds it logs a warning once (event id 9305) that names the stream and the time the row was written, and then looks every 5 seconds. After 15 minutes it fails with a `TimeoutException` that says the same, and nothing of that stream is applied. A start stops there, and `fluentcms migrate` exits with 1 and `FCMS3302`:

```text
FCMS3302: 'fluentcms migrate' failed: TimeoutException: EF Core's migrations lock, the row of __EFMigrationsLock written at 2026-11-15 10:00:00+00:00, was not released within 15 minutes, so the system stream was not migrated; ...
```

A healthy holder is another host's start or a `fluentcms migrate` applying migrations to the same database, and the row goes when it is done. The time in the row is when the lock was taken, and nothing renews it, so an old time does not show that the holder stopped. The row is never cleared on its own, because a migration that rebuilds large tables can take long. Check that no other host and no `fluentcms migrate` runs on the database file, then delete the row and start again ([in a container](docker.md#a-migrations-lock-left-behind)):

```sql
DELETE FROM "__EFMigrationsLock";
```

A migration that only adds tables, columns or indexes runs in one transaction, so a process killed inside it left nothing of it behind. A migration that rebuilds a table on SQLite, such as one that drops or changes a column, commits around the rebuild, and EF writes the migration's history row last. A process killed inside such a migration can leave it partly applied. Then the next run fails on a table or column that already exists, such as `duplicate column name`, or leaves a table named `ef_temp_...`. Restore the backup taken before the upgrade ([backups](backups.md)) and run again.

One gap remains. Two processes that both read that no row is there before either takes the lock leave the second one waiting inside EF. That wait logs no warning and has no bound, and if the first is killed, the second waits as it did before this check.

Schema sync at a start, with `SchemaSync` set to `Auto`, runs after the streams are applied and changes the content tables under the `fluentcms:schema-sync` lock of [schema sync](#schema-sync), not under this one, so a start beside it waits for that lock only when it has changes of its own to apply.

### The migrations lock on SQL Server and PostgreSQL

On SQL Server and PostgreSQL the lock ends with the database session that holds it, so a process that stops releases it and nothing is left behind. A start with `MigrateOnStartup` or a `fluentcms migrate` takes the lock before it checks the database against the [baselines](system-migrations.md) and reads what is pending, since those reads would otherwise wait behind what a running migration locks ([#3528](https://github.com/fluentcms/FluentCMS/issues/3528)). It so waits while another process applies migrations, such as a second init container or a host started beside a `fluentcms migrate`, also when it then finds nothing to apply. No command timeout ends the wait, apart from the cases listed below ([#3192](https://github.com/fluentcms/FluentCMS/issues/3192)), and it has the bounds of a wait on SQLite. After 30 seconds it logs a warning once (event id 9305) that names the lock and the stream it waits to apply, which is `system` for the wait before the checks. After 15 minutes it fails with a `TimeoutException` that names the lock and says that another process is applying migrations. On PostgreSQL a run waits once, before its checks. On SQL Server it can wait before its checks and again before each stream, and each of those waits logs its own warning and has its own 15 minutes, so a run that finds the lock taken again and again can wait longer than 15 minutes in all ([#3553](https://github.com/fluentcms/FluentCMS/issues/3553)). Where it waited before the checks, the error says that the run migrated no stream. Where it waited between two streams, which only SQL Server does, it names the stream that was not migrated, and those before it stay applied. A start stops there, and `fluentcms migrate` exits with 1 and `FCMS3302`:

```text
FCMS3302: 'fluentcms migrate' failed: TimeoutException: EF Core's migrations lock, the application lock __EFMigrationsLock that another session holds, was not released within 15 minutes, so this run migrated no stream; another process is applying migrations: ...
```

- On SQL Server the lock is EF's application lock `__EFMigrationsLock`. A run takes it around its checks, releases it, and takes it again for each stream, before it reads what that stream has pending.
- On PostgreSQL it is FluentCMS's lock of the whole run, an advisory lock of the session keyed by `hashtext(current_database() || ':fluentcms:migrations')`, which a run holds from before its checks until it has applied its last stream. The error calls it the migrations lock of FluentCMS.

The reads that follow the last stream, the check of the content tables at a start and the comparison after which `fluentcms migrate` records the schema history, run after the lock is released. Hosts of one version have then applied every stream, so these reads stay outside the lock rather than keep every other host waiting longer at a start. Only a host of an older version beside a newer one that migrates can meet the newer one's migration there, and its reads then wait on the command timeout, so apply the migrations of a new version from one `fluentcms migrate` before its hosts start.

To find the session that holds the lock, run the query of the provider in the FluentCMS database. It leaves out the sessions that wait for the lock, the same lock of other databases and every other lock.

On SQL Server, as a login that may read the server's state (`VIEW SERVER STATE`, or `VIEW SERVER PERFORMANCE STATE` from SQL Server 2022). On Azure SQL Database the user needs `VIEW DATABASE STATE` on the database, and on the Basic, S0 and S1 service objectives and in an elastic pool the server admin or a member of the server role `##MS_ServerStateReader##`:

```sql
SELECT l.request_session_id, s.login_name, s.host_name, s.program_name, s.status
FROM sys.dm_tran_locks AS l
JOIN sys.dm_exec_sessions AS s ON s.session_id = l.request_session_id
WHERE l.resource_type = 'APPLICATION'
  AND l.request_status = 'GRANT'
  AND l.resource_database_id = DB_ID()
  AND CHARINDEX('0:[__EFMigrationsLock]:', l.resource_description) = 1;
```

On PostgreSQL, where another role's `state` and `query` show only to a member of `pg_read_all_stats`:

```sql
SELECT l.pid, a.usename, a.application_name, a.client_addr, a.state, a.query
FROM pg_locks AS l
JOIN pg_stat_activity AS a ON a.pid = l.pid
WHERE l.locktype = 'advisory'
  AND l.granted
  AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
  AND l.objsubid = 1
  AND ((l.classid::bigint << 32) | l.objid::bigint) = hashtext(current_database() || ':fluentcms:migrations');
```

The command timeout, 30 seconds by default, still ends these waits:

- A start without `MigrateOnStartup`, `fluentcms migrate --check`, `migrations list` and `doctor` take no lock, so their reads wait behind a running migration only as long as a command may run. Run them after the migration.
- On PostgreSQL, a migration applied by something other than FluentCMS, such as `dotnet ef`, an EF bundle or a script, does not take the lock of FluentCMS, so a run meets that migration's own locks. On SQL Server `dotnet ef` and a bundle take the same lock and are waited for; a script takes none.
- On SQL Server, a run that found no database leaves creating it and taking the lock to EF, whose wait for a second such run has the command timeout.
- `fluentcms schema apply` changes tables under a lock of its own (`fluentcms:schema-sync`), so a run does not wait for it and meets its changes as it does those of a script. Schema sync at a start, with `SchemaSync` set to `Auto`, changes tables under that lock too, but only on SQLite, so a run here does not meet it.

A run holds the lock on a connection beside the one it reads with, during its checks and, on PostgreSQL, until its last stream, so the connection pool must allow two.

A release of the lock that fails is logged as a warning (event id 9307) and leaves the outcome of the run as it was. The connection is then closed rather than pooled, which ends the lock with its session.

A run that waited applies only what the other left pending. After the error, run again once the other process has finished; the lock needs no clearing. A migration that runs longer than 15 minutes makes the processes that wait for it fail, so apply such a migration from one `fluentcms migrate` before the hosts start.

## Removing the character U+0000 from stored entries

From 1.5.0 an entry cannot be saved or published with the character U+0000 in a text, which SQLite and SQL Server stored before and PostgreSQL cannot hold ([1.5.0](releases/1.5.0.md)). A client that may read and write the field sends the text again without it. No client reads or writes a field marked `Hidden`, so there, or for many entries, a hook of the host removes it on the next save or publish:

```csharp
using FluentCMS.Content;
using FluentCMS.Hooks;

public sealed class NullCharacters : IBeforeValidateHook<ContentDocument>
{
    public ValueTask BeforeValidateAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
    {
        foreach (var (name, value) in context.Entry.ToList())
        {
            if (value is string text && text.Contains('\0'))
            {
                context.Entry[name] = text.Replace("\0", "");
            }
        }

        return ValueTask.CompletedTask;
    }
}
```

Register it with `builder.Services.AddSingleton<IBeforeValidateHook<ContentDocument>, NullCharacters>()`, then publish each such entry, in each locale of a localized type, as a user who may write every field: a hook may not change a field that the user may not write, unless it is `Hidden` or `ReadOnly`. The hook looks at the text fields of the entry itself; a text inside a component, a block, rich text or a json field is changed in the value of that field. It also removes the character from new texts, which are refused without it, so take it out when the entries are repaired.

## Startup validation

With `MigrateOnStartup` set to `false`, startup stops with `FCMS1305` if the system or a plugin stream has a pending migration, which is what an upgrade to a new FluentCMS version can bring. A database that lacks a part of what it has applied stops it before that, with `FCMS1308` or `FCMS1309` ([system migrations](system-migrations.md#the-baseline)):

```text
FCMS1305: stream system has not applied 20270101000000_AddSites; run 'fluentcms migrate' to apply the pending migrations, or set FluentCms:Database:MigrateOnStartup to true
```

Unless schema sync ran, startup then compares the content model with the database and stops with `FCMS1301` if a table or column is missing:

```text
FCMS1301: table cms_article is missing column subtitle; run 'fluentcms migrations add AddSubtitle'
```

If a content migration exists but is not applied, it asks to run `fluentcms migrate` instead, with the startup option as the alternative. A host with no content migration at all is asked to run `fluentcms schema apply` first, since its types may be data, with `migrations add` as the alternative. It checks tables and columns only, not indexes or column types.

## Schema sync

With `Auto`, startup skips the content stream and applies additive changes by comparing the model with the database, so a new field needs no migration while you develop. `MigrationRunner.SyncContentSchemaAsync` does the same on a running host for a schema you pass it.

| Change | Result |
| --- | --- |
| New table, new index | Applied |
| New nullable column, or a `NOT NULL` column with a default such as a list | Applied |
| New `NOT NULL` column with no default, such as a required text, `slug` or `richText` field | Reported |
| Check constraint of a new JSON column | Reported, because SQLite adds one only by rebuilding the table |
| Dropped table, column or index; changed column type, nullability or index | Reported |

Reported changes are logged as warnings and never applied. To get them, recreate the development database. Instances that start together on one database apply each change once: an instance with something to apply takes the `fluentcms:schema-sync` lock and compares again before it applies. It waits up to 15 minutes for the lock and then fails to start with an error that names it. Check the `owner` and `lease_until` of the lock's row in `cms_lock`: a `lease_until` that keeps moving means its holder is still working, and one that stands still ahead of the instance's clock means its holder stopped and the clocks of the instances are not in step. On SQLite, one that stands still behind the clock can also mean that its holder is working inside a long write transaction, which keeps it from renewing until the transaction ends. When the log has event 9166 for the lock, it can also mean that the database was busy: another connection kept SQLite's one writer to the end of the wait, and the row may be free. Once no instance is running, set the row's `owner` to null. A table under a plugin's prefix (`cms_{plugin}_`) belongs to that plugin's stream, so schema sync never reports it as a dropped table. That holds for a plugin the host no longer adds too, while the database has the plugin's history table `cms_{plugin}__migrations`. For a host without content migrations, schema sync records the schema history only when it applied every change and the history counts none as lost, such as a removed type or a field renamed whose values are kept in JSON; such a change keeps the newest row for `fluentcms schema apply`. A host with content migrations records after every sync that left nothing undone, as before.

A database that schema sync has changed has no content history, so the first migration of the content stream will not apply to it. Switch to `Off` on a new database.
