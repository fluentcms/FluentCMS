using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Data.Tests.Migrations;

// A plugin stream with an index that has a filter and, on the servers, one that includes a column.
internal sealed class ShapedIndexPlugin : IPluginMigrations
{
    public const string PluginName = "shaped";
    public const string Rows = "cms_shaped_row";
    public const string FilteredIndex = "ix_cms_shaped_filtered";
    public const string CoveringIndex = "ix_cms_shaped_covering";
    public const string InitialId = "20261213000000_InitialShaped";

    public string Name => PluginName;

    public static string[] Indexes => TestProvider.IsSqlite ? [FilteredIndex] : [FilteredIndex, CoveringIndex];

    public static string Filter => $"{TestProvider.Quote("note")} IS NOT NULL";

    public static void Add(IServiceCollection services, TestDatabase database)
    {
        services.AddDbContext<ShapedIndexDbContext>(options => database.UseDriver(options, typeof(ShapedIndexDbContext).Assembly, "cms_shaped__migrations"));
        services.AddSingleton<IPluginMigrations, ShapedIndexPlugin>();
    }

    public DbContext ResolveContext(IServiceProvider scopedServices) => scopedServices.GetRequiredService<ShapedIndexDbContext>();

    public static void Map(ModelBuilder model) => model.Entity("ShapedRow", row =>
    {
        row.Property<Guid>("id");
        row.Property<string>("code").HasMaxLength(100);
        row.Property<string>("note").HasMaxLength(100);
        row.HasKey("id");
        row.HasIndex(["code"], "filtered").HasDatabaseName(FilteredIndex).HasFilter(Filter);
        if (!TestProvider.IsSqlite)
        {
            Include(row.HasIndex(["code"], "covering").HasDatabaseName(CoveringIndex), TestProvider.IsPostgreSql, TestProvider.IsSqlServer, "note");
        }

        row.ToTable(Rows);
    });

    public static void Include(IndexBuilder index, bool postgreSql, bool sqlServer, string column)
    {
        if (postgreSql)
        {
            NpgsqlIndexBuilderExtensions.IncludeProperties(index, column);
        }
        else if (sqlServer)
        {
            SqlServerIndexBuilderExtensions.IncludeProperties(index, column);
        }
    }
}

internal sealed class ShapedIndexDbContext(DbContextOptions<ShapedIndexDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => ShapedIndexPlugin.Map(modelBuilder);
}

[DbContext(typeof(ShapedIndexDbContext))]
[Migration(ShapedIndexPlugin.InitialId)]
internal sealed class InitialShaped : NotesMigration
{
    private static readonly string[] Included = ["note"];

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        NameTheProvider(modelBuilder);
        ShapedIndexPlugin.Map(modelBuilder);
    }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: ShapedIndexPlugin.Rows,
            columns: columns => new
            {
                id = columns.Column<Guid>(nullable: false),
                code = columns.Column<string>(maxLength: 100, nullable: true),
                note = columns.Column<string>(maxLength: 100, nullable: true),
            },
            constraints: constraints => constraints.PrimaryKey($"PK_{ShapedIndexPlugin.Rows}", row => row.id));
        migrationBuilder.CreateIndex(ShapedIndexPlugin.FilteredIndex, ShapedIndexPlugin.Rows, "code", filter: ShapedIndexPlugin.Filter);
        if (!TestProvider.IsSqlite)
        {
            migrationBuilder.CreateIndex(ShapedIndexPlugin.CoveringIndex, ShapedIndexPlugin.Rows, "code")
                .Annotation(TestProvider.IsSqlServer ? "SqlServer:Include" : "Npgsql:IndexInclude", Included);
        }
    }
}
