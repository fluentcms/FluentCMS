using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream merged from two branches: Tidy drops and renames what Initial made, and AddEntries, with a later id, was
// scaffolded without it, so its target model still has all of that. Repair makes the entries again in SQL where they are gone.
// AddEntries itself renames the topics, of which Tidy dropped one column and renamed another, and its target model has both under
// the new name. Tidy also makes the lists again, without a column and a unique index that Initial gave them.
internal sealed class BranchesPlugin : IPluginMigrations
{
    public const string PluginName = "branches";
    public const string Accounts = "cms_branches_account";
    public const string CodeIndex = "ux_cms_branches_account_code";
    public const string Drafts = "cms_branches_draft";
    public const string Scratch = "cms_branches_scratch";
    public const string Archive = "cms_branches_archive";
    public const string Vault = "cms_branches_vault";
    public const string Entries = "cms_branches_entry";
    public const string Topics = "cms_branches_topic";
    public const string Subjects = "cms_branches_subject";
    public const string Lists = "cms_branches_list";
    public const string ListIndex = "ux_cms_branches_list_code";
    public const string Audits = "cms_branches_audit";
    public const string InitialId = "20261113000000_InitialBranches";
    public const string TidyId = "20261114000000_Tidy";
    public const string AddEntriesId = "20261115000000_AddBranchEntries";
    public const string RepairId = "20261116000000_Repair";

    public string Name => PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<BranchesDbContext>(options => database.UseDriver(options, typeof(BranchesDbContext).Assembly, "cms_branches__migrations"));
        services.AddSingleton<IPluginMigrations, BranchesPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<BranchesDbContext>();

    public static void MapInitial(ModelBuilder model, string topics)
    {
        MapTitled(model, "Topic", topics, "title", "body");
        MapTitled(model, "List", Lists, "title", "code").HasIndex("code").IsUnique().HasDatabaseName(ListIndex);
        MapAccounts(model, "note").HasIndex("code").IsUnique().HasDatabaseName(CodeIndex);
        Array.ForEach([Drafts, Scratch, Archive], table => NotesPlugin.MapIds(model, table));
    }

    public static void MapTidy(ModelBuilder model, string topics)
    {
        MapTitled(model, "Topic", topics, "heading");
        MapTitled(model, "List", Lists, "title");
        MapAccounts(model, "remark");
        NotesPlugin.MapIds(model, Vault);
    }

    private static EntityTypeBuilder MapTitled(ModelBuilder model, string entity, string table, params string[] columns)
    {
        var titled = model.Entity($"Branch{entity}");
        titled.Property<Guid>("id");
        Array.ForEach(columns, column => titled.Property<string>(column).HasMaxLength(100));
        titled.HasKey("id");
        titled.ToTable(table);
        return titled;
    }

    private static EntityTypeBuilder MapAccounts(ModelBuilder model, string note)
    {
        var account = model.Entity("BranchAccount");
        account.Property<Guid>("id");
        account.Property<string>("code").IsRequired().HasMaxLength(100);
        account.Property<string>(note).HasMaxLength(100);
        account.HasKey("id");
        account.ToTable(Accounts);
        return account;
    }
}

internal sealed class BranchesDbContext(DbContextOptions<BranchesDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        BranchesPlugin.MapTidy(modelBuilder, BranchesPlugin.Subjects);
        NotesPlugin.MapIds(modelBuilder, BranchesPlugin.Entries);
        NotesPlugin.MapIds(modelBuilder, BranchesPlugin.Audits);
    }
}

