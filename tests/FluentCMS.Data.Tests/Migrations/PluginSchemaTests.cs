using System.Data.Common;
using System.Text.RegularExpressions;
using FluentCMS.Core.Commands;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Identity;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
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
    // core, whose migrations made them in the current one. The migrations run, and nothing else does.
    [Fact]
    public async Task ADefaultSchemaInAPluginsModelMovesTheTablesOfCoreInTheModelOfTheContent()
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

        (await Should.ThrowAsync<DbException>(() => content.Set<Site>().AnyAsync(Token))).Message.ShouldContain("cms_site");
        (await Should.ThrowAsync<Exception>(() => host.StartAsync(Token))).GetBaseException().Message.ShouldContain($"{ShiftedPlugin.Schema}.cms_");
    }

    private IHost CreateHost<TPlugin>(Action<IServiceCollection, TestDatabase> addStream)
        where TPlugin : class, IPlugin, new() =>
        _database.CreateHost(ArticleSchemas.NoTypes, "Production", services: services => addStream(services, _database), configure: cms =>
        {
            cms.AddPlugin<TPlugin>();
            cms.Services.AddSingleton<ILoggerProvider>(_logs);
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
}
