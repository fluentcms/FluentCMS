using System.Data.Common;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentCMS.Core.Commands;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Plugins;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Identity;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Plugins;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin may map a table to a schema that is not the connection's current one (#4381). What the check of the applied
// migrations finds there is the same as in the current one, and a refusal names the schema. SQLite leaves the schema out.
public sealed class PluginSchemaTests : IDisposable
{
    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly CapturedLogs _logs = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Entries => InTheOther(ApartPlugin.Entries);

    private static string CodeIndex => TestProvider.IsSqlite ? $"index {ApartPlugin.CodeIndex}" : $"index {ApartPlugin.CodeIndex} on {Entries}";

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task AHostWithAPluginTableInAnotherSchemaStartsAgain()
    {
        using (var first = CreateHost<ApartPlugin>(ApartStream.Add))
        {
            await first.StartAsync(Token);
            await first.StopAsync(Token);
        }

        using var second = CreateHost<ApartPlugin>(ApartStream.Add);
        await second.StartAsync(Token);
        await second.StopAsync(Token);

        using var output = new StringWriter();
        using var error = new StringWriter();
        await CommandRunner.RunAsync(second.Services, [CommandRunner.Prefix, "doctor"], output, error, Token);
        error.ToString().ShouldNotContain("the host would not start");
        _logs.Messages.ShouldNotContain(message => message.Contains(" lack ", StringComparison.Ordinal) || message.Contains(" lacks ", StringComparison.Ordinal));

        // The history of the plugin stays in the current schema, and both contexts read the table in the other.
        _database.Tables().ShouldContain(ApartPlugin.HistoryTable);
        using var scope = second.Services.CreateScope();
        foreach (var context in new DbContext[] { scope.ServiceProvider.GetRequiredService<PluginDbContext<ApartPlugin>>(), scope.ServiceProvider.GetRequiredService<CmsDbContext>() })
        {
            (await context.Set<Dictionary<string, object>>("ApartEntry").CountAsync(Token)).ShouldBe(0);
        }
    }

