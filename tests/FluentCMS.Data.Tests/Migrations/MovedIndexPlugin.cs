using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream merged from two branches, in which a unique index keeps its name and changes its table: Initial makes it on the
// first table, and Move drops it there and makes it on the second. AddMovedEntries, with a later id, was scaffolded without Move,
// so its target model still has it on the first. SQL Server lets two tables have an index of one name, so there Initial makes it
// on the third too. AddMovedAudits comes last.
internal sealed class MovedIndexPlugin : IPluginMigrations
{
    public const string PluginName = "moved";
    public const string First = "cms_moved_a";
    public const string Second = "cms_moved_b";
    public const string Third = "cms_moved_c";
    public const string Entries = "cms_moved_entry";
    public const string Audits = "cms_moved_audit";
    public const string CodeIndex = "ux_cms_moved_code";
    public const string InitialId = "20261113000000_InitialMoved";
    public const string MoveId = "20261114000000_MoveIndex";
    public const string AddEntriesId = "20261115000000_AddMovedEntries";
    public const string AddAuditsId = "20261116000000_AddMovedAudits";

    public string Name => PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<MovedIndexDbContext>(options => database.UseDriver(options, typeof(MovedIndexDbContext).Assembly, "cms_moved__migrations"));
        services.AddSingleton<IPluginMigrations, MovedIndexPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<MovedIndexDbContext>();

    public static void Map(ModelBuilder model, string indexed)
    {
        foreach (var table in new[] { First, Second, Third })
        {
            var entity = model.Entity(table);
            entity.Property<Guid>("id");
            entity.Property<string>("code").IsRequired().HasMaxLength(100);
            entity.HasKey("id");
            entity.ToTable(table);
            if (table == indexed || (table == Third && TestProvider.IsSqlServer))
            {
                entity.HasIndex("code").IsUnique().HasDatabaseName(CodeIndex);
            }
        }
    }
}

internal sealed class MovedIndexDbContext(DbContextOptions<MovedIndexDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        MovedIndexPlugin.Map(modelBuilder, MovedIndexPlugin.Second);
        NotesPlugin.MapIds(modelBuilder, MovedIndexPlugin.Entries);
        NotesPlugin.MapIds(modelBuilder, MovedIndexPlugin.Audits);
    }
}

[DbContext(typeof(MovedIndexDbContext))]
[Migration(MovedIndexPlugin.InitialId)]
internal sealed class InitialMoved : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        MovedIndexPlugin.Map(modelBuilder, MovedIndexPlugin.First);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var table in new[] { MovedIndexPlugin.First, MovedIndexPlugin.Second, MovedIndexPlugin.Third })
        {
            migrationBuilder.CreateTable(
                name: table,
                columns: columns => new { id = columns.Column<Guid>(nullable: false), code = columns.Column<string>(maxLength: 100, nullable: false) },
                constraints: constraints => constraints.PrimaryKey($"PK_{table}", row => row.id));
        }

        migrationBuilder.CreateIndex(MovedIndexPlugin.CodeIndex, MovedIndexPlugin.First, "code", unique: true);
        if (TestProvider.IsSqlServer)
        {
            migrationBuilder.CreateIndex(MovedIndexPlugin.CodeIndex, MovedIndexPlugin.Third, "code", unique: true);
        }
    }
}

[DbContext(typeof(MovedIndexDbContext))]
[Migration(MovedIndexPlugin.MoveId)]
internal sealed class MoveIndex : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        MovedIndexPlugin.Map(modelBuilder, MovedIndexPlugin.Second);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(MovedIndexPlugin.CodeIndex, MovedIndexPlugin.First);
        migrationBuilder.CreateIndex(MovedIndexPlugin.CodeIndex, MovedIndexPlugin.Second, "code", unique: true);
    }
}

[DbContext(typeof(MovedIndexDbContext))]
[Migration(MovedIndexPlugin.AddEntriesId)]
internal sealed class AddMovedEntries : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        MovedIndexPlugin.Map(modelBuilder, MovedIndexPlugin.First);
        NotesPlugin.MapIds(modelBuilder, MovedIndexPlugin.Entries);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => CreateIds(migrationBuilder, MovedIndexPlugin.Entries);
}

[DbContext(typeof(MovedIndexDbContext))]
[Migration(MovedIndexPlugin.AddAuditsId)]
internal sealed class AddMovedAudits : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        MovedIndexPlugin.Map(modelBuilder, MovedIndexPlugin.Second);
        NotesPlugin.MapIds(modelBuilder, MovedIndexPlugin.Entries);
        NotesPlugin.MapIds(modelBuilder, MovedIndexPlugin.Audits);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => CreateIds(migrationBuilder, MovedIndexPlugin.Audits);
}
