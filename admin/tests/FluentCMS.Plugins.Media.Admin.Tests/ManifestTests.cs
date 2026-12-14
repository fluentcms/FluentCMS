using FluentCMS.Admin.Plugins;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

public sealed class ManifestTests
{
    [Fact]
    public void TheManifestSaysWhatTheAttributesOfTheHalfDeclare() =>
        AdminPluginManifestCheck.VerifyFile(typeof(MediaAdminPlugin).Assembly, Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName), typeof(MediaResources));

    // GET /media answers folder by folder, so the widget shows for a grant limited to some folders.
    [Fact]
    public void TheWidgetAsksForSomeResourcesAtLeast() =>
        AdminPluginManifestCheck.FromAssembly(typeof(MediaAdminPlugin).Assembly).Widgets.ShouldHaveSingleItem().AllResources.ShouldBeFalse();
}
