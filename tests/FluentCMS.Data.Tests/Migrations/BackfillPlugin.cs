using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream whose second migration fills a column of the first in SQL, and makes the kinds again where they are gone.
internal sealed class BackfillPlugin : IPluginMigrations
{
    public const string PluginName = "backfill";
    public const string Roles = "cms_backfill_role";
    public const string Kind = "kind";
    public const string Kinds = "cms_backfill_kind";
    public const string Notes = "cms_backfill_note";
    public const string InitialId = "20261113000000_InitialBackfill";
    public const string FillKindId = "20261114000000_FillKind";

    public string Name => PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<BackfillDbContext>(options => database.UseDriver(options, typeof(BackfillDbContext).Assembly, "cms_backfill__migrations"));
        services.AddSingleton<IPluginMigrations, BackfillPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<BackfillDbContext>();

    public static void Map(ModelBuilder model)
    {
        model.Entity("BackfillRole", role =>
        {
            role.Property<Guid>("id");
            role.Property<string>(Kind).HasMaxLength(100);
            role.HasKey("id");
            role.ToTable(Roles);
        });
        NotesPlugin.MapIds(model, Kinds);
        NotesPlugin.MapIds(model, Notes);
    }
}

internal sealed class BackfillDbContext(DbContextOptions<BackfillDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => BackfillPlugin.Map(modelBuilder);
}

[DbContext(typeof(BackfillDbContext))]
[Migration(BackfillPlugin.InitialId)]
internal sealed class InitialBackfill : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        BackfillPlugin.Map(modelBuilder);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: BackfillPlugin.Roles,
            columns: columns => new { id = columns.Column<Guid>(nullable: false), kind = columns.Column<string>(maxLength: 100, nullable: true) },
            constraints: constraints => constraints.PrimaryKey($"PK_{BackfillPlugin.Roles}", role => role.id));
        CreateIds(migrationBuilder, BackfillPlugin.Kinds);
        CreateIds(migrationBuilder, BackfillPlugin.Notes);
    }
}

[DbContext(typeof(BackfillDbContext))]
[Migration(BackfillPlugin.FillKindId)]
internal sealed class FillKind : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        BackfillPlugin.Map(modelBuilder);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql($"UPDATE {BackfillPlugin.Roles} SET {BackfillPlugin.Kind} = 'member' WHERE {BackfillPlugin.Kind} IS NULL;");
        migrationBuilder.Sql(TestProvider.IsSqlServer
            ? $"IF OBJECT_ID(N'{BackfillPlugin.Kinds}') IS NULL CREATE TABLE {BackfillPlugin.Kinds} (id uniqueidentifier NOT NULL PRIMARY KEY);"
            : $"CREATE TABLE IF NOT EXISTS {BackfillPlugin.Kinds} (id {(TestProvider.IsPostgreSql ? "uuid" : "TEXT")} NOT NULL PRIMARY KEY);");
    }
}
