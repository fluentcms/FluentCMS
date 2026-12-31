using FluentCMS.Admin.Plugins;
using Xunit;

namespace FluentCMS.Plugins.ContentTypes.Admin.Tests;

public sealed class ManifestTests
{
    [Fact]
    public void TheManifestSaysWhatTheAttributesOfTheHalfDeclare() =>
        AdminPluginManifestCheck.VerifyFile(typeof(ContentTypesAdminPlugin).Assembly, Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName), typeof(ContentTypesResources));
}
