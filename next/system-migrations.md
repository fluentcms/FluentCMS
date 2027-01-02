# System migrations

`SystemDbContext` is the model of the system tables: what `SystemModelBuilder` maps, with no content tables and with the history table `cms__migrations`. Each data provider package holds the migrations of that model for its database, in its `Migrations` folder.

## The baseline

The first migration of each provider's set is the baseline, `Initial`, scaffolded from the model of the first preview ([#3052](https://github.com/fluentcms/FluentCMS/issues/3052)). It replaced the twenty migrations (twenty-one on SQL Server) that the build had made up to then, none of which was published, and so does `Initial` in each plugin's stream ([plugin migrations](plugin-migrations.md)).

The previews of 1.0.0 made no promise to upgrade a database: a later preview could need a new one. The baselines shipped in 1.0.0 and are never edited, and from 1.0.0 a change of the model is a migration of its own ("Adding a migration", below). A database made by the migrations from before the baseline is refused at start and by `fluentcms migrate`, before anything is applied, with `FCMS1307`, and `fluentcms doctor` names it among the reasons the host would not start. The check reads the history of the system stream and of each plugin stream, and refuses one that holds migrations but not the stream's first:

```text
FCMS1307: stream system has applied 20261102151133_InitialSystem but not its baseline 20261113071031_Initial; nothing was applied: the database was made by the migrations from before the baseline, which a preview does not upgrade, so recreate it (on SQLite, delete its file) and apply the migrations again
```

