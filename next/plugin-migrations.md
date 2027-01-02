# Plugin migrations

A plugin with tables has a migration stream of its own: the migrations in its assembly that name `PluginDbContext<TPlugin>` in `[DbContext]`, with the history table `cms_{plugin}__migrations` ([ADR 0003](decisions/0003-plugin-contribution-contracts.md)).

## The baseline

The first migration of each set of the first-party plugins (media, webhooks, MCP, multi-site, AI assist and search) is the baseline, `Initial`, scaffolded from the plugin's model of the first preview, as the system stream's is ([system migrations](system-migrations.md#the-baseline), [#3052](https://github.com/fluentcms/FluentCMS/issues/3052)). It replaced the nine migrations of those plugins, none of which was published. The previews of 1.0.0 made no promise to upgrade a database; the baselines shipped in 1.0.0, and from it a change of a plugin's model is a migration of its own in each set. A host refuses, with `FCMS1307` at start and in `fluentcms migrate`, a plugin stream whose history holds migrations but not the first of its set, which is also what a plugin that replaces its migrations with a new first one gets for every database of the old ones. The search baseline keeps the SQL written by hand that its first migration had (below), and the webhooks baseline leaves out the default that the chain gave `cms_webhooks_delivery.manual` when it added the column to a table with rows.

## A set per provider

A migration set applies only to the provider it was scaffolded for, because it carries that provider's store types. So one plugin assembly holds a set per provider, each in a namespace that ends in the provider's set name:

| Provider | Set name | Folder | Snapshot |
| --- | --- | --- | --- |
| SQLite | `Sqlite` | `Migrations/Sqlite` | `SqliteModelSnapshot` |
| PostgreSQL | `PostgreSql` | `Migrations/PostgreSql` | `PostgreSqlModelSnapshot` |
| SQL Server | `SqlServer` | `Migrations/SqlServer` | `SqlServerModelSnapshot` |

Each data provider's `ConfigurePluginMigrations` calls `UsePluginMigrationSet` with its set name, and the plugin's context then sees only the migrations and the snapshot in that namespace. The host, the foreign-set check and `dotnet ef` all read the migrations through it. The sets share migration names and steps; their ids differ by the time each was scaffolded. The history table keeps the ids only, so a database never needs to know which namespace a migration came from.

EF finds a context's migrations by the context type, which every provider's set shares here. EF supports several providers with a migrations assembly or a context type per provider, but a plugin is one assembly with one context type, `PluginDbContext<TPlugin>`. The plugin's context therefore replaces EF's `IMigrationsAssembly` with one that keeps a single namespace. `dotnet ef migrations add --output-dir Migrations/PostgreSql` writes that namespace, so scaffolding needs nothing more than the provider argument below.

An assembly with no set under any of these names holds one set, as every plugin did before [#2711](https://github.com/fluentcms/FluentCMS/issues/2711). Every provider takes it. A host on another provider than the one it was scaffolded for stops at startup with `FCMS1306`, before anything is applied, and the message names the set the plugin lacks:

```text
FCMS1306: stream acme was scaffolded for SQLite and has no set in a namespace ending in .PostgreSql; this host runs PostgreSQL, and a migration set applies only to the provider it was scaffolded for
```

Once an assembly has a set under any provider's name, a migration outside those namespaces belongs to no set and never runs, so a migration that every provider needs goes into each set. A plugin that has sets per provider but none for the host's provider, or a set with a snapshot and no migration, stops with `stream acme has no set in a namespace ending in .SqlServer`. A set in a provider's namespace that was scaffolded for another provider is still refused, as `stream acme was scaffolded for SQLite`. A hand-written migration with no target model names no provider and is never refused. Moving an existing database to another provider is not supported.

The PostgreSQL and SQL Server sets call their provider's model builder extensions, such as `UseIdentityByDefaultColumns`. The plugin references `Npgsql.EntityFrameworkCore.PostgreSQL` and `Microsoft.EntityFrameworkCore.SqlServer` with `PrivateAssets="all"`, so it compiles them while its package depends on neither provider. A host loads a set, and the provider assembly it calls, only when it runs on that provider. The plugin also references `System.Security.Cryptography.Pkcs` the same way, as `FluentCMS.Data.SqlServer` does, because `Microsoft.Data.SqlClient` brings a vulnerable version.

On SQL Server, the set is the `nvarchar(max)` form that core's system migrations use, on 2019 and 2025 alike: the webhooks and media plugins keep their JSON in text columns.

## The design-time factory

`PluginDbContext<TPlugin>` is generic, and a plugin references neither Core nor a data provider, so `dotnet ef` cannot build the context from the plugin's project. A startup project that references the plugin and the three providers holds a design-time factory for the closed type, which builds the context as a host does with `PluginDbContextDesignTime.Create`. The argument after `--` names the set to scaffold into. For the webhooks, media, MCP, multi-site, AI assist, search and workflows plugins, that is the plugin's test project, and for the sample plugin of the tests, `FluentCMS.Plugins.Tests`:

```csharp
public sealed class WebhooksDbContextFactory : IDesignTimeDbContextFactory<PluginDbContext<WebhooksPlugin>>
{
    public PluginDbContext<WebhooksPlugin> CreateDbContext(string[] args) =>
        PluginDbContextDesignTime.Create<WebhooksPlugin>(
            args,
            [
                new SqliteDataProvider("Data Source=:memory:"),
                new PostgreSqlDataProvider("Host=localhost;Database=never_opened"),
                new SqlServerDataProvider("Server=localhost;Database=never_opened"),
            ],
            new WebhookModel());
}
```

The factory names every model contributor the plugin adds. It never opens a database. The startup project references `Microsoft.EntityFrameworkCore.Design` with `PrivateAssets` set to `all`. A missing or unknown set name stops the command with the names it takes.

## Names of the model

The tables and views a model contributor maps are named `cms_{plugin}_...`, or the host stops with `FCMS1523`. Each name of the model has at most 63 bytes in UTF-8, the most of a name PostgreSQL keeps, or the host stops in `AddFluentCms` with `FCMS1529`, on every provider ([#3533](https://github.com/fluentcms/FluentCMS/issues/3533)). That holds for each table, view, column, key, foreign key, index and check constraint, with the name the model gives or else the one EF derives, such as `IX_{table}_{columns}` for an index given none. EF cuts a name it derives to 63 characters, which is 63 bytes only in ASCII, so a derived name built from names with other characters can be refused although each name the model gives fits. The refusal then says that EF derived the name and which call gives a shorter one: `HasColumnName`, `HasName` for a key, `HasConstraintName` for a foreign key or `HasDatabaseName` for an index ([#3562](https://github.com/fluentcms/FluentCMS/issues/3562)).

EF cuts a check constraint's given name of more than 63 characters to 63 in the same way before it is measured, so a longer ASCII name passes and PostgreSQL keeps it cut, ending in `~`. Give a check constraint a name of at most 63 bytes to keep the one you chose.

The check maps the contributor on a model without EF's conventions, so what only the conventions find or make is not measured: a property that no call of the contributor configures, and the foreign key that links the table of a TPT type or of an entity splitting fragment to the table it extends, such as `FK_{table}_{main table}_{key}`.

Without conventions that model also has two names that EF never emits, so they are left out ([#3562](https://github.com/fluentcms/FluentCMS/issues/3562)). This is where an owned type maps to its owner's table, or a type maps to its principal's table with a foreign key on its own primary key to the principal's (table splitting): the two types are one row. EF emits no foreign key for that link, and it maps the dependent's key to the principal's key columns, whose names the principal's measure. The model without conventions still has the foreign key, such as `FK_{table}_{table}_OrderId`, and gives an owned type a key column of its own, such as `Address_OrderId`. Every other foreign key is measured: one to another table, an owned type's on a table of its own included, and one to the same table on other columns, such as a parent reference.

## Adding a migration

You need the `dotnet-ef` tool (`dotnet tool install --global dotnet-ef`).

1. Change the plugin's model contributor.

2. Scaffold the migration once per set, with the same name, into the folder of that set, with the factory's project as the startup project. `dotnet ef` starts a fresh context each time.

   ```bash
   dotnet ef migrations add AddWebhookFilters --project src/plugins/FluentCMS.Plugins.Webhooks --startup-project tests/FluentCMS.Plugins.Webhooks.Tests --output-dir Migrations/Sqlite -- Sqlite
   ```

   ```bash
   dotnet ef migrations add AddWebhookFilters --project src/plugins/FluentCMS.Plugins.Webhooks --startup-project tests/FluentCMS.Plugins.Webhooks.Tests --output-dir Migrations/PostgreSql -- PostgreSql
   ```

   ```bash
   dotnet ef migrations add AddWebhookFilters --project src/plugins/FluentCMS.Plugins.Webhooks --startup-project tests/FluentCMS.Plugins.Webhooks.Tests --output-dir Migrations/SqlServer -- SqlServer
   ```

   Where the startup project sees more than one plugin context, as `FluentCMS.Plugins.Tests` does, add `--context` with the full name of the closed type, as `dotnet ef dbcontext list` prints it.

3. Add `// <auto-generated />` as the first line of each new migration file, as for the [system migrations](system-migrations.md).

4. Run the plugin's tests. A model ahead of its migrations stops the host with EF's pending model changes error, and the tests of the webhooks, media, MCP, multi-site, AI assist, search, workflows and sample plugins check that each set matches the model on its provider and makes the same tables, columns and indexes as the SQLite set.

The first migration of a new set needs one more step: rename its snapshot, `PluginDbContextModelSnapshot`, class and file, to the set's name, such as `PostgreSqlModelSnapshot`. `dotnet ef` looks for an existing snapshot file by its name anywhere in the project, so two sets whose snapshots share a name would write over each other. A plugin whose single set is still in `Migrations` moves it to `Migrations/Sqlite`, with its namespace and snapshot renamed, before it scaffolds a set for another provider: until then that set is every provider's, and the new set would be scaffolded on top of it. The history keeps the ids, so nothing changes for a database.

Do not edit a migration that has shipped. The PostgreSQL and SQL Server sets are checked against the model offline, by the plugin's own tests.

A set can add, by hand, SQL that only its provider has and that EF cannot model, as the search plugin adds an FTS5 table and its triggers on SQLite and a GIN index on PostgreSQL. Add it with `migrationBuilder.Sql` after the scaffolded steps, and drop what its table does not take with it in `Down`. The sets then differ by that SQL, so the plugin's test compares them with `MatchesTheSqliteSet(context, sqlite, exceptSql: true)` and checks the SQL of each set with `PluginMigrationSetChecks.Sql`, and a data test checks on the provider of the run that the objects exist and work.

## A table in another schema

On PostgreSQL and SQL Server a plugin may map a table to a schema of its own, with `ToTable("cms_acme_order", "acme")`. The name keeps its prefix. SQLite has no schemas: EF Core logs a warning and makes the table by its name alone, so there two tables of one name in two schemas would be one.

- **The schema.** `dotnet ef` writes `migrationBuilder.EnsureSchema("acme")` into the migration, which creates the schema where it is not there. The database user that applies the migrations then needs the right to create a schema (`CREATE` on the database on PostgreSQL, `CREATE SCHEMA` on SQL Server). Where it may not have it, an administrator creates the schema first and lets the user create tables in it: `USAGE` and `CREATE` on the schema on PostgreSQL, `CREATE TABLE` on the database and `ALTER` on the schema on SQL Server. A host that runs as another user than the one that migrates needs `USAGE` on the schema (PostgreSQL) and the rights on its tables.
- **The history.** The history table `cms_{plugin}__migrations` and the lock of the migrations stay where they are, in the schema of the connection.
- **The check below** looks for each table, column and index in the schema that the model gives it, and names it with the schema, as in `acme.cms_acme_order`. 1.4.0 looked in the schema of the connection alone, and refused such a database at its second start with `FCMS1308` although nothing was missing. Do not follow its advice to recreate the database: 1.5.0 starts on it ([#4381](https://github.com/fluentcms/FluentCMS/issues/4381)). A [data provider of your own](system-migrations.md#a-data-provider-of-your-own) may not get this check.
- **A long name.** PostgreSQL keeps the first 63 bytes of a schema's name in UTF-8 and drops the rest without a word, and the check looks for the schema by the name that PostgreSQL kept. Give it at most 63 bytes, so that the name in the database is the one in the model. SQL Server refuses a name of more than 128 characters.
- **Not `HasDefaultSchema`.** A model contributor is a part of the model of FluentCMS's own content context too, so a default schema it sets is also that of every table of core there, which the system migrations made in the schema of the connection. On PostgreSQL and SQL Server the plugin's migrations are applied, and then the host is refused with `FCMS1523`, which names the plugin, the contributor and the schema, when the database says that a table of core does not exist there and the schema of the connection has it. When that check itself fails, such as on a lost connection or a missing right, it refuses nothing, and the start goes on (event id 9308, warning). `fluentcms migrate` still passes, and `fluentcms doctor` says it once the system and plugin migrations are applied ([#4389](https://github.com/fluentcms/FluentCMS/issues/4389)). Give each table its schema in `ToTable`; the tables that the plugin's migrations made stay where they are. A default schema that is the connection's own, such as `public` or `dbo`, is not refused, and neither is any on SQLite, so a plugin tested there alone does not show it.

## What is checked before migrations are applied

At start, in `fluentcms migrate` and in `fluentcms doctor`, FluentCMS looks for what the applied migrations of each plugin made and the database no longer has, and refuses the database before anything is applied ([system migrations](system-migrations.md#the-baseline) has the details and what an operator does):

- A missing table, column or unique index is refused with `FCMS1308` or `FCMS1309`.
- A missing index that is not unique is only logged (event id 9306, warning), with the statement that makes it again, to run as the database user of the host. While a pending migration drops or renames that index, the database is refused with `FCMS1309`, since the migration would fail.

With migrations pending, the check has to know what each migration does to the names of tables, columns and indexes. It follows the operations of EF Core, such as `CreateTable`, `RenameColumn` and `DropIndex`. It does not read SQL. **So one of these in any migration after the first, applied or pending, switches the check of the plugin off while migrations are pending:**

- `migrationBuilder.Sql`, also for a statement that changes no table, such as an `UPDATE` that fills a new column;
- an operation that EF Core does not have, such as one of another package;
- a move of a table to another schema;
- a pending `DropIndex` or `RenameIndex` that does not name its table, where that index is missing and another table has one of its name, as two schemas on PostgreSQL can.

The pending migrations are then applied, or fail on what is missing with the error of the database, and the plugin is checked at the next start or run, when nothing is pending. None of this is an error, and a whole database is never refused for it. SQL in the first migration does not have this effect, so put there what every new database needs. A later migration that needs SQL should have it: a repair or a backfill is worth more than the earlier refusal ([#4349](https://github.com/fluentcms/FluentCMS/issues/4349)).

Event id 9309 (information) says that this happened and mattered: something seems to be missing, but the check was left until nothing is pending. It names the stream, what seems to be missing, the migration and the reason, which is one of the operations above, or a migration that commits in parts, as the rebuild of a table on SQLite does. Look at what it names: where a later migration removed it on purpose in SQL, nothing is wrong. Otherwise, once nothing is pending, the next start refuses the database for a missing table, column or unique index that the plugin's model still has, and only logs event id 9306 for an index that is not unique.

## Applying the sets on every provider

The data tests apply the stream of every first-party plugin on the provider of the run (`FLUENTCMS_TEST_PROVIDER`), so the PostgreSQL and SQL Server sets are applied to a server in CI. `PluginStreamTests` in `tests/FluentCMS.Data.Tests/Migrations` migrates a host that adds the plugins, checks that each stream wrote its history table, and reads every table of each plugin through its model, so a table or a column that the model has and the applied set lacks fails on that provider.

A plugin that gets a migration stream is added in two places:

1. a `ProjectReference` to the plugin in `tests/FluentCMS.Data.Tests/FluentCMS.Data.Tests.csproj`, beside the others;
2. a line in `PluginStreamTests.Streams`: `PluginStream.Of<AiAssistPlugin>()`.

A test of that class fails when a project under `src/plugins` has a `Migrations` folder and no line there.

The other data tests start hosts of their own, which must not load these plugins. So the project turns plugin discovery off with the `AppContext` switch `FluentCMS.Plugins.DisableDiscovery`, set in its project file, and the hosts of `PluginStreamTests` add the plugins with `AddPlugin`.

## A plugin taken out of a host

A host that no longer adds a plugin leaves the plugin's tables and its history table `cms_{plugin}__migrations` in the database, and nothing drops them. The history table tells that the prefix `cms_{plugin}_` is a plugin's, so schema sync does not report those tables and `fluentcms schema apply` lists them under `Left alone:`, also with `--allow-destructive` ([#3072](https://github.com/fluentcms/FluentCMS/issues/3072)). Added back, the plugin applies only the migrations its history does not hold. To remove its data, drop its tables and its history table by hand.
