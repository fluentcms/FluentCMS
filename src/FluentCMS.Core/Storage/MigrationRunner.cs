using System.Data.Common;
using System.Text;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Caching;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Plugins;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Providers;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Core.Storage;

// A migration of one stream: "system", a plugin's name, or "content".
public sealed record StreamMigration(string Stream, string Id);

// The migrations of one stream that its history holds, and those of its set that it does not.
public sealed record StreamMigrations(string Stream, IReadOnlyList<string> Applied, IReadOnlyList<string> Pending);

public sealed record SchemaSyncReport(IReadOnlyList<string> Applied, IReadOnlyList<string> NotApplied);

// Applies the streams in the order system, plugins, content. MigrationStartupService calls it at startup, and the
// commands `fluentcms migrate` and `migrations list` and `script` call it from the host's command entry point.
public sealed class MigrationRunner(
    IServiceScopeFactory scopes,
    IDataProvider provider,
    ISchemaAccessor schemas,
    IEnumerable<IPluginMigrations> plugins,
    IDistributedLock locks,
    ILogger<MigrationRunner> logger,
    IOptions<DatabaseOptions>? databaseOptions = null,
    IHostEnvironment? environment = null,
    TimeProvider? time = null)
{
    public const string SystemStream = "system";
    public const string ContentStream = "content";

    private const string ApplyPending = $"run 'fluentcms migrate' to apply the pending migrations, or set {DatabaseOptions.MigrateOnStartupKey} to true";

    // 1.0.0 was made on 12 December 2026, UTC, and the last preview the day before.
    private const string FirstDayAfterThePreviews = "20261212";

    internal const string SchemaSyncLock = "fluentcms:schema-sync";

    // Far above a healthy wait: a schema apply that rebuilds large tables can hold the lock for minutes. It still ends a wait
    // on a lease that never runs out by this instance's clock.
    internal static readonly TimeSpan SchemaSyncWait = TimeSpan.FromMinutes(15);

    // As far above a healthy wait: another process may be applying a migration that rebuilds large tables.
    private static readonly TimeSpan MigrationsLockWait = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan MigrationsLockWaitLogged = TimeSpan.FromSeconds(30);

    // For another process to end a migration that commits in parts, before what it left out so far is taken for lost. Short,
    // since a process that stopped leaves its lock behind and the refusal is then right.
    private static readonly TimeSpan PartlyAppliedWait = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan FirstMigrationsLockPoll = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan LongestMigrationsLockPoll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReportedMigrationsLockPoll = TimeSpan.FromSeconds(5);

    private static readonly Stream System = new(SystemStream, services => services.GetRequiredService<SystemDbContext>());
    private static readonly Stream Content = new(ContentStream, services => services.GetRequiredService<CmsDbContext>());

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private readonly SchemaHistory _history = new(scopes, time ?? TimeProvider.System, logger);

    private readonly IPluginMigrations[] _plugins = Checked(plugins);

    private IEnumerable<Stream> Plugins => _plugins.Select(plugin => new Stream(plugin.Name, plugin.ResolveContext));

    private IEnumerable<Stream> SystemAndPlugins => [System, .. Plugins];

    private IEnumerable<Stream> AllStreams => [System, .. Plugins, Content];

    // In the order they apply.
    public IReadOnlyList<string> Streams => [.. AllStreams.Select(stream => stream.Name)];

    public async Task RunAtStartupAsync(CancellationToken cancellationToken = default)
    {
        var options = ResolveOptions();
        var schema = schemas.Current;

        // Schema sync leaves the content stream out, so a host may sync on SQLite with content migrations of its server provider.
        var sync = options.MigrateOnStartup && options.SchemaSync == SchemaSyncMode.Auto;
        await RefuseForeignMigrationsAsync(sync ? Plugins : [.. Plugins, Content], cancellationToken);

        if (options.MigrateOnStartup)
        {
            await CheckAndApplyAsync(sync ? SystemAndPlugins : AllStreams, cancellationToken);
            await RefuseMovedCoreTablesAsync(cancellationToken);

            if (sync)
            {
                var (_, recorded) = await SyncAsync(schema, cancellationToken);
                if (!recorded)
                {
                    await _history.CheckDriftAsync(schema, UsesSchemaApplyAsync, cancellationToken);
                }

                return;
            }

            await ValidateContentSchemaAsync(cancellationToken);
            if (await HasContentMigrationsAsync(cancellationToken))
            {
                await _history.RecordAsync(schema, cancellationToken);
            }
            else
            {
                await _history.CheckDriftAsync(schema, _ => Task.FromResult(true), cancellationToken);
            }

            return;
        }

        await RefuseMigrationsBeforeBaselineAsync(cancellationToken);
        await RefuseEarlierBaselineAsync(cancellationToken);
        await ValidateSystemAndPluginStreamsAsync(cancellationToken);
        await RefuseMovedCoreTablesAsync(cancellationToken);
        await ValidateContentSchemaAsync(cancellationToken);
        await _history.CheckDriftAsync(schema, UsesSchemaApplyAsync, cancellationToken);
    }

    // Whatever FluentCms:Database:MigrateOnStartup says.
    public async Task<IReadOnlyList<StreamMigration>> MigrateAsync(CancellationToken cancellationToken = default)
    {
        await RefuseForeignMigrationsAsync(cancellationToken);
        var applied = await CheckAndApplyAsync(AllStreams, cancellationToken);
        if (!await HasContentMigrationsAsync(cancellationToken))
        {
            return applied;
        }

        // A database that lacks a column of the schema has not been brought up to it, so the history keeps its old row.
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        var diff = await ContentSchemaDiff.CompareAsync(context, provider.SchemaReader, PluginTablePrefixes(scope.ServiceProvider), cancellationToken);
        if (diff.Missing.Count == 0)
        {
            await _history.RecordAsync(context.Schema, cancellationToken);
        }

        return applied;
    }

    public Task<IReadOnlyList<StreamMigration>> GetPendingMigrationsAsync(CancellationToken cancellationToken = default) =>
        GetPendingAsync(AllStreams, cancellationToken);

    public async Task<IReadOnlyList<StreamMigrations>> ListAsync(CancellationToken cancellationToken = default)
    {
        var streams = new List<StreamMigrations>();
        foreach (var stream in AllStreams)
        {
            await using var scope = scopes.CreateAsyncScope();
            var database = stream.ResolveContext(scope.ServiceProvider).Database;
            var applied = await database.GetAppliedMigrationsAsync(cancellationToken);
            var pending = await database.GetPendingMigrationsAsync(cancellationToken);
            streams.Add(new StreamMigrations(stream.Name, [.. applied], [.. pending]));
        }

        return streams;
    }

    // The migrations of a stream's set, oldest first, read from its assembly without opening the database.
    public IReadOnlyList<string> MigrationsOf(string stream)
    {
        using var scope = scopes.CreateScope();
        return [.. Find(stream).ResolveContext(scope.ServiceProvider).Database.GetMigrations()];
    }

    // The SQL of the host's provider that takes a stream from one migration to another ("0" is before the first), without
    // opening the database. A set scaffolded for another provider is refused as MigrateAsync refuses it.
    public async Task<string> ScriptAsync(string stream, string? fromMigration, string? toMigration, bool idempotent, CancellationToken cancellationToken = default)
    {
        var target = Find(stream);
        if (target.Name != SystemStream)
        {
            await RefuseForeignMigrationsAsync([target], cancellationToken);
        }

        await using var scope = scopes.CreateAsyncScope();
        var context = target.ResolveContext(scope.ServiceProvider);
        return context.GetService<IMigrator>().GenerateScript(fromMigration, toMigration, idempotent ? MigrationsSqlGenerationOptions.Idempotent : MigrationsSqlGenerationOptions.Default);
    }

    internal Task<SchemaStatus> GetSchemaStatusAsync(CancellationToken cancellationToken = default) => _history.StatusAsync(schemas.Current, cancellationToken);

    internal Task<string?> GetAppliedSnapshotAsync(CancellationToken cancellationToken = default) => _history.AppliedSnapshotAsync(cancellationToken);

    // What schema apply checks first: the content migrations of the host's set and of the content history, which own the
    // content tables of a host that has any, and what the system and plugin streams have not applied.
    internal async Task<IReadOnlyList<string>> GetContentMigrationsAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var database = Content.ResolveContext(scope.ServiceProvider).Database;
        return [.. database.GetMigrations().Union(await database.GetAppliedMigrationsAsync(cancellationToken), StringComparer.Ordinal)];
    }

    // Content migrations bring a host's content tables up to its schema, so migrate and a start that migrates record the
    // schema history. Without them schema apply or schema sync does, and only they record it, so that the newest row keeps
    // telling schema apply what it still has to change.
    private async Task<bool> HasContentMigrationsAsync(CancellationToken cancellationToken) =>
        (await GetContentMigrationsAsync(cancellationToken)).Count > 0;

    private async Task<bool> UsesSchemaApplyAsync(CancellationToken cancellationToken) => !await HasContentMigrationsAsync(cancellationToken);

    internal Task<IReadOnlyList<StreamMigration>> GetPendingSystemAndPluginMigrationsAsync(CancellationToken cancellationToken = default) =>
        GetPendingAsync(SystemAndPlugins, cancellationToken);

    // Held by schema apply and schema sync, which change the same tables, so that two runs apply each operation once.
    internal async Task<IDistributedLockHandle> LockContentSchemaAsync(CancellationToken cancellationToken = default) =>
        await locks.TryAcquireAsync(SchemaSyncLock, SchemaSyncWait, cancellationToken) ?? throw SchemaSyncBusy();

    private static TimeoutException SchemaSyncBusy() => new(
        $"The lock {SchemaSyncLock} was not free within {SchemaSyncWait.TotalMinutes:0} minutes, so the content tables were not changed; " +
        $"check the owner and lease_until of its row in {StorageNames.Lock}: a lease_until that keeps moving means another instance or a " +
        "'fluentcms schema apply' still holds it and is working, and one that stands still ahead of this instance's clock means its holder " +
        "stopped and the clocks of the instances are not in step; on SQLite one that stands still behind the clock can also mean that its " +
        "holder is working inside a long write transaction, which keeps it from renewing until the transaction ends; when the log has " +
        $"event {LockLog.TimedOutBusyId} for the lock, it can also mean that the database was busy: another connection kept SQLite's one " +
        "writer to the end of the wait, and the row may be free; once no instance is running, set the row's owner to null.");

    // The steps that bring the content tables up to the host's schema: schema sync's comparison, with renames and the
    // changes sync leaves undone. The applied snapshot tells which tables under a plugin's prefix are content tables.
    internal async Task<SchemaApplyPlan> PlanContentSchemaAsync(string? appliedSnapshot, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        var diff = await ContentSchemaDiff.PlanAsync(context, context.Schema, appliedSnapshot, provider.SchemaReader, PluginTablePrefixes(scope.ServiceProvider), cancellationToken);
        return new SchemaApplyPlan(diff.Steps, diff.LeftAlone);
    }

    // With the SQL of the provider's migrations generator, which EF's executor runs in one transaction; it commits early
    // only before a command the provider runs outside one, such as the foreign key pragma of a SQLite table rebuild.
    internal async Task ApplyContentSchemaAsync(IReadOnlyList<SchemaApplyStep> steps, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        var commands = context.GetService<IMigrationsSqlGenerator>().Generate(ContentSchemaDiff.OperationsOf(steps), context.GetService<IDesignTimeModel>().Model);
        await context.GetService<IMigrationCommandExecutor>().ExecuteNonQueryAsync(commands, context.GetService<IRelationalConnection>(), cancellationToken);
    }

    // The same SQL as a script in the provider's dialect, in a transaction as `migrations script` writes one.
    internal string ScriptContentSchema(IReadOnlyList<SchemaApplyStep> steps)
    {
        using var scope = scopes.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        var sql = context.GetService<ISqlGenerationHelper>();
        var commands = context.GetService<IMigrationsSqlGenerator>().Generate(ContentSchemaDiff.OperationsOf(steps), context.GetService<IDesignTimeModel>().Model, MigrationsSqlGenerationOptions.Script);

        var script = new StringBuilder();
        var inTransaction = false;
        foreach (var command in commands)
        {
            if (!inTransaction && !command.TransactionSuppressed)
            {
                script.AppendLine(sql.StartTransactionStatement).Append(sql.BatchTerminator);
                inTransaction = true;
            }
            else if (inTransaction && command.TransactionSuppressed)
            {
                script.AppendLine(sql.CommitTransactionStatement).Append(sql.BatchTerminator);
                inTransaction = false;
            }

            script.Append(command.CommandText).Append(sql.BatchTerminator);
        }

        if (inTransaction)
        {
            script.AppendLine(sql.CommitTransactionStatement).Append(sql.BatchTerminator);
        }

        return script.ToString();
    }

    // Unlike the runner's own record, a row that cannot be written fails: it is what schema apply was asked for.
    internal Task RecordSchemaAsync(CancellationToken cancellationToken = default) => _history.RecordOrThrowAsync(schemas.Current, cancellationToken);

    // Applies the additive changes a schema needs and reports the rest. Startup calls this for the host's schema;
    // passing another applies a changed schema without a restart. Refuses where schema sync is not Auto.
    public async Task<SchemaSyncReport> SyncContentSchemaAsync(SchemaModel? changedSchema = null, CancellationToken cancellationToken = default)
    {
        if (ResolveOptions().SchemaSync != SchemaSyncMode.Auto)
        {
            throw new InvalidOperationException($"Schema sync needs {DatabaseOptions.SchemaSyncKey} = Auto, on SQLite in Development or with AllowSchemaSyncOutsideDevelopment.");
        }

        return (await SyncAsync(changedSchema ?? schemas.Current, cancellationToken)).Report;
    }

    // Fails with FCMS1301 if the database lacks a table or column of the content model.
    public async Task ValidateContentSchemaAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();

        var diff = await ContentSchemaDiff.CompareAsync(context, provider.SchemaReader, PluginTablePrefixes(scope.ServiceProvider), cancellationToken);
        if (diff.Missing.Count == 0)
        {
            return;
        }

        // A migration that exists only needs applying, which is what FluentCms:Database:MigrateOnStartup = false leaves to do.
        // A host with no content migrations may have types that are data, whose tables schema apply brings up to the schema.
        var pending = await context.Database.GetPendingMigrationsAsync(cancellationToken);
        var fix = pending.Any() ? ApplyPending
            : context.Database.GetMigrations().Any() ? $"run 'fluentcms migrations add {diff.SuggestedMigrationName}'"
            : $"run 'fluentcms schema apply', or 'fluentcms migrations add {diff.SuggestedMigrationName}' to give the host content migrations";

        throw new FluentCmsConfigurationException(StorageErrorCodes.MissingContentSchema, $"{string.Join("; ", diff.Missing)}; {fix}");
    }

    // A plugin's name is its stream's, which names its history table and what the commands take, so core's are not one.
    internal static bool IsCoreStream(string name) => name is SystemStream or ContentStream;

    // The plugin host checks the names of its plugins; a stream registered through the seam is checked here.
    private static IPluginMigrations[] Checked(IEnumerable<IPluginMigrations> plugins)
    {
        IPluginMigrations[] streams = [.. plugins];
        if (streams.FirstOrDefault(stream => IsCoreStream(stream.Name)) is { } taken)
        {
            throw new FluentCmsConfigurationException(
                PluginErrorCodes.InvalidName,
                $"The plugin stream {taken.GetType().FullName} is named '{taken.Name}', which is a stream of core; '{SystemStream}' and '{ContentStream}' are not plugin names.");
        }

        return streams;
    }

    private Stream Find(string stream) =>
        AllStreams.FirstOrDefault(candidate => candidate.Name == stream)
        ?? throw new ArgumentOutOfRangeException(nameof(stream), stream, $"The streams are {string.Join(", ", Streams)}.");

    private DatabaseStartup ResolveOptions() => DatabaseStartup.Resolve(provider, databaseOptions?.Value, environment, logger);

    // An upgrade can bring a system migration with no content change, and the first query would then fail on a raw
    // missing relation. Content has its own check, which also looks at the database.
    private async Task ValidateSystemAndPluginStreamsAsync(CancellationToken cancellationToken)
    {
        var pending = await GetPendingAsync(SystemAndPlugins, cancellationToken);
        if (pending.Count == 0)
        {
            return;
        }

        var streams = pending
            .GroupBy(migration => migration.Stream)
            .Select(stream => $"stream {stream.Key} has not applied {string.Join(", ", stream.Select(migration => migration.Id))}");

        throw new FluentCmsConfigurationException(StorageErrorCodes.PendingStreamMigrations, $"{string.Join("; ", streams)}; {ApplyPending}");
    }

    // What MigrateAsync checks first, for every stream that it applies.
    internal Task RefuseForeignMigrationsAsync(CancellationToken cancellationToken = default) =>
        RefuseForeignMigrationsAsync([.. Plugins, Content], cancellationToken);

    // What a start checks: without the content stream when schema sync runs, as RunAtStartupAsync does.
    internal Task RefuseForeignMigrationsAtStartupAsync(CancellationToken cancellationToken = default)
    {
        var options = ResolveOptions();
        var sync = options.MigrateOnStartup && options.SchemaSync == SchemaSyncMode.Auto;
        return RefuseForeignMigrationsAsync(sync ? Plugins : [.. Plugins, Content], cancellationToken);
    }

    // EF would apply a set scaffolded for another provider with that provider's store types, and startup validation compares
    // names only, so a switch of provider would go unnoticed. The system stream comes with the provider package.
    private async Task RefuseForeignMigrationsAsync(IEnumerable<Stream> streams, CancellationToken cancellationToken)
    {
        var foreign = new List<string>();
        foreach (var stream in streams)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var scope = scopes.CreateAsyncScope();
            if (MigrationProviders.RefusalOf(stream.ResolveContext(scope.ServiceProvider)) is { } refusal)
            {
                foreign.Add($"stream {stream.Name} {refusal}");
            }
        }

        if (foreign.Count > 0)
        {
            throw new FluentCmsConfigurationException(
                StorageErrorCodes.ForeignMigrations,
                $"{string.Join("; ", foreign)}; this host runs {provider.Name}, and a migration set applies only to the provider it was scaffolded for");
        }
    }

    // Each system and plugin stream starts with one baseline migration (#3052). A history that holds migrations but not the
    // baseline was written by the chain from before it, and EF would apply the baseline over tables that exist. Previews
    // do not upgrade a database until 1.0.0, so it is refused before anything is applied.
    internal async Task RefuseMigrationsBeforeBaselineAsync(CancellationToken cancellationToken = default)
    {
        var refused = new List<string>();
        foreach (var stream in SystemAndPlugins)
        {
            await using var scope = scopes.CreateAsyncScope();
            var database = stream.ResolveContext(scope.ServiceProvider).Database;
            if (database.GetMigrations().FirstOrDefault() is not { } baseline)
            {
                continue;
            }

            var applied = (await database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
            if (applied.Count > 0 && !applied.Contains(baseline, StringComparer.Ordinal))
            {
                refused.Add($"stream {stream.Name} has applied {applied[0]} but not its baseline {baseline}");
            }
        }

        if (refused.Count > 0)
        {
            throw new FluentCmsConfigurationException(
                StorageErrorCodes.MigrationsBeforeBaseline,
                $"{string.Join("; ", refused)}; nothing was applied: the database was made by the migrations from before the baseline, which a preview does not upgrade, so recreate it (on SQLite, delete its file) and apply the migrations again");
        }
    }

    // The model of a plugin is a part of the content context's, so a default schema that it sets is also that of the tables of
    // core there, which the system migrations made in the schema of the connection. That can be the same one, by a name that
    // only the database can compare, so the check reads a table that every start reads too (LocaleLimitStartupCheck): what is
    // refused here would have failed there. It is refused only when the database says that the table does not exist, and the
    // system context, which has no model of a plugin, reads it. Any other fault is not this check's to report (#4390).
    internal async Task RefuseMovedCoreTablesAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (provider is not IMissingTableErrors errors
            || scope.ServiceProvider.GetService<PluginRegistry>()?.Contributions.Storage.LastOrDefault(storage => storage.DefaultSchema is not null) is not { } storage)
        {
            return;
        }

        Exception? missing = null;
        try
        {
            if ((await GetPendingSystemAndPluginMigrationsAsync(cancellationToken)).Count > 0)
            {
                return;
            }

            try
            {
                await RoleService.ReadGrantsAsync(scope.ServiceProvider.GetRequiredService<CmsDbContext>(), cancellationToken);
                return;
            }
            catch (Exception exception) when (errors.IsMissingTable(exception))
            {
                missing = exception;
            }

            await RoleService.ReadGrantsAsync(System.ResolveContext(scope.ServiceProvider), cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            MigrationLog.CheckFailed(logger, System.Name, "tables that the default schema of a plugin moves", exception.GetType().Name, "nothing is said of them", exception);
            return;
        }

        var (schema, contributor) = storage.DefaultSchema!.Value;
        throw new FluentCmsConfigurationException(
            PluginErrorCodes.TableOutsidePrefix,
            $"The plugin '{storage.Plugin.Name}' ({storage.Plugin.Type.FullName}) sets the default schema '{schema}' in {contributor.GetType().FullName} with HasDefaultSchema. Its model is a part of FluentCMS's own, so that moves the tables of core too, which are not in that schema ({missing.GetType().Name}: {missing.Message.Split('\n')[0].Trim()}). Remove the call and give each table of the plugin its schema with ToTable(name, schema).");
    }

    // Until 1.0.0 a change of the model goes into each stream's baseline (10.4, H5), so a database made by an earlier build of
    // a baseline holds it in its history with nothing pending and lacks what was added to it since, on which the first query
    // would fail with a raw missing relation. A stream whose history holds its baseline must therefore hold every table and
    // column of its model, or what SurelyLostAsync says when migrations are pending (#4348), or the database is refused before
    // anything is applied. The baselines shipped in 1.0.0, so what a later migration or a baseline made since then made can
    // only be missing because something removed it, and recreating that database would lose content that is whole: it has a
    // code and an advice of its own (#4335). What an older baseline made can be missing for either reason: no history tells
    // which build applied it, so the refusal names both (#4344).
    internal Task RefuseEarlierBaselineAsync(CancellationToken cancellationToken = default) => RefuseEarlierBaselineAsync(onWait: null, cancellationToken);

    // onWait is told, with the time in the lock's row and the bound, when the check waits for another process, which the log
    // says too, but at a level that a host can leave out.
    internal async Task RefuseEarlierBaselineAsync(Func<string, TimeSpan, Task>? onWait, CancellationToken cancellationToken)
    {
        long? started = null;
        while (await FindEarlierBaselineAsync(cancellationToken) is { } found)
        {
            started ??= _time.GetTimestamp();
            if (_time.GetElapsedTime(started.Value) >= PartlyAppliedWait || !await AnotherRunMigratedAsync(found.Histories, started.Value, onWait, cancellationToken))
            {
                throw found.Refusal;
            }
        }
    }

    // On SQLite no lock keeps the check out while another process migrates, and the rebuild of a table commits before it makes
    // the table's indexes again. A newer version can rebuild one while nothing is pending for this one (#4349). Its lock is
    // read before the histories, since it writes the history before it lets the lock go.
    private async Task<bool> AnotherRunMigratedAsync(IReadOnlyList<(Stream Stream, List<string> Applied)> histories, long started, Func<string, TimeSpan, Task>? onWait, CancellationToken cancellationToken)
    {
        var held = false;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var context = System.ResolveContext(scope.ServiceProvider);
            var poll = FirstMigrationsLockPoll;
            while (await provider.ReadMigrationsLockAsync(context, cancellationToken) is { } written)
            {
                if (!held)
                {
                    MigrationLog.CheckWaitsForMigration(logger, written, PartlyAppliedWait.TotalSeconds);
                    held = true;
                    if (onWait is not null)
                    {
                        await onWait(written, PartlyAppliedWait);
                    }
                }

                if (_time.GetElapsedTime(started) >= PartlyAppliedWait)
                {
                    break;
                }

                await Task.Delay(poll, _time, cancellationToken);
                poll = poll * 2 < LongestMigrationsLockPoll ? poll * 2 : LongestMigrationsLockPoll;
            }
        }

        if (held)
        {
            return true;
        }

        foreach (var (stream, applied) in histories)
        {
            await using var scope = scopes.CreateAsyncScope();
            if (!(await stream.ResolveContext(scope.ServiceProvider).Database.GetAppliedMigrationsAsync(cancellationToken)).SequenceEqual(applied, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // Null when the database is whole.
    private async Task<(FluentCmsConfigurationException Refusal, IReadOnlyList<(Stream Stream, List<string> Applied)> Histories)?> FindEarlierBaselineAsync(CancellationToken cancellationToken)
    {
        var atBaseline = new List<(Stream Stream, string Baseline, List<string> Applied, IReadOnlyModel? Model)>();
        foreach (var stream in SystemAndPlugins)
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = stream.ResolveContext(scope.ServiceProvider);
            var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
            if (context.Database.GetMigrations().FirstOrDefault() is not { } baseline || !applied.Contains(baseline, StringComparer.Ordinal))
            {
                continue;
            }

            var pending = context.Database.GetMigrations().Except(applied, StringComparer.Ordinal).Any();
            atBaseline.Add((stream, baseline, applied, pending ? null : context.GetService<IDesignTimeModel>().Model));
        }

        if (atBaseline.Count == 0)
        {
            return null;
        }

        // After every history: another process may be creating the database, and commits a stream's tables with or before
        // the row of its history, so a catalog read later holds the tables of each history read here (#3528).
        var database = await ReadDatabaseAsync(cancellationToken);
        var refused = new List<string>();
        var removed = false;
        var unknown = false;
        var needed = new List<(string Lacks, string Needs, string Statements)>();
        var slow = new List<(string Stream, string Migrations, string Indexes, string Statements)>();
        foreach (var (stream, baseline, applied, model) in atBaseline)
        {
            var found = model is null ? database : await WithSchemasOfAsync(database, model, cancellationToken);
            var (missing, indexes) = model is null
                ? await SurelyLostAsync(stream, baseline, applied, database, cancellationToken)
                : (MissingFrom(found, model), []);
            foreach (var (migrations, _, names) in await MakersOfAsync(stream, baseline, applied, database.Names, missing.Select(part => ((part with { WithTable = false }).ToString(), part.ToString()))))
            {
                var ofPreview = migrations == baseline && MayBeOfAPreview(baseline);
                removed |= !ofPreview;
                unknown |= ofPreview;
                refused.Add($"{Applied(migrations)} but lacks {names}");
            }

            foreach (var needs in indexes.GroupBy(index => index.Migration, StringComparer.Ordinal))
            {
                foreach (var (migrations, made, names) in await MakersOfAsync(stream, baseline, applied, database.Names, needs.Select(index => (index.Part.Name, index.Part.ShownName))))
                {
                    needed.Add((
                        $"{Applied(migrations)} but lacks index {names}",
                        $"its pending migration {needs.Key} drops or renames {string.Join(", ", made)}",
                        string.Join(" ", needs.Where(index => made.Contains(index.Part.ShownName)).Select(index => index.Statement))));
                }
            }

            if (model is null || IndexesMissingFrom(found, model).FindAll(index => !index.IsUnique) is not { Count: > 0 } notUnique)
            {
                continue;
            }

            await using var scope = scopes.CreateAsyncScope();
            var context = stream.ResolveContext(scope.ServiceProvider);
            List<(string Migrations, List<string> Made, string Names)> makers;
            try
            {
                makers = await MakersOfAsync(stream, baseline, applied, database.Names, notUnique.Select(index => (index.Part.Name, index.Part.ShownName)));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Only the text of a warning needs them, which must not stop the start.
                List<string> all = [.. notUnique.Select(index => index.Part.ShownName)];
                makers = [($"its migrations (which of them made the indexes is unknown: {exception.GetType().Name})", all, string.Join(", ", all))];
            }

            foreach (var (migrations, made, names) in makers)
            {
                slow.Add((stream.Name, migrations, names, string.Join(" ", notUnique.Where(index => made.Contains(index.Part.ShownName)).Select(index => CreateStatementOf(context, model, database.Names, index.Part)))));
            }

            string Applied(string migrations) => $"stream {stream.Name} has applied {(migrations == baseline ? "its baseline " : "")}{migrations}";
        }

        // Also when an older baseline lacks something too: recreating the database would lose the content.
        if (removed)
        {
            return Refused(
                StorageErrorCodes.RemovedAfterMigration,
                $"{string.Join("; ", refused)}; nothing was applied: {(unknown ? "at least part of " : "")}what is missing was removed after the migration that made it had run, and an applied migration does not run again, so restore the database from a backup made before the removal");
        }

        if (refused.Count > 0)
        {
            return Refused(
                StorageErrorCodes.EarlierBaseline,
                $"{string.Join("; ", refused)}; nothing was applied: if what is missing was removed after the baseline had run, restore the database from a backup made before the removal, and do not delete it, since the content in its other tables is still there; only if the database was made by an earlier build of the baseline, such as that of a preview of 1.0.0, which does not upgrade, recreate it (on SQLite, delete its file) and apply the migrations again");
        }

        // Only when nothing else is missing: a backup would bring the index back too.
        if (needed.Count > 0)
        {
            return Refused(
                StorageErrorCodes.RemovedAfterMigration,
                $"{string.Join("; ", needed.Select(index => $"{index.Lacks}, and {index.Needs}, which fails without it"))}; nothing was applied: the content is whole, so do not restore or delete the database, but make what is missing again, as the host's database user, and then apply the migrations: {string.Join(" ", needed.Select(index => index.Statements))}");
        }

        foreach (var (name, migrations, indexes, statements) in slow)
        {
            MigrationLog.IndexesMissing(logger, name, migrations, indexes, statements);
        }

        return null;

        (FluentCmsConfigurationException, IReadOnlyList<(Stream, List<string>)>) Refused(string code, string message) =>
            (new FluentCmsConfigurationException(code, message), [.. atBaseline.Select(stream => (stream.Stream, stream.Applied))]);
    }

    // Written from the model and not taken from the script of the stream, where an index that a later migration renamed, or
    // whose table or column one renamed, can be made under the old name only. It is the text of a message, so a statement that
    // cannot be given is said to be left out, and neither stops a start nor changes what is refused. The names, for a model
    // that may not know every applied migration, tell a column that it has by an old name.
    internal static string CreateStatementOf(DbContext context, IReadOnlyModel model, TableNames tables, SchemaPart index, MigrationNames? names = null)
    {
        try
        {
            var initialized = context.GetService<IModelRuntimeInitializer>().Initialize((IModel)model);
            var found = initialized.GetRelationalModel().Tables.Where(table => tables.Of(table.Schema, table.Name) == index.Table).SelectMany(table => table.Indexes).First(candidate => candidate.Name == index.Name);
            var operation = CreateIndexOperation.CreateFrom(found);
            if (names?.RenamedAColumnOf(operation) == true)
            {
                return $"(index {index.Name} on {index.Table}: no statement, since an applied migration renamed a column of it that the model of the last applied one has by its old name; make it as its migration does, on the column as it is named now)";
            }

            var commands = context.GetService<IMigrationsSqlGenerator>().Generate([operation], initialized);
            return string.Join(" ", commands.Select(command => command.CommandText.Trim()));
        }
        catch (Exception exception)
        {
            return $"(index {index.Name} on {index.Table}: no statement, since it could not be generated ({exception.GetType().Name}); make it as its migration does)";
        }
    }

    // An id starts with the time, in UTC, at which its migration was scaffolded.
    private static bool MayBeOfAPreview(string baseline) => string.CompareOrdinal(baseline, FirstDayAfterThePreviews) < 0;

    // The target model of the last applied migration. Null when that was written by hand without one, or when this build does
    // not have an applied migration: neither says what the database holds.
    private static IReadOnlyModel? TargetModelOf(DbContext context, List<string> applied)
    {
        var assembly = context.GetService<IMigrationsAssembly>();
        if (!applied.TrueForAll(assembly.Migrations.ContainsKey))
        {
            return null;
        }

        IReadOnlyModel model = assembly.CreateMigration(assembly.Migrations[applied.Max(StringComparer.Ordinal)!], context.Database.ProviderName!).TargetModel;
        return model.GetEntityTypes().Any() ? model : null;
    }

    // What a stream with pending migrations has surely lost, since a refusal says to restore a backup: what the target model of
    // its last applied migration has, a replay of the applied ones leaves too, which that target model may not know when one
    // came from another branch, and no pending one can make. Whatever is not sure leaves the stream until nothing is pending.
    // An index that is not unique is not refused for being gone, since an operator may have dropped it, but only when a pending
    // migration drops or renames it, which fails.
    private async Task<(List<SchemaPart> Lost, List<NeededIndex> Needed)> SurelyLostAsync(Stream stream, string baseline, List<string> applied, FoundTables database, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = stream.ResolveContext(scope.ServiceProvider);
            if (TargetModelOf(context, applied) is not { } model)
            {
                return ([], []);
            }

            database = await WithSchemasOfAsync(database, model, cancellationToken);
            var notUnique = IndexesMissingFrom(database, model).Where(index => !index.IsUnique).Select(index => index.Part).ToList();
            List<SchemaPart> missing = [.. MissingFrom(database, model), .. notUnique];
            if (missing.Count == 0)
            {
                return ([], []);
            }

            // Another process can have applied a migration that drops something between the reads of the history and the catalog,
            // on SQLite also in a run that migrates.
            if (!(await context.Database.GetAppliedMigrationsAsync(cancellationToken)).SequenceEqual(applied, StringComparer.Ordinal))
            {
                return ([], []);
            }

            var assembly = context.GetService<IMigrationsAssembly>();
            var ran = new List<MigrationOperation>();
            var pending = new List<(string Id, Migration Migration)>();
            foreach (var (id, type) in assembly.Migrations)
            {
                var migration = assembly.CreateMigration(type, context.Database.ProviderName!);
                var operations = migration.UpOperations;

                // Every later target model descends from the baseline's, so what is not listed there cannot hide a later drop.
                if (id != baseline && operations.FirstOrDefault(operation => NameChange.Of(operation, database.Names) is null) is { } unknown)
                {
                    return Leave(missing, id, $"holds an operation the check does not follow ({unknown.GetType().Name}), which can have removed them or can still make them");
                }

                if (applied.Contains(id, StringComparer.Ordinal))
                {
                    ran.AddRange(operations);
                }
                else
                {
                    pending.Add((id, migration));
                }
            }

            var names = new MigrationNames(ran, database.Names);
            var made = pending.SelectMany(waiting => waiting.Migration.UpOperations).ToList();
            foreach (var (id, migration) in pending)
            {
                if (migration.UpOperations.Select(operation => names.UnclearIndex(operation, missing, made, database.Tables.Values)).FirstOrDefault(name => name is not null) is { } unclear)
                {
                    return Leave(missing, id, $"drops or renames the index {unclear} without naming its table, and more than one table has an index of that name");
                }
            }

            var lost = missing.Where(part => !notUnique.Contains(part) && names.Has(part) && !MigrationNames.CanBeMadeBy(made, part, database.Names)).ToList();
            var needed = notUnique
                .Where(names.Has)
                .Select(part => (Part: part, First: MigrationNames.FirstToNeed(made, part, database.Names)))
                .Where(index => index.First is not null)
                .ToList();
            if (lost.Count + needed.Count > 0 && pending.Find(waiting => CommitsInParts(context, waiting.Migration)) is { Id: { } inParts })
            {
                return Leave([.. lost, .. needed.Select(index => index.Part)], inParts, "commits in parts, so a run of it that was stopped can have left them out");
            }

            if (lost.Count > 0)
            {
                return (lost, []);
            }

            return ([], [.. needed.Select(index => new NeededIndex(
                index.Part,
                pending.First(waiting => waiting.Migration.UpOperations.Contains(index.First!)).Id,
                CreateStatementOf(context, model, database.Names, index.Part, names)))]);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            MigrationLog.CheckFailed(logger, stream.Name, "missing tables, columns and indexes", exception.GetType().Name, "the stream is not checked until nothing is pending", exception);
            return ([], []);
        }

        (List<SchemaPart>, List<NeededIndex>) Leave(List<SchemaPart> parts, string migration, string reason)
        {
            var listed = string.Join(", ", parts);
            MigrationLog.PendingStreamLeft(logger, stream.Name, listed, migration, reason);
            return ([], []);
        }
    }

    // Whether a part of the migration's work is committed before the row of its history, which a run that is stopped in between
    // leaves behind. On SQLite the rebuild of a table does so, with a pragma outside the transaction, and which operations need
    // one depends on the model and on the operations before them, so the SQL is generated as EF does to apply it.
    private static bool CommitsInParts(DbContext context, Migration migration) =>
        context.GetService<IMigrationsSqlGenerator>()
            .Generate(migration.UpOperations, context.GetService<IModelRuntimeInitializer>().Initialize(migration.TargetModel))
            .Any(command => command.TransactionSuppressed);

    // What is missing, by the applied migrations that can have made it: from the newest back, the last whose target model has
    // the name before one whose target model lacks it. A migration written by hand without a target model does not say what it
    // made, so those between the two count too. What no migration can have made counts as the baseline's. Each comes as
    // NamesOf has it, without the table of an index, which a later migration can have renamed, and as a message shows it.
    private async Task<List<(string Migrations, List<string> Made, string Names)>> MakersOfAsync(Stream stream, string baseline, List<string> applied, TableNames tables, IEnumerable<(string Known, string Shown)> names)
    {
        var missing = names.Distinct().ToList();
        if (missing.Count == 0)
        {
            return [];
        }

        await using var scope = scopes.CreateAsyncScope();
        var context = stream.ResolveContext(scope.ServiceProvider);
        var assembly = context.GetService<IMigrationsAssembly>();
        var newestFirst = assembly.Migrations
            .Where(migration => applied.Contains(migration.Key, StringComparer.Ordinal))
            .Select(migration => (Id: migration.Key, Model: (IReadOnlyModel)assembly.CreateMigration(migration.Value, context.Database.ProviderName!).TargetModel))
            .Select(migration => (migration.Id, Names: migration.Model.GetEntityTypes().Any() ? NamesOf(migration.Model, tables) : null))
            .Reverse()
            .ToList();

        return [.. missing
            .GroupBy(part => MakersOf(part.Known), part => part.Shown)
            .OrderBy(made => made.Key.Migrations, StringComparer.Ordinal)
            .Select(made => (made.Key.Migrations, made.ToList(), string.Join(", ", made) + (made.Key.Several ? " (made by one of these migrations)" : "")))];

        (string Migrations, bool Several) MakersOf(string name)
        {
            var makers = new List<string>();
            foreach (var (id, known) in newestFirst)
            {
                if (known is null)
                {
                    makers.Insert(0, id);
                }
                else if (known.Contains(name))
                {
                    makers = [id];
                }
                else
                {
                    break;
                }
            }

            return makers.Count == 0 ? (baseline, false) : (string.Join(", ", makers), makers.Count > 1);
        }
    }

    // As the refusal and the warning name them, which differs for a unique index, so the migration that made an index unique
    // under the same name counts as its maker.
    private static HashSet<string> NamesOf(IReadOnlyModel model, TableNames tables)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in model.GetEntityTypes())
        {
            if (entity.GetTableName() is not { } name)
            {
                continue;
            }

            var store = StoreObjectIdentifier.Table(name, entity.GetSchema());
            var table = tables.Of(entity.GetSchema(), name);
            names.Add(table);
            names.UnionWith(entity.GetProperties().Select(property => property.GetColumnName(store)).OfType<string>().Select(column => $"{table}.{column}"));
            names.UnionWith(entity.GetIndexes().Where(index => index.GetDatabaseName(store) is not null).Select(index => index.IsUnique ? $"index {index.GetDatabaseName(store)}" : index.GetDatabaseName(store)!));
        }

        return names;
    }

    // An index of the model the database lacks on a table it has. A missing unique index would let rows in that the model
    // refuses, so it is refused with the columns; any other only makes what it serves read more rows, so the host starts with
    // a warning rather than be refused for it (#3407).
    private static List<(SchemaPart Part, bool IsUnique)> IndexesMissingFrom(FoundTables database, IReadOnlyModel model)
    {
        var missing = new List<(string Table, string Name, bool IsUnique, bool InAnotherSchema)>();
        foreach (var table in TablesOf(model, database))
        {
            if (table.Key == StorageNames.SchemaHistory || !database.Tables.TryGetValue(table.Key, out var found))
            {
                continue;
            }

            var schema = table.First().GetSchema();
            var store = StoreObjectIdentifier.Table(table.First().GetTableName()!, schema);
            foreach (var index in table.SelectMany(entity => entity.GetIndexes()))
            {
                if (index.GetDatabaseName(store) is { } name
                    && !found.Indexes.Any(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                    && !missing.Any(other => other.Table == table.Key && other.Name == name))
                {
                    missing.Add((table.Key, name, index.IsUnique, !database.Names.IsCurrent(schema)));
                }
            }
        }

        return [.. missing
            .OrderBy(index => index.Name, StringComparer.Ordinal)
            .ThenBy(index => index.Table, StringComparer.Ordinal)
            .Select(index => (new SchemaPart(NamedObject.Index, index.Table, index.Name, index.InAnotherSchema || SharesName(index.Table, index.Name)), index.IsUnique))];

        bool SharesName(string table, string name) =>
            missing.Any(other => other.Table != table && other.Name == name)
            || database.Tables.Values.Any(other => !string.Equals(other.Name, table, StringComparison.OrdinalIgnoreCase)
                && other.Indexes.Any(index => string.Equals(index.Name, name, StringComparison.OrdinalIgnoreCase)));
    }

    // A table of the model the database lacks, or a column or a unique index of one it has. The columns of the schema history
    // are not asked for: a history that cannot be read or written is logged and the start goes on, so a column folded into
    // that table later is not refused here.
    private static List<SchemaPart> MissingFrom(FoundTables database, IReadOnlyModel model)
    {
        var missing = new List<SchemaPart>();
        foreach (var table in TablesOf(model, database))
        {
            if (!database.Tables.TryGetValue(table.Key, out var found))
            {
                missing.Add(new SchemaPart(NamedObject.Table, table.Key, table.Key));
                continue;
            }

            if (table.Key == StorageNames.SchemaHistory)
            {
                continue;
            }

            var columns = found.Columns.Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var store = StoreObjectIdentifier.Table(table.First().GetTableName()!, table.First().GetSchema());
            missing.AddRange(table
                .SelectMany(entity => entity.GetProperties())
                .Select(property => property.GetColumnName(store))
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .Where(column => !columns.Contains(column))
                .Select(column => new SchemaPart(NamedObject.Column, table.Key, column)));
        }

        return
        [
            .. missing.OrderBy(part => part.ToString(), StringComparer.Ordinal),
            .. IndexesMissingFrom(database, model).Where(index => index.IsUnique).Select(index => index.Part),
        ];
    }

    // The tables of a model that the database is asked for, by the name the check has for them.
    private static IEnumerable<IGrouping<string, IReadOnlyEntityType>> TablesOf(IReadOnlyModel model, FoundTables database) =>
        model.GetEntityTypes()
            .Where(entity => entity.GetViewName() is null && !entity.IsTableExcludedFromMigrations() && entity.GetTableName() is not null)
            .Where(entity => database.ReadsOtherSchemas || entity.GetSchema() is null)
            .GroupBy(entity => database.Names.Of(entity.GetSchema(), entity.GetTableName()!), StringComparer.Ordinal);

    // With the tables of each other schema that the model names, which a plugin's can (#4381).
    private async Task<FoundTables> WithSchemasOfAsync(FoundTables database, IReadOnlyModel model, CancellationToken cancellationToken)
    {
        var others = TablesOf(model, database)
            .Select(table => table.First().GetSchema())
            .Where(schema => !database.Names.IsCurrent(schema))
            .Select(schema => database.Names.Kept(schema!))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (others.Count == 0)
        {
            return database;
        }

        return await OnSystemConnectionAsync(async connection =>
        {
            var tables = new Dictionary<string, DatabaseTable>(database.Tables, StringComparer.OrdinalIgnoreCase);
            foreach (var schema in others)
            {
                var found = await ((IOtherSchemaReader)provider.SchemaReader).ReadSchemaAsync(connection, schema, cancellationToken);
                foreach (var table in found.Tables.Values)
                {
                    var name = database.Names.Of(schema, table.Name);
                    tables[name] = table with { Name = name };
                }
            }

            return database with { Tables = tables };
        }, cancellationToken);
    }

    private Task<FoundTables> ReadDatabaseAsync(CancellationToken cancellationToken) =>
        OnSystemConnectionAsync(async connection =>
        {
            var current = await provider.SchemaReader.ReadAsync(connection, cancellationToken);
            var names = provider.SchemaReader is IOtherSchemaReader reader ? await reader.ReadTableNamesAsync(connection, cancellationToken) : null;
            return new FoundTables(current.Tables, names ?? TableNames.WithoutSchemas, names is not null);
        }, cancellationToken);

    private async Task<FoundTables> OnSystemConnectionAsync(Func<DbConnection, Task<FoundTables>> read, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = System.ResolveContext(scope.ServiceProvider);
        await context.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            return await read(context.Database.GetDbConnection());
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }

    // Every plugin's tables belong to its own stream: the plugins of the plugin host and the streams registered through the seam.
    private List<string> PluginTablePrefixes(IServiceProvider services) =>
        [.. _plugins.Select(plugin => plugin.Name)
            .Concat(services.GetService<PluginRegistry>()?.Plugins.Select(plugin => plugin.Name) ?? [])
            .Distinct(StringComparer.Ordinal)
            .Select(PluginStorage.TablePrefixOf)];

    private async Task<IReadOnlyList<StreamMigration>> GetPendingAsync(IEnumerable<Stream> streams, CancellationToken cancellationToken)
    {
        var pending = new List<StreamMigration>();
        foreach (var stream in streams)
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = stream.ResolveContext(scope.ServiceProvider);
            pending.AddRange((await context.Database.GetPendingMigrationsAsync(cancellationToken)).Select(id => new StreamMigration(stream.Name, id)));
        }

        return pending;
    }

    // The checks read what a running migration locks, the history tables on PostgreSQL and the catalog on SQL Server, so a
    // run takes the lock first. EF takes its own in the session that migrates, so the system context's is released before
    // anything is applied: held across MigrateAsync it would keep EF waiting for this process.
    private async Task<IReadOnlyList<StreamMigration>> CheckAndApplyAsync(IEnumerable<Stream> streams, CancellationToken cancellationToken)
    {
        await using var run = await WaitForSessionLockAsync(provider.LockMigrationsAsync, stream: null, DatabaseMigrationsLock, cancellationToken);
        await using (var scope = scopes.CreateAsyncScope())
        {
            var context = System.ResolveContext(scope.ServiceProvider);
            await using var checking = await WaitForSessionLockAsync(token => provider.TakeMigrationsLockAsync(context, token), stream: null, EfApplicationLock, cancellationToken);
            await RefuseMigrationsBeforeBaselineAsync(cancellationToken);
            await RefuseEarlierBaselineAsync(cancellationToken);
        }

        return await ApplyAsync(streams, cancellationToken);
    }

    private async Task<IReadOnlyList<StreamMigration>> ApplyAsync(IEnumerable<Stream> streams, CancellationToken cancellationToken)
    {
        var applied = new List<StreamMigration>();
        foreach (var stream in streams)
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = stream.ResolveContext(scope.ServiceProvider);

            // Before the pending migrations are read, which another process's migration can block and can change.
            await using var taken = await WaitForSessionLockAsync(token => provider.TakeMigrationsLockAsync(context, token), stream.Name, EfApplicationLock, cancellationToken);

            // Migrating with nothing to do would still create the history table.
            var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (pending.Count == 0)
            {
                continue;
            }

            await WaitForMigrationsLockAsync(context, stream.Name, cancellationToken);
            MigrationLog.ApplyingStream(logger, pending.Count, stream.Name);
            using var recorder = AppliedMigrations.Record(context.GetService<IMigrator>());
            await context.Database.MigrateAsync(cancellationToken);
            applied.AddRange(recorder.Ids.Select(id => new StreamMigration(stream.Name, id)));
        }

        return applied;
    }

    // EF waits for its migrations lock without end, and on SQLite the lock is a row that a process stopped while it migrated
    // leaves behind, so the runner waits for the row to go first, with a bound. It does not clear the row: a `migrate` beside
    // the host may still be applying a long migration. A process that takes the lock after the last read is working, and EF
    // waits for it as before.
    private async Task WaitForMigrationsLockAsync(DbContext context, string stream, CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        var poll = FirstMigrationsLockPoll;
        var logged = false;
        while (await provider.ReadMigrationsLockAsync(context, cancellationToken) is { } written)
        {
            // Before the bound, so that a wait that ends in the timeout has always logged it.
            var waited = _time.GetElapsedTime(started);
            var row = $"EF Core's migrations lock, the row of __EFMigrationsLock written at {written}";
            if (!logged && waited >= MigrationsLockWaitLogged)
            {
                MigrationLog.WaitingForMigrationsLock(logger, stream, row, MigrationsLockWait.TotalMinutes, MigrationsLockFix);
                logged = true;
            }

            if (waited >= MigrationsLockWait)
            {
                throw MigrationsLockTimeout(row, stream, MigrationsLockFix);
            }

            // Each read is logged by EF, so a wait that has been reported looks less often.
            await Task.Delay(poll, _time, cancellationToken);
            poll = logged ? ReportedMigrationsLockPoll : poll * 2 < LongestMigrationsLockPoll ? poll * 2 : LongestMigrationsLockPoll;
        }
    }

    private const string MigrationsLockFix =
        "the time is when the lock was taken, and it is never renewed; a host that starts or a 'fluentcms migrate' holds the " +
        "lock while it applies migrations, and one that stopped while it migrated left the row behind; check that no other host " +
        "and no 'fluentcms migrate' runs on the database, then delete the row with DELETE FROM \"__EFMigrationsLock\" and run " +
        "again; a migration that rebuilds a table may have been partly applied, so if the next run fails on a table or column " +
        "that already exists, restore the backup taken before the upgrade; a migration without a rebuild rolls back whole";

    private const string EfApplicationLock = "EF Core's migrations lock, the application lock __EFMigrationsLock that another session holds";

    private const string DatabaseMigrationsLock = "the migrations lock of FluentCMS, which another session of the database holds";

    private const string SessionLockFix =
        "another process is applying migrations: a host that starts or a 'fluentcms migrate' holds this lock while it applies " +
        "migrations, and the lock ends with its database session, so a process that stopped did not leave it behind; let that " +
        "process finish and run again, and if it does not finish, find the session that holds the lock on the database server " +
        "and what it runs";

    // A null stream is the wait of a whole run, before it has read what any stream has pending.
    private static TimeoutException MigrationsLockTimeout(string held, string? stream, string fix, Exception? inner = null) => new(
        $"{held}, was not released within {MigrationsLockWait.TotalMinutes:0} minutes, so " +
        $"{(stream is null ? "this run migrated no stream" : $"the {stream} stream was not migrated")}; {fix}.", inner);

    // EF waits for a lock that ends with its holder's session no longer than a command may run, 30 seconds by default, and its
    // timeout names nothing, and the lock of a whole run has no bound at all. So a provider takes such a lock with no timeout of
    // its own, and the runner bounds the wait as it bounds the wait for SQLite's row. A lock granted as the wait gives up is kept.
    private async Task<IAsyncDisposable?> WaitForSessionLockAsync(
        Func<CancellationToken, Task<IAsyncDisposable?>> take, string? stream, string held, CancellationToken cancellationToken)
    {
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var taking = take(giveUp.Token);
        var started = _time.GetTimestamp();
        var poll = FirstMigrationsLockPoll;
        var logged = false;
        while (!taking.IsCompleted && !cancellationToken.IsCancellationRequested)
        {
            var waited = _time.GetElapsedTime(started);
            if (!logged && waited >= MigrationsLockWaitLogged)
            {
                MigrationLog.WaitingForMigrationsLock(logger, stream ?? SystemStream, held, MigrationsLockWait.TotalMinutes, SessionLockFix);
                logged = true;
            }

            if (waited >= MigrationsLockWait)
            {
                await giveUp.CancelAsync();
                break;
            }

            await Task.WhenAny(taking, Task.Delay(poll, _time, cancellationToken));
            poll = poll * 2 < LongestMigrationsLockPoll ? poll * 2 : LongestMigrationsLockPoll;
        }

        try
        {
            return await taking is { } taken ? new SessionLock(taken, logger) : null;
        }
        catch (Exception exception) when (giveUp.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw MigrationsLockTimeout(held, stream, SessionLockFix, exception);
        }
    }

    // A release that threw would replace the outcome of what ran under the lock.
    private sealed class SessionLock(IAsyncDisposable taken, ILogger logger) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await taken.DisposeAsync();
            }
            catch (Exception exception)
            {
                MigrationLog.MigrationsLockNotReleased(logger, exception.GetType().Name, exception);
            }
        }
    }

    // With whether it recorded the schema history, which it does when it applied every change and, for a host that schema
    // apply serves, the history says none is lost.
    private async Task<(SchemaSyncReport Report, bool Recorded)> SyncAsync(SchemaModel target, CancellationToken cancellationToken)
    {
        // The host's context for the target schema, so that its model maps the plugins' tables as the host's does.
        await using var scope = scopes.CreateAsyncScope();
        await using var context = new CmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmsDbContext>>().WithSchema(target));

        var prefixes = PluginTablePrefixes(scope.ServiceProvider);
        var diff = await ContentSchemaDiff.CompareAsync(context, provider.SchemaReader, prefixes, cancellationToken);
        if (diff.Additive.Count > 0)
        {
            // Nodes that start together diff the same database, and the second to create a table would fail on it. The
            // lock waits for the first, and the diff taken under it leaves out what the first applied.
            await using var held = await locks.TryAcquireAsync(SchemaSyncLock, SchemaSyncWait, cancellationToken) ?? throw SchemaSyncBusy();
            using var guarded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, held.Lost);

            diff = await ContentSchemaDiff.CompareAsync(context, provider.SchemaReader, prefixes, guarded.Token);
            if (diff.Additive.Count > 0)
            {
                var commands = context.GetService<IMigrationsSqlGenerator>().Generate(diff.Additive, context.GetService<IDesignTimeModel>().Model);
                await context.GetService<IMigrationCommandExecutor>().ExecuteNonQueryAsync(commands, context.GetService<IRelationalConnection>(), guarded.Token);
            }
        }

        var applied = diff.Additive.Select(Describe).ToList();
        foreach (var change in applied)
        {
            MigrationLog.SchemaSyncApplied(logger, change);
        }

        foreach (var change in diff.NotApplied)
        {
            MigrationLog.SchemaSyncNotApplied(logger, change);
        }

        var recorded = diff.NotApplied.Count == 0 && await _history.RecordAfterSyncAsync(target, UsesSchemaApplyAsync, cancellationToken);
        return (new SchemaSyncReport(applied, diff.NotApplied), recorded);
    }

    private static string Describe(MigrationOperation operation) => operation switch
    {
        CreateTableOperation table => $"create table {table.Name}",
        AddColumnOperation column => $"add column {column.Name} to table {column.Table}",
        CreateIndexOperation index => $"create index {index.Name} on table {index.Table}",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation.GetType().Name, null),
    };

    // An index that is not unique, with the pending migration that drops or renames it and the statement that makes it again.
    private sealed record NeededIndex(SchemaPart Part, string Migration, string Statement);

    // What the check found in the database. A reader that reads the current schema alone leaves every table that a model puts in
    // a schema it names out of the check.
    private sealed record FoundTables(IReadOnlyDictionary<string, DatabaseTable> Tables, TableNames Names, bool ReadsOtherSchemas);

    private sealed record Stream(string Name, Func<IServiceProvider, DbContext> ResolveContext);
}
