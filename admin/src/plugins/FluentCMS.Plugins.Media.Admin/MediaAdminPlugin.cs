using FluentCMS.Admin.Plugins;
using FluentCMS.Plugins.Media.Admin;

[assembly: FluentCmsAdminPlugin(typeof(MediaAdminPlugin))]

namespace FluentCMS.Plugins.Media.Admin;

// The media library (A-21) and the field editor are here; the presets, the list cell and the picker (A-20) and the widget
// (A-22) join this half later.
[FluentCmsAdminPlugin("media", Version = "1.0.0", AdminRange = "[1.0.0,2.0.0)")]
public sealed class MediaAdminPlugin : IAdminPlugin
{
    public void Configure(IAdminPluginBuilder admin) => ArgumentNullException.ThrowIfNull(admin);
}
