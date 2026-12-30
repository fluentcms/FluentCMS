using System.Reflection;
using System.Text.RegularExpressions;
using FluentCMS.Core.Commands;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Diagnostics;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Providers;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Migrations;

// `fluentcms schema apply` on the provider of the run, on hosts with no content migrations that are built and never
// started, as in a process that runs the command. MigrateOnStartup is false, which is the default on a server.
public sealed partial class SchemaApplyTests : IDisposable
{
    private const string Production = "Production";

    private static readonly Dictionary<string, string?> NoMigrationOnStartup = new() { ["FluentCms:Database:MigrateOnStartup"] = "false" };

    private static readonly Dictionary<string, string?> MigrationOnStartup = new() { ["FluentCms:Database:MigrateOnStartup"] = "true" };

    private static readonly string[] HeroBlock = ["hero"];

    private readonly TestDatabase _database = TestDatabase.Create();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task AFirstRunCreatesTheTablesAndASecondRunChangesNothing()
    {
        await MigrateAsync(ArticleSchemas.Titled);

        var (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain($"Operations:{Environment.NewLine}  create table cms_article{Environment.NewLine}");
        output.ShouldContain("Applied ");
        _database.Tables().ShouldContain("cms_article");
        History().ShouldHaveSingleItem();

        (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldStartWith("Nothing to apply; the content tables match schema ");
        History().ShouldHaveSingleItem();
        await StartWithoutDriftAsync(ArticleSchemas.Titled);
    }

    [Fact]
    public async Task ARuntimeTypeChangesNoTableAndNoHistory()
    {
        await MigrateAndApplyAsync(ArticleSchemas.Titled);

        var (exitCode, output, error) = await RunAsync(ArticleSchemas.TitledAndRuntime, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldStartWith("Nothing to apply; the content tables match schema ");
        _database.Tables().ShouldNotContain("cms_event");
        History().ShouldHaveSingleItem();
        await StartWithoutDriftAsync(ArticleSchemas.TitledAndRuntime);
    }

    [Fact]
    public async Task AnAddedFieldStopsTheHostWithTheCommandToRunUntilSchemaApplyAddsIt()
    {
        await MigrateAndApplyAsync(ArticleSchemas.Titled);
        InsertArticle("Kept");

        using (var stopped = Host(ArticleSchemas.WithSubtitle))
        {
            var exception = await Should.ThrowAsync<FluentCmsConfigurationException>(() => stopped.StartAsync(Token));
            exception.Message.ShouldBe("FCMS1301: table cms_article is missing column subtitle; run 'fluentcms schema apply', or 'fluentcms migrations add AddSubtitle' to give the host content migrations");
        }

        var (exitCode, output, error) = await RunAsync(ArticleSchemas.WithSubtitle, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain($"Changes from the applied schema:{Environment.NewLine}field 'article.subtitle' added{Environment.NewLine}");
        output.ShouldContain("  add column subtitle to table cms_article");
        _database.Columns("cms_article").ShouldContain("subtitle");
        _database.ReadStrings("select title from cms_article").ShouldBe(["Kept"]);
        History().Count.ShouldBe(2);
        await StartWithoutDriftAsync(ArticleSchemas.WithSubtitle);
    }

    [Fact]
    public async Task AFieldWithFormerNamesKeepsItsValuesUnderTheNewName()
    {
        await MigrateAndApplyAsync(ArticleSchemas.Article("summary"));
        InsertArticle("Kept", column: "summary");

        var renamed = SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("abstract", "text", field => field.FormerNames("summary")))
            .Build();
        var (exitCode, output, error) = await RunAsync(renamed, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain("field 'article.summary' renamed to 'abstract'");
        output.ShouldContain("  rename column summary to abstract on table cms_article");
        output.ShouldNotContain("[destructive]");
        _database.Columns("cms_article").ShouldContain("abstract");
        _database.Columns("cms_article").ShouldNotContain("summary");
        _database.ReadStrings("select abstract from cms_article").ShouldBe(["Kept"]);
        (await RunAsync(renamed, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");
    }

    // A component kept in columns only has its columns renamed. One that is also kept in JSON keeps its values there under
    // the former name, so the rename counts as lost.
    [Fact]
    public async Task AComponentFieldRenamedRenamesItsColumnAndNeedsAllowDestructiveWhenTheComponentIsAlsoInJson()
    {
        await MigrateAndApplyAsync(WithSeo(field => field.Field("metaTitle", "text")));
        InsertArticle("Kept", column: "seo_meta_title");

        var renamed = WithSeo(field => field.Field("pageTitle", "text", title => title.FormerNames("metaTitle")));
        var (exitCode, output, error) = await RunAsync(renamed, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain("  rename column seo_meta_title to seo_page_title on table cms_article");
        output.ShouldNotContain("[destructive]");
        _database.ReadStrings("select seo_page_title from cms_article").ShouldBe(["Kept"]);

        var listed = WithSeo(field => field.Field("heading", "text", title => title.FormerNames("pageTitle")), repeated: true);
        (exitCode, _, error) = await RunAsync(listed, "schema", "apply");

        exitCode.ShouldBe(1);
        error.ShouldStartWith("FCMS3337: the schema change loses data: field 'component seo.pageTitle' renamed to 'heading', whose values are kept in JSON under 'pageTitle', which schema apply does not rename");
    }

    // SQLite and SQL Server keep the name a check was made with when its column is renamed. Only SQL Server's reader
    // reports check constraints, so on SQLite the table's SQL is read. PostgreSQL keeps JSON as jsonb, which has no check.
    [Fact]
    public async Task ARenamedJsonFieldKeepsItsValuesAndItsCheckTakesTheNewName()
    {
        await MigrateAndApplyAsync(SampleSchema.NewBuilder().AddCollection("article", type => type.Field("title", "text").Field("data", "json")).Build());
        InsertArticle("{}", column: "data");

        var renamed = SampleSchema.NewBuilder().AddCollection("article", type => type.Field("title", "text").Field("payload", "json", field => field.FormerNames("data"))).Build();
        var (exitCode, output, error) = await RunAsync(renamed, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain("  rename column data to payload on table cms_article");
        _database.ReadStrings("select payload from cms_article").ShouldBe(["{}"]);
        (await RunAsync(renamed, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");

        using var host = Host(renamed);
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        await context.Database.OpenConnectionAsync(Token);
        var database = await scope.ServiceProvider.GetRequiredService<IDataProvider>().SchemaReader.ReadAsync(context.Database.GetDbConnection(), Token);
        database.Tables["cms_article"].CheckConstraints.Select(check => check.Name).ShouldBe(TestProvider.IsSqlServer ? ["ck_cms_article_payload_json"] : []);
        if (TestProvider.IsSqlite)
        {
            var table = _database.ReadStrings("select sql from sqlite_master where type = 'table' and name = 'cms_article'").ShouldHaveSingleItem();
            table.ShouldContain("\"ck_cms_article_payload_json\"");
            table.ShouldNotContain("ck_cms_article_data_json");
        }
    }

    // The content model cannot declare an index with an expression key, so schema apply keeps one made by hand, as it did
    // while the PostgreSQL reader did not list it, and still drops one of plain columns that the model lacks (#3530).
    [Fact]
    public async Task AnIndexOfAnExpressionMadeByHandIsKeptAndOneOfColumnsIsDropped()
    {
        Assert.SkipWhen(TestProvider.IsSqlServer, "SQL Server indexes no expression.");
        await MigrateAndApplyAsync(ArticleSchemas.Titled);
        _database.Execute("create index ix_hand_lower on cms_article (lower(title))");
        _database.Execute("create index ix_hand_title on cms_article (title)");

        var (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain("  drop index ix_hand_title from table cms_article");
        output.ShouldNotContain("ix_hand_lower");
        (await RunAsync(ArticleSchemas.Titled, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");

        using var host = Host(ArticleSchemas.Titled);
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        await context.Database.OpenConnectionAsync(Token);
        var database = await scope.ServiceProvider.GetRequiredService<IDataProvider>().SchemaReader.ReadAsync(context.Database.GetDbConnection(), Token);
        var indexes = database.Tables["cms_article"].Indexes.Select(index => index.Name).ToList();
        indexes.ShouldContain("ix_hand_lower");
        indexes.ShouldNotContain("ix_hand_title");
    }

    // A rebuild makes the table again from the model, which has no index of expressions, so one made by hand is lost with
    // the old table and has to be made again after the run, which then keeps it (#3562).
    [Fact]
    public async Task ATableRebuildOnSqliteLosesAnIndexOfAnExpressionMadeByHand()
    {
        Assert.SkipUnless(TestProvider.IsSqlite, "Only SQLite rebuilds a table to add a check.");
        await MigrateAndApplyAsync(ArticleSchemas.Titled);
        InsertArticle("Kept");
        const string Create = "create index ix_hand_lower on cms_article (lower(title))";
        _database.Execute(Create);
        var withBody = SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("title", "text").Field("body", "richText"))
            .Build();

        (await RunAsync(withBody, "schema", "apply", "--script")).Output.ShouldContain("CREATE TABLE \"ef_temp_cms_article\"");
        var (exitCode, _, error) = await RunAsync(withBody, "schema", "apply");

        exitCode.ShouldBe(0, error);
        _database.ReadStrings("select title from cms_article").ShouldBe(["Kept"]);
        Indexes().ShouldNotContain("ix_hand_lower");
        (await RunAsync(withBody, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");

        _database.Execute(Create);
        (await RunAsync(withBody, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");
        Indexes().ShouldContain("ix_hand_lower");

        List<string> Indexes() => _database.ReadStrings("select name from sqlite_master where type = 'index' and tbl_name = 'cms_article'");
    }

    // A content table made before the model gave its text a collation (#2874, #3308) keeps the one it has, which the plan
    // names; the column's type and nullability are the model's, so nothing is applied (#3476).
    [Fact]
    public async Task AContentTextColumnOfAnotherCollationIsListedAndLeftAlone()
    {
        Assert.SkipWhen(TestProvider.IsSqlite, "SQLite's model gives content text no collation.");
        await MigrateAndApplyAsync(ArticleSchemas.Titled);
        var (model, other, described) = TestProvider.IsPostgreSql
            ? ("C", "default", "the database's default")
            : ("Latin1_General_100_BIN2", "Latin1_General_100_CI_AS", "Latin1_General_100_CI_AS");
        Collation().ShouldBe(model);
        CollateTitle(other);
        var leftAlone = $"column title on table cms_article, whose collation is {described} and not {model} as in the content model; schema apply does not change a collation, so a sort and a cursor on the column follow the one it has until it is altered by hand";

        var (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldStartWith($"Left alone:{Environment.NewLine}  {leftAlone}{Environment.NewLine}Nothing to apply; what is listed above was left alone, and the schema history records schema ");
        Collation().ShouldBe(TestProvider.IsPostgreSql ? null : other);
        (await RunAsync(ArticleSchemas.Titled, "schema", "apply", "--script")).Output.ShouldContain($"-- Left alone: {leftAlone}{Environment.NewLine}");

        CollateTitle(model);
        (await RunAsync(ArticleSchemas.Titled, "schema", "apply")).Output.ShouldStartWith("Nothing to apply; the content tables match schema ");
    }

    // The column is renamed and then altered. SQLite's text has no length, so there only its nullability changes.
    [Fact]
    public async Task ARenamedFieldWhoseColumnAlsoChangesKeepsItsValues()
    {
        await MigrateAndApplyAsync(SampleSchema.NewBuilder().AddCollection("article", type => type.Field("title", "text").Field("code", "text", field => field.Length(null, 20))).Build());
        InsertArticle("Kept", column: "code");

        var changed = SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("title", "text").Field("sku", "text", field => field.Required().Length(null, 40).FormerNames("code")))
            .Build();
        var (exitCode, output, error) = await RunAsync(changed, "schema", "apply");

        exitCode.ShouldBe(1);
        output.ShouldContain("  rename column code to sku on table cms_article");
        output.ShouldContain("  change column sku on table cms_article from ");
        error.ShouldStartWith("FCMS3337: the schema change loses data: change column sku on table cms_article from ");
        _database.ReadStrings("select code from cms_article").ShouldBe(["Kept"]);

        (exitCode, _, error) = await RunAsync(changed, "schema", "apply", "--allow-destructive");

        exitCode.ShouldBe(0, error);
        _database.Columns("cms_article").ShouldNotContain("code");
        _database.ReadStrings("select sku from cms_article").ShouldBe(["Kept"]);
        (await RunAsync(changed, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");
    }

    // The database has the history table of the plugin demo, which the host that applies no longer registers. A removed
    // type's tables are dropped all the same, also under the plugin's prefix: demo-post's table and the locale table of
    // the localized type demo, which the applied snapshot names. Neither the system's history table (cms__migrations) nor
    // the content stream's (cms_content__migrations) is a plugin's, and cms_demonstration is not under cms_demo_.
    [Fact]
    public async Task TheTablesOfAPluginTheHostDoesNotRegisterAreLeftAloneAndARemovedTypesTablesAreDropped()
    {
        var before = SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("title", "text"))
            .AddCollection("demo", type => type.Localized().Field("title", "text", field => field.Localizable()))
            .AddCollection("demo-post", type => type.Field("title", "text"))
            .AddCollection("tag", type => type.Field("name", "text"))
            .Build();
        using (var withPlugin = PluginHost(before))
        {
            (await RunAsync(withPlugin, "migrate")).ExitCode.ShouldBe(0);
            var first = await RunAsync(withPlugin, "schema", "apply");
            first.ExitCode.ShouldBe(0, first.Error);
            first.Output.ShouldNotContain("Left alone:");

            using var scope = withPlugin.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<CmsDbContext>().GetService<IHistoryRepository>().CreateIfNotExistsAsync(Token);
        }

        _database.Tables().ShouldContain("cms_demo_i18n");
        _database.Execute("create table cms_demonstration (id int)");
        _database.Execute("create table cms_content_extra (id int)");
        var leftAlone = $"Left alone:{Environment.NewLine}  table {DemoPlugin.Table}, under cms_demo_, the prefix of a plugin that this host does not register and whose history table {DemoPlugin.HistoryTable} the database has{Environment.NewLine}";

        var (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(1);
        string[] dropped = ["cms_content_extra", "cms_demo", "cms_demo_i18n", "cms_demo_post", "cms_demonstration", "cms_tag"];
        output.ShouldContain($"Operations:{Environment.NewLine}{string.Concat(dropped.Select(table => $"  drop table {table} [destructive]{Environment.NewLine}"))}{leftAlone}");
        error.ShouldStartWith("FCMS3337: ");
        error.ShouldNotContain(DemoPlugin.Table);

        (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply", "--script", "--allow-destructive");

        exitCode.ShouldBe(0, error);
        output.ShouldContain($"-- Left alone: table {DemoPlugin.Table}, under cms_demo_, ");

        // The plugin's table is named once, in that comment.
        output.Split(DemoPlugin.Table).Length.ShouldBe(2);

        (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply", "--allow-destructive");

        exitCode.ShouldBe(0, error);
        output.ShouldContain(leftAlone);
        _database.Tables().ShouldContain(DemoPlugin.Table);
        _database.Tables().ShouldContain(DemoPlugin.HistoryTable);
        _database.Tables().ShouldNotContain(table => dropped.Contains(table));
        _database.ReadStrings($"select \"MigrationId\" from {DemoPlugin.HistoryTable}").ShouldBe([DemoPlugin.MigrationId]);

        (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldStartWith($"{leftAlone}Nothing to apply; what is listed above was left alone, and the schema history records schema ");

        // A host that registers the plugin again leaves its tables to the plugin's stream and lists nothing.
        using var registered = PluginHost(ArticleSchemas.Titled);
        (exitCode, output, error) = await RunAsync(registered, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldStartWith("Nothing to apply; the content tables match schema ");
    }

    [Fact]
    public async Task TheReferencesOfARenamedRelationMoveToItsPathAndASecondRunFindsNothing()
    {
        await MigrateAndApplyAsync(Authored("writer"));
        _database.Execute($"insert into cms_reference (id, source_type, source_document_id, state, locale, field, position, target_type, target_id) values ('{Guid.CreateVersion7()}', 'article', '{Guid.CreateVersion7()}', 0, '', 'writer', 0, 'author', '{Guid.CreateVersion7()}')");

        var renamed = Authored("author", former: "writer");
        var (exitCode, output, error) = await RunAsync(renamed, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain("field 'article.writer' renamed to 'author'");
        output.ShouldContain("  rename field article.writer to article.author in table cms_reference");
        output.ShouldNotContain("[destructive]");
        _database.ReadStrings("select field from cms_reference").ShouldBe(["author"]);
        (await RunAsync(renamed, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");
    }

    [Fact]
    public async Task ARemovedFieldIsRefusedAndListedAndAppliedWithAllowDestructive()
    {
        await MigrateAndApplyAsync(ArticleSchemas.Article("title", "legacy"));
        InsertArticle("Kept", column: "legacy");

        var (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(1);
        output.ShouldContain("  drop column legacy from table cms_article [destructive]");
        error.ShouldStartWith("FCMS3337: the schema change loses data: drop column legacy from table cms_article; field 'article.legacy' removed; nothing was applied. Pass --allow-destructive to apply it.");
        _database.ReadStrings("select legacy from cms_article").ShouldBe(["Kept"]);
        History().ShouldHaveSingleItem();

        (exitCode, _, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply", "--allow-destructive");

        exitCode.ShouldBe(0, error);
        error.ShouldStartWith("FCMS3337: warning: the schema change loses data: drop column legacy from table cms_article");
        _database.Columns("cms_article").ShouldNotContain("legacy");
        History().Count.ShouldBe(2);
        await StartWithoutDriftAsync(ArticleSchemas.Titled);
    }

    // A JSON column has a check constraint on SQLite, which SQLite adds by rebuilding the table, and on SQL Server, which
    // keeps the column until the constraint is dropped. The rows a table has get the field's empty value.
    [Fact]
    public async Task ARequiredJsonFieldIsAddedWithItsEmptyValueAndDroppedWithItsConstraint()
    {
        await MigrateAndApplyAsync(ArticleSchemas.Titled);
        InsertArticle("Kept");

        var withBody = SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("title", "text").Field("body", "richText"))
            .Build();
        var (exitCode, output, error) = await RunAsync(withBody, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain("  add column body to table cms_article, empty in the rows it has");
        _database.ReadStrings("select title from cms_article").ShouldBe(["Kept"]);
        _database.ReadStrings("select body from cms_article").ShouldHaveSingleItem().ShouldContain("paragraph");
        (await RunAsync(withBody, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");

        (exitCode, _, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply", "--allow-destructive");

        exitCode.ShouldBe(0, error);
        _database.Columns("cms_article").ShouldNotContain("body");
        _database.ReadStrings("select title from cms_article").ShouldBe(["Kept"]);
        (await RunAsync(ArticleSchemas.Titled, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");
    }

    // A wider column is altered, a removed type's table dropped, and an index the schema no longer has dropped, which
    // holds no data and so needs no flag.
    [Fact]
    public async Task AChangedColumnAndARemovedTypeNeedAllowDestructiveAndARemovedIndexDoesNot()
    {
        var before = SampleSchema.NewBuilder()
            .AddCollection("article", type => type
                .Field("title", "text", field => field.Length(null, 100))
                .Field("code", "text", field => field.Length(null, 20).Indexed()))
            .AddCollection("tag", type => type.Field("name", "text"))
            .Build();
        await MigrateAndApplyAsync(before);
        InsertArticle("Kept");

        var unindexed = SampleSchema.NewBuilder()
            .AddCollection("article", type => type
                .Field("title", "text", field => field.Length(null, 100))
                .Field("code", "text", field => field.Length(null, 20)))
            .AddCollection("tag", type => type.Field("name", "text"))
            .Build();
        var (exitCode, output, error) = await RunAsync(unindexed, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain("  drop index ix_cms_article_code from table cms_article");

        var after = SampleSchema.NewBuilder()
            .AddCollection("article", type => type
                .Field("title", "text", field => field.Length(null, 200))
                .Field("code", "text", field => field.Length(null, 20)))
            .Build();
        (exitCode, output, error) = await RunAsync(after, "schema", "apply");

        exitCode.ShouldBe(1);
        output.ShouldContain("  drop table cms_tag [destructive]");
        if (!TestProvider.IsSqlite)
        {
            // SQLite's TEXT has no length.
            output.ShouldContain("  change column title on table cms_article from ");
        }

        error.ShouldStartWith("FCMS3337: ");
        _database.Tables().ShouldContain("cms_tag");

        (exitCode, _, error) = await RunAsync(after, "schema", "apply", "--allow-destructive");

        exitCode.ShouldBe(0, error);
        _database.Tables().ShouldNotContain("cms_tag");
        _database.ReadStrings("select title from cms_article").ShouldBe(["Kept"]);
        (await RunAsync(after, "schema", "apply")).Output.ShouldStartWith("Nothing to apply;");
    }

    // Neither migrate nor a start that migrates records a history row for a host without content migrations, so schema
    // apply still reads the row it wrote, which names demo-post. Its table is under the prefix of demo, which the host
    // registers, and is dropped all the same.
    [Fact]
    public async Task MigrateAndAStartBeforeSchemaApplyLeaveItTheRowThatNamesARemovedType()
    {
        var before = SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("title", "text"))
            .AddCollection("demo-post", type => type.Field("title", "text"))
            .Build();
        await MigrateAsync(PluginHost(before));
        (await RunWithPluginAsync(before, "schema", "apply")).ExitCode.ShouldBe(0);

        await MigrateAsync(PluginHost(ArticleSchemas.Titled));
        await StartAndStopAsync(PluginHost(ArticleSchemas.Titled, MigrationOnStartup));
        History().ShouldHaveSingleItem();

        var (exitCode, output, error) = await RunWithPluginAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(1);
        output.ShouldContain("  drop table cms_demo_post [destructive]");
        error.ShouldContain("type 'demo-post' removed");

        (exitCode, output, error) = await RunWithPluginAsync(ArticleSchemas.Titled, "schema", "apply", "--allow-destructive");

        exitCode.ShouldBe(0, error);
        output.ShouldNotContain("Left alone:");
        _database.Tables().ShouldNotContain("cms_demo_post");
        _database.Tables().ShouldContain(DemoPlugin.Table);
        History().Count.ShouldBe(2);
    }

    // The values stay under the former name in the JSON of sections, so the rename loses them although no column changes.
    [Fact]
    public async Task ABlockFieldRenamedBeforeMigrateAndAStartIsStillALoss()
    {
        await MigrateAndApplyAsync(WithHero("heading"));
        var renamed = WithHero("title", former: "heading");

        await MigrateAsync(Host(renamed));
        await StartAndStopAsync(Host(renamed, settings: MigrationOnStartup));
        History().ShouldHaveSingleItem();

        var (exitCode, output, error) = await RunAsync(renamed, "schema", "apply");

        exitCode.ShouldBe(1);
        output.ShouldContain("field 'block hero.heading' renamed to 'title'");
        error.ShouldStartWith("FCMS3337: the schema change loses data: field 'block hero.heading' renamed to 'title', whose values are kept in JSON under 'heading', which schema apply does not rename");
    }

    // Without the types of a readable newest row, a table under a plugin's prefix may be the plugin's, so it stays.
    [Fact]
    public async Task WithoutAReadableHistoryRowEveryTableUnderAPluginsPrefixIsLeftAlone()
    {
        var before = SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("title", "text"))
            .AddCollection("demo-post", type => type.Field("title", "text"))
            .AddCollection("tag", type => type.Field("name", "text"))
            .Build();
        await MigrateAsync(PluginHost(before));
        (await RunWithPluginAsync(before, "schema", "apply")).ExitCode.ShouldBe(0);
        var leftAlone = $"Left alone:{Environment.NewLine}  table {DemoPlugin.Table}, under cms_demo_, the prefix of a plugin that this host does not register and whose history table {DemoPlugin.HistoryTable} the database has{Environment.NewLine}  table cms_demo_post, under cms_demo_, ";

        _database.Execute("update cms_schema_history set snapshot = '[]'");
        var (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply", "--allow-destructive", "--dry-run");

        exitCode.ShouldBe(0, error);
        output.ShouldContain($"Operations:{Environment.NewLine}  drop table cms_tag [destructive]{Environment.NewLine}{leftAlone}");
        error.ShouldContain("is not in the form of a schema");

        _database.Execute("delete from cms_schema_history");
        (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply", "--allow-destructive");

        exitCode.ShouldBe(0, error);
        output.ShouldContain(leftAlone);
        _database.Tables().ShouldContain("cms_demo_post");
        _database.Tables().ShouldNotContain("cms_tag");
    }

    // No content table has a control character in its name, and a GO on a line of its own would split a SQL Server script,
    // so such a table is left alone. A line break in a name would also end a comment of the script, so names are escaped.
    [Fact]
    public async Task ATableWhoseNameHasAControlCharacterIsLeftAloneAndItsNameEscaped()
    {
        await MigrateAndApplyAsync(ArticleSchemas.Titled);
        _database.Execute("create table \"cms_bad\nGO\nname\" (id int)");
        const string LeftAlone = "table cms_bad\\u000AGO\\u000Aname, whose name has a control character, which no content table has";

        var (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply", "--script");

        exitCode.ShouldBe(0, error);
        output.ShouldContain($"-- Left alone: {LeftAlone}{Environment.NewLine}");
        output.ShouldNotContain("cms_bad\nGO");

        (exitCode, output, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldStartWith($"Left alone:{Environment.NewLine}  {LeftAlone}{Environment.NewLine}Nothing to apply;");
        _database.Tables().ShouldContain("cms_bad\nGO\nname");
    }

    [Fact]
    public async Task DryRunAndScriptChangeNothingAndTheScriptAppliesOnTheDatabaseItWasWrittenFor()
    {
        await MigrateAndApplyAsync(ArticleSchemas.Titled);
        var file = Path.Combine(Path.GetTempPath(), $"fluentcms-schema-apply-{Guid.NewGuid():N}.sql");

        try
        {
            var (exitCode, output, error) = await RunAsync(ArticleSchemas.WithSubtitle, "schema", "apply", "--dry-run");

            exitCode.ShouldBe(0, error);
            output.ShouldContain("  add column subtitle to table cms_article");
            output.ShouldEndWith($"Dry run; nothing was applied.{Environment.NewLine}");

            (exitCode, output, error) = await RunAsync(ArticleSchemas.WithSubtitle, "schema", "apply", "--script", "--output", file);

            exitCode.ShouldBe(0, error);
            output.ShouldBe($"Wrote {file}{Environment.NewLine}");
            _database.Columns("cms_article").ShouldNotContain("subtitle");
            History().ShouldHaveSingleItem();

            var script = await File.ReadAllTextAsync(file, Token);
            script.ShouldContain("-- add column subtitle to table cms_article");
            ApplyScript(script);
            _database.Columns("cms_article").ShouldContain("subtitle");

            // The history row is the next run's, which finds nothing to do.
            (exitCode, output, error) = await RunAsync(ArticleSchemas.WithSubtitle, "schema", "apply");

            exitCode.ShouldBe(0, error);
            output.ShouldContain("Nothing to apply;");
            History().Count.ShouldBe(2);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task TwoRunsStartedTogetherApplyEachOperationOnce()
    {
        await MigrateAsync(ArticleSchemas.Titled);
        using var first = Host(ArticleSchemas.Titled);
        using var second = Host(ArticleSchemas.Titled);

        var runs = await Task.WhenAll(RunAsync(first, "schema", "apply"), RunAsync(second, "schema", "apply"));

        runs.ShouldAllBe(run => run.ExitCode == 0, string.Join(Environment.NewLine, runs.Select(run => run.Error)));
        runs.Count(run => run.Output.Contains("  create table cms_article", StringComparison.Ordinal)).ShouldBe(1);
        runs.Count(run => run.Output.StartsWith("Nothing to apply;", StringComparison.Ordinal)).ShouldBe(1);
        History().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task TheOperationsOfARunAreOneTransaction()
    {
        var titled = SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("title", "text", field => field.Length(null, 100)))
            .Build();
        await MigrateAndApplyAsync(titled);
        InsertArticle("Same", published: true);
        InsertArticle("Same", published: true);

        // The unique index fails on the two rows, after the column is added.
        var unique = SampleSchema.NewBuilder()
            .AddCollection("article", type => type
                .Field("title", "text", field => field.Length(null, 100).Unique())
                .Field("subtitle", "text"))
            .Build();
        var (exitCode, output, error) = await RunAsync(unique, "schema", "apply");

        exitCode.ShouldBe(1);
        output.ShouldContain("  add column subtitle to table cms_article");
        error.ShouldStartWith("FCMS3339: the database refused an operation (");
        _database.Columns("cms_article").ShouldNotContain("subtitle");
        History().ShouldHaveSingleItem();
    }

    // schema diff --applied names what records the history: schema apply for a host without content migrations.
    [Fact]
    public async Task ADiffFromAnEmptyOrUnreadableHistoryNamesWhatRecordsItForTheHost()
    {
        await MigrateAsync(ArticleSchemas.Titled);

        (await RunAsync(ArticleSchemas.Titled, "schema", "diff", "--applied")).Error
            .ShouldStartWith("FCMS3323: the schema history of the host's database is empty; run 'fluentcms schema apply' to apply the schema and record it");
        using (var withMigrations = Host(ArticleSchemas.Titled, GeneratedMigrations.CompileFirst(ArticleSchemas.Titled)))
        {
            (await RunAsync(withMigrations, "schema", "diff", "--applied")).Error
                .ShouldStartWith("FCMS3323: the schema history of the host's database is empty; run 'fluentcms migrate' to apply the schema and record it");
        }

        _database.Execute("drop table cms_schema_history");

        var unreadable = (await RunAsync(ArticleSchemas.Titled, "schema", "diff", "--applied")).Error;

        unreadable.ShouldStartWith("FCMS3324: the schema history of the host's database could not be read (");
        unreadable.ShouldContain("; run 'fluentcms migrate' to create it, then 'fluentcms schema apply' to record the schema");
    }

    [Fact]
    public async Task AHostWithContentMigrationsIsRefused()
    {
        var migrations = GeneratedMigrations.CompileFirst(ArticleSchemas.Titled);
        await MigrateAsync(ArticleSchemas.Titled, migrations);

        using var host = Host(ArticleSchemas.WithSubtitle, migrations);
        var (exitCode, _, error) = await RunAsync(host, "schema", "apply");

        exitCode.ShouldBe(1);
        error.ShouldStartWith("FCMS3335: this host has content migrations (");
        error.ShouldContain("_Initial), so its content tables follow them");
        _database.Columns("cms_article").ShouldNotContain("subtitle");
    }

    [Fact]
    public async Task PendingSystemMigrationsAreRefused()
    {
        var (exitCode, _, error) = await RunAsync(ArticleSchemas.Titled, "schema", "apply");

        exitCode.ShouldBe(1);
        error.ShouldStartWith("FCMS3336: stream system has not applied ");
        error.ShouldContain("run 'fluentcms migrate' first");
        _database.Tables().ShouldNotContain("cms_article");
    }

    // A lock that is never released, as when its release failed and a wall clock that stands still never ends its lease. The
    // lock's monotonic clock runs a thousand times fast, so the wait reaches its timeout within a second or two.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARunGivesUpOnALockThatIsNeverReleased(bool frozenWallClock)
    {
        await MigrateAsync(ArticleSchemas.Titled);
        var clock = new FastMonotonicClock(frozenWallClock ? DateTimeOffset.UtcNow : null);
        using var host = _database.CreateHost(ArticleSchemas.Titled, Production, settings: NoMigrationOnStartup, services: services => FastMonotonicClock.Lock(services, clock));

        await using var other = await host.Services.GetRequiredService<IDistributedLock>().TryAcquireAsync(MigrationRunner.SchemaSyncLock, TimeSpan.Zero, Token);
        other.ShouldNotBeNull();

        var exception = await Should.ThrowAsync<TimeoutException>(host.Services.GetRequiredService<MigrationRunner>().LockContentSchemaAsync(Token).WaitAsync(TimeSpan.FromSeconds(30), Token));

        exception.Message.ShouldStartWith($"The lock {MigrationRunner.SchemaSyncLock} was not free within 15 minutes, so the content tables were not changed; check the owner and lease_until of its row in cms_lock");
    }

    // SQLite has one writer, so the lock cannot renew its lease while the transaction of the run lasts.
    [SqliteFact("SQLite's one writer")]
    public async Task ARunWhoseTransactionOutlastsTheLeaseOfItsLockFinishes()
    {
        await MigrateAndApplyAsync(ArticleSchemas.Titled);
        var work = new LongTransaction();
        using var host = _database.CreateHost(ArticleSchemas.Article("title", "subtitle", "summary"), Production, settings: NoMigrationOnStartup, services: LongTransaction.Lock, configure: work.Configure);

        var (exitCode, output, error) = await RunAsync(host, "schema", "apply");

        exitCode.ShouldBe(0, error);
        output.ShouldContain("Applied 2 changes; the schema history records schema ");
        _database.Columns("cms_article").ShouldContain("subtitle");
        _database.Columns("cms_article").ShouldContain("summary");
    }

    // The lock is lost, as when a waiter on SQLite took it at the end of a long transaction: before the plan, while the
    // operations run once the first of them ran, or after they committed and before the history is written.
    [Theory]
    [InlineData(LostLock.Moment.BeforeThePlan, "FCMS3339: the lock fluentcms:schema-sync was lost", "while the operations were planned, so nothing was applied")]
    [InlineData(LostLock.Moment.WhileTheOperationsRun, "FCMS3339: the lock fluentcms:schema-sync was lost", "while the operations were applied; their transaction was rolled back")]
    [InlineData(LostLock.Moment.AfterTheOperations, "FCMS3340: the content tables match schema ", "the lock fluentcms:schema-sync was lost")]
    public async Task ARunThatLosesItsLockSaysToRunAgain(LostLock.Moment when, string start, string middle)
    {
        await MigrateAndApplyAsync(ArticleSchemas.Titled);
        var schema = ArticleSchemas.Article("title", "subtitle", "summary");
        var afterTheOperations = when == LostLock.Moment.AfterTheOperations;
        using var lost = new LostLock(when);

        using (var host = _database.CreateHost(schema, Production, settings: NoMigrationOnStartup, services: lost.Lock, configure: lost.Configure))
        {
            var (exitCode, _, error) = await RunAsync(host, "schema", "apply");

            exitCode.ShouldBe(1);
            error.ShouldStartWith(start);
            error.ShouldContain(middle);
            error.ShouldContain("run 'fluentcms schema apply' again");
        }

        History().ShouldHaveSingleItem();
        _database.Columns("cms_article").Contains("subtitle").ShouldBe(afterTheOperations);

        var (again, _, againError) = await RunAsync(schema, "schema", "apply");

        again.ShouldBe(0, againError);
        _database.Columns("cms_article").ShouldContain("summary");
        History().Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(new[] { "--output", "schema.sql" }, "FCMS3300: --output names the file of --script, so it needs --script")]
    [InlineData(new[] { "--script", "--dry-run" }, "FCMS3300: --script and --dry-run both apply nothing; give one")]
    public async Task BadUsageExitsWithTwo(string[] options, string message)
    {
        var (exitCode, _, error) = await RunAsync(ArticleSchemas.Titled, ["schema", "apply", .. options]);

        exitCode.ShouldBe(2);
        error.ShouldStartWith(message);
        error.ShouldContain("Usage: fluentcms schema apply");
    }

    private static SchemaModel WithSeo(Action<ITypeBuilder> seo, bool repeated = false) =>
        SampleSchema.NewBuilder()
            .AddComponent("seo", seo)
            .AddCollection("article", type =>
            {
                type.Field("title", "text").Field("seo", "component", field => field.Setting(FieldSettings.Component, "seo"));
                if (repeated)
                {
                    type.Field("variants", "component", field => field.Multiple().Setting(FieldSettings.Component, "seo"));
                }
            })
            .Build();

    private static SchemaModel Authored(string field, string? former = null) =>
        SampleSchema.NewBuilder()
            .AddCollection("author", type => type.Field("name", "text"))
            .AddCollection("article", type => type
                .Field("title", "text")
                .Field(field, "relation", relation => relation.Relation("author").FormerNames(former is null ? [] : [former])))
            .Build();

    private static SchemaModel WithHero(string field, string? former = null) =>
        SampleSchema.NewBuilder()
            .AddBlock("hero", block => block.Field(field, "text", heading => heading.FormerNames(former is null ? [] : [former])))
            .AddCollection("article", type => type.Field("title", "text").Field("sections", "blocks", sections => sections.Setting(FieldSettings.Blocks, HeroBlock)))
            .Build();

    private IHost Host(SchemaModel schema, Assembly? migrations = null, Dictionary<string, string?>? settings = null) =>
        _database.CreateHost(schema, Production, migrations, settings ?? NoMigrationOnStartup);

    private IHost PluginHost(SchemaModel schema, Dictionary<string, string?>? settings = null) =>
        _database.CreateHost(schema, Production, settings: settings ?? NoMigrationOnStartup, services: services => DemoPlugin.Add(services, _database));

    private Task MigrateAsync(SchemaModel schema, Assembly? migrations = null) => MigrateAsync(Host(schema, migrations));

    private static async Task MigrateAsync(IHost host)
    {
        using (host)
        {
            var (exitCode, _, error) = await RunAsync(host, "migrate");
            exitCode.ShouldBe(0, error);
        }
    }

    private static async Task StartAndStopAsync(IHost host)
    {
        using (host)
        {
            await host.StartAsync(Token);
            await host.StopAsync(Token);
        }
    }

    private async Task MigrateAndApplyAsync(SchemaModel schema)
    {
        await MigrateAsync(schema);
        var (exitCode, _, error) = await RunAsync(schema, "schema", "apply");
        exitCode.ShouldBe(0, error);
    }

    // The startup report of a host that starts after schema apply shows the applied schema as its own.
    private async Task StartWithoutDriftAsync(SchemaModel schema)
    {
        using var host = Host(schema);
        await host.StartAsync(Token);
        var report = await host.Services.GetRequiredService<StartupReportFactory>().CreateAsync(Token);
        await host.StopAsync(Token);

        report.Schema.Drifted.ShouldBeFalse();
        report.Schema.AppliedHash.ShouldBe(report.Schema.Hash);
    }

    private List<string> History() => _database.ReadStrings("select hash from cms_schema_history");

    private string? Collation() =>
        _database.ReadStrings("select coalesce(collation_name, '') from information_schema.columns where table_name = 'cms_article' and column_name = 'title'")
            .ShouldHaveSingleItem() is { Length: > 0 } name ? name : null;

    // With the type and nullability the column has: title is text, and nvarchar(max) on SQL Server.
    private void CollateTitle(string collation)
    {
        if (TestProvider.IsPostgreSql)
        {
            _database.Execute($"alter table cms_article alter column title type text collate \"{collation}\"");
            return;
        }

        var nullable = _database.ReadStrings("select is_nullable from information_schema.columns where table_name = 'cms_article' and column_name = 'title'").ShouldHaveSingleItem();
        _database.Execute($"alter table cms_article alter column title nvarchar(max) collate {collation} {(nullable == "YES" ? "null" : "not null")}");
    }

    private void InsertArticle(string value, string column = "title", bool published = false) =>
        _database.Execute($"insert into cms_article (id, document_id, site_id, state, {column}) values ('{Guid.CreateVersion7()}', '{Guid.CreateVersion7()}', '{Guid.Empty}', {(published ? 1 : 0)}, '{value}')");

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(SchemaModel schema, params string[] args)
    {
        using var host = Host(schema);
        return await RunAsync(host, args);
    }

    private async Task<(int ExitCode, string Output, string Error)> RunWithPluginAsync(SchemaModel schema, params string[] args)
    {
        using var host = PluginHost(schema);
        return await RunAsync(host, args);
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(IHost host, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await CommandRunner.RunAsync(host.Services, [CommandRunner.Prefix, .. args], output, error, Token);
        return (exitCode!.Value, output.ToString(), error.ToString());
    }

    // A SQL Server script separates its batches with GO, which only tools understand. One connection, as a tool runs a
    // script, so that the transaction the script begins is the one it commits.
    private void ApplyScript(string script) =>
        _database.ExecuteBatches(TestProvider.IsSqlServer ? GoSeparator().Split(script) : [script]);

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline)]
    private static partial Regex GoSeparator();
}