    [Theory]
    [InlineData(ApartPlugin.InitialId)]
    [InlineData(ApartPlugin.AddNoteId)]
    [InlineData(ApartPlugin.TidyId)]
    public async Task AWholeDatabaseWithAPluginTableInAnotherSchemaIsNotRefusedAfterAnyMigration(string applied)
    {
        using var host = CreateHost<ApartPlugin>(ApartStream.Add);
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await MigrateToAsync(host, applied);

        await runner.RefuseEarlierBaselineAsync(Token);
        await runner.MigrateAsync(Token);
        await runner.MigrateAsync(Token);

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
        _logs.Messages.ShouldNotContain(message => message.Contains(" lack ", StringComparison.Ordinal) || message.Contains(" lacks ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatIsMissingInAnotherSchemaIsRefusedWithItsSchema(bool pending)
    {
        using var host = CreateHost<ApartPlugin>(ApartStream.Add);
        await MigrateAsync(host, pending);

        DropIndex(ApartPlugin.CodeIndex);
        (await RefusalOfAsync(host)).ShouldStartWith($"FCMS1308: stream apart has applied its baseline {ApartPlugin.InitialId} but lacks {CodeIndex}; nothing was applied: ");

        _database.Execute($"alter table {Entries} drop column code");
        (await RefusalOfAsync(host)).ShouldStartWith($"FCMS1308: stream apart has applied its baseline {ApartPlugin.InitialId} but lacks {Entries}.code, {CodeIndex}; nothing was applied: ");

        _database.Execute($"drop table {Entries}");
        (await RefusalOfAsync(host)).ShouldStartWith($"FCMS1308: stream apart has applied its baseline {ApartPlugin.InitialId} but lacks {Entries}; nothing was applied: ");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ATableIsNotTakenForTheOneOfItsNameInAnotherSchema(bool pending, bool ofTheOther)
    {
        Assert.SkipWhen(TestProvider.IsSqlite, TestProvider.ServerOnlyReason("two schemas with a table of one name"));
        using var host = CreateHost<ApartPlugin>(ApartStream.Add);
        await MigrateAsync(host, pending);

        var table = ofTheOther ? InTheOther(ApartPlugin.Items) : ApartPlugin.Items;
        _database.Execute($"drop table {table}");

        (await RefusalOfAsync(host)).ShouldStartWith($"FCMS1308: stream apart has applied its baseline {ApartPlugin.InitialId} but lacks {table}; nothing was applied: ");
    }

    [Fact]
    public async Task ADroppedIndexInAnotherSchemaIsMadeAgainByTheStatementOfTheWarning()
    {
        using var host = CreateHost<ApartPlugin>(ApartStream.Add);
        await MigrateAsync(host, pending: false);
        DropIndex(ApartPlugin.NoteIndex);
        var runner = host.Services.GetRequiredService<MigrationRunner>();

        await runner.RefuseEarlierBaselineAsync(Token);

        var warning = _logs.Messages.Where(message => message.Contains("but lacks the indexes", StringComparison.Ordinal)).ShouldHaveSingleItem();
        warning.ShouldStartWith($"The apart stream has applied {ApartPlugin.AddNoteId} but lacks the indexes {ApartPlugin.NoteIndex}");
        _database.Execute(StatementIn(warning, ApartPlugin.NoteIndex));

        _logs.Messages.Clear();
        await runner.RefuseEarlierBaselineAsync(Token);
        _logs.Messages.ShouldNotContain(message => message.Contains("but lacks the indexes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMissingIndexInAnotherSchemaThatAPendingMigrationDropsIsRefusedWithItsStatement()
    {
        using var host = CreateHost<ApartPlugin>(ApartStream.Add);
        await MigrateAsync(host, pending: true);
        DropIndex(ApartPlugin.TitleIndex);

        var refusal = await RefusalOfAsync(host);

        refusal.ShouldStartWith($"FCMS1309: stream apart has applied its baseline {ApartPlugin.InitialId} but lacks index {ApartPlugin.TitleIndex}");
        refusal.ShouldContain($"and its pending migration {ApartPlugin.TidyId} drops or renames {ApartPlugin.TitleIndex}");
        _database.Execute(StatementIn(refusal, ApartPlugin.TitleIndex));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);
        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
    }

    // The contributor is a part of the model of CmsDbContext too, so the default schema it sets becomes that of the tables of
    // core, whose migrations made them in the current one. The migrations run, and the start then names the plugin.
    [Fact]
    public async Task ADefaultSchemaInAPluginsModelThatMovesTheTablesOfCoreIsRefused()
    {
        using var host = CreateHost<ShiftedPlugin>(ShiftedStream.Add);
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Database.MigrateAsync(Token);
        await scope.ServiceProvider.GetRequiredService<ShiftedDbContext>().Database.MigrateAsync(Token);

        await runner.RefuseEarlierBaselineAsync(Token);

        _database.Tables().ShouldContain(ShiftedPlugin.HistoryTable);
        var content = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        content.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Site))!.GetSchema().ShouldBe(ShiftedPlugin.Schema);
        if (TestProvider.IsSqlite)
        {
            await host.StartAsync(Token);
            await host.StopAsync(Token);
            return;
        }

        var refusal = (await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token))).Message;
        refusal.ShouldStartWith(MovedByTheShiftedPlugin);
        refusal.ShouldContain($"{ShiftedPlugin.Schema}.cms_");
        refusal.ShouldEndWith("with ToTable(name, schema).");

        using var output = new StringWriter();
        using var error = new StringWriter();
        await CommandRunner.RunAsync(host.Services, [CommandRunner.Prefix, "doctor"], output, error, Token);
        (output.ToString() + error).ShouldContain(refusal);
    }

    // The content migrations pass too, into the schema of the plugin, and the check of the content tables would name those.
    [Fact]
    public async Task ADefaultSchemaThatMovesTheTablesOfCoreIsNamedBeforeTheContentTablesItMoves()
    {
        Assert.SkipWhen(TestProvider.IsSqlite, TestProvider.ServerOnlyReason("a second schema"));
        var migration = ContentMigrationGenerator.Scaffold(
            () =>
            {
                var options = new DbContextOptionsBuilder<CmsDbContext>();
                ContentMigrations.Configure(options, TestProvider.Offline(), ArticleSchemas.Titled, typeof(CmsDbContext).Assembly, PluginModels.Of([new ShiftedModel()]));
                return new CmsDbContext(options.Options);
            },
            "Initial",
            GeneratedMigrations.Namespace);
        var migrations = GeneratedMigrations.Compile(migration.MigrationCode, migration.MetadataCode, migration.SnapshotCode);
        using var host = CreateHost<ShiftedPlugin>(ShiftedStream.Add, ArticleSchemas.Titled, migrations);

        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token))).Message.ShouldStartWith(MovedByTheShiftedPlugin);
    }

    // Each of the three reads of the check, and a fault that says nothing of a schema: one of the database, and one that an
    // execution strategy of EF wraps (#4390).
    [Theory]
    [InlineData(ReadOfTheCheck.History, true)]
    [InlineData(ReadOfTheCheck.History, false)]
    [InlineData(ReadOfTheCheck.Content, true)]
    [InlineData(ReadOfTheCheck.Content, false)]
    [InlineData(ReadOfTheCheck.System, true)]
    [InlineData(ReadOfTheCheck.System, false)]
    public async Task ACheckOfTheDefaultSchemaThatFailsRefusesNothing(ReadOfTheCheck read, bool ofTheDatabase)
    {
        Assert.SkipWhen(TestProvider.IsSqlite, TestProvider.ServerOnlyReason("a second schema"));
        var fault = new FaultyRead(read, ofTheDatabase ? new LostConnectionException() : new InvalidOperationException("wrapped"));
        using var host = CreateHost<ShiftedPlugin>(ShiftedStream.Add, fault: fault);
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);

        fault.Armed = true;
        await runner.RefuseMovedCoreTablesAsync(Token);

        fault.Armed.ShouldBeFalse("the read failed");
        _logs.Messages.ShouldContain(CheckFailed(fault.Exception));

        // The next run of the check has no fault, and the cause is proven.
        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.RefuseMovedCoreTablesAsync(Token))).Message.ShouldStartWith(MovedByTheShiftedPlugin);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHostStartsWhereTheCheckOfItsDefaultSchemaFails(bool ofTheDatabase)
    {
        Assert.SkipWhen(TestProvider.IsSqlite, TestProvider.ServerOnlyReason("a second schema"));
        var fault = new FaultyRead(ReadOfTheCheck.Content, ofTheDatabase ? new LostConnectionException() : new InvalidOperationException("wrapped"));
        using var host = CreateHost<LevelPlugin>((services, database) => SchemaStream.Add<LevelDbContext>(services, database, "level"), fault: fault);
        await host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);

        fault.Armed = true;
        await host.StartAsync(Token);
        await host.StopAsync(Token);

        _logs.Messages.ShouldContain(CheckFailed(fault.Exception));
    }

    // On SQL Server the name is in other letters than the schema's own, which are the same there.
    [Fact]
    public async Task ADefaultSchemaThatIsTheCurrentOneStarts()
    {
        for (var start = 0; start < 2; start++)
        {
            using var host = CreateHost<LevelPlugin>((services, database) => SchemaStream.Add<LevelDbContext>(services, database, "level"));
            await host.StartAsync(Token);
            await host.StopAsync(Token);
        }

        ShouldLackNothing();
    }

    [Fact]
    public async Task ADefaultSchemaThatTheSearchPathMakesTheCurrentOneStarts()
    {
        Assert.SkipUnless(TestProvider.IsPostgreSql, TestProvider.PostgreSqlOnlyReason("search_path"));
        _database.Execute($"create schema {ShiftedPlugin.Schema}");
        _database.Execute($"alter database \"{_database.ReadStrings("select current_database()").Single()}\" set search_path to {ShiftedPlugin.Schema}");
        using (var connection = new NpgsqlConnection(_database.ConnectionString))
        {
            NpgsqlConnection.ClearPool(connection);
        }

        for (var start = 0; start < 2; start++)
        {
            using var host = CreateHost<ShiftedPlugin>(ShiftedStream.Add);
            await host.StartAsync(Token);
            await host.StopAsync(Token);
        }

        _database.ReadStrings("select current_schema()").ShouldBe([ShiftedPlugin.Schema]);
        _database.Tables().ShouldContain("cms_site");
        ShouldLackNothing();
    }

    // PostgreSQL keeps the first 63 bytes of the name, which are those that the check has to look for.
    [Fact]
    public async Task ASchemaWithALongNameIsFoundByTheNameItHasInTheDatabase()
    {
        using var host = CreateHost((services, database) => SchemaStream.Add<LongDbContext>(services, database, "long"));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);

        await runner.MigrateAsync(Token);

        ShouldLackNothing();
        if (TestProvider.IsSqlite)
        {
            return;
        }

        var schema = TestProvider.IsPostgreSql ? LongDbContext.KeptByPostgreSql : LongDbContext.Schema;
        _database.Execute($"drop table {schema}.{LongDbContext.Rows}");
        (await RefusalOfAsync(host)).ShouldStartWith($"FCMS1308: stream long has applied its baseline {LongDbContext.InitialId} but lacks {schema}.{LongDbContext.Rows}; ");
    }

    [Fact]
    public async Task ATableMovedToAnotherSchemaIsLookedUpThere()
    {
        using var host = CreateHost((services, database) => SchemaStream.Add<MovedDbContext>(services, database, "moved"));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);

        await runner.MigrateAsync(Token);

        ShouldLackNothing();
        if (TestProvider.IsSqlite)
        {
            return;
        }

        // One of its name where it was is not taken for it.
        _database.Execute($"create table {MovedDbContext.Rows} (id int not null)");
        await runner.MigrateAsync(Token);
        _database.Execute($"drop table {InTheOther(MovedDbContext.Rows)}");
        (await RefusalOfAsync(host)).ShouldStartWith($"FCMS1309: stream moved has applied {MovedDbContext.MoveId} but lacks {InTheOther(MovedDbContext.Rows)}; ");
    }

    // The pending migration means the index of the other schema, and only its SQL says so.
    [Fact]
    public async Task ADroppedIndexIsNotTakenForTheOneOfItsNameThatAPendingMigrationDropsWithoutATable()
    {
        Assert.SkipUnless(TestProvider.IsPostgreSql, TestProvider.PostgreSqlOnlyReason("an index dropped without its table"));
        using var host = CreateHost((services, database) => SchemaStream.Add<TwinDbContext>(services, database, "twin"));
        using (var scope = host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<TwinDbContext>().Database.GetService<IMigrator>().MigrateAsync(TwinDbContext.InitialId, Token);
        }

        _database.Execute($"drop index {TwinDbContext.CodeIndex}");
        var runner = host.Services.GetRequiredService<MigrationRunner>();

        await runner.MigrateAsync(Token);

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
        _database.ReadStrings($"select schemaname from pg_indexes where indexname = '{TwinDbContext.CodeIndex}'").ShouldBeEmpty();
        _logs.Messages.ShouldContain($"The twin stream seems to lack index {TwinDbContext.CodeIndex} on {TwinDbContext.Rows}, but its migration {TwinDbContext.DropId} drops or renames the index {TwinDbContext.CodeIndex} without naming its table, and more than one table has an index of that name, so the stream is not checked until nothing is pending.");

        await runner.RefuseEarlierBaselineAsync(Token);
        _logs.Messages.ShouldContain(message => message.StartsWith("The twin stream has applied ", StringComparison.Ordinal)
            && message.Contains($" but lacks the indexes {TwinDbContext.CodeIndex}", StringComparison.Ordinal));
    }

    private static string CheckFailed(Exception exception) =>
        $"The check of the system stream for tables that the default schema of a plugin moves failed ({exception.GetType().Name}), so nothing is said of them.";

    private static string MovedByTheShiftedPlugin =>
        $"FCMS1523: The plugin 'shifted' ({typeof(ShiftedPlugin).FullName}) sets the default schema '{ShiftedPlugin.Schema}' in {typeof(ShiftedModel).FullName} with HasDefaultSchema. ";

    private void ShouldLackNothing() =>
        _logs.Messages.ShouldNotContain(message => message.Contains(" lack ", StringComparison.Ordinal) || message.Contains(" lacks ", StringComparison.Ordinal));

    private IHost CreateHost(Action<IServiceCollection, TestDatabase> addStream) =>
        _database.CreateHost(ArticleSchemas.NoTypes, "Production", services: services => addStream(services, _database), configure: cms => cms.Services.AddSingleton<ILoggerProvider>(_logs));

    private IHost CreateHost<TPlugin>(Action<IServiceCollection, TestDatabase> addStream, SchemaModel? schema = null, Assembly? contentMigrations = null, FaultyRead? fault = null)
        where TPlugin : class, IPlugin, new() =>
        _database.CreateHost(schema ?? ArticleSchemas.NoTypes, "Production", contentMigrations, services: services => addStream(services, _database), configure: cms =>
        {
            cms.AddPlugin<TPlugin>();
            cms.Services.AddSingleton<ILoggerProvider>(_logs);
            if (fault is not null)
            {
                cms.Services.ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(fault));
                cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(fault));
            }
        });

    private static async Task MigrateAsync(IHost host, bool pending)
    {
        if (pending)
        {
            await MigrateToAsync(host, ApartPlugin.InitialId);
        }
        else
        {
            await host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);
        }
    }

    private static async Task MigrateToAsync(IHost host, string migration)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ApartDbContext>().Database.GetService<IMigrator>().MigrateAsync(migration, Token);
    }

    private static async Task<string> RefusalOfAsync(IHost host) =>
        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token))).Message;

    private static string InTheOther(string name) => TestProvider.IsSqlite ? name : $"{ApartPlugin.Schema}.{name}";

    private void DropIndex(string index) => _database.Execute(TestProvider.IsSqlServer ? $"drop index {index} on {Entries}" : $"drop index {InTheOther(index)}");

    private static string StatementIn(string message, string index) => Regex.Match(message, $@"CREATE INDEX \W?{index}\W[^;]*;").Value;

    public enum ReadOfTheCheck
    {
        History,
        Content,
        System,
    }

    private sealed class LostConnectionException() : DbException("the connection was lost");

    // Fails the next such read once it is armed.
    private sealed class FaultyRead(ReadOfTheCheck read, Exception exception) : DbCommandInterceptor
    {
        public Exception Exception => exception;

        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            var text = read == ReadOfTheCheck.History ? "MigrationId" : StorageNames.RolePermission;
            if (Armed && eventData.Context is CmsDbContext == (read == ReadOfTheCheck.Content) && command.CommandText.Contains(text, StringComparison.Ordinal))
            {
                Armed = false;
                throw exception;
            }

            return ValueTask.FromResult(result);
        }
    }
}
