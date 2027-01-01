using System.Text.RegularExpressions;
using FluentCMS.Core.Commands;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Plugins;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Identity;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Plugins.AiAssist;
using FluentCMS.Plugins.Mcp;
using FluentCMS.Plugins.Media;
using FluentCMS.Plugins.MultiSite;
using FluentCMS.Plugins.Search;
using FluentCMS.Plugins.Webhooks;
using FluentCMS.Plugins.Workflows;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Migrations;

// Each system and plugin stream starts with one baseline migration, Initial, for each provider (#3052). The chains it replaced
// are kept here only as test data, in BeforeBaseline/{provider}/{stream}.sql: the SQL that 'dotnet ef migrations script' wrote
// for them before they were deleted. This class builds a database with that SQL and one with the baseline, on the provider of
// the run, and compares them, and it checks that a database of the chain is refused and left as it was.
public sealed partial class BaselineTests : IDisposable
{
    private const string Production = "Production";

    // In the order a host applies them.
    private static readonly (string Stream, Action<FluentCmsBuilder> Add)[] Streams =
    [
        (MigrationRunner.SystemStream, _ => { }),
        ("media", cms => cms.AddPlugin<MediaPlugin>()),
        ("webhooks", cms => cms.AddPlugin<WebhooksPlugin>()),
        ("mcp", cms => cms.AddPlugin<McpPlugin>()),
        ("multi-site", cms => cms.AddPlugin<MultiSitePlugin>()),
        ("ai", cms => cms.AddPlugin<AiAssistPlugin>()),
        ("search", cms => cms.AddPlugin<SearchPlugin>()),
    ];

    // What the chain left that the model does not say, so the baseline does not make it. A NOT NULL column that a migration
    // added to a table with rows got a default for those rows; EF writes the column's value on every insert.
    private static readonly (string Table, string Column)[] DefaultsOfAddedColumns = [("cms_role", "require_two_factor"), ("cms_webhooks_delivery", "manual")];

    // What a preview added to the baseline after the squash, which the chain never made: a preview does not upgrade a
    // database (10.4, H5), so a change of the model goes into the baseline until 1.0.0.
    private static readonly string[] TablesAddedToTheBaseline = ["cms_default_grant", "cms_user_preference", "cms_plugin_store"];
    private static readonly (string Table, string Column)[] ColumnsAddedToTheBaseline = [("cms_version", "author_kind"), ("cms_version", "author_name"), ("cms_media_asset", "owns_file"), ("cms_media_asset", "version"), ("cms_webhooks_subscription", "version"), ("cms_mcp_instruction", "version"), ("cms_mcp_prompt", "version"), ("cms_search_entry", "field"), ("cms_ai_usage", "principal_name"), ("cms_signing_key", "sequence"), ("cms_signing_key", "active_from"), ("cms_signing_key", "retired_at")];

    // What a migration after the baseline adds, which the chain never made: the baselines shipped in 1.0.0, and a change of a
    // model since is a migration of its own.
    private static readonly string[] TablesAddedAfterTheBaseline = ["cms_autosave", "cms__entry", "cms__entry_i18n", "cms__entry_index", "cms__entry_unique", "cms__schema_source"];
    private static readonly (string Table, string Column)[] ColumnsAddedAfterTheBaseline = [("cms_schema_history", "source"), ("cms_search_entry", "version"), ("cms_media_asset", "frames")];

    // Indexes added the same way, by the prefix of their catalog lines.
    private static readonly string[] IndexesAddedToTheBaseline = ["index:cms_media_asset.ix_cms_media_asset_site_owns_file:", "index:cms_webhooks_delivery.ix_cms_webhooks_delivery_queued:", "index:cms_job.ix_cms_job_status_completed:", "index:cms_outbox.ix_cms_outbox_failed:", "index:cms_outbox.ix_cms_outbox_handler_pending:", "index:cms_outbox.ix_cms_outbox_failed_available_at:", "index:cms_outbox.ix_cms_outbox_failed_handler:", "index:cms_signing_key.uq_cms_signing_key_use_sequence:"];

    // The keys, in order with their directions, and the filter of the core indexes added to the baseline, as every provider's
    // catalog line reads once quotes, brackets, parentheses, casts and spaces are taken out.
    private static readonly (string Index, string Keys, string? Filter)[] AddedIndexShapes =
    [
        ("index:cms_job.ix_cms_job_status_completed:", "status,completed_atdesc,id", null),
        ("index:cms_outbox.ix_cms_outbox_failed:", "sequencedesc,id", "status='failed'"),
        ("index:cms_outbox.ix_cms_outbox_handler_pending:", "handler,sequence,id", "status='pending'"),
        ("index:cms_outbox.ix_cms_outbox_failed_available_at:", "available_at,attempts", "status='failed'"),
        ("index:cms_outbox.ix_cms_outbox_failed_handler:", "handler", "status='failed'"),
        ("index:cms_signing_key.uq_cms_signing_key_use_sequence:", "use,sequence", null),
    ];

    // Without the index's name, which can hold a key's, as ix_cms_outbox_failed_handler does.
    private static string DefinitionOf(List<string> catalog, string index)
    {
        var line = catalog.Single(item => item.StartsWith(index, StringComparison.Ordinal))[index.Length..];
        return Normalized(line.Replace(index[(index.IndexOf('.', StringComparison.Ordinal) + 1)..^1], "", StringComparison.Ordinal));
    }

    // The whole key list of an index, and what it includes after it, so that a key too many or an included column fails the
    // comparison as a wrong key does. SQLite and PostgreSQL list the keys in the parentheses after the table, and SQL Server
    // in fields of its own.
    private static string KeysOf(List<string> catalog, string index)
    {
        var line = catalog.Single(item => item.StartsWith(index, StringComparison.Ordinal))[index.Length..];
        string keys;
        string included;
        if (TestProvider.IsSqlServer)
        {
            var fields = SqlServerKeys().Match(line);
            keys = fields.Groups["keys"].Value;
            included = fields.Groups["include"].Value;
        }
        else
        {
            var start = line.IndexOf('(', line.IndexOf(" ON ", StringComparison.OrdinalIgnoreCase));
            var end = start + 1;
            for (var depth = 1; depth > 0; end++)
            {
                depth += line[end] switch { '(' => 1, ')' => -1, _ => 0 };
            }

            keys = line[(start + 1)..(end - 1)];
            included = Include().Match(line[end..]).Groups["columns"].Value;
        }

        return Normalized(keys) + (included.Length == 0 ? "" : $"include:{Normalized(included)}");
    }

    [GeneratedRegex(":keys=(?<keys>[^:]*):include=(?<include>.*)$")]
    private static partial Regex SqlServerKeys();

    [GeneratedRegex(@"^\s*INCLUDE\s*\((?<columns>[^)]*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Include();

    private static string Normalized(string line) =>
        new([.. line.Replace("::text", "", StringComparison.Ordinal).ToLowerInvariant().Where(character => character is not ('"' or '[' or ']' or '(' or ')' or ' ' or '`'))]);

    // Indexes the baseline changed, each with a column the baseline's has and the chain's does not, and the whole line of the
    // baseline's on the provider of the run, so that its uniqueness and its other columns are held too.
    private static readonly (string Index, string Column, string Line)[] IndexesChangedInTheBaseline =
    [
        ("index:cms_search_entry.ux_cms_search_entry_document:", "field", TestProvider.Name switch
        {
            TestProvider.Sqlite => "createuniqueindexux_cms_search_entry_documentoncms_search_entrydocument_id,locale,state,field",
            TestProvider.PostgreSql => "createuniqueindexux_cms_search_entry_documentonpublic.cms_search_entryusingbtreedocument_id,locale,state,field",
            _ => "nonclustered:unique=1:pk=0:constraint=0:filter=:keys=document_id,locale,state,field:include=",
        }),
    ];

    // The chain raised the stamp of the Author role when it changed that role's seeded grants, so that a cached grant was
    // read again; the baseline seeds every role at its first stamp.
    private const string AuthorRole = "00000000-0000-7000-8000-000000000003";

    private readonly TestDatabase _database = TestDatabase.Create();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            if (TestProvider.IsSqlServer)
            {
                SetSnapshot(_database, true);
            }
        }
        finally
        {
            _database.Dispose();
        }
    }

