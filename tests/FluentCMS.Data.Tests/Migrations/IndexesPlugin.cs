using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream with indexes that are not unique: Initial makes three, Rename renames the first with its table and its column,
// so that on the servers the script of the stream makes it only under the old names, and Tidy drops the second and renames the third.
internal sealed class IndexesPlugin : IPluginMigrations
{
    public const string PluginName = "indexes";
    public const string Items = "cms_indexes_item";
    public const string Entries = "cms_indexes_entry";
    public const string TitleIndex = "ix_cms_indexes_item_title";
    public const string HeadingIndex = "ix_cms_indexes_entry_heading";
    public const string CodeIndex = "ix_cms_indexes_code";
    public const string NoteIndex = "ix_cms_indexes_note";
    public const string RemarkIndex = "ix_cms_indexes_remark";
    public const string InitialId = "20261113000000_InitialIndexes";
    public const string RenameId = "20261114000000_RenameItems";
    public const string TidyId = "20261115000000_TidyIndexes";

    public string Name => PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<IndexesDbContext>(options => database.UseDriver(options, typeof(IndexesDbContext).Assembly, "cms_indexes__migrations"));
        services.AddSingleton<IPluginMigrations, IndexesPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<IndexesDbContext>();

    public static void Map(ModelBuilder model, string table, string title, params (string Column, string Index)[] indexes) => model.Entity("Indexed", item =>
    {
        item.Property<Guid>("id");
        Array.ForEach([title, "code", "note"], column => item.Property<string>(column).HasMaxLength(100));
        item.HasKey("id");
        Array.ForEach(indexes, index => item.HasIndex(index.Column).HasDatabaseName(index.Index));
        item.ToTable(table);
    });
}

internal sealed class IndexesDbContext(DbContextOptions<IndexesDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        IndexesPlugin.Map(modelBuilder, IndexesPlugin.Entries, "heading", ("heading", IndexesPlugin.HeadingIndex), ("note", IndexesPlugin.RemarkIndex));
}

[DbContext(typeof(IndexesDbContext))]
[Migration(IndexesPlugin.InitialId)]
internal sealed class InitialIndexes : NotesMigration
{
    // Set by one test of BaselineTests, whose tests run one at a time.
    public static bool TargetModelFails { get; set; }

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        if (TargetModelFails)
        {
            throw new InvalidOperationException("The target model cannot be built.");
        }

        NameTheProvider(modelBuilder);
        IndexesPlugin.Map(modelBuilder, IndexesPlugin.Items, "title", ("title", IndexesPlugin.TitleIndex), ("code", IndexesPlugin.CodeIndex), ("note", IndexesPlugin.NoteIndex));
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: IndexesPlugin.Items,
            columns: columns => new
            {
                id = columns.Column<Guid>(nullable: false),
                title = columns.Column<string>(maxLength: 100, nullable: true),
                code = columns.Column<string>(maxLength: 100, nullable: true),
                note = columns.Column<string>(maxLength: 100, nullable: true),
            },
            constraints: constraints => constraints.PrimaryKey($"PK_{IndexesPlugin.Items}", item => item.id));
        migrationBuilder.CreateIndex(IndexesPlugin.TitleIndex, IndexesPlugin.Items, "title");
        migrationBuilder.CreateIndex(IndexesPlugin.CodeIndex, IndexesPlugin.Items, "code");
        migrationBuilder.CreateIndex(IndexesPlugin.NoteIndex, IndexesPlugin.Items, "note");
    }
}

[DbContext(typeof(IndexesDbContext))]
[Migration(IndexesPlugin.RenameId)]
internal sealed class RenameItems : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        IndexesPlugin.Map(modelBuilder, IndexesPlugin.Entries, "heading", ("heading", IndexesPlugin.HeadingIndex), ("code", IndexesPlugin.CodeIndex), ("note", IndexesPlugin.NoteIndex));
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameTable(IndexesPlugin.Items, newName: IndexesPlugin.Entries);
        migrationBuilder.RenameColumn("title", IndexesPlugin.Entries, "heading");
        migrationBuilder.RenameIndex(IndexesPlugin.TitleIndex, IndexesPlugin.HeadingIndex, IndexesPlugin.Entries);
    }
}

[DbContext(typeof(IndexesDbContext))]
[Migration(IndexesPlugin.TidyId)]
internal sealed class TidyIndexes : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        IndexesPlugin.Map(modelBuilder, IndexesPlugin.Entries, "heading", ("heading", IndexesPlugin.HeadingIndex), ("note", IndexesPlugin.RemarkIndex));
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(IndexesPlugin.CodeIndex, IndexesPlugin.Entries);
        migrationBuilder.RenameIndex(IndexesPlugin.NoteIndex, IndexesPlugin.RemarkIndex, IndexesPlugin.Entries);
    }
}
