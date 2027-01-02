using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream with a context of its own, for the small streams below.
internal sealed class SchemaStream(string name, Type context) : IPluginMigrations
{
    public string Name => name;

    public static void Add<TContext>(IServiceCollection services, TestDatabase database, string name)
        where TContext : DbContext
    {
        services.AddDbContext<TContext>(options => database.UseDriver(options, typeof(TContext).Assembly, $"cms_{name}__migrations"));
        services.AddSingleton<IPluginMigrations>(new SchemaStream(name, typeof(TContext)));
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => (DbContext)scopedServices.GetRequiredService(context);
}

// A plugin that sets the schema of its whole model to the one that the connection has anyway.
[FluentCmsPlugin("level", SdkRange = "[1.0.0,2.0.0)")]
public sealed class LevelPlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<LevelModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class LevelModel : IPluginModelContributor
{
    public const string Rows = "cms_level_row";

    public static string Schema => TestProvider.IsSqlServer ? "DBO" : "public";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        NotesPlugin.MapIds(modelBuilder, Rows);
    }
}

internal sealed class LevelDbContext(DbContextOptions<LevelDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => new LevelModel().Configure(modelBuilder);
}

[DbContext(typeof(LevelDbContext))]
[Migration("20261113000000_InitialLevel")]
internal sealed class InitialLevel : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        new LevelModel().Configure(modelBuilder);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(LevelModel.Schema);
        migrationBuilder.CreateTable(
            name: LevelModel.Rows,
            schema: LevelModel.Schema,
            columns: columns => new { id = columns.Column<Guid>(nullable: false) },
            constraints: constraints => constraints.PrimaryKey($"PK_{LevelModel.Rows}", row => row.id));
    }
}

// A table in a schema whose name has 64 bytes in UTF-8 and 62 characters, so that PostgreSQL cuts the last character whole.
internal sealed class LongDbContext(DbContextOptions<LongDbContext> options) : DbContext(options)
{
    public const string InitialId = "20261113000000_InitialLong";
    public const string Rows = "cms_long_row";

    public static readonly string KeptByPostgreSql = new string('s', 60) + "\u00e9";
    public static readonly string Schema = KeptByPostgreSql + "\u00e9";

    public static void Map(ModelBuilder model)
    {
        NotesPlugin.MapIds(model, Rows);
        model.Entity(Rows).ToTable(Rows, Schema);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Map(modelBuilder);
}

[DbContext(typeof(LongDbContext))]
[Migration(LongDbContext.InitialId)]
internal sealed class InitialLong : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        LongDbContext.Map(modelBuilder);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(LongDbContext.Schema);
        migrationBuilder.CreateTable(
            name: LongDbContext.Rows,
            schema: LongDbContext.Schema,
            columns: columns => new { id = columns.Column<Guid>(nullable: false) },
            constraints: constraints => constraints.PrimaryKey($"PK_{LongDbContext.Rows}", row => row.id));
    }
}

// A table that Initial makes in the current schema and Move takes to another.
internal sealed class MovedDbContext(DbContextOptions<MovedDbContext> options) : DbContext(options)
{
    public const string InitialId = "20261113000000_InitialMoved";
    public const string MoveId = "20261114000000_MoveRows";
    public const string Rows = "cms_moved_row";

    public static void Map(ModelBuilder model, string? schema)
    {
        NotesPlugin.MapIds(model, Rows);
        model.Entity(Rows).ToTable(Rows, schema);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Map(modelBuilder, ApartPlugin.Schema);
}

[DbContext(typeof(MovedDbContext))]
[Migration(MovedDbContext.InitialId)]
internal sealed class InitialMovedRows : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        MovedDbContext.Map(modelBuilder, null);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => CreateIds(migrationBuilder, MovedDbContext.Rows);
}

[DbContext(typeof(MovedDbContext))]
[Migration(MovedDbContext.MoveId)]
internal sealed class MoveRows : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        MovedDbContext.Map(modelBuilder, ApartPlugin.Schema);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(ApartPlugin.Schema);
        migrationBuilder.RenameTable(MovedDbContext.Rows, newName: MovedDbContext.Rows, newSchema: ApartPlugin.Schema);
    }
}

// Two tables of one name in two schemas, each with an index of one name, as PostgreSQL allows. Drop takes the index of the
// other schema, without naming its table.
internal sealed class TwinDbContext(DbContextOptions<TwinDbContext> options) : DbContext(options)
{
    public const string InitialId = "20261113000000_InitialTwin";
    public const string DropId = "20261114000000_DropTheOther";
    public const string Rows = "cms_twin_row";
    public const string CodeIndex = "ix_cms_twin_row_code";

    public static void Map(ModelBuilder model, bool indexOfTheOther)
    {
        foreach (var schema in new[] { null, ApartPlugin.Schema })
        {
            model.Entity($"Twin{schema}", row =>
            {
                row.Property<Guid>("id");
                row.Property<string>("code").HasMaxLength(100);
                row.HasKey("id");
                if (schema is null || indexOfTheOther)
                {
                    row.HasIndex("code").HasDatabaseName(CodeIndex);
                }

                row.ToTable(Rows, schema);
            });
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Map(modelBuilder, indexOfTheOther: false);
}

[DbContext(typeof(TwinDbContext))]
[Migration(TwinDbContext.InitialId)]
internal sealed class InitialTwin : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        TwinDbContext.Map(modelBuilder, indexOfTheOther: true);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(ApartPlugin.Schema);
        foreach (var schema in new[] { null, ApartPlugin.Schema })
        {
            migrationBuilder.CreateTable(
                name: TwinDbContext.Rows,
                schema: schema,
                columns: columns => new { id = columns.Column<Guid>(nullable: false), code = columns.Column<string>(maxLength: 100, nullable: true) },
                constraints: constraints => constraints.PrimaryKey($"PK_{TwinDbContext.Rows}", row => row.id));
            migrationBuilder.CreateIndex(TwinDbContext.CodeIndex, TwinDbContext.Rows, "code", schema);
        }
    }
}

[DbContext(typeof(TwinDbContext))]
[Migration(TwinDbContext.DropId)]
internal sealed class DropTheOther : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        TwinDbContext.Map(modelBuilder, indexOfTheOther: false);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropIndex(TwinDbContext.CodeIndex, schema: ApartPlugin.Schema);
}