    [Fact]
    public async Task TheBaselineBuildsWhatTheChainBeforeItBuilt()
    {
        using var baseline = TestDatabase.Create();
        if (TestProvider.IsSqlServer)
        {
            // From model, both databases have it on already, so the chain's database has it off to show that the chain turns
            // it on. SqlServerSnapshotTests show that the baseline does: turning it on ends the database's other sessions,
            // which would include the pooled ones of the runner here.
            SetSnapshot(_database, false);
        }

        foreach (var (stream, _) in Streams)
        {
            ApplyChain(_database, stream);
        }

        using (var host = baseline.CreateHost(ArticleSchemas.Titled, Production, configure: cms => Array.ForEach(Streams, stream => stream.Add(cms))))
        {
            var applied = await host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);
            applied.Select(migration => migration.Stream).Distinct().ShouldBe(Streams.Select(stream => stream.Stream));
            applied.DistinctBy(migration => migration.Stream).ShouldAllBe(migration => migration.Id.EndsWith("_Initial", StringComparison.Ordinal));
        }

        var chain = WithoutWhatTheModelDoesNotSay(DatabaseCatalog.Of(_database, historyRows: false));
        var built = WithoutWhatWasAddedToTheBaseline(DatabaseCatalog.Of(baseline, historyRows: false));

        chain.Except(built).ShouldBeEmpty("made by the chain and not by the baseline");
        built.Except(chain).ShouldBeEmpty("made by the baseline and not by the chain");
        chain.ShouldBe(built);

        // The indexes the baseline added are left out of that comparison, so their shape is checked here.
        var all = DatabaseCatalog.Of(baseline, historyRows: false);
        foreach (var (index, keys, filter) in AddedIndexShapes)
        {
            KeysOf(all, index).ShouldBe(keys, index);
            var line = DefinitionOf(all, index);
            if (filter is null)
            {
                line.ShouldNotContain("status='", Case.Sensitive, index);
            }
            else
            {
                line.ShouldContain(filter, Case.Sensitive, index);
            }
        }

