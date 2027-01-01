using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin with a table in the connection's own schema and one in another (#4381). On the servers the other schema also has a
// table of the first one's name, with a column of its own. SQLite has no schemas, so there the two would be one table. Initial
// makes the tables, AddNote adds a column and its index, and Tidy drops an index that is not unique. The stream has a context of its
// own, as the other streams of these tests have.
[FluentCmsPlugin("apart", SdkRange = "[1.0.0,2.0.0)")]
public sealed class ApartPlugin : IPlugin
{
    public const string PluginName = "apart";
    public const string HistoryTable = "cms_apart__migrations";
    public const string Schema = "other";
    public const string Items = "cms_apart_item";
    public const string Entries = "cms_apart_entry";
    public const string CodeIndex = "ux_cms_apart_entry_code";
    public const string TitleIndex = "ix_cms_apart_entry_title";
    public const string NoteIndex = "ix_cms_apart_entry_note";
    public const string InitialId = "20261113000000_InitialApart";
    public const string AddNoteId = "20261114000000_AddNoteToEntries";
    public const string TidyId = "20261115000000_TidyEntries";

    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<ApartModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }

    public static void Map(ModelBuilder model, bool note, bool titleIndex)
    {
        MapItem(model, "ApartItem", "code", null);
        if (!TestProvider.IsSqlite)
        {
            MapItem(model, "ApartItemOfTheOther", "size", Schema);
        }

        model.Entity("ApartEntry", entry =>
        {
            entry.Property<Guid>("id");
            entry.Property<string>("code").HasMaxLength(100);
            entry.Property<string>("title").HasMaxLength(100);
            entry.HasKey("id");
            entry.HasIndex("code").IsUnique().HasDatabaseName(CodeIndex);
            if (titleIndex)
            {
                entry.HasIndex("title").HasDatabaseName(TitleIndex);
            }

            if (note)
            {
                entry.Property<string>("note").HasMaxLength(100);
                entry.HasIndex("note").HasDatabaseName(NoteIndex);
            }

            entry.ToTable(Entries, Schema);
        });
    }

    private static void MapItem(ModelBuilder model, string name, string column, string? schema) => model.Entity(name, item =>
    {
        item.Property<Guid>("id");
        item.Property<string>(column).HasMaxLength(100);
        item.HasKey("id");
        item.ToTable(Items, schema);
    });
}

public sealed class ApartModel : IPluginModelContributor
{
    public void Configure(ModelBuilder modelBuilder) => ApartPlugin.Map(modelBuilder, note: true, titleIndex: false);
}

internal sealed class ApartStream : IPluginMigrations
{
    public string Name => ApartPlugin.PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<ApartDbContext>(options => database.UseDriver(options, typeof(ApartDbContext).Assembly, ApartPlugin.HistoryTable));
        services.AddSingleton<IPluginMigrations, ApartStream>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<ApartDbContext>();
}

internal sealed class ApartDbContext(DbContextOptions<ApartDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => new ApartModel().Configure(modelBuilder);
}

[DbContext(typeof(ApartDbContext))]
[Migration(ApartPlugin.InitialId)]
internal sealed class InitialApart : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        ApartPlugin.Map(modelBuilder, note: false, titleIndex: true);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(ApartPlugin.Schema);
        migrationBuilder.CreateTable(
            name: ApartPlugin.Items,
            columns: columns => new { id = columns.Column<Guid>(nullable: false), code = columns.Column<string>(maxLength: 100, nullable: true) },
            constraints: constraints => constraints.PrimaryKey($"PK_{ApartPlugin.Items}", item => item.id));
        if (!TestProvider.IsSqlite)
        {
            migrationBuilder.CreateTable(
                name: ApartPlugin.Items,
                schema: ApartPlugin.Schema,
                columns: columns => new { id = columns.Column<Guid>(nullable: false), size = columns.Column<string>(maxLength: 100, nullable: true) },
                constraints: constraints => constraints.PrimaryKey($"PK_{ApartPlugin.Items}", item => item.id));
        }

        migrationBuilder.CreateTable(
            name: ApartPlugin.Entries,
            schema: ApartPlugin.Schema,
            columns: columns => new
            {
                id = columns.Column<Guid>(nullable: false),
                code = columns.Column<string>(maxLength: 100, nullable: true),
                title = columns.Column<string>(maxLength: 100, nullable: true),
            },
            constraints: constraints => constraints.PrimaryKey($"PK_{ApartPlugin.Entries}", entry => entry.id));
        migrationBuilder.CreateIndex(ApartPlugin.CodeIndex, ApartPlugin.Entries, "code", ApartPlugin.Schema, unique: true);
        migrationBuilder.CreateIndex(ApartPlugin.TitleIndex, ApartPlugin.Entries, "title", ApartPlugin.Schema);
    }
}

[DbContext(typeof(ApartDbContext))]
[Migration(ApartPlugin.AddNoteId)]
internal sealed class AddNoteToEntries : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        ApartPlugin.Map(modelBuilder, note: true, titleIndex: true);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("note", ApartPlugin.Entries, maxLength: 100, schema: ApartPlugin.Schema, nullable: true);
        migrationBuilder.CreateIndex(ApartPlugin.NoteIndex, ApartPlugin.Entries, "note", ApartPlugin.Schema);
    }
}

[DbContext(typeof(ApartDbContext))]
[Migration(ApartPlugin.TidyId)]
internal sealed class TidyEntries : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        ApartPlugin.Map(modelBuilder, note: true, titleIndex: false);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropIndex(ApartPlugin.TitleIndex, ApartPlugin.Entries, ApartPlugin.Schema);
}

// A plugin that sets the schema of its whole model, which is a part of the model of CmsDbContext too.
[FluentCmsPlugin("shifted", SdkRange = "[1.0.0,2.0.0)")]
public sealed class ShiftedPlugin : IPlugin
{
    public const string HistoryTable = "cms_shifted__migrations";
    public const string Schema = "other";
    public const string Rows = "cms_shifted_row";
    public const string InitialId = "20261113000000_InitialShifted";

    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<ShiftedModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class ShiftedModel : IPluginModelContributor
{
    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ShiftedPlugin.Schema);
        NotesPlugin.MapIds(modelBuilder, ShiftedPlugin.Rows);
    }
}

internal sealed class ShiftedStream : IPluginMigrations
{
    public string Name => "shifted";

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<ShiftedDbContext>(options => database.UseDriver(options, typeof(ShiftedDbContext).Assembly, ShiftedPlugin.HistoryTable));
        services.AddSingleton<IPluginMigrations, ShiftedStream>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<ShiftedDbContext>();
}

internal sealed class ShiftedDbContext(DbContextOptions<ShiftedDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => new ShiftedModel().Configure(modelBuilder);
}

[DbContext(typeof(ShiftedDbContext))]
[Migration(ShiftedPlugin.InitialId)]
internal sealed class InitialShifted : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        new ShiftedModel().Configure(modelBuilder);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(ShiftedPlugin.Schema);
        migrationBuilder.CreateTable(
            name: ShiftedPlugin.Rows,
            schema: ShiftedPlugin.Schema,
            columns: columns => new { id = columns.Column<Guid>(nullable: false) },
            constraints: constraints => constraints.PrimaryKey($"PK_{ShiftedPlugin.Rows}", row => row.id));
    }
}
