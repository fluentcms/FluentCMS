using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream whose second migration makes a column required, for which SQLite rebuilds the table.
internal sealed class RebuildPlugin : IPluginMigrations
{
    public const string PluginName = "rebuild";
    public const string Rows = "cms_rebuild_row";
    public const string TitleIndex = "ux_cms_rebuild_row_title";
    public const string InitialId = "20261113000000_InitialRebuild";
    public const string RequireTitleId = "20261114000000_RequireTitle";

    public string Name => PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<RebuildDbContext>(options => database.UseDriver(options, typeof(RebuildDbContext).Assembly, "cms_rebuild__migrations"));
        services.AddSingleton<IPluginMigrations, RebuildPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<RebuildDbContext>();

    public static void MapRows(ModelBuilder model, bool required) => model.Entity("RebuildRow", row =>
    {
        row.Property<Guid>("id");
        row.Property<string>("title").IsRequired(required).HasMaxLength(100);
        row.HasKey("id");
        row.HasIndex("title").IsUnique().HasDatabaseName(TitleIndex);
        row.ToTable(Rows);
    });
}

internal sealed class RebuildDbContext(DbContextOptions<RebuildDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => RebuildPlugin.MapRows(modelBuilder, required: true);
}

[DbContext(typeof(RebuildDbContext))]
[Migration(RebuildPlugin.InitialId)]
internal class InitialRebuild : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        RebuildPlugin.MapRows(modelBuilder, required: false);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: RebuildPlugin.Rows,
            columns: columns => new { id = columns.Column<Guid>(nullable: false), title = columns.Column<string>(maxLength: 100, nullable: true) },
            constraints: constraints => constraints.PrimaryKey($"PK_{RebuildPlugin.Rows}", row => row.id));
        migrationBuilder.CreateIndex(RebuildPlugin.TitleIndex, RebuildPlugin.Rows, "title", unique: true);
    }
}

[DbContext(typeof(RebuildDbContext))]
[Migration(RebuildPlugin.RequireTitleId)]
internal sealed class RequireTitle : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        RebuildPlugin.MapRows(modelBuilder, required: true);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AlterColumn<string>(
        name: "title", table: RebuildPlugin.Rows, maxLength: 100, nullable: false, defaultValue: "", oldClrType: typeof(string), oldMaxLength: 100, oldNullable: true);
}

// The same stream as an earlier version of the plugin has it, without RequireTitle.
internal sealed class EarlierRebuildPlugin : IPluginMigrations
{
    public string Name => RebuildPlugin.PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<EarlierRebuildDbContext>(options => database.UseDriver(options, typeof(EarlierRebuildDbContext).Assembly, "cms_rebuild__migrations"));
        services.AddSingleton<IPluginMigrations, EarlierRebuildPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<EarlierRebuildDbContext>();
}

internal sealed class EarlierRebuildDbContext(DbContextOptions<EarlierRebuildDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => RebuildPlugin.MapRows(modelBuilder, required: false);
}

[DbContext(typeof(EarlierRebuildDbContext))]
[Migration(RebuildPlugin.InitialId)]
internal sealed class EarlierInitialRebuild : InitialRebuild;
