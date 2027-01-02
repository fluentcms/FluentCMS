using FluentCMS.Activity;
using FluentCMS.Events;
using FluentCMS.Plugins;
using FluentCMS.Plugins.MultiSite;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

[assembly: FluentCmsPlugin(typeof(MultiSitePlugin))]

namespace FluentCMS.Plugins.MultiSite;

[FluentCmsPlugin("multi-site", SdkRange = "[1.5.0,2.0.0)")]
public sealed class MultiSitePlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);

        plugin.Services.AddSingleton<SiteHostMap>();
        plugin.Services.AddSingleton<ISiteHostResolver>(services => services.GetRequiredService<SiteHostMap>());
        plugin.Services.AddScoped<SiteHostService>();
        plugin.Services.AddScoped<SiteHostCommit>();
        plugin.Services.ConfigureDbContext<PluginDbContext<MultiSitePlugin>>((services, options) => options.AddInterceptors(services.GetRequiredService<SiteHostCommit>()));

        plugin
            .AddModel<MultiSiteModel>()
            .AddMigrations(typeof(MultiSitePlugin).Assembly)
            .AddOutboxHandler<SiteDeletedEvent, DeletedSiteHosts>("multi-site.cleanup.site.deleted")
            .AddActivity<SiteHostChanged>("site.host-changed", changed => new ActivityEntry(changed.Action)
            {
                TargetType = "site",
                TargetId = changed.SiteId.ToString("D"),
                TargetLabel = changed.Slug,
                Details = new Dictionary<string, string?> { ["hostname"] = changed.Hostname },
            })
            .AddErrorCode(MultiSiteErrorCodes.InvalidHostName, 422, "Invalid host name")
            .AddErrorCode(MultiSiteErrorCodes.WildcardHostName, 422, "Wildcard host name")
            .AddErrorCode(MultiSiteErrorCodes.HostNameWithPort, 422, "Host name with a port")
            .AddErrorCode(MultiSiteErrorCodes.HostNameTaken, 409, "Host name taken")
            .AddErrorCode(MultiSiteErrorCodes.HostNotFound, 404, "Host name not found")
            .AddErrorCode(MultiSiteErrorCodes.PrimaryHostNeeded, 409, "Primary host needed")
            .AddErrorCode(MultiSiteErrorCodes.HostNamesBusy, 503, "Host names busy");
    }

    public void Configure(IPluginAppBuilder app) => app.MapManagement("/sites").MapMultiSiteEndpoints();
}
