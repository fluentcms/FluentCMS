using FluentCMS.Admin.Plugins;
using FluentCMS.Plugins.Workflows.Admin;
using Microsoft.Extensions.DependencyInjection;

[assembly: FluentCmsAdminPlugin(typeof(WorkflowsAdminPlugin))]

namespace FluentCMS.Plugins.Workflows.Admin;

[FluentCmsAdminPlugin("workflows", Version = "1.0.0", AdminRange = "[1.0.0,2.0.0)")]
public sealed class WorkflowsAdminPlugin : IAdminPlugin
{
    public void Configure(IAdminPluginBuilder admin)
    {
        ArgumentNullException.ThrowIfNull(admin);
        admin.Services.AddScoped<WorkflowsOfSite>();
        admin.Services.AddScoped<WindowInterop>();
    }
}
