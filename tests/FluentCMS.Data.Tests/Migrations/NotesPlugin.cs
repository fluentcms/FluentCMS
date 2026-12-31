using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream in which migrations written by hand, without a target model, alternate with scaffolded ones: Initial makes
// the notes, AddTags (by hand) the tags, UniqueTitle makes the index of the notes unique, and AddLabels (by hand) the labels.
internal sealed class NotesPlugin : IPluginMigrations
{
    public const string PluginName = "notes";
    public const string Notes = "cms_notes_note";
    public const string Tags = "cms_notes_tag";
    public const string Labels = "cms_notes_label";
    public const string TitleIndex = "ix_cms_notes_note_title";
    public const string InitialId = "20261113000000_InitialNotes";
    public const string AddTagsId = "20261114000000_AddTags";
    public const string UniqueTitleId = "20261115000000_UniqueTitle";
    public const string AddLabelsId = "20261116000000_AddLabels";

    public string Name => PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<NotesDbContext>(options => database.UseDriver(options, typeof(NotesDbContext).Assembly, "cms_notes__migrations"));
        services.AddSingleton<IPluginMigrations, NotesPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<NotesDbContext>();

    public static void MapNotes(ModelBuilder model, bool uniqueTitle) => model.Entity("Note", note =>
    {
        note.Property<Guid>("id");
        note.Property<string>("title").IsRequired().HasMaxLength(100);
        note.HasKey("id");
        note.HasIndex("title").IsUnique(uniqueTitle).HasDatabaseName(TitleIndex);
        note.ToTable(Notes);
    });

    public static void MapIds(ModelBuilder model, string table) => model.Entity(table, row =>
    {
        row.Property<Guid>("id");
        row.HasKey("id");
        row.ToTable(table);
    });
}

internal sealed class NotesDbContext(DbContextOptions<NotesDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        NotesPlugin.MapNotes(modelBuilder, uniqueTitle: true);
        NotesPlugin.MapIds(modelBuilder, NotesPlugin.Tags);
        NotesPlugin.MapIds(modelBuilder, NotesPlugin.Labels);
    }
}

internal abstract class NotesMigration : Migration
{
    // What a scaffold for the provider writes on every target model, without which the set counts as one of SQLite.
    protected static void NameTheProvider(ModelBuilder modelBuilder)
    {
        if (TestProvider.IsPostgreSql)
        {
            NpgsqlModelBuilderExtensions.UseIdentityByDefaultColumns(modelBuilder);
        }
        else if (TestProvider.IsSqlServer)
        {
            SqlServerModelBuilderExtensions.UseIdentityColumns(modelBuilder);
        }
    }

    protected static void CreateIds(MigrationBuilder migrationBuilder, string table) =>
        migrationBuilder.CreateTable(
            name: table,
            columns: columns => new { id = columns.Column<Guid>(nullable: false) },
            constraints: constraints => constraints.PrimaryKey($"PK_{table}", row => row.id));
}

[DbContext(typeof(NotesDbContext))]
[Migration(NotesPlugin.InitialId)]
internal sealed class InitialNotes : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        NotesPlugin.MapNotes(modelBuilder, uniqueTitle: false);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: NotesPlugin.Notes,
            columns: columns => new { id = columns.Column<Guid>(nullable: false), title = columns.Column<string>(maxLength: 100, nullable: false) },
            constraints: constraints => constraints.PrimaryKey($"PK_{NotesPlugin.Notes}", note => note.id));
        migrationBuilder.CreateIndex(NotesPlugin.TitleIndex, NotesPlugin.Notes, "title");
    }
}

[DbContext(typeof(NotesDbContext))]
[Migration(NotesPlugin.AddTagsId)]
internal sealed class AddTags : NotesMigration
{
    protected override void Up(MigrationBuilder migrationBuilder) => CreateIds(migrationBuilder, NotesPlugin.Tags);
}

[DbContext(typeof(NotesDbContext))]
[Migration(NotesPlugin.UniqueTitleId)]
internal sealed class UniqueTitle : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        NotesPlugin.MapNotes(modelBuilder, uniqueTitle: true);
        NotesPlugin.MapIds(modelBuilder, NotesPlugin.Tags);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(NotesPlugin.TitleIndex, NotesPlugin.Notes);
        migrationBuilder.CreateIndex(NotesPlugin.TitleIndex, NotesPlugin.Notes, "title", unique: true);
    }
}

[DbContext(typeof(NotesDbContext))]
[Migration(NotesPlugin.AddLabelsId)]
internal sealed class AddLabels : NotesMigration
{
    protected override void Up(MigrationBuilder migrationBuilder) => CreateIds(migrationBuilder, NotesPlugin.Labels);
}
