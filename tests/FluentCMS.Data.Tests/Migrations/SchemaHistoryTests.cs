using System.Collections.Concurrent;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Migrations;

public sealed class SchemaHistoryTests : IDisposable
{
    // Leaves a history that no read or write of it can use. Its table stays, since a start refuses a system stream that lacks
    // a table of its baseline (FCMS1308); its columns are the one set that check leaves out.
    internal const string UnreadableHistory = "alter table cms_schema_history drop column hash";

    private const string Production = "Production";

    private static readonly Dictionary<string, string?> NoMigrationOnStartup = new() { ["FluentCms:Database:MigrateOnStartup"] = "false" };

    private static readonly Dictionary<string, string?> MigrationOnStartup = new() { ["FluentCms:Database:MigrateOnStartup"] = "true" };

    private readonly TestDatabase _database = TestDatabase.Create();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _database.Dispose();

    private static Action<IServiceCollection> Capture(CapturedLogs logs) => services => services.AddSingleton<ILoggerProvider>(logs);

    private static async Task<List<SchemaHistoryRow>> RowsAsync(IHost host)
    {
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        return [.. (await context.Set<SchemaHistoryRow>().AsNoTracking().ToListAsync(Token)).OrderBy(row => row.Id)];
    }

    private static async Task StartAndStopAsync(IHost host)
    {
        using (host)
        {
            await host.StartAsync(Token);
            await host.StopAsync(Token);
        }
    }

    [Fact]
    public async Task ApplyingContentMigrationsWritesTheSnapshotAndItsHash()
    {
        var before = DateTimeOffset.UtcNow;
        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, GeneratedMigrations.CompileFirst(ArticleSchemas.Titled));
        await host.StartAsync(Token);