        // What no scaffold writes, which the baseline carries by hand.
        if (TestProvider.IsSqlite)
        {
            built.ShouldContain(line => line.StartsWith("table:cms_search_entry_fts:CREATE VIRTUAL TABLE", StringComparison.Ordinal));
            built.Count(line => line.StartsWith("trigger:cms_search_entry.cms_search_entry_fts_", StringComparison.Ordinal)).ShouldBe(3);
        }
        else if (TestProvider.IsPostgreSql)
        {
            built.ShouldContain(line => line.StartsWith("index:cms_search_entry.ix_cms_search_entry_text:", StringComparison.Ordinal) && line.Contains("USING gin", StringComparison.Ordinal));
        }
        else
        {
            built.ShouldContain("option:read_committed_snapshot=1");
        }
    }

    // An index of that name on another key, on the right key with one more after it, and on another key with the right one
    // included, which SQLite cannot make.
    [Theory]
    [InlineData("sequence", null)]
    [InlineData("handler,sequence", null)]
    [InlineData("sequence", "handler")]
    public async Task TheShapeCheckFailsForAnIndexOfTheRightNameOnOtherKeys(string columns, string? include)
    {
        Assert.SkipWhen(include is not null && TestProvider.IsSqlite, "SQLite has no included columns.");
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production);
        await host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);
        var (index, keys, _) = AddedIndexShapes.Single(shape => shape.Index == "index:cms_outbox.ix_cms_outbox_failed_handler:");
        KeysOf(DatabaseCatalog.Of(_database, historyRows: false), index).ShouldBe(keys);

        var name = TestProvider.Quote("ix_cms_outbox_failed_handler");
        var table = TestProvider.Quote("cms_outbox");
        string Quoted(string list) => string.Join(", ", list.Split(',').Select(TestProvider.Quote));
        _database.Execute(TestProvider.IsSqlServer ? $"drop index {name} on {table}" : $"drop index {name}");
        _database.Execute($"create index {name} on {table} ({Quoted(columns)}){(include is null ? "" : $" include ({Quoted(include)})")} where {TestProvider.Quote("status")} = 'failed'");

        KeysOf(DatabaseCatalog.Of(_database, historyRows: false), index).ShouldNotBe(keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHostRefusesADatabaseOfTheChainAndAppliesNothing(bool migrateOnStartup)
    {
        ApplyChain(_database, MigrationRunner.SystemStream);
        var before = DatabaseCatalog.Of(_database, historyRows: true);

        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, settings: new() { ["FluentCms:Database:MigrateOnStartup"] = migrateOnStartup ? "true" : "false" });
        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));

        exception.Code.ShouldBe("FCMS1307");
        exception.Message.ShouldBe($"FCMS1307: stream system has applied {FirstOfChain(MigrationRunner.SystemStream)} but not its baseline {BaselineOf<SystemDbContext>(host.Services)}; {WhatToDo}");
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    [Fact]
    public async Task MigrateRefusesADatabaseOfTheChainAndAppliesNothing()
    {
        ApplyChain(_database, MigrationRunner.SystemStream);
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, settings: NoMigrationOnStartup);

        var (exitCode, output, error) = await RunAsync(host, "migrate");

        exitCode.ShouldBe(1);
        output.ShouldBeEmpty();
        error.ShouldBe($"FCMS1307: stream system has applied {FirstOfChain(MigrationRunner.SystemStream)} but not its baseline {BaselineOf<SystemDbContext>(host.Services)}; {WhatToDo}{Environment.NewLine}");
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    [Fact]
    public async Task DoctorNamesADatabaseOfTheChainAsAReasonTheHostWouldNotStart()
    {
        ApplyChain(_database, MigrationRunner.SystemStream);
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, settings: NoMigrationOnStartup);

        var (exitCode, _, error) = await RunAsync(host, "doctor");

        exitCode.ShouldBe(1);
        error.ShouldContain($"FCMS3325: the host would not start: FCMS1307: stream system has applied {FirstOfChain(MigrationRunner.SystemStream)} but not its baseline {BaselineOf<SystemDbContext>(host.Services)}; {WhatToDo}{Environment.NewLine}");
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    [Fact]
    public async Task APluginStreamOfTheChainIsRefusedOnADatabaseWhoseSystemStreamIsOnTheBaseline()
    {
        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, configure: cms => cms.AddPlugin<MediaPlugin>());
        using (var scope = host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Database.MigrateAsync(Token);
        }

        ApplyChain(_database, "media");
        var before = DatabaseCatalog.Of(_database, historyRows: true);

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token));

        exception.Message.ShouldBe($"FCMS1307: stream media has applied {FirstOfChain("media")} but not its baseline {BaselineOf<PluginDbContext<MediaPlugin>>(host.Services)}; {WhatToDo}");
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    // Until 1.0.0 a change of the model goes into the baseline, so a database made by an earlier build of it holds the
    // baseline in its history, has nothing pending and lacks what came since, as one without the dropped tables does.
    [Fact]
    public async Task ADatabaseOfAnEarlierBuildOfTheBaselineIsRefusedAndNothingIsApplied()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<MediaPlugin>()))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        _database.Execute($"drop table {TestProvider.Quote(TablesAddedToTheBaseline[0])}");
        _database.Execute($"drop table {TestProvider.Quote("cms_media_preset")}");
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<MediaPlugin>());
        var refusal = $"FCMS1308: stream system has applied its baseline {BaselineOf<SystemDbContext>(host.Services)} but lacks cms_default_grant; " +
            $"stream media has applied its baseline {BaselineOf<PluginDbContext<MediaPlugin>>(host.Services)} but lacks cms_media_preset; " +
            RestoreOrRecreate;

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));
        var (exitCode, _, error) = await RunAsync(host, "migrate");

        exception.Code.ShouldBe("FCMS1308");
        exception.Message.ShouldBe(refusal);
        exitCode.ShouldBe(1);
        error.ShouldBe(refusal + Environment.NewLine);
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    // A host that does not migrate takes no lock, so the order of its reads alone keeps it from refusing the database: the
    // other process applies the media stream just after the host first read the catalog.
    [Fact]
    public async Task ADatabaseThatAnotherProcessIsCreatingIsNotRefusedAsAnEarlierBaseline()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        using var creating = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<MediaPlugin>());
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, settings: NoMigrationOnStartup, configure: cms => cms.AddPlugin<MediaPlugin>());
        var catalog = new CatalogReader(
            host.Services.GetRequiredService<IDataProvider>().SchemaReader,
            afterFirstRead: () => creating.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token));
        var runner = InterceptedProvider.Runner(host.Services, (member, value) => member == $"get_{nameof(IDataProvider.SchemaReader)}" ? catalog : value);

        await runner.RunAtStartupAsync(Token);

        _database.Tables().ShouldContain("cms_media_preset");
    }

    // A column folded into a table the earlier build already made, as cms_version.author_kind (#3097), is missed the same way.
    [Fact]
    public async Task ADatabaseOfAnEarlierBuildOfTheBaselineThatLacksAColumnIsRefused()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        var (table, column) = ColumnsAddedToTheBaseline[0];
        _database.Execute($"alter table {TestProvider.Quote(table)} drop column {TestProvider.Quote(column)}");
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production);
        var refusal = $"FCMS1308: stream system has applied its baseline {BaselineOf<SystemDbContext>(host.Services)} but lacks {table}.{column}; " +
            RestoreOrRecreate;

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));
        var (exitCode, _, error) = await RunAsync(host, "migrate");

        exception.Code.ShouldBe("FCMS1308");
        exception.Message.ShouldBe(refusal);
        exitCode.ShouldBe(1);
        error.ShouldBe(refusal + Environment.NewLine);
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    // The same for a plugin stream: a media database of a build before owns_file (#3133).
    [Fact]
    public async Task AMediaDatabaseOfAnEarlierBuildOfTheBaselineThatLacksAColumnIsRefused()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<MediaPlugin>()))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        var (table, column) = ColumnsAddedToTheBaseline.Last(added => added.Table == "cms_media_asset");
        var index = TestProvider.Quote("ix_cms_media_asset_site_owns_file");
        _database.Execute(TestProvider.IsSqlServer ? $"drop index {index} on {TestProvider.Quote(table)}" : $"drop index {index}");
        _database.Execute($"alter table {TestProvider.Quote(table)} drop column {TestProvider.Quote(column)}");
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<MediaPlugin>());
        var refusal = $"FCMS1308: stream media has applied its baseline {BaselineOf<PluginDbContext<MediaPlugin>>(host.Services)} but lacks {table}.{column}; " +
            RestoreOrRecreate;

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));

        exception.Code.ShouldBe("FCMS1308");
        exception.Message.ShouldBe(refusal);
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    // And for the AI usage log of a build before principal_name (#3418), which 1.0.0-preview.1 made.
    [Fact]
    public async Task AnAiDatabaseOfAnEarlierBuildOfTheBaselineThatLacksAColumnIsRefused()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<AiAssistPlugin>()))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        var (table, column) = ColumnsAddedToTheBaseline.Last(added => added.Table == "cms_ai_usage");
        _database.Execute($"alter table {TestProvider.Quote(table)} drop column {TestProvider.Quote(column)}");
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<AiAssistPlugin>());
        var refusal = $"FCMS1308: stream ai has applied its baseline {BaselineOf<PluginDbContext<AiAssistPlugin>>(host.Services)} but lacks {table}.{column}; " +
            RestoreOrRecreate;

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));

        exception.Code.ShouldBe("FCMS1308");
        exception.Message.ShouldBe(refusal);
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    // An index folded into the baseline later, as ix_cms_job_status_completed (#3285), only makes what it serves read more
    // rows, so a database without it starts and the index is named (#3407). One made by the baseline names none.
    [Fact]
    public async Task ADatabaseOfAnEarlierBuildOfTheBaselineThatLacksAnIndexStartsAndNamesIt()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => Array.ForEach(Streams, stream => stream.Add(cms))))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        // The start that makes the database compares no index, since its migrations are still pending when it checks.
        var healthy = new CapturedLogs();
        using (var untouched = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms =>
        {
            Array.ForEach(Streams, stream => stream.Add(cms));
            cms.Services.AddSingleton<ILoggerProvider>(healthy);
        }))
        {
            await untouched.StartAsync(Token);
            await untouched.StopAsync(Token);
        }

        healthy.Messages.ShouldNotContain(message => LacksIndexes(message));

        const string index = "ix_cms_job_status_completed";
        DropIndex(index, "cms_job");
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs));

        await host.StartAsync(Token);
        await host.StopAsync(Token);

        logs.Messages.ShouldContain(message => message.StartsWith($"The system stream has applied {BaselineOf<SystemDbContext>(host.Services)} but lacks the indexes {index}. {MakeTheIndexes}CREATE INDEX ", StringComparison.Ordinal));
    }

    // An index of a later migration was removed after it ran (#4344): the warning names that migration, and the statement it
    // gives brings back an index of a baseline and one of a later migration alike.
    [Fact]
    public async Task ADroppedIndexIsNamedWithItsMigrationAndTheStatementThatMakesItAgain()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<WorkflowsPlugin>()))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        (string Stream, string Table, string Index)[] dropped = [("system", "cms_job", "ix_cms_job_status_completed"), ("workflows", "cms_workflows_state", "ix_cms_workflows_state_site_entered")];
        foreach (var (_, table, index) in dropped)
        {
            DropIndex(index, table);
        }

        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms =>
        {
            cms.AddPlugin<WorkflowsPlugin>();
            cms.Services.AddSingleton<ILoggerProvider>(logs);
        });
        var runner = host.Services.GetRequiredService<MigrationRunner>();

        await runner.RunAtStartupAsync(Token);

        var warnings = logs.Messages.Where(LacksIndexes).ToList();
        warnings.Count.ShouldBe(2);
        warnings[0].ShouldStartWith($"The system stream has applied {BaselineOf<SystemDbContext>(host.Services)} but lacks the indexes {dropped[0].Index}. {MakeTheIndexes}CREATE INDEX ");
        warnings[1].ShouldStartWith($"The workflows stream has applied {MigrationOf<PluginDbContext<WorkflowsPlugin>>(host.Services, "AddAssigneesAndNotifications")} but lacks the indexes {dropped[1].Index}. {MakeTheIndexes}CREATE INDEX ");

        foreach (var (stream, _, index) in dropped)
        {
            _database.Execute(StatementIn(warnings.Single(message => message.StartsWith($"The {stream} stream", StringComparison.Ordinal)), index));
        }

        logs.Messages.Clear();
        await runner.RunAtStartupAsync(Token);

        logs.Messages.ShouldNotContain(message => LacksIndexes(message));
    }

    // A later migration renamed the index, its table and its column (#4349), so on the servers the script of the stream makes it
    // only under the old names. The statement of the warning is that of the model.
    [Fact]
    public async Task ADroppedIndexThatALaterMigrationRenamedIsMadeAgainByTheStatementOfTheWarning()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services => IndexesPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        DropIndex(IndexesPlugin.HeadingIndex, IndexesPlugin.Entries);

        await runner.RefuseEarlierBaselineAsync(Token);

        var warning = logs.Messages.Where(LacksIndexes).ShouldHaveSingleItem();
        warning.ShouldStartWith($"The indexes stream has applied {IndexesPlugin.RenameId} but lacks the indexes {IndexesPlugin.HeadingIndex}. {MakeTheIndexes}CREATE INDEX ");
        _database.Execute(StatementIn(warning, IndexesPlugin.HeadingIndex));
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);

        logs.Messages.Clear();
        await runner.RefuseEarlierBaselineAsync(Token);
        logs.Messages.ShouldNotContain(message => LacksIndexes(message));
    }

    // Tidy drops one of the indexes and renames another, so it fails without them (#4349). The third is missing too, which no
    // pending migration minds, so it only gets its warning once nothing is pending.
    [Fact]
    public async Task AMissingIndexThatAPendingMigrationDropsOrRenamesIsRefusedWithTheStatementThatMakesIt()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services => IndexesPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await MigrateToAsync<IndexesDbContext>(host.Services, IndexesPlugin.RenameId);
        Array.ForEach([IndexesPlugin.HeadingIndex, IndexesPlugin.CodeIndex, IndexesPlugin.NoteIndex], index => DropIndex(index, IndexesPlugin.Entries));
        var before = DatabaseCatalog.Of(_database, historyRows: true);

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token));

        exception.Code.ShouldBe("FCMS1309");
        exception.Message.ShouldStartWith($"FCMS1309: stream indexes has applied its baseline {IndexesPlugin.InitialId} but lacks index {IndexesPlugin.CodeIndex}, {IndexesPlugin.NoteIndex}, " +
            $"and its pending migration {IndexesPlugin.TidyId} drops or renames {IndexesPlugin.CodeIndex}, {IndexesPlugin.NoteIndex}, which fails without it; nothing was applied: " +
            $"{MakeThenApply}CREATE INDEX ");
        exception.Message.ShouldNotContain(IndexesPlugin.HeadingIndex);
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);

        _database.Execute(StatementIn(exception.Message, IndexesPlugin.CodeIndex));
        _database.Execute(StatementIn(exception.Message, IndexesPlugin.NoteIndex));
        await runner.MigrateAsync(Token);
        logs.Messages.ShouldNotContain(message => LacksIndexes(message));
        await runner.MigrateAsync(Token);

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
        logs.Messages.Where(LacksIndexes).ShouldHaveSingleItem().ShouldContain($"lacks the indexes {IndexesPlugin.HeadingIndex}. ");
    }

    // The target model of AddMovedEntries has the index on the first table, where Move of another branch dropped it, and the
    // database has one of that name on the second (#4349). On SQL Server the third has its own, which something removed.
    [Fact]
    public async Task AnIndexOfTheSameNameOnAnotherTableIsNotTakenForTheOneThatIsMissing()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => MovedIndexPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await MigrateToAsync<MovedIndexDbContext>(host.Services, MovedIndexPlugin.AddEntriesId);

        await runner.RefuseEarlierBaselineAsync(Token);

        if (TestProvider.IsSqlServer)
        {
            DropIndex(MovedIndexPlugin.CodeIndex, MovedIndexPlugin.Third);
            (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message
                .ShouldBe($"FCMS1308: stream moved has applied its baseline {MovedIndexPlugin.InitialId} but lacks index {MovedIndexPlugin.CodeIndex} on {MovedIndexPlugin.Third}; {RestoreOrRecreate}");
            _database.Execute($"create unique index {MovedIndexPlugin.CodeIndex} on {MovedIndexPlugin.Third} (code)");
        }

        await runner.MigrateAsync(Token);

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();

        // The one that is lost is told from that of the other table (#4373).
        DropIndex(MovedIndexPlugin.CodeIndex, MovedIndexPlugin.Second);
        _database.Execute($"create unique index {MovedIndexPlugin.CodeIndex} on {MovedIndexPlugin.First} (code)");
        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message
            .ShouldContain($" but lacks index {MovedIndexPlugin.CodeIndex} on {MovedIndexPlugin.Second}; ");
    }

    // The statement keeps what the index filters and includes (#4373).
    [Fact]
    public async Task ADroppedIndexWithAFilterOrIncludedColumnsIsMadeAgainByTheStatementOfTheWarning()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services => ShapedIndexPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        Array.ForEach(ShapedIndexPlugin.Indexes, index => DropIndex(index, ShapedIndexPlugin.Rows));
        DatabaseCatalog.Of(_database, historyRows: true).ShouldNotBe(before);

        await runner.RefuseEarlierBaselineAsync(Token);

        var warning = logs.Messages.Where(LacksIndexes).ShouldHaveSingleItem();
        Array.ForEach(ShapedIndexPlugin.Indexes, index => _database.Execute(StatementIn(warning, index)));
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    // The statement is only the text of a message (#4373): the host starts as it does with one, and is refused as it is with one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStatementThatCannotBeGeneratedChangesOnlyTheMessage(bool pending)
    {
        using var built = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => IndexesPlugin.Add(services, _database));
        if (pending)
        {
            await MigrateToAsync<IndexesDbContext>(built.Services, IndexesPlugin.RenameId);
        }
        else
        {
            await built.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);
        }

        var index = pending ? IndexesPlugin.CodeIndex : IndexesPlugin.HeadingIndex;
        DropIndex(index, IndexesPlugin.Entries);
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services =>
        {
            IndexesPlugin.Add(services, _database);
            services.ConfigureDbContext<IndexesDbContext>(options => options
                .ReplaceService<IMigrationsSqlGenerator, NoIndexStatements>()
                .EnableServiceProviderCaching(false)
                .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)));
        });
        var left = $"(index {index} on {IndexesPlugin.Entries}: no statement, since it could not be generated (NotSupportedException); make it as its migration does)";

        if (pending)
        {
            var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));
            exception.Code.ShouldBe("FCMS1309");
            exception.Message.ShouldEndWith($"{MakeThenApply}{left}");
            return;
        }

        await host.StartAsync(Token);
        await host.StopAsync(Token);

        logs.Messages.Where(LacksIndexes).ShouldHaveSingleItem().ShouldEndWith($"{MakeTheIndexes}{left}");
    }

    // Nor do the names of the migrations that made the index stop a start that only warns.
    [Fact]
    public async Task ATargetModelThatCannotBeBuiltDoesNotStopAStartThatOnlyWarns()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services => IndexesPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);
        DropIndex(IndexesPlugin.HeadingIndex, IndexesPlugin.Entries);
        InitialIndexes.TargetModelFails = true;
        try
        {
            await runner.RefuseEarlierBaselineAsync(Token);
        }
        finally
        {
            InitialIndexes.TargetModelFails = false;
        }

        logs.Messages.Where(LacksIndexes).ShouldHaveSingleItem()
            .ShouldStartWith($"The indexes stream has applied its migrations (which of them made the indexes is unknown: InvalidOperationException) but lacks the indexes {IndexesPlugin.HeadingIndex}. {MakeTheIndexes}CREATE INDEX ");
    }

    // The target model of AddEntries has the index on the note, which the applied Tidy of another branch renamed (#4373), so a
    // statement from it would fail.
    [Fact]
    public async Task AMissingIndexWhoseColumnAnotherBranchRenamedIsRefusedWithoutAStatement()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => BranchesPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await MigrateToAsync<BranchesDbContext>(host.Services, BranchesPlugin.AddEntriesId);
        DropIndex(BranchesPlugin.NoteIndex, BranchesPlugin.Accounts);

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token));

        exception.Code.ShouldBe("FCMS1309");
        exception.Message.ShouldEndWith($"{MakeThenApply}(index {BranchesPlugin.NoteIndex} on {BranchesPlugin.Accounts}: no statement, since an applied migration renamed a column of it " +
            "that the model of the last applied one has by its old name; make it as its migration does, on the column as it is named now)");

        _database.Execute($"create index {TestProvider.Quote(BranchesPlugin.NoteIndex)} on {TestProvider.Quote(BranchesPlugin.Accounts)} ({TestProvider.Quote("remark")})");
        await runner.MigrateAsync(Token);

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
    }

    // A unique index that is missing would let in rows the model refuses, so it is refused with the columns.
    [Fact]
    public async Task ADatabaseOfAnEarlierBuildOfTheBaselineThatLacksAUniqueIndexIsRefused()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        const string index = "uq_cms_schedule_pending";
        _database.Execute(TestProvider.IsSqlServer ? $"drop index {TestProvider.Quote(index)} on {TestProvider.Quote("cms_schedule")}" : $"drop index {TestProvider.Quote(index)}");
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production);
        var refusal = $"FCMS1308: stream system has applied its baseline {BaselineOf<SystemDbContext>(host.Services)} but lacks index {index}; " +
            RestoreOrRecreate;

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));

        exception.Code.ShouldBe("FCMS1308");
        exception.Message.ShouldBe(refusal);
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    // What 'schema apply --allow-destructive' of 1.4.0 leaves of a database of 1.5.0 (#4335): the baseline is whole and so is
    // the content, so the refusal names the migrations that made the tables and does not say to recreate the database.
    [Fact]
    public async Task ADatabaseWhoseTablesOfALaterMigrationWereDroppedIsRefusedWithAnAdviceToRestoreIt()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        foreach (var table in new[] { "cms__entry_index", "cms__entry_unique", "cms__entry_i18n", "cms__entry", "cms__schema_source" })
        {
            _database.Execute($"drop table {TestProvider.Quote(table)}");
        }

        var before = DatabaseCatalog.Of(_database, historyRows: true);
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production);
        var refusal = $"FCMS1309: stream system has applied {MigrationOf<SystemDbContext>(host.Services, "AddDocumentEntries")} but lacks cms__entry, cms__entry_i18n, cms__entry_index, cms__entry_unique; " +
            $"stream system has applied {MigrationOf<SystemDbContext>(host.Services, "AddSchemaSource")} but lacks cms__schema_source; {Restore}";

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));
        var (exitCode, _, error) = await RunAsync(host, "migrate");
        var (_, _, doctor) = await RunAsync(host, "doctor");

        exception.Code.ShouldBe("FCMS1309");
        exception.Message.ShouldBe(refusal);
        exitCode.ShouldBe(1);
        error.ShouldBe(refusal + Environment.NewLine);
        doctor.ShouldContain(refusal);
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    // A plugin's stream is told apart the same way. With a table of a baseline missing too, the advice that keeps the content
    // is the one given.
    [Fact]
    public async Task ADroppedTableOfALaterPluginMigrationIsRefusedSoAlsoWhenABaselineLacksATable()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<WorkflowsPlugin>()))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        _database.Execute($"drop table {TestProvider.Quote("cms_workflows_assignee")}");
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<WorkflowsPlugin>());
        var workflows = $"stream workflows has applied {MigrationOf<PluginDbContext<WorkflowsPlugin>>(host.Services, "AddAssigneesAndNotifications")} but lacks cms_workflows_assignee";
        var runner = host.Services.GetRequiredService<MigrationRunner>();

        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message.ShouldBe($"FCMS1309: {workflows}; {Restore}");

        _database.Execute($"drop table {TestProvider.Quote(TablesAddedToTheBaseline[0])}");
        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message
            .ShouldBe($"FCMS1309: stream system has applied its baseline {BaselineOf<SystemDbContext>(host.Services)} but lacks {TablesAddedToTheBaseline[0]}; {workflows}; {RestorePart}");
    }

    // A column that a later migration added to a table of the baseline, and a unique index of a later migration's table.
    [Fact]
    public async Task ADroppedColumnOrUniqueIndexOfALaterMigrationNamesThatMigration()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<MediaPlugin>()))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        var index = TestProvider.Quote("uq_cms_autosave_key");
        _database.Execute(TestProvider.IsSqlServer ? $"drop index {index} on {TestProvider.Quote("cms_autosave")}" : $"drop index {index}");
        _database.Execute($"alter table {TestProvider.Quote("cms_media_asset")} drop column {TestProvider.Quote("frames")}");
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<MediaPlugin>());

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token));

        exception.Message.ShouldBe($"FCMS1309: stream system has applied {MigrationOf<SystemDbContext>(host.Services, "AddAutosave")} but lacks index uq_cms_autosave_key; " +
            $"stream media has applied {MigrationOf<PluginDbContext<MediaPlugin>>(host.Services, "AssetFrames")} but lacks cms_media_asset.frames; {Restore}");
    }

    // No preview had the workflows plugin (#4344), so its baseline made the table and something removed it since.
    [Fact]
    public async Task ADroppedTableOfABaselineMadeAfterThePreviewsIsRefusedWithAnAdviceToRestoreIt()
    {
        using (var built = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<WorkflowsPlugin>()))
        {
            await built.StartAsync(Token);
            await built.StopAsync(Token);
        }

        _database.Execute($"drop table {TestProvider.Quote("cms_workflows_state")}");
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<WorkflowsPlugin>());

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token));

        exception.Code.ShouldBe("FCMS1309");
        exception.Message.ShouldBe($"FCMS1309: stream workflows has applied its baseline {BaselineOf<PluginDbContext<WorkflowsPlugin>>(host.Services)} but lacks cms_workflows_state; {Restore}");
    }

    // A migration without a target model does not say what it made (#4344), so the newest one is named for what no target model
    // has, and one just before the first target model that has the table is named with that model's migration.
    [Fact]
    public async Task ADroppedTableThatAMigrationWithoutATargetModelMadeIsRefusedWithAnAdviceToRestoreIt()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => NotesPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);

        _database.Execute($"drop table {TestProvider.Quote(NotesPlugin.Labels)}");
        var labels = $"stream notes has applied {NotesPlugin.AddLabelsId} but lacks {NotesPlugin.Labels}; {Restore}";
        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message.ShouldBe($"FCMS1309: {labels}");

        _database.Execute($"drop table {TestProvider.Quote(NotesPlugin.Tags)}");
        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message
            .ShouldBe($"FCMS1309: stream notes has applied {NotesPlugin.AddTagsId}, {NotesPlugin.UniqueTitleId} but lacks {NotesPlugin.Tags} (made by one of these migrations); {labels}");
    }

    // The baseline made an index of that name, but not a unique one (#4344). AddTags has no target model, so it is named too.
    [Fact]
    public async Task ADroppedIndexThatALaterMigrationMadeUniqueNamesThatMigration()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => NotesPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);

        DropIndex(NotesPlugin.TitleIndex, NotesPlugin.Notes);

        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message
            .ShouldBe($"FCMS1309: stream notes has applied {NotesPlugin.AddTagsId}, {NotesPlugin.UniqueTitleId} but lacks index {NotesPlugin.TitleIndex} (made by one of these migrations); {Restore}");
    }

    // A database that lacks a part of its baseline, as one of preview.2 does, and that a later version opens with migrations of
    // its own (#4348): it is refused before they are applied, with the advice it would get without them.
    [Fact]
    public async Task ADatabaseThatLacksATableOfItsBaselineIsRefusedBeforeItsPendingMigrationsAreApplied()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production);
        using var waiting = _database.CreateHost(ArticleSchemas.NoTypes, Production, settings: NoMigrationOnStartup);
        await MigrateToAsync<SystemDbContext>(host.Services, BaselineOf<SystemDbContext>(host.Services));
        _database.Execute($"drop table {TestProvider.Quote(TablesAddedToTheBaseline[0])}");
        var before = DatabaseCatalog.Of(_database, historyRows: true);
        var refusal = $"FCMS1308: stream system has applied its baseline {BaselineOf<SystemDbContext>(host.Services)} but lacks {TablesAddedToTheBaseline[0]}; {RestoreOrRecreate}";

        var (exitCode, _, error) = await RunAsync(host, "migrate");
        var (_, _, doctor) = await RunAsync(host, "doctor");
        var start = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.StartAsync(Token));
        var startWithoutMigrating = await Should.ThrowAsync<FluentCmsConfigurationException>(() => waiting.StartAsync(Token));

        exitCode.ShouldBe(1);
        error.ShouldBe(refusal + Environment.NewLine);
        doctor.ShouldContain(refusal);
        start.Message.ShouldBe(refusal);
        startWithoutMigrating.Message.ShouldBe(refusal);
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    [Fact]
    public async Task ADatabaseThatLacksATableOfAnAppliedLaterMigrationIsRefusedBeforeItsPendingMigrationsAreApplied()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => LedgerPlugin.Add(services, _database));
        var autosave = MigrationOf<SystemDbContext>(host.Services, "AddAutosave");
        await MigrateToAsync<SystemDbContext>(host.Services, autosave);
        await MigrateToAsync<LedgerDbContext>(host.Services, LedgerPlugin.AddEntriesId);
        _database.Execute($"drop table {TestProvider.Quote("cms_autosave")}");
        _database.Execute($"drop table {TestProvider.Quote(LedgerPlugin.Entries)}");
        DropIndex(LedgerPlugin.CodeIndex, LedgerPlugin.Accounts);
        var before = DatabaseCatalog.Of(_database, historyRows: true);

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token));

        exception.Message.ShouldBe($"FCMS1309: stream system has applied {autosave} but lacks cms_autosave; " +
            $"stream ledger has applied its baseline {LedgerPlugin.InitialId} but lacks index {LedgerPlugin.CodeIndex}; " +
            $"stream ledger has applied {LedgerPlugin.AddEntriesId} but lacks {LedgerPlugin.Entries}; {RestorePart}");
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    // After each migration but the last, a stream has one or more pending, and the target model of the last applied must hold
    // nothing that the database lacks.
    [Fact]
    public async Task AWholeDatabaseIsNotRefusedAfterAnyMigrationOfAFirstPartyStream()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms =>
        {
            Array.ForEach(Streams, stream => stream.Add(cms));
            cms.AddPlugin<WorkflowsPlugin>();
        });
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        using var scope = host.Services.CreateScope();
        DbContext[] contexts = [scope.ServiceProvider.GetRequiredService<SystemDbContext>(), .. host.Services.GetServices<IPluginMigrations>().Select(plugin => plugin.ResolveContext(scope.ServiceProvider))];
        contexts.Length.ShouldBe(Streams.Length + 1);

        foreach (var database in contexts.Select(context => context.Database))
        {
            foreach (var id in database.GetMigrations())
            {
                await database.GetService<IMigrator>().MigrateAsync(id, Token);
                await runner.RefuseEarlierBaselineAsync(Token);
            }
        }

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
    }

    // With several migrations pending, and with one that drops and renames what the target model of the last applied has.
    [Theory]
    [InlineData(LedgerPlugin.InitialId)]
    [InlineData(LedgerPlugin.AddEntriesId)]
    public async Task AWholeDatabaseWithPendingMigrationsIsUpgraded(string applied)
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => LedgerPlugin.Add(services, _database));
        await MigrateToAsync<SystemDbContext>(host.Services, BaselineOf<SystemDbContext>(host.Services));
        await MigrateToAsync<LedgerDbContext>(host.Services, applied);
        var runner = host.Services.GetRequiredService<MigrationRunner>();

        await runner.MigrateAsync(Token);
        await runner.MigrateAsync(Token);

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
        _database.Tables().ShouldNotContain(LedgerPlugin.Drafts);
        _database.Tables().ShouldContain(LedgerPlugin.Audits);
    }

    // The target model of the last applied migration holds what the pending one before it makes, as when two branches are merged.
    [Fact]
    public async Task WhatAPendingMigrationBeforeTheLastAppliedOneMakesIsNotMissing()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => LedgerPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await runner.MigrateAsync(Token);
        _database.Execute($"drop table {TestProvider.Quote(LedgerPlugin.Entries)}");
        _database.Execute($"delete from {LedgerPlugin.HistoryTable} where \"MigrationId\" = '{LedgerPlugin.AddEntriesId}'");

        var applied = await runner.MigrateAsync(Token);

        applied.ShouldBe([new StreamMigration(LedgerPlugin.PluginName, LedgerPlugin.AddEntriesId)]);
        _database.Tables().ShouldContain(LedgerPlugin.Entries);
    }

    // AddTags has no target model, so nothing says what the database holds after it, and the stream is checked once nothing is
    // pending.
    [Fact]
    public async Task AStreamWhoseLastAppliedMigrationHasNoTargetModelIsRefusedOnlyWithNothingPending()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => NotesPlugin.Add(services, _database));
        await MigrateToAsync<NotesDbContext>(host.Services, NotesPlugin.AddTagsId);
        _database.Execute($"drop table {TestProvider.Quote(NotesPlugin.Tags)}");
        var runner = host.Services.GetRequiredService<MigrationRunner>();

        await runner.MigrateAsync(Token);

        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message.ShouldStartWith("FCMS1309: stream notes has applied ");
    }

    // The target model of AddEntries has what the applied Tidy, of another branch, dropped, renamed and made again without a
    // column, also in a table that AddEntries renamed. What Tidy left is still checked.
    [Fact]
    public async Task WhatAnAppliedMigrationOfAnotherBranchDroppedOrRenamedIsNotMissing()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => BranchesPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await MigrateToAsync<BranchesDbContext>(host.Services, BranchesPlugin.AddEntriesId);
        _database.Execute($"alter table {TestProvider.Quote(BranchesPlugin.Accounts)} drop column {TestProvider.Quote("code")}");
        var before = DatabaseCatalog.Of(_database, historyRows: true);

        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message
            .ShouldBe($"FCMS1308: stream branches has applied its baseline {BranchesPlugin.InitialId} but lacks {BranchesPlugin.Accounts}.code; {RestoreOrRecreate}");
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);

        _database.Execute($"alter table {TestProvider.Quote(BranchesPlugin.Accounts)} add {TestProvider.Quote("code")} {(TestProvider.IsSqlServer ? "nvarchar(100)" : "varchar(100)")}");
        await runner.MigrateAsync(Token);

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
        _database.Tables().ShouldContain(BranchesPlugin.Audits);
    }

    // The same state, with one of the renames in SQL that no reader of it could follow.
    [Fact]
    public async Task WhatAnAppliedMigrationRemovedInSqlLeavesTheStreamUntilNothingIsPending()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services => SqlBranchesPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await MigrateToAsync<SqlBranchesDbContext>(host.Services, BranchesPlugin.AddEntriesId);

        await runner.MigrateAsync(Token);
        await runner.MigrateAsync(Token);

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
        _database.Tables().ShouldContain(BranchesPlugin.Audits);
        logs.Messages.ShouldContain(message => message.StartsWith("The branches stream seems to lack ", StringComparison.Ordinal)
            && message.Contains($"{BranchesPlugin.Accounts}.note", StringComparison.Ordinal)
            && message.Contains($"its migration {BranchesPlugin.TidyId} holds an operation the check does not follow (SqlOperation)", StringComparison.Ordinal));
    }

    // The pending SQL can be a repair, as it is here for one of the two tables, so it is applied, and the next check refuses the
    // database for the other.
    [Fact]
    public async Task AStreamWithPendingSqlIsRefusedOnlyWithNothingPending()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => BackfillPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await MigrateToAsync<BackfillDbContext>(host.Services, BackfillPlugin.InitialId);
        _database.Execute($"drop table {TestProvider.Quote(BackfillPlugin.Kinds)}");
        _database.Execute($"drop table {TestProvider.Quote(BackfillPlugin.Notes)}");

        (await runner.MigrateAsync(Token)).ShouldContain(new StreamMigration(BackfillPlugin.PluginName, BackfillPlugin.FillKindId));

        _database.Tables().ShouldContain(BackfillPlugin.Kinds);
        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message
            .ShouldBe($"FCMS1308: stream backfill has applied its baseline {BackfillPlugin.InitialId} but lacks {BackfillPlugin.Notes}; {RestoreOrRecreate}");
    }

    // The baseline of the search stream has raw SQL on SQLite and PostgreSQL, and that of the system stream, which the test of
    // the baseline above takes, has it on SQL Server.
    [Fact]
    public async Task RawSqlInABaselineDoesNotTurnTheCheckOff()
    {
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.AddPlugin<SearchPlugin>());
        var baseline = BaselineOf<PluginDbContext<SearchPlugin>>(host.Services);
        await MigrateToAsync<PluginDbContext<SearchPlugin>>(host.Services, baseline);
        DropIndex("ux_cms_search_entry_document", "cms_search_entry");
        _database.Execute($"alter table {TestProvider.Quote("cms_search_entry")} drop column {TestProvider.Quote("field")}");
        var before = DatabaseCatalog.Of(_database, historyRows: true);

        (await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token))).Message
            .ShouldBe($"FCMS1308: stream search has applied its baseline {baseline} but lacks cms_search_entry.field, index ux_cms_search_entry_document; {RestoreOrRecreate}");
        DatabaseCatalog.Of(_database, historyRows: true).ShouldBe(before);
    }

    [Fact]
    public async Task AnOperationOfAnotherPackageLeavesItsStreamUnchecked()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, settings: NoMigrationOnStartup, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services => CustomPlugin.Add(services, _database));
        await MigrateToAsync<SystemDbContext>(host.Services, MigrationOf<SystemDbContext>(host.Services, "AddSchemaSource"));
        await MigrateToAsync<CustomDbContext>(host.Services, CustomPlugin.InitialId);
        _database.Execute($"drop table {TestProvider.Quote(CustomPlugin.Rows)}");

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.Services.GetRequiredService<MigrationRunner>().RunAtStartupAsync(Token));

        exception.Message.ShouldStartWith($"FCMS1305: stream custom has not applied {CustomPlugin.CustomId}; ");
        logs.Messages.ShouldContain($"The custom stream seems to lack {CustomPlugin.Rows}, but its migration {CustomPlugin.CustomId} holds an operation the check does not follow (CustomOperation), which can have removed them or can still make them, so the stream is not checked until nothing is pending.");
    }

    // On SQLite the pending migration rebuilds the table, and a run that was stopped after the rebuild leaves the index out with
    // nothing in the history, so the migration runs again. The servers apply it in one transaction.
    [Fact]
    public async Task WhatAStoppedRebuildOfAPendingMigrationLeftOutIsMadeByTheNextRun()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services => RebuildPlugin.Add(services, _database));
        var runner = host.Services.GetRequiredService<MigrationRunner>();
        await MigrateToAsync<RebuildDbContext>(host.Services, RebuildPlugin.InitialId);
        DropIndex(RebuildPlugin.TitleIndex, RebuildPlugin.Rows);

        if (!TestProvider.IsSqlite)
        {
            (await Should.ThrowAsync<FluentCmsConfigurationException>(() => runner.MigrateAsync(Token))).Message
                .ShouldBe($"FCMS1308: stream rebuild has applied its baseline {RebuildPlugin.InitialId} but lacks index {RebuildPlugin.TitleIndex}; {RestoreOrRecreate}");
            return;
        }

        await runner.MigrateAsync(Token);
        await runner.MigrateAsync(Token);

        (await runner.GetPendingMigrationsAsync(Token)).ShouldBeEmpty();
        logs.Messages.ShouldContain($"The rebuild stream seems to lack index {RebuildPlugin.TitleIndex}, but its migration {RebuildPlugin.RequireTitleId} commits in parts, so a run of it that was stopped can have left them out, so the stream is not checked until nothing is pending.");
    }

    [Fact]
    public async Task ACheckThatIsCancelledIsNotLoggedAsAFailedOne()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs));
        await MigrateToAsync<SystemDbContext>(host.Services, BaselineOf<SystemDbContext>(host.Services));
        _database.Execute($"drop table {TestProvider.Quote(TablesAddedToTheBaseline[0])}");
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var catalog = new CatalogReader(host.Services.GetRequiredService<IDataProvider>().SchemaReader, afterFirstRead: stopping.CancelAsync);
        var runner = InterceptedProvider.Runner(host.Services, (member, value) => member == $"get_{nameof(IDataProvider.SchemaReader)}" ? catalog : value);

        await Should.ThrowAsync<OperationCanceledException>(() => runner.RefuseEarlierBaselineAsync(stopping.Token));

        logs.Messages.ShouldNotContain(message => message.StartsWith("The check of the system stream", StringComparison.Ordinal));
    }

    // The start then ends as it did before the check read the operations, with the pending migration named.
    [Fact]
    public async Task AMigrationWhoseOperationsCannotBeReadLeavesItsStreamUnchecked()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, settings: NoMigrationOnStartup, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services => UnreadablePlugin.Add(services, _database));
        await MigrateToAsync<SystemDbContext>(host.Services, MigrationOf<SystemDbContext>(host.Services, "AddSchemaSource"));
        await MigrateToAsync<UnreadableDbContext>(host.Services, UnreadablePlugin.InitialId);
        _database.Execute($"drop table {TestProvider.Quote(UnreadablePlugin.Rows)}");

        var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => host.Services.GetRequiredService<MigrationRunner>().RunAtStartupAsync(Token));

        exception.Message.ShouldStartWith($"FCMS1305: stream unreadable has not applied {UnreadablePlugin.FromFileId}; ");
        logs.Messages.ShouldContain("The check of the unreadable stream for missing tables, columns and indexes failed (FileNotFoundException), so the stream is not checked until nothing is pending.");
    }

    [Fact]
    public async Task ATargetModelThatCannotBeBuiltLeavesItsStreamUnchecked()
    {
        var logs = new CapturedLogs();
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, configure: cms => cms.Services.AddSingleton<ILoggerProvider>(logs), services: services => UnreadablePlugin.Add(services, _database));
        await MigrateToAsync<UnreadableDbContext>(host.Services, UnreadablePlugin.InitialId);
        InitialUnreadable.TargetModelFails = true;
        try
        {
            await host.Services.GetRequiredService<MigrationRunner>().RefuseEarlierBaselineAsync(Token);
        }
        finally
        {
            InitialUnreadable.TargetModelFails = false;
        }

        logs.Messages.ShouldContain("The check of the unreadable stream for missing tables, columns and indexes failed (InvalidOperationException), so the stream is not checked until nothing is pending.");
    }

    // The other process drops a table between this host's read of the history and its read of the catalog.
    [Fact]
    public async Task ADatabaseThatAnotherProcessIsUpgradingIsNotRefused()
    {
        using var upgrading = _database.CreateHost(ArticleSchemas.NoTypes, Production, services: services => LedgerPlugin.Add(services, _database));
        await MigrateToAsync<SystemDbContext>(upgrading.Services, MigrationOf<SystemDbContext>(upgrading.Services, "AddSchemaSource"));
        await MigrateToAsync<LedgerDbContext>(upgrading.Services, LedgerPlugin.AddEntriesId);
        using var host = _database.CreateHost(ArticleSchemas.NoTypes, Production, settings: NoMigrationOnStartup, services: services => LedgerPlugin.Add(services, _database));
        var catalog = new CatalogReader(
            host.Services.GetRequiredService<IDataProvider>().SchemaReader,
            beforeFirstRead: () => MigrateToAsync<LedgerDbContext>(upgrading.Services, LedgerPlugin.ReshapeId));
        var runner = InterceptedProvider.Runner(host.Services, (member, value) => member == $"get_{nameof(IDataProvider.SchemaReader)}" ? catalog : value);

        await runner.RunAtStartupAsync(Token);

        _database.Tables().ShouldNotContain(LedgerPlugin.Drafts);
    }

    private static async Task MigrateToAsync<TContext>(IServiceProvider services, string migration)
        where TContext : DbContext
    {
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<TContext>().Database.GetService<IMigrator>().MigrateAsync(migration, Token);
    }

    // Generates nothing, and fails for an index.
    private sealed class NoIndexStatements : IMigrationsSqlGenerator
    {
        public IReadOnlyList<MigrationCommand> Generate(IReadOnlyList<MigrationOperation> operations, IModel? model = null, MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default) =>
            operations.Any(operation => operation is CreateIndexOperation) ? throw new NotSupportedException() : [];
    }

    private void DropIndex(string index, string table) =>
        _database.Execute(TestProvider.IsSqlServer ? $"drop index {TestProvider.Quote(index)} on {TestProvider.Quote(table)}" : $"drop index {TestProvider.Quote(index)}");

    private static bool LacksIndexes(string message) => message.Contains("but lacks the indexes", StringComparison.Ordinal);

    private const string MakeTheIndexes =
        "The host starts and its content is whole, but what they serve reads more rows. An applied migration does not run again, so to get them back, run on the database, as the host's database user: ";

    private const string MakeThenApply =
        "the content is whole, so do not restore or delete the database, but make what is missing again, as the host's database user, and then apply the migrations: ";

    private static string StatementIn(string message, string index) => Regex.Match(message, $@"CREATE INDEX \W?{index}\W[^;]*;").Value;

    private static readonly Dictionary<string, string?> NoMigrationOnStartup = new() { ["FluentCms:Database:MigrateOnStartup"] = "false" };

    private const string WhatToDo = "nothing was applied: the database was made by the migrations from before the baseline, which a preview does not upgrade, so recreate it (on SQLite, delete its file) and apply the migrations again";

    private const string Restore = "nothing was applied: what is missing was removed after the migration that made it had run, and an applied migration does not run again, so restore the database from a backup made before the removal";

    private const string RestorePart = "nothing was applied: at least part of what is missing was removed after the migration that made it had run, and an applied migration does not run again, so restore the database from a backup made before the removal";

    private const string RestoreOrRecreate = "nothing was applied: if what is missing was removed after the baseline had run, restore the database from a backup made before the removal, and do not delete it, since the content in its other tables is still there; only if the database was made by an earlier build of the baseline, such as that of a preview of 1.0.0, which does not upgrade, recreate it (on SQLite, delete its file) and apply the migrations again";

    private static string ProviderFolder => TestProvider.Name switch
    {
        TestProvider.Sqlite => "Sqlite",
        TestProvider.PostgreSql => "PostgreSql",
        _ => "SqlServer",
    };

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(IHost host, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await CommandRunner.RunAsync(host.Services, [CommandRunner.Prefix, .. args], output, error, Token);
        return (exitCode!.Value, output.ToString(), error.ToString());
    }

    private static string HistoryTable(string stream) =>
        stream == MigrationRunner.SystemStream ? SystemDbContext.HistoryTable : $"cms_{stream.Replace('-', '_')}__migrations";

    // A SQL Server script separates its batches with GO, which only tools understand. A SQLite file that the provider made is
    // in WAL mode.
    private static void ApplyChain(TestDatabase database, string stream)
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Migrations", "BeforeBaseline", ProviderFolder, $"{stream}.sql"));
        database.UseJournalMode("wal");
        if (TestProvider.IsSqlServer)
        {
            database.ExecuteBatches(GoSeparator().Split(script));
        }
        else
        {
            database.Execute(script);
        }
    }

    // EF lists the history of a stream in the order of the ids.
    private string FirstOfChain(string stream) =>
        _database.ReadStrings($"select \"MigrationId\" from {HistoryTable(stream)} order by \"MigrationId\"")[0];

    private static string BaselineOf<TContext>(IServiceProvider services)
        where TContext : DbContext
    {
        // The first of the stream; a change of the model since 1.0.0 is a migration after it.
        using var scope = services.CreateScope();
        var baseline = scope.ServiceProvider.GetRequiredService<TContext>().Database.GetMigrations().First();
        baseline.ShouldEndWith("_Initial");
        return baseline;
    }

    private static string MigrationOf<TContext>(IServiceProvider services, string name)
        where TContext : DbContext
    {
        using var scope = services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<TContext>().Database.GetMigrations().Single(id => id.EndsWith($"_{name}", StringComparison.Ordinal));
    }

    private static List<string> WithoutWhatTheModelDoesNotSay(List<string> catalog)
    {
        var result = new List<string>(catalog);
        foreach (var (table, column) in DefaultsOfAddedColumns)
        {
            var at = result.FindIndex(line => line.StartsWith($"column:{table}.{column}:", StringComparison.Ordinal));
            at.ShouldBeGreaterThanOrEqualTo(0, $"{table}.{column}");
            DefaultValue().Match(result[at]).Value.ShouldNotBeEmpty($"{table}.{column} has no default to leave out");
            result[at] = DefaultValue().Replace(result[at], "");
        }

        foreach (var (index, column, _) in IndexesChangedInTheBaseline)
        {
            result.ShouldContain(line => line.StartsWith(index, StringComparison.Ordinal) && !line.Contains(column, StringComparison.Ordinal), index);
            result.RemoveAll(line => line.StartsWith(index, StringComparison.Ordinal));
        }

        var author = result.FindIndex(line => line.StartsWith("row:cms_role:", StringComparison.Ordinal) && line.Contains($"|id={AuthorRole}|", StringComparison.OrdinalIgnoreCase));
        author.ShouldBeGreaterThanOrEqualTo(0, "the Author role");
        result[author].ShouldContain("|permissions_version=2|");
        result[author] = result[author].Replace("|permissions_version=2|", "|permissions_version=1|", StringComparison.Ordinal);

        return [.. result.Order(StringComparer.Ordinal)];
    }

    // A line names its table after its kind, as in column:cms_default_grant.role_id:..., and what was added must be there.
    private static List<string> WithoutWhatWasAddedToTheBaseline(List<string> catalog)
    {
        var tables = TablesAddedToTheBaseline.Concat(TablesAddedAfterTheBaseline).ToList();
        foreach (var table in tables)
        {
            catalog.Any(line => line.StartsWith("table:", StringComparison.Ordinal) && OfTable(line, table)).ShouldBeTrue(table);
        }

        var columns = ColumnsAddedToTheBaseline.Concat(ColumnsAddedAfterTheBaseline).ToList();
        foreach (var (table, column) in columns)
        {
            catalog.Any(line => OfColumn(line, table, column)).ShouldBeTrue($"{table}.{column}");
        }

        foreach (var added in IndexesAddedToTheBaseline)
        {
            catalog.Any(line => line.StartsWith(added, StringComparison.Ordinal)).ShouldBeTrue(added);
        }

        foreach (var (index, _, expected) in IndexesChangedInTheBaseline)
        {
            Normalized(catalog.Single(line => line.StartsWith(index, StringComparison.Ordinal))).ShouldBe(index + expected, index);
        }

        return [.. catalog.Where(line => !tables.Any(table => OfTable(line, table)) && !columns.Any(added => OfColumn(line, added.Table, added.Column)) && !IndexesAddedToTheBaseline.Any(added => line.StartsWith(added, StringComparison.Ordinal)) && !IndexesChangedInTheBaseline.Any(changed => line.StartsWith(changed.Index, StringComparison.Ordinal)))];

        static bool OfTable(string line, string table)
        {
            var name = line.AsSpan(line.IndexOf(':', StringComparison.Ordinal) + 1);
            return name.StartsWith(table, StringComparison.Ordinal) && (name.Length == table.Length || name[table.Length] is '.' or ':');
        }

        static bool OfColumn(string line, string table, string column) => line.StartsWith($"column:{table}.{column}:", StringComparison.Ordinal);
    }

    private static void SetSnapshot(TestDatabase database, bool on)
    {
        using var connection = new SqlConnection(new SqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"IF (SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID()) <> {(on ? 1 : 0)} ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT {(on ? "ON" : "OFF")} WITH ROLLBACK IMMEDIATE";
        command.ExecuteNonQuery();
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline)]
    private static partial Regex GoSeparator();

    // The default of a column line of DatabaseCatalog, up to the next field.
    [GeneratedRegex("(?<=:default=)[^:]*")]
    private static partial Regex DefaultValue();
}
