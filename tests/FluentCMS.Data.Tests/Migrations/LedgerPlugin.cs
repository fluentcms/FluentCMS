using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream whose last migration takes away what the target models before it have: Initial makes the accounts and the
// drafts, AddEntries the entries, and Reshape drops the drafts, renames a column of the accounts, makes their unique index
// again on one key more and makes the audits.
internal sealed class LedgerPlugin : IPluginMigrations
{
    public const string PluginName = "ledger";
    public const string Accounts = "cms_ledger_account";
    public const string Drafts = "cms_ledger_draft";
    public const string Entries = "cms_ledger_entry";
    public const string Audits = "cms_ledger_audit";
    public const string CodeIndex = "ux_cms_ledger_account_code";
    public const string HistoryTable = "cms_ledger__migrations";
    public const string InitialId = "20261113000000_InitialLedger";
    public const string AddEntriesId = "20261114000000_AddEntries";
    public const string ReshapeId = "20261115000000_Reshape";

    public string Name => PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<LedgerDbContext>(options => database.UseDriver(options, typeof(LedgerDbContext).Assembly, HistoryTable));
        services.AddSingleton<IPluginMigrations, LedgerPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<LedgerDbContext>();

    public static void MapAccounts(ModelBuilder model, string note, params string[] codeKeys) => model.Entity("Account", account =>
    {
        account.Property<Guid>("id");
        account.Property<string>("code").IsRequired().HasMaxLength(100);
        account.Property<string>(note).HasMaxLength(100);
        account.HasKey("id");
        account.HasIndex(codeKeys).IsUnique().HasDatabaseName(CodeIndex);
        account.ToTable(Accounts);
    });
}

internal sealed class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        LedgerPlugin.MapAccounts(modelBuilder, "remark", "code", "remark");
        NotesPlugin.MapIds(modelBuilder, LedgerPlugin.Entries);
        NotesPlugin.MapIds(modelBuilder, LedgerPlugin.Audits);
    }
}

[DbContext(typeof(LedgerDbContext))]
[Migration(LedgerPlugin.InitialId)]
internal sealed class InitialLedger : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        LedgerPlugin.MapAccounts(modelBuilder, "note", "code");
        NotesPlugin.MapIds(modelBuilder, LedgerPlugin.Drafts);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: LedgerPlugin.Accounts,
            columns: columns => new
            {
                id = columns.Column<Guid>(nullable: false),
                code = columns.Column<string>(maxLength: 100, nullable: false),
                note = columns.Column<string>(maxLength: 100, nullable: true),
            },
            constraints: constraints => constraints.PrimaryKey($"PK_{LedgerPlugin.Accounts}", account => account.id));
        migrationBuilder.CreateIndex(LedgerPlugin.CodeIndex, LedgerPlugin.Accounts, "code", unique: true);
        CreateIds(migrationBuilder, LedgerPlugin.Drafts);
    }
}

[DbContext(typeof(LedgerDbContext))]
[Migration(LedgerPlugin.AddEntriesId)]
internal sealed class AddEntries : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        LedgerPlugin.MapAccounts(modelBuilder, "note", "code");
        NotesPlugin.MapIds(modelBuilder, LedgerPlugin.Drafts);
        NotesPlugin.MapIds(modelBuilder, LedgerPlugin.Entries);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => CreateIds(migrationBuilder, LedgerPlugin.Entries);
}

[DbContext(typeof(LedgerDbContext))]
[Migration(LedgerPlugin.ReshapeId)]
internal sealed class Reshape : NotesMigration
{
    private static readonly string[] CodeAndRemark = ["code", "remark"];

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        LedgerPlugin.MapAccounts(modelBuilder, "remark", "code", "remark");
        NotesPlugin.MapIds(modelBuilder, LedgerPlugin.Entries);
        NotesPlugin.MapIds(modelBuilder, LedgerPlugin.Audits);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(LedgerPlugin.Drafts);
        migrationBuilder.DropIndex(LedgerPlugin.CodeIndex, LedgerPlugin.Accounts);
        migrationBuilder.RenameColumn("note", LedgerPlugin.Accounts, "remark");
        migrationBuilder.CreateIndex(LedgerPlugin.CodeIndex, LedgerPlugin.Accounts, CodeAndRemark, unique: true);
        CreateIds(migrationBuilder, LedgerPlugin.Audits);
    }
}
