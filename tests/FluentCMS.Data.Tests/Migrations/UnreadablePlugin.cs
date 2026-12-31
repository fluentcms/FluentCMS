using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream whose second migration fails before it gives its operations, as one that reads its SQL from a file that was
// not deployed does.
internal sealed class UnreadablePlugin : IPluginMigrations
{
    public const string PluginName = "unreadable";
    public const string Rows = "cms_unreadable_row";
    public const string InitialId = "20261113000000_InitialUnreadable";
    public const string FromFileId = "20261114000000_FromFile";

    public string Name => PluginName;

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<UnreadableDbContext>(options => database.UseDriver(options, typeof(UnreadableDbContext).Assembly, "cms_unreadable__migrations"));
        services.AddSingleton<IPluginMigrations, UnreadablePlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<UnreadableDbContext>();
}

internal sealed class UnreadableDbContext(DbContextOptions<UnreadableDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => NotesPlugin.MapIds(modelBuilder, UnreadablePlugin.Rows);
}

[DbContext(typeof(UnreadableDbContext))]
[Migration(UnreadablePlugin.InitialId)]
internal sealed class InitialUnreadable : NotesMigration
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
        NotesPlugin.MapIds(modelBuilder, UnreadablePlugin.Rows);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => CreateIds(migrationBuilder, UnreadablePlugin.Rows);
}

[DbContext(typeof(UnreadableDbContext))]
[Migration(UnreadablePlugin.FromFileId)]
internal sealed class FromFile : NotesMigration
{
    protected override void Up(MigrationBuilder migrationBuilder) => throw new FileNotFoundException("The SQL of the migration is not there.");
}
