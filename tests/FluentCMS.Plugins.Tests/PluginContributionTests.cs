using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Activity;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Events;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Sqlite;
using FluentCMS.Events;
using FluentCMS.Jobs;
using FluentCMS.Plugins.Sample;
using FluentCMS.Schema;
using FluentCMS.Settings;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Tests;

// The contributions of #2829, through the sample plugin that every host of these tests discovers.
public sealed class PluginContributionTests(PluginContributionFixture fixture) : IClassFixture<PluginContributionFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void TheSamplePluginReferencesTheContractPackagesAndNotCore()
    {
        var references = typeof(SamplePlugin).Assembly.GetReferencedAssemblies()
            .Select(assembly => assembly.Name!)
            .Where(name => name.StartsWith("FluentCMS.", StringComparison.Ordinal))
            .ToList();

        references.ShouldBe(["FluentCMS.Sdk", "FluentCMS.Plugins.Abstractions"], ignoreOrder: true);
    }

    [Fact]
    public async Task TheSamplePluginBootsWithItsTablePermissionSettingsAndJob()
    {
        await using var host = new FluentCmsTestHost();

        await using var scope = host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PluginDbContext<SamplePlugin>>();
        (await database.Database.GetAppliedMigrationsAsync(Token)).ShouldBe(["20261107014749_InitialSample"]);
        (await database.Set<SampleNote>().CountAsync(Token)).ShouldBe(0);
        (await TablesAsync(database)).ShouldContain("cms_sample__migrations");

        var catalogue = host.Services.GetRequiredService<PermissionCatalogue>();
        catalogue.Find(SamplePermissions.NotesManage)!.Source.ShouldBe(PermissionSource.Plugin);
        catalogue.Contains("settings.sample.manage").ShouldBeTrue();
        (await scope.ServiceProvider.GetRequiredService<ISettings<SampleSettings>>().GetDefaultAsync(Token)).Greeting.ShouldBe("hello");
        host.Services.GetServices<JobRegistration>().ShouldContain(job => job.Type == SampleNoteJob.Type);
        host.Services.GetRequiredService<JobRunnerOptions>().Queues[SampleNoteJob.Queue].ShouldBe(1);
    }

    [Fact]
    public async Task TheHostsWorkersForAPluginsQueueWin()
    {
        await using var host = new FluentCmsTestHost().Configure(cms => cms.Jobs.Options.Queues[SampleNoteJob.Queue] = 0);

        host.Services.GetRequiredService<JobRunnerOptions>().Queues[SampleNoteJob.Queue].ShouldBe(0);
    }

    [Fact]
    public async Task ThePluginsTablesJoinTheRuntimeModelOutsideItsMigrations()
    {
        var host = fixture.Host;

        await using var scope = host.Services.CreateAsyncScope();
        var model = scope.ServiceProvider.GetRequiredService<CmsDbContext>().GetService<IDesignTimeModel>().Model;
        var entity = model.FindEntityType(typeof(SampleNote)).ShouldNotBeNull();

        entity.GetTableName().ShouldBe(SampleModel.Table);
        entity.IsTableExcludedFromMigrations().ShouldBeTrue();
    }

    [Fact]
    public async Task PluginStreamsRunAfterTheSystemStreamInPluginOrder()
    {
        var file = Path.Combine(Path.GetTempPath(), $"fluentcms-plugins-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection().AddLogging();
            services.AddFluentCms(cms => cms.UseSqlite($"Data Source={file};Pooling=False").AddPlugin<LatePlugin>());
            await using var provider = services.BuildServiceProvider();

            var applied = await provider.GetRequiredService<MigrationRunner>().MigrateAsync(Token);

            applied.Select(migration => migration.Stream).Distinct().ShouldBe([MigrationRunner.SystemStream, "sample", "late"]);
            applied.Where(migration => migration.Stream == "late").Select(migration => migration.Id).ShouldBe([LatePlugin.MigrationId]);
            await using var scope = provider.CreateAsyncScope();
            var tables = await TablesAsync(scope.ServiceProvider.GetRequiredService<PluginDbContext<LatePlugin>>());
            tables.ShouldContain("cms_late__migrations");
            tables.ShouldContain(LatePlugin.Table);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public async Task SchemaSyncLeavesThePluginsTableAloneAndRecordsTheSchema()
    {
        var host = fixture.Host;
        var runner = host.Services.GetRequiredService<MigrationRunner>();

        var report = await runner.SyncContentSchemaAsync(cancellationToken: Token);

        report.NotApplied.ShouldBeEmpty();
        (await runner.GetSchemaStatusAsync(Token)).AppliedHash.ShouldNotBeNull();
    }

    [Fact]
    public void ATableOutsideThePluginsPrefixStopsTheHost()
    {
        Refused(cms => cms.AddPlugin<StrayTablePlugin>(), "FCMS1523", "'stray'", "'cms_other_item'", "cms_stray_");
        Refused(cms => cms.AddPlugin<HistoryTablePlugin>(), "FCMS1523", "'cms_history__migrations'");
        Refused(cms => cms.AddPlugin<AiPlugin>().AddPlugin<AiAssistPlugin>(), "FCMS1523", "'ai-assist'", "'cms_ai_assist_usage'", "the plugin 'ai'");
        Refused(cms => cms.AddPlugin<SiteTablePlugin>(), "FCMS1523", "'cms_site_locale'", "core");
    }

    // PostgreSQL keeps the first 63 bytes of a name, so the baseline check would not find a longer one (#3533). Bytes, not
    // characters: é takes two, so the name refused has 37 characters. A name of 63 ASCII characters passes, and so does the
    // longer one EF derives from it for the index it names, since EF cuts that to 63 characters. A name of 63 bytes with é
    // passes where EF derives no name from it.
    [Theory]
    [InlineData("table", "the table", true)]
    [InlineData("view", "the view", false)]
    [InlineData("column", "the column", true)]
    [InlineData("table column", "the column", true)]
    [InlineData("key", "the key", false)]
    [InlineData("foreign key", "the foreign key", false)]
    [InlineData("index", "the index", false)]
    [InlineData("named index", "the index", false)]
    [InlineData("check constraint", "the check constraint", false)]
    public void ANameOfAPluginsModelOverSixtyThreeBytesStopsTheHost(string named, string what, bool derives)
    {
        var tooLong = "cms_long_" + new string('é', 28);
        LongNamePlugin.Naming.Value = (named, tooLong);
        Refused(cms => cms.AddPlugin<LongNamePlugin>(), "FCMS1529", "'long'", $"gives {what} of LongNamedNote the name '{tooLong}' in ", "65 bytes", "at most 63");

        AcceptedLongName(named, "cms_long_" + new string('a', 54));
        if (!derives)
        {
            AcceptedLongName(named, "cms_long_" + new string('é', 27));
        }
    }

    // EF cuts the names it derives by characters, so the index it names after a column of 63 bytes with é, of 56 characters,
    // has 83 bytes, which PostgreSQL would cut. The refusal says that EF derived it and how to give one (#3562).
    [Fact]
    public void ANameThatEFDerivesOverSixtyThreeBytesStopsTheHost()
    {
        var column = "cms_long_" + new string('é', 27);
        LongNamePlugin.Naming.Value = ("column", column);
        Refused(cms => cms.AddPlugin<LongNamePlugin>(), "FCMS1529", "gives the index of LongNamedNote no name in ", $"the name EF derives for it, 'IX_cms_long_note_{column}_id', has 83 bytes", "Give it a shorter one with HasDatabaseName.");
    }

    // The same for a key and a foreign key given no name on a table of 63 bytes with é, which EF's name starts with.
    [Theory]
    [InlineData("derived key", "the key", "'PK_cms_long_", "66 bytes", "HasName")]
    [InlineData("derived foreign key", "the foreign key", "'FK_cms_long_", "103 bytes", "HasConstraintName")]
    public void AKeyOrForeignKeyNameThatEFDerivesOverSixtyThreeBytesStopsTheHost(string named, string what, string name, string bytes, string call)
    {
        LongNamePlugin.Naming.Value = (named, "cms_long_" + new string('é', 27));
        Refused(cms => cms.AddPlugin<LongNamePlugin>(), "FCMS1529", $"gives {what} of LongNamedNote no name in ", $"the name EF derives for it, {name}", bytes, $"Give it a shorter one with {call}.");

        AcceptedLongName(named, "cms_long_note");
    }

    // EF cuts a check constraint's given name of more than 63 characters to 63 before it is measured, as it cuts a name it
    // derives, so an ASCII name of 70 passes, as PostgreSQL would keep it cut; with é the name it cuts to is too long (#3562).
    [Fact]
    public void ACheckConstraintNameIsMeasuredAsEFCutsIt()
    {
        AcceptedLongName("check constraint", "ck_" + new string('c', 67));

        var given = "ck_" + new string('é', 67);
        LongNamePlugin.Naming.Value = ("check constraint", given);
        Refused(cms => cms.AddPlugin<LongNamePlugin>(), "FCMS1529", $"gives the check constraint of LongNamedNote the name '{given}' in ", $"which EF cuts to 'ck_{new string('é', 59)}~', of 122 bytes");
    }

    // EF emits no foreign key, and no key column of the dependent's own, where an owned type or a type split from its owner
    // shares the owner's table by its key, so a long table name with é passes there; the key columns are the owner's (#3562).
    [Theory]
    [InlineData("owned")]
    [InlineData("split")]
    public void ATypeOnItsPrincipalsTableByItsKeyIsMeasuredWithoutTheForeignKeyEFDoesNotEmit(string shape)
    {
        SharedTablePlugin.Shaping.Value = (shape, LongSharedTable);
        new ServiceCollection().AddFluentCms(cms =>
        {
            cms.UseSqlite("Data Source=:memory:");
            cms.AddPlugin<SharedTablePlugin>();
        });
    }

    // A foreign key EF does emit is still measured: between two tables, of an owned type mapped to a table of its own too.
    [Theory]
    [InlineData("two tables")]
    [InlineData("owned table")]
    public void AForeignKeyBetweenTwoTablesOverSixtyThreeBytesStopsTheHost(string shape)
    {
        SharedTablePlugin.Shaping.Value = (shape, LongSharedTable);
        Refused(cms => cms.AddPlugin<SharedTablePlugin>(), "FCMS1529", "'shared'", "gives the foreign key of ", $"'FK_{LongSharedTable}_cms_shared_", "Give it a shorter one with HasConstraintName.");
    }

    private static string LongSharedTable => "cms_shared_" + new string('é', 26);

    private static void AcceptedLongName(string named, string name)
    {
        LongNamePlugin.Naming.Value = (named, name);
        new ServiceCollection().AddFluentCms(cms =>
        {
            cms.UseSqlite("Data Source=:memory:");
            cms.AddPlugin<LongNamePlugin>();
        });
    }

    [Fact]
    public async Task AContentTypeWhoseTableAPluginMapsStopsTheHost()
    {
        await using var host = new FluentCmsTestHost().WithServices(services => services.AddSingleton(provider => new SchemaBuilder(provider.GetRequiredService<IFieldTypeRegistry>())
            .AddCollection("sample-note", note => note.Field("title", "text"))
            .Build()));

        var exception = Should.Throw<FluentCmsConfigurationException>(() => host.Services);

        exception.Code.ShouldBe("FCMS1206");
        exception.Message.ShouldContain("cms_sample_note");
    }

    [Fact]
    public void ARequiredFieldReferenceStopsTheHost() =>
        Refused(cms => cms.AddPlugin<RequiredReferencePlugin>(), "FCMS1526", "'required'", "'of'");

    [Fact]
    public void APluginHasOneMigrationStream() =>
        Refused(cms => cms.AddPlugin<TwiceMigratedPlugin>(), "FCMS1525", "'twice'");

    [Theory]
    [InlineData("FCMS3104", 404, "Not found", "a code of core")]
    [InlineData(SamplePlugin.NoteExists, 409, "Taken", "the plugin 'sample'")]
    [InlineData("fcms0001", 409, "Lower", "upper case letters")]
    [InlineData("FCMS99", 409, "Short", "four digits")]
    [InlineData("FCMS9902", 302, "Redirect", "302")]
    [InlineData("FCMS9902", 409, " ", "no title")]
    public void AnErrorCodeThatCannotBeAPluginsStopsTheHost(string code, int status, string title, string named) =>
        Refused(cms => cms.AddPlugin<CodedPlugin>(coded => (coded.Code, coded.Status, coded.Title) = (code, status, title)), "FCMS1522", "'coded'", named);

    [Fact]
    public void AFieldTypeNameThatCoreOrAnotherPluginHasStopsTheHost()
    {
        Refused(cms => cms.AddPlugin<TextImpostorPlugin>(), "FCMS1521", "'typed'", "'text'", "core");
        Refused(cms => cms.AddPlugin<ExcerptImpostorPlugin>(), "FCMS1521", "'excerpt'", "'sampleExcerpt'", "the plugin 'sample'");
    }

    // generate refuses a schema snapshot whose field type generated code cannot name, so the host refuses the type first.
    [Fact]
    public void AFieldTypeNameThatIsNotANameStopsTheHost()
    {
        Refused(cms => cms.AddPlugin<NamedFieldTypePlugin>(named => named.AddFieldType = plugin => plugin.AddFieldType<ColonFieldType>()), "FCMS1528", "'named'", "'acme:geo'", nameof(ColonFieldType));
        Refused(cms => cms.AddPlugin<NamedFieldTypePlugin>(named => named.AddFieldType = plugin => plugin.AddFieldType<DigitFirstFieldType>()), "FCMS1528", "'3d'");
        Refused(cms => cms.AddPlugin<NamedFieldTypePlugin>(named => named.AddFieldType = plugin => plugin.AddFieldType<CommentFieldType>()), "FCMS1528", "'geo*/'");
    }

    [Fact]
    public void AFieldTypeSettingWithTheNameOfAKeyOfTheDefinitionsStopsTheHost()
    {
        Refused(cms => cms.AddPlugin<NamedFieldTypePlugin>(named => named.AddFieldType = plugin => plugin.AddFieldType<RetiredSettingFieldType>()), "FCMS1530", "'named'", "'geo'", "the setting 'retired'");
        Refused(cms => cms.AddPlugin<NamedFieldTypePlugin>(named => named.AddFieldType = plugin => plugin.AddFieldType<HeldLongTextSettingFieldType>()), "FCMS1530", "'named'", "'geo'", "the setting 'heldLongText'");
    }

    [Fact]
    public async Task AFieldTypeNameMayHoldDigitsDotsHyphensAndUnderscoresAfterItsFirstLetter()
    {
        await using var provider = new ServiceCollection()
            .AddFluentCms(cms => cms.UseSqlite("Data Source=:memory:").AddPlugin<NamedFieldTypePlugin>(named => named.AddFieldType = plugin => plugin.AddFieldType<DottedFieldType>()))
            .BuildServiceProvider();

        provider.GetRequiredService<IFieldTypeRegistry>().Find("acme.geo-point_2").ShouldBeOfType<DottedFieldType>();
    }

    [Fact]
    public void TheTableContributionsNeedTheBuilderOfAHost() =>
        Should.Throw<InvalidOperationException>(() => new FakeServiceBuilder().AddModel<SampleModel>()).Message.ShouldContain(nameof(FakeServiceBuilder));

    // A builder written before the resumable overload builds as before. It takes a job that is not resumable through the
    // overload without one, and refuses a resumable one.
    [Fact]
    public void ABuilderWithoutTheResumableOverloadRefusesOnlyAResumableJob()
    {
        IPluginServiceBuilder builder = new FakeServiceBuilder();
        var limit = TimeSpan.FromMinutes(1);

        builder.AddJob<SampleNoteJob, SampleNotePayload>(SampleNoteJob.Type, null, resumable: false).ShouldBeSameAs(builder);
        builder.AddJob<SampleNoteJob, SampleNotePayload>(SampleNoteJob.Type, limit, resumable: false).ShouldBeSameAs(builder);
        Should.Throw<NotSupportedException>(() => builder.AddJob<SampleNoteJob, SampleNotePayload>(SampleNoteJob.Type, limit, resumable: true));
    }

    [Fact]
    public async Task TheManagementEndpointIsServedUnderTheManagementApiAndThePathBase()
    {
        await using var host = new FluentCmsTestHost().WithServices(services => services.PostConfigure<ReverseProxyOptions>(proxy => proxy.PathBase = "/cms"));
        var key = await host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.SuperAdminName, cancellationToken: Token);
        using var client = host.AsKey(key);

        using var notes = await client.GetAsync(new Uri("/cms/api/management/v1/sample/notes", UriKind.Relative), Token);
        using var outside = await client.GetAsync(new Uri("/api/management/v1/sample/notes", UriKind.Relative), Token);
        using var greeting = await client.GetAsync(new Uri("/cms/sample/greeting", UriKind.Relative), Token);

        notes.StatusCode.ShouldBe(HttpStatusCode.OK, await notes.Content.ReadAsStringAsync(Token));
        JsonNode.Parse(await notes.Content.ReadAsStringAsync(Token))!.AsArray().ShouldBeEmpty();
        outside.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        greeting.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode.Parse(await greeting.Content.ReadAsStringAsync(Token))!["text"]!.GetValue<string>().ShouldBe("discovered");
    }

    [Fact]
    public async Task TheManagementEndpointRefusesACallerWithoutTheManagementScope()
    {
        var host = fixture.Host;
        var delivery = await host.CreateApiKeyAsync(ApiKeyClass.Delivery, BuiltInRoles.SuperAdminName, cancellationToken: Token);
        var notes = new Uri("/api/management/v1/sample/notes", UriKind.Relative);

        using var anonymous = await host.CreateClient().GetAsync(notes, Token);
        using var deliveryKey = await host.AsKey(delivery).GetAsync(notes, Token);

        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        deliveryKey.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CodeAsync(deliveryKey)).ShouldBe("FCMS3103");
    }

    [Fact]
    public async Task ARefusalThePluginThrowsHasThePluginsCodeAndStatus()
    {
        var host = fixture.Host;
        var key = await host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.SuperAdminName, cancellationToken: Token);
        using var client = host.AsKey(key);
        var notes = new Uri("/api/management/v1/sample/notes", UriKind.Relative);

        using var created = await client.PostAsJsonAsync(notes, new { text = "first" }, Token);
        using var refused = await client.PostAsJsonAsync(notes, new { text = "first" }, Token);

        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Token));
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = JsonNode.Parse(await refused.Content.ReadAsStringAsync(Token))!;
        problem["code"]!.GetValue<string>().ShouldBe(SamplePlugin.NoteExists);
        problem["title"]!.GetValue<string>().ShouldBe("Note exists");
        problem["type"]!.GetValue<string>().ShouldBe($"urn:fluentcms:error:{SamplePlugin.NoteExists}");
    }

    [Theory]
    [InlineData("/api/management/v1/routed", false)]
    [InlineData("/API/Delivery/v1", false)]
    [InlineData("/connect/routed", false)]
    [InlineData("/.well-known/routed", false)]
    [InlineData("/{area}", false)]
    [InlineData("/*rest", false)]
    [InlineData("routed", false)]
    [InlineData("/", true)]
    [InlineData("/routed/", true)]
    public async Task APrefixOutsideThePluginsOwnGroupsStopsTheHost(string prefix, bool management)
    {
        await using var host = new FluentCmsTestHost().Configure(cms => cms.AddPlugin<RoutedPlugin>(routed => (routed.Prefix, routed.Management) = (prefix, management)));

        var exception = Should.Throw<FluentCmsConfigurationException>(() => host.Services);

        exception.Code.ShouldBe("FCMS1524");
        exception.Message.ShouldContain("'routed'");
    }

    [Fact]
    public async Task ThePermissionsOfAPluginAreListedAndGrantable()
    {
        var host = fixture.Host;
        var key = await host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.SuperAdminName, cancellationToken: Token);
        using var client = host.AsKey(key);

        using var listed = await client.GetAsync(new Uri("/api/management/v1/permissions", UriKind.Relative), Token);
        using var role = await client.PostAsync(
            new Uri("/api/management/v1/roles", UriKind.Relative),
            Json($$"""{ "name": "note-keeper", "grants": [ { "permission": "{{SamplePermissions.NotesManage}}" }, { "permission": "settings.sample.manage" } ] }"""),
            Token);

        var items = JsonNode.Parse(await listed.Content.ReadAsStringAsync(Token))!["items"]!.AsArray();
        var entry = items.Single(item => item!["name"]!.GetValue<string>() == SamplePermissions.NotesManage)!;
        entry["description"]!.GetValue<string>().ShouldBe("Add and remove sample notes.");
        entry["source"]!.GetValue<string>().ShouldBe("plugin");
        items.ShouldContain(item => item!["name"]!.GetValue<string>() == "settings.sample.manage");
        role.StatusCode.ShouldBe(HttpStatusCode.Created, await role.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task ThePluginsSettingsAreReadAndWrittenThroughTheirArea()
    {
        // The settings are read before any write, at their first version.
        await using var host = new FluentCmsTestHost();
        var key = await host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.SuperAdminName, cancellationToken: Token);
        using var client = host.AsKey(key);
        var area = new Uri("/api/management/v1/settings/sample", UriKind.Relative);

        using var read = await client.GetAsync(area, Token);
        using var write = new HttpRequestMessage(HttpMethod.Put, area) { Content = Json("""{ "greeting": "hi", "maxNotes": 3 }""") };
        write.Headers.TryAddWithoutValidation("If-Match", "\"0\"");
        using var written = await client.SendAsync(write, Token);

        read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync(Token));
        JsonNode.Parse(await read.Content.ReadAsStringAsync(Token))!["value"]!["greeting"]!.GetValue<string>().ShouldBe("hello");
        written.StatusCode.ShouldBe(HttpStatusCode.OK, await written.Content.ReadAsStringAsync(Token));
        await using var scope = host.Services.CreateAsyncScope();
        var settings = await scope.ServiceProvider.GetRequiredService<ISettings<SampleSettings>>().GetAsync(new SiteId(DefaultSite.Id), Token);
        (settings.Greeting, settings.MaxNotes).ShouldBe(("hi", 3));
    }

    // The settings menu of the admin groups the areas by the plugin that registers each, and core's under none.
    [Fact]
    public async Task TheListOfSettingsAreasNamesThePluginOfEach()
    {
        var key = await fixture.Host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.SuperAdminName, cancellationToken: Token);
        using var client = fixture.Host.AsKey(key);

        using var response = await client.GetAsync(new Uri("/api/management/v1/settings", UriKind.Relative), Token);

        var body = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        var items = JsonNode.Parse(body)!["items"]!.AsArray();
        var sample = items.Single(item => item!["area"]!.GetValue<string>() == "sample")!;
        (sample["plugin"]!.GetValue<string>(), sample["instanceOnly"]!.GetValue<bool>()).ShouldBe(("sample", false));
        items.Single(item => item!["area"]!.GetValue<string>() == "branding")!["plugin"].ShouldBeNull();
    }

    // The drain gives each plugin a lane, and core's handlers one together, from the plugin that added each handler.
    [Fact]
    public void TheDrainTakesTheOwnerOfAnOutboxHandlerFromThePluginThatAddedIt()
    {
        var drainer = fixture.Host.Services.GetRequiredService<OutboxDrainer>();
        var names = fixture.Host.Services.GetRequiredService<OutboxRegistry>().Names.ToList();

        drainer.OwnerOf("sample.note-added").ShouldBe("sample");
        names.ShouldContain(name => !name.StartsWith("sample.", StringComparison.Ordinal));
        names.Where(name => !name.StartsWith("sample.", StringComparison.Ordinal)).ShouldAllBe(name => drainer.OwnerOf(name) == null);
    }

    [Fact]
    public async Task ThePluginsJobRunsAndItsEventReachesItsOutboxHandlerAndTheActivityLog()
    {
        var host = fixture.Host;
        var admin = host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));

        await host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync<SampleNoteJob, SampleNotePayload>(new SampleNotePayload("from a job"), cancellationToken: Token);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<JobExecutor>().RunNextAsync(JobRunnerOptions.DefaultQueue, "test", Token)).ShouldBeTrue();
        }

        await using var read = host.Services.CreateAsyncScope();
        var added = (await read.ServiceProvider.GetRequiredService<PluginDbContext<SamplePlugin>>().Set<SampleNote>().Where(note => note.Text == "from a job").ToListAsync(Token)).ShouldHaveSingleItem();

        // No worker drains the outbox, so once it is drained the handler has run and the activity row is written.
        while (await host.Services.GetRequiredService<OutboxDrainer>().DrainAsync(Token) > 0)
        {
        }

        var items = (await admin.RunAsync<IActivityQuery, PagedResult<ActivityItem>>(query => query.QueryAsync(new ActivityFilter { TargetId = added.Id.ToString() }, null, Token))).Items;
        fixture.Calls.All.ShouldContain("sample.outbox:from a job");
        var item = items.ShouldHaveSingleItem();
        item.Action.ShouldBe("sample.note_added");
        item.TargetLabel.ShouldBe("from a job");
        item.Origin.ShouldBe(Origin.Job);
    }

    // #2885: the end of a plugin's own transaction cannot be seen, so a publish inside it is refused as on a core context.
    [Fact]
    public async Task APublishInsideATransactionOnThePluginsContextIsRefusedAndLeavesNoOutboxRow()
    {
        var host = fixture.Host;
        var calls = fixture.Calls;

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<PluginDbContext<SamplePlugin>>();
            var events = scope.ServiceProvider.GetRequiredService<IEventBus>();
            await using (var transaction = await database.Database.BeginTransactionAsync(Token))
            {
                var note = new SampleNote { Id = Guid.CreateVersion7(), Text = "rolled back", CreatedAt = host.Time.GetUtcNow() };
                database.Add(note);
                await database.SaveChangesAsync(Token);

                var refused = await Should.ThrowAsync<InvalidOperationException>(async () => await events.PublishAsync(new SampleNoteAdded(note.Id, note.Text), Token));
                refused.Message.ShouldStartWith("FCMS2602");
                await transaction.RollbackAsync(Token);
            }

            await events.PublishAsync(new SampleNoteAdded(Guid.CreateVersion7(), "after the transaction"), Token);
        }

        await using var read = host.Services.CreateAsyncScope();
        (await read.ServiceProvider.GetRequiredService<PluginDbContext<SamplePlugin>>().Set<SampleNote>().CountAsync(note => note.Text == "rolled back", Token)).ShouldBe(0);
        var rows = await read.ServiceProvider.GetRequiredService<SystemDbContext>().Set<OutboxMessage>().AsNoTracking()
            .Where(row => row.Payload.Contains("rolled back") || row.Payload.Contains("after the transaction"))
            .ToListAsync(Token);
        rows.ShouldNotBeEmpty();
        rows.ShouldAllBe(row => row.Payload.Contains("after the transaction"));
        calls.All.ShouldContain("sample.event:after the transaction");
        calls.All.ShouldNotContain("sample.event:rolled back");
    }

    [Fact]
    public async Task AFieldReferenceThatNamesNoSiblingStopsTheHost()
    {
        await using var host = WithMemo(new FluentCmsTestHost(), of: "missing");

        var exception = Should.Throw<SchemaValidationException>(() => host.Services);

        var error = exception.Errors.ShouldHaveSingleItem();
        error.Code.ShouldBe("FCMS1520");
        error.Message.ShouldContain("'missing'");
        error.Message.ShouldContain("memo.summary");
    }

    [Fact]
    public async Task AFieldReferenceToAFieldTheCallerCannotReadIsLeftOutOfTheSchema()
    {
        await using var host = WithMemo(new FluentCmsTestHost(), of: "title");
        var admin = await host.AsUserAsync(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));
        using var role = await admin.PostAsync(
            new Uri("/api/management/v1/roles", UriKind.Relative),
            Json("""{ "name": "summary-reader", "grants": [ { "permission": "schema.read" }, { "permission": "content.memo.read", "constraints": { "fields": ["body", "summary"] } } ] }"""),
            Token);
        role.StatusCode.ShouldBe(HttpStatusCode.Created, await role.Content.ReadAsStringAsync(Token));
        var reader = await host.AsUserAsync(await host.CreateUserAsync("summary-reader", cancellationToken: Token));

        var full = await TextAsync(admin, "schema/types/memo");
        JsonNode.Parse(full)!["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == "summary")!["settings"]!["of"]!.GetValue<string>().ShouldBe("title");

        foreach (var path in new[] { "schema", "schema/types/memo", "schema/snapshot" })
        {
            var text = await TextAsync(reader, path);
            text.ShouldContain("\"summary\"");
            text.ShouldNotContain("\"title\"");
            text.ShouldNotContain("\"of\"");
        }

        var snapshot = await TextAsync(reader, "schema/snapshot");
        snapshot.ShouldBe(SchemaJsonWriter.Write(new SchemaBuilder(host.Services.GetRequiredService<IFieldTypeRegistry>()).AddSchemaJson(snapshot).Build()));
    }

    private static FluentCmsTestHost WithMemo(FluentCmsTestHost host, string of) =>
        host.WithServices(services => services.AddSingleton(provider => new SchemaBuilder(provider.GetRequiredService<IFieldTypeRegistry>())
            .AddCollection("memo", memo => memo
                .Field("title", "text")
                .Field("body", "text")
                .Field("summary", ExcerptFieldType.TypeName, summary => summary.Setting(ExcerptFieldType.Of, of)))
            .Build()));

    private static async Task<string> TextAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri($"/api/management/v1/{path}", UriKind.Relative), Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        return text;
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["code"]!.GetValue<string>();

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<List<string>> TablesAsync(DbContext context)
    {
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync(Token);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
            List<string> tables = [];
            await using var reader = await command.ExecuteReaderAsync(Token);
            while (await reader.ReadAsync(Token))
            {
                tables.Add(reader.GetString(0));
            }

            return tables;
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }

    private static void Refused(Action<FluentCmsBuilder> configure, string code, params string[] named)
    {
        var exception = Should.Throw<FluentCmsConfigurationException>(() => new ServiceCollection().AddFluentCms(cms =>
        {
            cms.UseSqlite("Data Source=:memory:");
            configure(cms);
        }));

        exception.Code.ShouldBe(code);
        foreach (var name in named)
        {
            exception.Message.ShouldContain(name);
        }
    }
}