        var row = (await RowsAsync(host)).ShouldHaveSingleItem();
        var expected = SchemaSnapshot.Of(ArticleSchemas.Titled);
        row.Hash.ShouldBe(expected.Hash);
        row.Snapshot.ShouldBe(expected.Json);
        SchemaSnapshot.HashOf(row.Snapshot).ShouldBe(row.Hash);
        row.AppliedAt.ShouldBeGreaterThanOrEqualTo(before.AddSeconds(-1));
        row.FluentcmsVersion.ShouldNotBeNullOrWhiteSpace();
        row.FluentcmsVersion.ShouldNotContain('+');
        _database.Columns("cms_schema_history").ShouldBe(["applied_at", "fluentcms_version", "hash", "id", "snapshot", "source"]);
    }

    [Fact]
    public async Task ARestartWithTheSameSchemaAddsNoRow()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));

        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, migrations);
        await host.StartAsync(Token);

        (await RowsAsync(host)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task ANewMigrationAddsANewestRow()
    {
        var first = GeneratedMigrations.Scaffold(ArticleSchemas.Titled, "Initial");
        var firstAssembly = GeneratedMigrations.Compile(first.MigrationCode, first.MetadataCode, first.SnapshotCode);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, firstAssembly));

        var second = GeneratedMigrations.Scaffold(ArticleSchemas.WithSubtitle, "AddSubtitle", firstAssembly);
        var secondAssembly = GeneratedMigrations.Compile(first.MigrationCode, first.MetadataCode, second.MigrationCode, second.MetadataCode, second.SnapshotCode);
        using var host = _database.CreateHost(ArticleSchemas.WithSubtitle, Production, secondAssembly);
        await host.StartAsync(Token);

        (await RowsAsync(host)).Select(row => row.Hash).ShouldBe([SchemaSnapshot.Of(ArticleSchemas.Titled).Hash, SchemaSnapshot.Of(ArticleSchemas.WithSubtitle).Hash]);
    }

    [Fact]
    public async Task AChangeTheDatabaseDoesNotStoreIsRecordedWhenStartupMigrates()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));

        using var host = _database.CreateHost(ArticleSchemas.TitledAndRequired, Production, migrations);
        await host.StartAsync(Token);

        (await RowsAsync(host)).Last().Hash.ShouldBe(SchemaSnapshot.Of(ArticleSchemas.TitledAndRequired).Hash);
    }

    [Fact]
    public async Task MigrateRecordsTheSchemaWhenStartupDoesNot()
    {
        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, GeneratedMigrations.CompileFirst(ArticleSchemas.Titled), NoMigrationOnStartup);

        await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));
        await host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);

        (await RowsAsync(host)).ShouldHaveSingleItem().Hash.ShouldBe(SchemaSnapshot.Of(ArticleSchemas.Titled).Hash);
    }

    [SqliteFact("schema sync, which only SQLite supports")]
    public async Task DevelopmentSyncRecordsTheSchemaOnceAndNoMore()
    {
        using var host = _database.CreateHost(ArticleSchemas.Titled, Environments.Development);
        await host.StartAsync(Token);
        (await RowsAsync(host)).Count.ShouldBe(1);

        await host.Services.GetRequiredService<MigrationRunner>().SyncContentSchemaAsync(ArticleSchemas.Titled, Token);

        (await RowsAsync(host)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task StartupLogsTheDriftBetweenTheCodeAndTheLastAppliedSnapshot()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        var logs = new CapturedLogs();

        using var host = _database.CreateHost(ArticleSchemas.TitledAndRequired, Production, migrations, NoMigrationOnStartup, Capture(logs));
        await host.StartAsync(Token);

        var drift = logs.Warnings.ShouldHaveSingleItem();
        drift.ShouldContain("field 'article.title' changed (required)");
        drift.ShouldContain(SchemaSnapshot.Of(ArticleSchemas.Titled).Hash);
        drift.ShouldContain(SchemaSnapshot.Of(ArticleSchemas.TitledAndRequired).Hash);
        (await RowsAsync(host)).Count.ShouldBe(1);
    }

    // A host without content migrations has its schema recorded by schema apply, which a start of either kind asks for: one
    // that migrates records nothing, so it logs what one that does not would. Neither type needs a table.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStartOfAHostWithoutContentMigrationsRecordsNothingAndAsksForSchemaApply(bool migrateOnStartup)
    {
        Dictionary<string, string?> settings = new() { ["FluentCms:Database:MigrateOnStartup"] = migrateOnStartup ? "true" : "false" };
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.NoTypes, Production, settings: MigrationOnStartup));
        var empty = new CapturedLogs();

        using (var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, settings: settings, services: Capture(empty)))
        {
            await host.StartAsync(Token);
            (await RowsAsync(host)).ShouldBeEmpty();
            await host.Services.GetRequiredService<MigrationRunner>().RecordSchemaAsync(Token);
            await host.StopAsync(Token);
        }

        empty.Informations.ShouldContain("The schema history is empty, so the schema in code cannot be compared; run 'fluentcms schema apply' to record it.");
        var drifted = new CapturedLogs();
        var withComponent = SampleSchema.NewBuilder().AddComponent("seo", type => type.Field("title", "text")).Build();

        using var changed = _database.CreateHost(withComponent, Production, settings: settings, services: Capture(drifted));
        await changed.StartAsync(Token);

        drifted.Warnings.ShouldHaveSingleItem().ShouldEndWith("component 'seo' added. Run 'fluentcms schema apply' to apply and record it.");
        (await RowsAsync(changed)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task NoDriftLogsNothing()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        var logs = new CapturedLogs();

        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, migrations, NoMigrationOnStartup, Capture(logs));
        await host.StartAsync(Token);

        logs.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUnreadableStoredSnapshotIsReportedAndDoesNotStopStartup()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        _database.Execute("update cms_schema_history set hash = 'x', snapshot = 'not json'");
        var logs = new CapturedLogs();

        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, migrations, NoMigrationOnStartup, Capture(logs));
        await host.StartAsync(Token);

        logs.Warnings.ShouldHaveSingleItem().ShouldContain("the stored snapshot cannot be read");
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("5")]
    [InlineData("{\"collections\":5}")]
    [InlineData("{\"collections\":[{\"fields\":[]}]}")]
    [InlineData("{\"collections\":[{\"name\":\"\\ud800\",\"fields\":[]}]}")]
    public async Task AStoredSnapshotOfAnotherShapeDoesNotStopStartup(string stored)
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        _database.Execute($"update cms_schema_history set hash = 'x', snapshot = '{stored}'");
        var logs = new CapturedLogs();

        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, migrations, NoMigrationOnStartup, Capture(logs));
        await host.StartAsync(Token);

        logs.Warnings.ShouldHaveSingleItem().ShouldContain("the stored snapshot cannot be read");
    }

    [Fact]
    public async Task AStoredSnapshotOfAnotherShapeDoesNotStopRecording()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        _database.Execute("update cms_schema_history set hash = 'x', snapshot = '[]'");

        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, migrations);
        await host.StartAsync(Token);

        (await RowsAsync(host)).Last().Hash.ShouldBe(SchemaSnapshot.Of(ArticleSchemas.Titled).Hash);
    }

    [Fact]
    public async Task ARecordThatCannotBeWrittenIsLoggedAndStartupGoesOn()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        _database.Execute(UnreadableHistory);
        var logs = new CapturedLogs();

        using var host = _database.CreateHost(ArticleSchemas.TitledAndRequired, Production, migrations, services: Capture(logs));
        await Should.NotThrowAsync(() => host.StartAsync(Token));

        var warning = logs.Warnings.ShouldHaveSingleItem();
        warning.ShouldContain("not recorded");
        warning.ShouldContain(TestProvider.DriverException);
    }

    [Fact]
    public async Task ADriftCheckThatCannotReadTheHistoryIsLoggedAndStartupGoesOn()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        _database.Execute(UnreadableHistory);
        var logs = new CapturedLogs();

        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, migrations, NoMigrationOnStartup, Capture(logs));
        await Should.NotThrowAsync(() => host.StartAsync(Token));

        var warning = logs.Warnings.ShouldHaveSingleItem();
        warning.ShouldContain("could not be compared");
        warning.ShouldContain(TestProvider.DriverException);
    }

    [Fact]
    public async Task NodesThatMigrateTogetherAddOneRow()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        _database.Execute("delete from cms_schema_history");

        var logs = new CapturedLogs();
        var hosts = Enumerable.Range(0, 4).Select(_ => _database.CreateHost(ArticleSchemas.Titled, Production, migrations, NoMigrationOnStartup, Capture(logs))).ToList();
        try
        {
            await Task.WhenAll(hosts.Select(host => Task.Run(() => host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token))));

            (await RowsAsync(hosts[0])).Count.ShouldBe(1);

            // A node that a server failed (a deadlock, a serialization failure) read again, rather than giving up.
            logs.Warnings.ShouldNotContain(message => message.Contains("was not recorded", StringComparison.Ordinal), string.Join(Environment.NewLine, logs.Warnings));
        }
        finally
        {
            hosts.ForEach(host => host.Dispose());
        }
    }

    [SqliteFact("schema sync, which only SQLite supports")]
    public async Task ARuntimeSyncIsRecorded()
    {
        using var host = _database.CreateHost(ArticleSchemas.Titled, Environments.Development);
        await host.StartAsync(Token);

        var report = await host.Services.GetRequiredService<MigrationRunner>().SyncContentSchemaAsync(ArticleSchemas.WithSubtitle, Token);

        report.NotApplied.ShouldBeEmpty();
        (await RowsAsync(host)).Select(row => row.Hash).ShouldBe([SchemaSnapshot.Of(ArticleSchemas.Titled).Hash, SchemaSnapshot.Of(ArticleSchemas.WithSubtitle).Hash]);
    }

    [Fact]
    public async Task TheNewestRowIsTheLastAddedWhateverTheClocksSay()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));
        Action<IServiceCollection> time = services => services.AddSingleton<TimeProvider>(clock);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations, services: time));

        clock.Now = clock.Now.AddMinutes(-5);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.TitledAndRequired, Production, migrations, services: time));
        var logs = new CapturedLogs();

        using var again = _database.CreateHost(ArticleSchemas.TitledAndRequired, Production, migrations, NoMigrationOnStartup, services => Capture(logs)(services));
        await again.StartAsync(Token);

        (await RowsAsync(again)).Count.ShouldBe(2);
        logs.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheDriftWarningCarriesNoValues()
    {
        var withDefault = SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("title", "text", field => field.DefaultValue("secret-default")))
            .Build();
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        var logs = new CapturedLogs();

        using var host = _database.CreateHost(withDefault, Production, migrations, NoMigrationOnStartup, Capture(logs));
        await host.StartAsync(Token);

        var warning = logs.Warnings.ShouldHaveSingleItem();
        warning.ShouldContain("field 'article.title' changed (defaultValue)");
        warning.ShouldNotContain("secret-default");
    }

    [Fact]
    public async Task AnEmptyHistoryIsReportedAsInformation()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await StartAndStopAsync(_database.CreateHost(ArticleSchemas.Titled, Production, migrations));
        _database.Execute("delete from cms_schema_history");
        var logs = new CapturedLogs();

        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, migrations, NoMigrationOnStartup, Capture(logs));
        await host.StartAsync(Token);

        logs.Warnings.ShouldBeEmpty();
        logs.Informations.ShouldContain(message => message.Contains("schema history is empty", StringComparison.Ordinal));
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CapturedLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message)> _messages = new();

        public IReadOnlyList<string> Warnings => Of(LogLevel.Warning);

        public IReadOnlyList<string> Informations => Of(LogLevel.Information);

        // Only what the history logs counts, through the logger of MigrationRunner. The rest of a started host logs too, in
        // the background: EF Core warns of a Take without OrderBy when the first host of the process compiles such a query.
        public ILogger CreateLogger(string categoryName) => categoryName == typeof(MigrationRunner).FullName ? new Logger(_messages) : NullLogger.Instance;

        public void Dispose()
        {
        }

        private List<string> Of(LogLevel level) => [.. _messages.Where(entry => entry.Level == level).Select(entry => entry.Message)];

        private sealed class Logger(ConcurrentQueue<(LogLevel, string)> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue((logLevel, formatter(state, exception)));
        }
    }
}
