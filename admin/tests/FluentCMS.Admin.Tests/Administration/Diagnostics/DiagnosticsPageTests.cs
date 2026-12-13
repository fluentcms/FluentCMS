using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Administration.Diagnostics;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Diagnostics;

// The tiles of the diagnostics page: the tone of each value follows the state its text says.
public sealed class DiagnosticsPageTests : AdminTestContext
{
    public DiagnosticsPageTests()
    {
        UseNeutralResources();
        Management.Grant(MainSite, ["schema.read"]);
        Management.Access[MainSite]["instancePermissions"] = new JsonArray("system.read");
    }

    [Theory]
    [InlineData(false, "good", "good", "good", "good")]
    [InlineData(true, "bad", "warning", "warning", "bad")]
    public void TheValueOfEachTileHasTheToneOfItsState(bool problems, string health, string migrations, string schema, string insecure)
    {
        Management.Respond = (request, path, _) => path switch
        {
            "system/health" => Json(new JsonObject { ["status"] = problems ? "Unhealthy" : "Healthy", ["totalDurationMs"] = 12.5, ["checks"] = new JsonArray() }),
            "system/diagnostics" => Json(new JsonObject
            {
                ["startedAt"] = "2026-11-22T10:00:00+00:00",
                ["environment"] = "Production",
                ["version"] = "1.0.0",
                ["failure"] = null,
                ["dataProvider"] = new JsonObject { ["provider"] = "PostgreSQL", ["providerVersion"] = "17", ["migrateOnStartup"] = true, ["schemaSync"] = "apply" },
                ["assemblies"] = new JsonArray(),
                ["plugins"] = new JsonArray(),
                ["providerSlots"] = new JsonArray(),
                ["pendingMigrations"] = problems ? new JsonArray(new JsonObject { ["stream"] = "core", ["id"] = "0042" }) : new JsonArray(),
                ["schema"] = new JsonObject { ["hash"] = "a", ["appliedHash"] = problems ? "b" : "a", ["drifted"] = problems },
                ["insecureDefaults"] = problems ? new JsonArray(new JsonObject { ["id"] = "cors", ["message"] = "Any origin." }) : new JsonArray(),
            }),
            _ => null,
        };

        var app = Load("system/diagnostics");

        app.WaitForAssertion(() => app.FindAll("main .fl-stat-tile").Count.ShouldBe(4));
        app.FindAll("main .fl-stat-tile__value").Select(value => value.ClassList.Single(name => name.StartsWith("fl-stat-tile__value--", StringComparison.Ordinal)))
            .ShouldBe([.. new[] { health, migrations, schema, insecure }.Select(tone => $"fl-stat-tile__value--{tone}")]);
    }

    private IRenderedComponent<AdminApp> Load(string route)
    {
        Services.AddScoped<IAdminAssemblyLoader>(_ => new AdministrationLoader());
        Start();
        Services.GetRequiredService<NavigationManager>().NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
        app.Settle();
        return app;
    }

    private sealed class AdministrationLoader : IAdminAssemblyLoader
    {
        public async Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return assemblyName == AdministrationAreas.AssemblyName ? typeof(DiagnosticsResources).Assembly
                : throw new InvalidOperationException($"{assemblyName} is not an assembly these tests load.");
        }
    }
}
