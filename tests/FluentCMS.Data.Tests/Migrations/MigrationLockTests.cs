using System.Data.Common;
using System.Threading.Channels;
using FluentCMS.Core.Commands;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Data.Tests.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Migrations;

// EF locks a SQLite database for its migrations with the row of __EFMigrationsLock, which a process that is killed while it
// migrates leaves behind, and EF then waits for it without end (#3177).
public sealed class MigrationLockTests : IDisposable
{
    private const string Production = "Production";

    private const string Because = "EF's migrations lock, a row on SQLite only";

    private readonly SqliteFileDatabase _database = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _database.Dispose();

    // Through EF itself and never released, as by a process killed while it migrates; the time EF wrote in the row.
    private async Task<string> LeaveLockAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        _ = await context.GetService<IHistoryRepository>().AcquireDatabaseLockAsync(Token);
        return _database.ReadStrings("select \"Timestamp\" from \"__EFMigrationsLock\"").ShouldHaveSingleItem();
    }

    // A bound of its own, so that a wait without end fails the test as a cancellation rather than hanging it.
    private static CancellationTokenSource Bound()
    {
        var bound = CancellationTokenSource.CreateLinkedTokenSource(Token);
        bound.CancelAfter(TimeSpan.FromSeconds(60));
        return bound;
    }

    // The runner's monotonic clock runs a thousand times fast, so the 15 minutes of its wait pass within a second or two.
    private IHost FastHost(Dictionary<string, string?>? settings, Logs logs)
    {
        var clock = new FastMonotonicClock(null);
        return _database.CreateHost(ArticleSchemas.Titled, Production, GeneratedMigrations.CompileFirst(ArticleSchemas.Titled), settings, services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<ILoggerProvider>(logs);
        });
    }

    [SqliteFact(Because)]
    public async Task AStartGivesUpOnALockRowLeftBehindAndNamesIt()
    {
        var logs = new Logs();
        using var host = FastHost(null, logs);
        var written = await LeaveLockAsync(host);
        using var bound = Bound();

        var exception = await Should.ThrowAsync<TimeoutException>(host.StartAsync(bound.Token));

        exception.Message.ShouldStartWith($"EF Core's migrations lock, the row of __EFMigrationsLock written at {written}, was not released within 15 minutes, so the system stream was not migrated;");
        exception.Message.ShouldContain("the time is when the lock was taken, and it is never renewed;");
        exception.Message.ShouldContain("check that no other host and no 'fluentcms migrate' runs on the database, then delete the row with DELETE FROM \"__EFMigrationsLock\"");
        logs.Messages(9305).ShouldHaveSingleItem().ShouldStartWith($"The system stream waits for EF Core's migrations lock, the row of __EFMigrationsLock written at {written};");
        _database.Tables().ShouldNotContain("cms_role");
    }

    [SqliteFact(Because)]
    public async Task MigrateGivesUpOnALockRowLeftBehindAndNamesIt()
    {
        using var host = FastHost(new() { ["FluentCms:Database:MigrateOnStartup"] = "false" }, new Logs());
        var written = await LeaveLockAsync(host);
        using var bound = Bound();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await CommandRunner.RunAsync(host.Services, [CommandRunner.Prefix, "migrate"], output, error, bound.Token);

        exitCode.ShouldBe(1);
        error.ToString().ShouldStartWith("FCMS3302: 'fluentcms migrate' failed: TimeoutException: ");
        error.ToString().ShouldContain($"the row of __EFMigrationsLock written at {written}, was not released within 15 minutes");
        _database.Tables().ShouldNotContain("cms_role");
    }

    [SqliteFact(Because)]
    public async Task AStartWaitsForTheRowToGoAndThenMigrates()
    {
        var reads = new LockReads();
        using var host = _database.CreateHost(
            ArticleSchemas.Titled,
            Production,
            GeneratedMigrations.CompileFirst(ArticleSchemas.Titled),
            configure: cms => cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(reads)));
        await LeaveLockAsync(host);
        using var bound = Bound();

        var start = host.StartAsync(bound.Token);

        // Two reads of the row: the start found the lock held, waited, and looked again.
        await reads.NextAsync(2);
        start.IsCompleted.ShouldBeFalse();
        _database.Execute("DELETE FROM \"__EFMigrationsLock\"");

        await start;

        _database.Tables().ShouldContain("cms_role");
        _database.ReadStrings("select count(*) from \"__EFMigrationsLock\"").ShouldBe(["0"]);
        await host.StopAsync(Token);
    }

    // The runner reads what is pending first, and takes the lock only for a stream that has something to apply.
    [SqliteFact(Because)]
    public async Task AStartWithNothingPendingLeavesTheRowAlone()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        using (var first = _database.CreateHost(ArticleSchemas.Titled, Production, migrations))
        {
            await first.StartAsync(Token);
            await first.StopAsync(Token);
        }

        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, migrations);
        var written = await LeaveLockAsync(host);
        using var bound = Bound();

        await host.StartAsync(bound.Token);

        _database.ReadStrings("select \"Timestamp\" from \"__EFMigrationsLock\"").ShouldBe([written]);
        await host.StopAsync(Token);
    }

    // The rebuild of a table commits before it makes the table's indexes again, and a host of an earlier version, for which
    // nothing is pending, looks at the database in between (#4349).
    [SqliteTheory(Because)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADatabaseInWhichANewerVersionRebuildsATableIsNotRefused(bool endsBeforeTheLockIsRead)
    {
        var pause = new RebuildPause();
        using var upgrading = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services =>
        {
            RebuildPlugin.Add(services, _database);
            services.ConfigureDbContext<RebuildDbContext>(options => options.AddInterceptors(pause));
        });
        await MigrateRebuildToAsync(upgrading, RebuildPlugin.InitialId);
        var logs = new Logs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services =>
        {
            EarlierRebuildPlugin.Add(services, _database);
            services.AddSingleton<ILoggerProvider>(logs);
        });
        pause.On = true;
        var upgrade = Task.Run(() => MigrateRebuildToAsync(upgrading, RebuildPlugin.RequireTitleId), Token);
        await pause.Reached.WaitAsync(TimeSpan.FromSeconds(30), Token);
        _database.ReadStrings($"select name from sqlite_master where name = '{RebuildPlugin.TitleIndex}'").ShouldBeEmpty();
        var catalog = new CatalogReader(host.Services.GetRequiredService<IDataProvider>().SchemaReader, afterFirstRead: async () =>
        {
            if (endsBeforeTheLockIsRead)
            {
                pause.End();
                await upgrade;
            }
        });
        var runner = InterceptedProvider.Runner(host.Services, (member, value) =>
        {
            if (member == nameof(IDataProvider.ReadMigrationsLockAsync))
            {
                pause.End();
            }

            return member == $"get_{nameof(IDataProvider.SchemaReader)}" ? catalog : value;
        });
        using var bound = Bound();

        await runner.RefuseEarlierBaselineAsync(bound.Token);

        await upgrade;
        logs.Messages(9310).Count.ShouldBe(endsBeforeTheLockIsRead ? 0 : 1);
        _database.ReadStrings($"select name from sqlite_master where name = '{RebuildPlugin.TitleIndex}'").ShouldHaveSingleItem();
    }

    // What is missing is not hidden by a row that a stopped process left, only refused later.
    [SqliteFact(Because)]
    public async Task ALockRowLeftBehindOnlyDelaysARefusal()
    {
        var logs = new Logs();
        using var host = FastHost(new() { ["FluentCms:Database:MigrateOnStartup"] = "false" }, logs);
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);
        _database.Execute("drop table cms_autosave");
        var written = await LeaveLockAsync(host);
        using var bound = Bound();

        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.RefuseEarlierBaselineAsync(bound.Token))).Message.ShouldContain("but lacks cms_autosave; ");

        logs.Messages(9310).ShouldHaveSingleItem().ShouldContain($"the row of __EFMigrationsLock written at {written}.");
    }

    // The host's clock says how long the rebuild has gone on (#4373): just short of the 30 seconds the check still waits, and the
    // row goes; at 30 seconds it refuses the database, which it accepts once the rebuild has ended.
    [SqliteTheory(Because)]
    [InlineData(29)]
    [InlineData(30)]
    public async Task TheCheckWaitsForARebuildForThirtySeconds(int seconds)
    {
        var pause = new RebuildPause();
        using var upgrading = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services =>
        {
            RebuildPlugin.Add(services, _database);
            services.ConfigureDbContext<RebuildDbContext>(options => options.AddInterceptors(pause));
        });
        await MigrateRebuildToAsync(upgrading, RebuildPlugin.InitialId);
        var clock = new SteppedClock();
        var logs = new Logs();
        var reads = new LockReads();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services =>
        {
            EarlierRebuildPlugin.Add(services, _database);
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddSingleton<TimeProvider>(clock);
            services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(reads));
        });
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        pause.On = true;
        var upgrade = Task.Run(() => MigrateRebuildToAsync(upgrading, RebuildPlugin.RequireTitleId), Token);
        await pause.Reached.WaitAsync(TimeSpan.FromSeconds(30), Token);
        using var bound = Bound();

        var check = runner.RefuseEarlierBaselineAsync(bound.Token);
        await reads.NextAsync(1);
        clock.Elapsed = TimeSpan.FromSeconds(seconds);
        if (seconds < 30)
        {
            await reads.NextAsync(3);
            check.IsCompleted.ShouldBeFalse();
        }
        else
        {
            (await Should.ThrowAsync<FluentCmsConfigurationException>(() => check)).Message.ShouldContain($"but lacks index {RebuildPlugin.TitleIndex}; ");
        }

        pause.End();
        await upgrade;
        await (seconds < 30 ? check : runner.RefuseEarlierBaselineAsync(bound.Token));

        logs.Messages(9310).ShouldHaveSingleItem();
    }

    // The log says it too, at a level that a host can leave out (#4373). The report stays alone on the output.
    [SqliteFact(Because)]
    public async Task DoctorSaysThatItWaitsForTheLock()
    {
        using var host = FastHost(new() { ["FluentCms:Database:MigrateOnStartup"] = "false" }, new Logs());
        await host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);
        _database.Execute("drop table cms_autosave");
        var written = await LeaveLockAsync(host);
        using var bound = Bound();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await CommandRunner.RunAsync(host.Services, [CommandRunner.Prefix, "doctor", "--json"], output, error, bound.Token);

        exitCode.ShouldBe(1);
        error.ToString().ShouldStartWith("Something seems to be missing from the database, but another process may be applying a migration: waiting up to 30 seconds " +
            $"for EF Core's migrations lock, the row of __EFMigrationsLock written at {written}.{Environment.NewLine}FCMS3325: the host would not start: FCMS1309: ");
        output.ToString().Trim().ShouldStartWith("{");
        output.ToString().Trim().ShouldNotContain("\n");
    }

    private static async Task MigrateRebuildToAsync(IHost host, string migration)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RebuildDbContext>().Database.GetService<IMigrator>().MigrateAsync(migration, Token);
    }

    // The read of the lock leaves a database that does not exist yet to EF, which creates it in WAL mode, also for a host
    // that keeps the rollback journal and so sets no journal mode itself.
    [SqliteFact(Because)]
    public async Task AFirstStartCreatesTheDatabaseInWalModeAsEfDoes()
    {
        using var database = new SqliteFileDatabase(writeAheadLog: false);
        using var host = database.CreateHost(ArticleSchemas.Titled, Production, GeneratedMigrations.CompileFirst(ArticleSchemas.Titled));

        await host.StartAsync(Token);

        database.ReadStrings("PRAGMA journal_mode").ShouldBe(["wal"]);
        await host.StopAsync(Token);
    }

    // A monotonic clock that stands still until the test moves it. Timers and the wall clock stay real.
    private sealed class SteppedClock : TimeProvider
    {
        private long _ticks;

        public TimeSpan Elapsed
        {
            set => Interlocked.Exchange(ref _ticks, value.Ticks);
        }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        private readonly List<(int EventId, string Message)> _messages = [];

        public List<string> Messages(int eventId)
        {
            lock (_messages)
            {
                return [.. _messages.Where(message => message.EventId == eventId).Select(message => message.Message)];
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_messages)
            {
                _messages.Add((eventId.Id, formatter(state, exception)));
            }
        }
    }

    // Signals each read of the lock's row, which a start waiting for the lock repeats while the row is there.
    private sealed class LockReads : DbCommandInterceptor
    {
        private readonly Channel<bool> _reads = Channel.CreateUnbounded<bool>();

        public async Task NextAsync(int count)
        {
            for (var read = 0; read < count; read++)
            {
                await _reads.Reader.ReadAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Token);
            }
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"__EFMigrationsLock\"", StringComparison.Ordinal))
            {
                _reads.Writer.TryWrite(true);
            }

            return ValueTask.FromResult(result);
        }
    }

    // Holds a migration just before it makes the unique index of the table again.
    private sealed class RebuildPause : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _end = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool On { get; set; }

        public Task Reached => _reached.Task;

        public void End() => _end.TrySetResult();

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (On && command.CommandText.Contains("CREATE UNIQUE INDEX", StringComparison.Ordinal))
            {
                _reached.TrySetResult();
                await _end.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
