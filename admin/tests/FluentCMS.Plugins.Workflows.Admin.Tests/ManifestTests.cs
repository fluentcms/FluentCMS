using FluentCMS.Admin.Plugins;
using Xunit;

namespace FluentCMS.Plugins.Workflows.Admin.Tests;

public sealed class ManifestTests
{
    [Fact]
    public void TheManifestSaysWhatTheAttributesOfTheHalfDeclare() =>
        AdminPluginManifestCheck.VerifyFile(typeof(WorkflowsAdminPlugin).Assembly, Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName), typeof(WorkflowsResources));
}
