using FluentCMS.Admin.Plugins;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.AiAssist.Admin.Tests;

public sealed class ManifestTests
{
    [Fact]
    public void TheManifestSaysWhatTheAttributesOfTheHalfDeclare() =>
        AdminPluginManifestCheck.VerifyFile(typeof(AiAssistAdminPlugin).Assembly, Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName), typeof(AiAssistResources));

    // Every call of an action requires ai.use, which a grant limited to resources does not give.
    [Fact]
    public void EveryFieldActionAsksForAllResources()
    {
        var actions = AdminPluginManifestCheck.FromAssembly(typeof(AiAssistAdminPlugin).Assembly).FieldActions;

        actions.ShouldNotBeEmpty();
        actions.ShouldAllBe(action => action.AllResources);
    }
}
