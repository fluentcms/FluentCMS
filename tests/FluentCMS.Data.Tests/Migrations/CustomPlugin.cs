using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream whose second migration holds an operation of its own, which no test applies, since it has no SQL generator.
internal sealed class CustomPlugin : IPluginMigrations
{
    public const string PluginName = "custom";
    public const string Rows = "cms_custom_row";
    public const string InitialId = "20261113000000_InitialCustom";
    public const string CustomId = "20261114000000_Custom";

    public string Name => PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<CustomDbContext>(options => database.UseDriver(options, typeof(CustomDbContext).Assembly, "cms_custom__migrations"));
        services.AddSingleton<IPluginMigrations, CustomPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<CustomDbContext>();
}

internal sealed class CustomOperation : MigrationOperation;

internal sealed class CustomDbContext(DbContextOptions<CustomDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => NotesPlugin.MapIds(modelBuilder, CustomPlugin.Rows);
}

[DbContext(typeof(CustomDbContext))]
[Migration(CustomPlugin.InitialId)]
internal sealed class InitialCustom : NotesMigration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        NotesPlugin.MapIds(modelBuilder, CustomPlugin.Rows);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => CreateIds(migrationBuilder, CustomPlugin.Rows);
}

[DbContext(typeof(CustomDbContext))]
[Migration(CustomPlugin.CustomId)]
internal sealed class Custom : NotesMigration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Operations.Add(new CustomOperation());
}