[DbContext(typeof(BranchesDbContext))]
[Migration(BranchesPlugin.InitialId)]
internal sealed class InitialBranches : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        BranchesPlugin.MapInitial(modelBuilder, BranchesPlugin.Topics);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: BranchesPlugin.Accounts,
            columns: columns => new
            {
                id = columns.Column<Guid>(nullable: false),
                code = columns.Column<string>(maxLength: 100, nullable: false),
                note = columns.Column<string>(maxLength: 100, nullable: true),
            },
            constraints: constraints => constraints.PrimaryKey($"PK_{BranchesPlugin.Accounts}", account => account.id));
        migrationBuilder.CreateIndex(BranchesPlugin.CodeIndex, BranchesPlugin.Accounts, "code", unique: true);
        CreateTitled(migrationBuilder, BranchesPlugin.Topics, "body");
        CreateTitled(migrationBuilder, BranchesPlugin.Lists, "code");
        migrationBuilder.CreateIndex(BranchesPlugin.ListIndex, BranchesPlugin.Lists, "code", unique: true);
        CreateIds(migrationBuilder, BranchesPlugin.Drafts);
        CreateIds(migrationBuilder, BranchesPlugin.Scratch);
        CreateIds(migrationBuilder, BranchesPlugin.Archive);
    }

    private static void CreateTitled(MigrationBuilder migrationBuilder, string table, string column)
    {
        migrationBuilder.CreateTable(
            name: table,
            columns: columns => new
            {
                id = columns.Column<Guid>(nullable: false),
                title = columns.Column<string>(maxLength: 100, nullable: true),
            },
            constraints: constraints => constraints.PrimaryKey($"PK_{table}", row => row.id));
        migrationBuilder.AddColumn<string>(column, table, maxLength: 100, nullable: true);
    }
}

[DbContext(typeof(BranchesDbContext))]
[Migration(BranchesPlugin.TidyId)]
internal sealed class Tidy : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        BranchesPlugin.MapTidy(modelBuilder, BranchesPlugin.Topics);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(BranchesPlugin.Drafts);
        migrationBuilder.Sql($"DROP TABLE {BranchesPlugin.Scratch};");
        migrationBuilder.RenameTable(BranchesPlugin.Archive, newName: BranchesPlugin.Vault);
        migrationBuilder.DropIndex(BranchesPlugin.CodeIndex, BranchesPlugin.Accounts);
        migrationBuilder.RenameColumn("note", BranchesPlugin.Accounts, "remark");
        migrationBuilder.DropColumn("body", BranchesPlugin.Topics);
        migrationBuilder.RenameColumn("title", BranchesPlugin.Topics, "heading");
        migrationBuilder.DropTable(BranchesPlugin.Lists);
        migrationBuilder.CreateTable(
            name: BranchesPlugin.Lists,
            columns: columns => new
            {
                id = columns.Column<Guid>(nullable: false),
                title = columns.Column<string>(maxLength: 100, nullable: true),
            },
            constraints: constraints => constraints.PrimaryKey($"PK_{BranchesPlugin.Lists}", list => list.id));
    }
}

[DbContext(typeof(BranchesDbContext))]
[Migration(BranchesPlugin.AddEntriesId)]
internal sealed class AddBranchEntries : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        BranchesPlugin.MapInitial(modelBuilder, BranchesPlugin.Subjects);
        NotesPlugin.MapIds(modelBuilder, BranchesPlugin.Entries);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        CreateIds(migrationBuilder, BranchesPlugin.Entries);
        migrationBuilder.RenameTable(BranchesPlugin.Topics, newName: BranchesPlugin.Subjects);
    }
}

[DbContext(typeof(BranchesDbContext))]
[Migration(BranchesPlugin.RepairId)]
internal sealed class Repair : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        BranchesPlugin.MapTidy(modelBuilder, BranchesPlugin.Subjects);
        NotesPlugin.MapIds(modelBuilder, BranchesPlugin.Entries);
        NotesPlugin.MapIds(modelBuilder, BranchesPlugin.Audits);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(TestProvider.IsSqlServer
            ? $"IF OBJECT_ID(N'{BranchesPlugin.Entries}') IS NULL CREATE TABLE {BranchesPlugin.Entries} (id uniqueidentifier NOT NULL PRIMARY KEY);"
            : $"CREATE TABLE IF NOT EXISTS {BranchesPlugin.Entries} (id {(TestProvider.IsPostgreSql ? "uuid" : "TEXT")} NOT NULL PRIMARY KEY);");
        CreateIds(migrationBuilder, BranchesPlugin.Audits);
    }
}