Until 1.0.0 a change of the model went into the baseline itself, so a database made by an earlier build of `Initial` has it in its history, has nothing pending and lacks what was added since. Such a database is refused the same way, at start, by `fluentcms migrate` and by `fluentcms doctor`, when a system or plugin stream whose history holds its baseline lacks a table of its model, or a column of one it has, which it names as `table.column`, such as `cms_version.author_kind`. The columns of `cms_schema_history` are left out, since a history that cannot be read or written is logged and the start goes on. The catalog is read after the histories, so a database that another process is creating at that moment is not taken for one ([#3528](https://github.com/fluentcms/FluentCMS/issues/3528)):

```text
FCMS1308: stream system has applied its baseline 20261113071031_Initial but lacks cms_default_grant; nothing was applied: if what is missing was removed after the baseline had run, restore the database from a backup made before the removal, and do not delete it, since the content in its other tables is still there; only if the database was made by an earlier build of the baseline, such as that of a preview of 1.0.0, which does not upgrade, recreate it (on SQLite, delete its file) and apply the migrations again
```

The message names two causes, since neither the history nor the schema history proves which build applied a baseline ([#4344](https://github.com/fluentcms/FluentCMS/issues/4344)). A database that 1.0.0 or later made had the whole baseline, so something removed what is missing: [restore a backup](backups.md) made before that. Recreate only a database that a preview made.

The check runs before anything is applied, also when migrations are pending ([#4348](https://github.com/fluentcms/FluentCMS/issues/4348)), so a database of `1.0.0-preview.2` is refused by a later version before that version's migrations touch it. A stream with nothing pending is compared with its current model. A stream with pending migrations is refused only when it is sure that something is lost, which takes all three of these:

- The target model of the last applied migration, the one in that migration's designer file, has it.
- The operations of the applied migrations, replayed in order, leave it. After two branches are merged, a target model may still have what a migration of the other branch dropped or renamed.
- No operation of a pending migration makes it. One that drops or renames it first does not count, since it would fail.

Otherwise the pending migrations are applied, or fail on what is missing, and the stream is checked once nothing is pending. That is also what happens when one of these leaves the check without an answer:

- A migration after the baseline, applied or pending, runs SQL written by hand (`migrationBuilder.Sql`) or holds an operation the check does not know, such as one of another package. It can have removed what is missing, or can still make it. When something seems to be missing, the stream, the migration and the operation are logged (event id 9309, information). SQL in the baseline does not matter, since the target model of every later migration starts from the baseline's.
- A pending migration drops or renames a missing index without naming its table, and another table has an index of that name, as two schemas on PostgreSQL can. Which one it means is not known. This is logged with event id 9309 too ([#4389](https://github.com/fluentcms/FluentCMS/issues/4389)).
- A pending migration commits a part of its work before it is recorded, as one that rebuilds a table on SQLite does. When such a run was stopped halfway, an index can be missing that the migration makes when it runs again. This is logged with event id 9309 too.
- The last applied migration has no target model, because it was written by hand without a designer file. Every migration that `dotnet ef` scaffolds has one.
- The build does not have a migration that the history holds.
- The check itself fails, for example on a migration that takes its SQL from a file that is not there (event id 9308, warning).

A start that does not migrate and `fluentcms doctor` take no lock for the check, and on SQLite a run that migrates takes none either, since EF Core's lock there is a row that EF takes itself for each stream. So another process can apply a migration while the check reads. Before a database is refused, the histories are therefore read again, and when one has moved on, the check runs again. On SQLite the rebuild of a table also commits before it makes the indexes of the table again, which a host of an older version, with nothing pending of its own, can see. When the row of `__EFMigrationsLock` is there while something is missing, the check waits for it to go and looks again (event id 9310, information), for up to 30 seconds ([#4349](https://github.com/fluentcms/FluentCMS/issues/4349)). `fluentcms doctor` says on standard error that it waits. Two limits remain: a rebuild that takes longer than that can still have the older host refused, which then starts once the migration has ended, and a row that a stopped process left behind delays a refusal by those 30 seconds.

The same check compares the indexes of the model, by name, on the tables the database has ([#3407](https://github.com/fluentcms/FluentCMS/issues/3407)). A missing unique index would let in rows the model refuses, so it is refused too, with `FCMS1308` or `FCMS1309` (below), named as `index ux_...`, with `on` and its table where another table has an index of that name too, which SQL Server allows, or where a plugin keeps the table [in another schema](plugin-migrations.md#a-table-in-another-schema). Any other missing index, such as `ix_cms_job_status_completed` on a database made by `1.0.0-preview.1`, only makes the lists and prunes it serves read more rows: the host starts and logs a warning (event id 9306) that names the stream, the migration that made the indexes and the indexes. The database is whole, so do not recreate it. No command makes the indexes again, since an applied migration does not run again, but the warning ends with the `CREATE INDEX` statement of each: run them on the database, as the database user of the host. They name a schema only where the model does, and no model of FluentCMS does, so they find the table through the default schema of the user on SQL Server and the `search_path` on PostgreSQL. Where the connection string of the host sets `Search Path`, set the same in the session. They come from the model, so they are right also for an index that a later migration renamed, or whose table or column one renamed, which the output of `fluentcms migrations script` can make under the old name only, as it does on PostgreSQL and SQL Server ([#4349](https://github.com/fluentcms/FluentCMS/issues/4349)). On SQL Server run them with `sqlcmd -I`: without `-I`, `sqlcmd` has `QUOTED_IDENTIFIER` off, and an index with a filter (`WHERE`) then fails with error 1934. In place of a statement that could not be generated, the message names the index and its table: make the index as the migration that made it does ([#4373](https://github.com/fluentcms/FluentCMS/issues/4373)). A stream with pending migrations is not checked for these indexes until they are applied, with one exception, below.

An operator may have dropped an index that is not unique on purpose, so its absence alone refuses no database. A pending migration that drops or renames the index fails without it, though, so then the database is refused before anything is applied, with `FCMS1309`, under the same conditions as for a table ([#4349](https://github.com/fluentcms/FluentCMS/issues/4349)). Nothing of the content is lost, so do not restore a backup: run the `CREATE INDEX` statement that ends the message, as above, and apply the migrations. This statement comes from the target model of the last applied migration. After two branches are merged, that model can have a column of the index by the name it had before a migration of the other branch renamed it, and the message then gives no statement and says so: make the index on the column as it is named now ([#4373](https://github.com/fluentcms/FluentCMS/issues/4373)). Only a migration that names the index counts. On SQL Server a migration that changes the type of a column also drops and makes the indexes of that column, which the check does not see, and it still fails with the error of the database when one of them is missing.

The baseline carries what the model cannot say and the scaffold therefore does not write: on SQL Server its first step turns `READ_COMMITTED_SNAPSHOT` on, outside a transaction ([ADR 0005](decisions/0005-sql-server-read-committed-snapshot.md)), so that a user without `ALTER` on the database stops it before anything is created. Because that step runs outside the transaction of the others, EF logs `NonTransactionalMigrationOperationWarning` once when it applies `Initial` on SQL Server; the warning is expected. It leaves out what the chain left only because it upgraded databases that had rows: the default of `cms_role.require_two_factor`, a column it added to a table with rows, and the raised stamp of the Author role, whose seeded grants it changed. EF writes every column on insert, and a new database caches no grant. `BaselineTests` in `tests/FluentCMS.Data.Tests/Migrations` compares a database built by the baseline with one built by the SQL of the old chain, which the test project keeps as test data in `Migrations/BeforeBaseline`, on the provider of the run. It leaves out of the comparison the tables added to the baseline since the squash, such as `cms_default_grant` ([#3103](https://github.com/fluentcms/FluentCMS/issues/3103)), after checking that the baseline makes them, and the columns added to a table it already had, such as `cms_version.author_kind` and `author_name` ([#3097](https://github.com/fluentcms/FluentCMS/issues/3097)).

## A table removed after its migration

The check behind `FCMS1308` tells one case apart ([#4335](https://github.com/fluentcms/FluentCMS/issues/4335)). When a migration after the baseline made what is missing, or a baseline scaffolded after the previews, such as that of the workflows plugin, the database is not one of a preview: something removed the table, column or unique index after the migration had run. One cause is `fluentcms schema apply --allow-destructive` of 1.4.0 on a database that has the migrations of 1.5.0, since it takes the new tables for those of removed types. Such a database is refused with `FCMS1309`, in the same places, and the message names each migration and what is gone of it:

```text
FCMS1309: stream system has applied 20261230225558_AddSchemaSource but lacks cms__schema_source; nothing was applied: what is missing was removed after the migration that made it had run, and an applied migration does not run again, so restore the database from a backup made before the removal
```

Do not delete this database: the content in its other tables is still there. [Restore a backup](backups.md) made before the removal. A backup from before the upgrade works too, since its migrations are then pending and `fluentcms migrate` applies them.

When a baseline of the previews lacks something as well, the message names both, says that at least part of what is missing was removed, and has the code `FCMS1309`. A migration written by hand without a target model does not say what it made, so for a plugin that has such migrations the message can name more than one, and then says that what is missing was `made by one of these migrations`. A plugin in development whose baseline or latest migration was edited after it ran on the database gets `FCMS1309` too, although nothing was removed: recreate the development database, or add a migration instead of editing the one that ran. So does a plugin whose model changed with no migration added: no migration made what is missing, and the message names the baseline, with `FCMS1308` when the id of the baseline is from before 12 December 2026. Add the migration.

## A data provider of your own

`IDataProvider` and its `IDatabaseSchemaReader` are public, so a data provider can be written outside this repository. What the check above finds then depends on its reader, which reads the schema of the connection:

- **A reader of your own** has its tables checked where the model names no schema. A table that a plugin gives a schema is left out of the check, also where that is the schema of the connection, which 1.4.0 did check. So nothing is refused wrongly, and a table of a plugin that was removed there is not noticed.
- **`InformationSchemaReader`** also checks the tables in a schema that the model names, when the query of the indexes you give it finds the current schema by the same expression as the one you give it for that. Do not use it so with an EF Core provider that leaves schemas out, as SQLite's does: the check would look in a schema that was never made, and refuse the second start. Write a reader of your own there.

## Adding a migration

Do this in the pull request that changes `SystemModelBuilder`, such as one that adds `cms_site` or `cms_job`. Until 1.0.0 such a change went into each provider's `Initial`; from 1.0.0 `Initial` has shipped and a change is a migration of its own. You need the `dotnet-ef` tool (`dotnet tool install --global dotnet-ef`). No database is needed, because the design-time factory in each package never connects.

1. Map the table in `SystemModelBuilder`.

2. Scaffold the migration once per provider, with the same name. `dotnet ef` starts a fresh context each time, which matters: scaffolding on a context that has already called `HasPendingModelChanges()` silently emits `CreateTable` for every table.

   ```bash
   dotnet ef migrations add AddSites --project src/FluentCMS.Data.Sqlite --context SystemDbContext --output-dir Migrations
   ```

   ```bash
   dotnet ef migrations add AddSites --project src/FluentCMS.Data.PostgreSql --context SystemDbContext --output-dir Migrations
   ```

   ```bash
   dotnet ef migrations add AddSites --project src/FluentCMS.Data.SqlServer --context SystemDbContext --output-dir Migrations
   ```

3. Add `// <auto-generated />` as the first line of each new migration file. EF marks only the designer and snapshot files, and the composite index columns in the migration file otherwise fail the build with CA1861.

4. Run `dotnet test --project tests/FluentCMS.Data.Tests -c Release`. The tests fail if a provider's snapshot no longer matches the model, so a skipped provider is caught.

A migration that changes the grants of a seeded role also raises `permissions_version` of that role, with `migrationBuilder.Sql` and relative to its current value, because the seed cannot say what a live role has reached and the evaluator's cache is keyed on the stamp. Add the statement to the scaffolded `Up` and `Down`.

Do not edit a migration that has shipped. Every data test database on PostgreSQL and SQL Server is built by these migrations, so CI applies them on PostgreSQL 15 and SQL Server 2019 and 2025 ([#2711](https://github.com/fluentcms/FluentCMS/issues/2711)).

## Applying them

A host applies the system stream first, then the plugins' streams and its content stream: at start when `FluentCms:Database:MigrateOnStartup` is true (the default on SQLite), or with `fluentcms migrate`, which an upgrade to a new FluentCMS version needs on PostgreSQL and SQL Server, where startup otherwise stops with `FCMS1305`. `fluentcms migrations script --stream system --idempotent` writes the SQL of these migrations for a database that only an administrator may change ([content migrations](content-migrations.md#applying-migrations)).
