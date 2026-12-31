using FluentCMS.Admin.Plugins;
using FluentCMS.Plugins.ContentTypes.Admin;
using Microsoft.Extensions.DependencyInjection;

[assembly: FluentCmsAdminPlugin(typeof(ContentTypesAdminPlugin))]

namespace FluentCMS.Plugins.ContentTypes.Admin;

[FluentCmsAdminPlugin("types", Version = "1.0.0", AdminRange = "[1.0.0,2.0.0)")]
public sealed class ContentTypesAdminPlugin : IAdminPlugin
{
    public void Configure(IAdminPluginBuilder admin)
    {
        ArgumentNullException.ThrowIfNull(admin);
        admin.Services.AddScoped<TypesInterop>();
    }
}
