using FluentCMS.Core.Plugins;
using FluentCMS.Data.PostgreSql;
using FluentCMS.Data.Sqlite;
using FluentCMS.Data.SqlServer;
using Microsoft.EntityFrameworkCore.Design;

namespace FluentCMS.Plugins.Workflows.Tests;

// Used only by `dotnet ef migrations add` for the workflows stream, which never opens these databases. The argument after
// `--` names the set to scaffold into. See docs/plugin-migrations.md.
public sealed class WorkflowsDbContextFactory : IDesignTimeDbContextFactory<PluginDbContext<WorkflowsPlugin>>
{
    public PluginDbContext<WorkflowsPlugin> CreateDbContext(string[] args) =>
        PluginDbContextDesignTime.Create<WorkflowsPlugin>(
            args,
            [
                new SqliteDataProvider("Data Source=:memory:"),
                new PostgreSqlDataProvider("Host=localhost;Database=never_opened"),
                new SqlServerDataProvider("Server=localhost;Database=never_opened"),
            ],
            new WorkflowModel());
}
