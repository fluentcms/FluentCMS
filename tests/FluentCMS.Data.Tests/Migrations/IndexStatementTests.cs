using FluentCMS.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Migrations;

// The statement that a message gives for a missing index (#4373), for the servers too, since no database is opened. What a server
// makes of it is tested in BaselineTests.
public sealed class IndexStatementTests
{
    private const string Sqlite = "sqlite";
    private const string PostgreSql = "postgresql";
    private const string SqlServer = "sqlserver";

    [Theory]
    [InlineData(Sqlite, null, "CREATE INDEX \"ix_filtered\" ON \"items\" (\"code\") WHERE note IS NOT NULL;")]
    [InlineData(PostgreSql, null, "CREATE INDEX ix_filtered ON items (code) WHERE note IS NOT NULL;")]
    [InlineData(SqlServer, null, "CREATE INDEX [ix_filtered] ON [items] ([code]) WHERE note IS NOT NULL;")]
    [InlineData(PostgreSql, "other", "CREATE INDEX ix_filtered ON other.items (code) WHERE note IS NOT NULL;")]
    [InlineData(SqlServer, "other", "CREATE INDEX [ix_filtered] ON [other].[items] ([code]) WHERE note IS NOT NULL;")]
    public void TheStatementHasTheFilterAndTheSchemaThatTheModelNames(string provider, string? schema, string statement) =>
        StatementOf(provider, schema, "ix_filtered").ShouldBe(statement);

    [Theory]
    [InlineData(PostgreSql, "CREATE INDEX ix_covering ON items (code) INCLUDE (note);")]
    [InlineData(SqlServer, "CREATE INDEX [ix_covering] ON [items] ([code]) INCLUDE ([note]);")]
    public void TheStatementHasTheIncludedColumns(string provider, string statement) =>
        StatementOf(provider, null, "ix_covering").ShouldBe(statement);

    private static readonly TableNames Tables = new(true, "current");

    private static string StatementOf(string provider, string? schema, string index)
    {
        using var context = new ItemsContext(provider, schema);
        return MigrationRunner.CreateStatementOf(context, context.GetService<IDesignTimeModel>().Model, Tables, new SchemaPart(NamedObject.Index, Tables.Of(schema, "items"), index));
    }

    private sealed class ItemsContext(string provider, string? schema) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            _ = provider switch
            {
                PostgreSql => optionsBuilder.UseNpgsql("Host=localhost;Database=never_opened"),
                SqlServer => optionsBuilder.UseSqlServer("Server=localhost;Database=never_opened"),
                _ => optionsBuilder.UseSqlite("Data Source=:memory:"),
            };

            // EF fails a process that has made twenty service providers of its own, which the tests beside this one come near to. One
            // that is not kept also has no model of another schema.
            optionsBuilder.EnableServiceProviderCaching(false).ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity("Item", item =>
        {
            item.Property<Guid>("id");
            item.Property<string>("code").HasMaxLength(100);
            item.Property<string>("note").HasMaxLength(100);
            item.HasKey("id");
            item.HasIndex(["code"], "filtered").HasDatabaseName("ix_filtered").HasFilter("note IS NOT NULL");
            ShapedIndexPlugin.Include(item.HasIndex(["code"], "covering").HasDatabaseName("ix_covering"), provider == PostgreSql, provider == SqlServer, "note");
            item.ToTable("items", schema);
        });
    }
}
