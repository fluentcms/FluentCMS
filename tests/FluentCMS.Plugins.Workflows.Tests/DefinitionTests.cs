using FluentCMS.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Workflows.Tests;

// The rules of ADR 0014, section 4, that stop a host.
public sealed class DefinitionTests
{
    [Theory]
    [InlineData("FCMS1800", "Editorial")]
    [InlineData("FCMS1800", "two words")]
    [InlineData("FCMS1800", "a--b")]
    [InlineData("FCMS1800", "a-")]
    [InlineData("FCMS1800", "")]
    [InlineData("FCMS1806", "none")]
    public void AWorkflowHasALowerKebabNameThatIsNotKept(string code, string name) =>
        Broken(plugin => plugin.Add(name, "Name", Valid)).ShouldBe(code);

    [Fact]
    public void ANameOfMoreThanItsColumnHoldsIsRefused() =>
        Broken(plugin => plugin.Add(new string('a', 65), "Name", Valid)).ShouldBe("FCMS1800");

    // workflows.{64}.{53} is 128 characters, what a grant of a role holds.
    [Fact]
    public void ThePermissionOfATransitionFitsAGrant()
    {
        static Func<WorkflowsPlugin, WorkflowsPlugin> Named(int transition) => plugin => plugin.Add(new string('a', 64), "Name", flow => flow.Stage("a", "A").Stage("b", "B").Transition(new string('t', transition), "a", "b"));

        Should.NotThrow(() => Named(53)(new WorkflowsPlugin()));
        Broken(Named(54)).ShouldBe("FCMS1800");
    }

    [Fact]
    public void StagesAndTransitionsHaveLowerKebabNames()
    {
        Broken(flow => flow.Stage("In review", "In review")).ShouldBe("FCMS1800");
        Broken(flow => flow.Stage("review", "In review", stage => stage.FormerNames("In review"))).ShouldBe("FCMS1800");
        Broken(flow => flow.Stage("a", "A").Stage("b", "B").Transition("Go", "a", "b")).ShouldBe("FCMS1800");
    }

    [Fact]
    public void NamesAreUnique()
    {
        Broken(plugin => plugin.Add("one", "One", Valid).Add("one", "Two", Valid)).ShouldBe("FCMS1801");
        Broken(flow => flow.Stage("a", "A").Stage("a", "B")).ShouldBe("FCMS1801");
        Broken(flow => flow.Stage("a", "A").Stage("b", "B", stage => stage.FormerNames("a"))).ShouldBe("FCMS1801");
        Broken(flow => flow.Stage("a", "A", stage => stage.FormerNames("old")).Stage("b", "B", stage => stage.FormerNames("old"))).ShouldBe("FCMS1801");
        Broken(flow => flow.Stage("a", "A").Stage("b", "B").Transition("go", "a", "b").Transition("go", "b", "a")).ShouldBe("FCMS1801");
    }

    [Fact]
    public void OnEditAndTheEndsOfATransitionAreStages()
    {
        Broken(flow => flow.Stage("a", "A").OnEdit("b")).ShouldBe("FCMS1802");
        Broken(flow => flow.Stage("a", "A").Transition("go", "a", "b")).ShouldBe("FCMS1802");
        Broken(flow => flow.Stage("a", "A").Transition("go", "b", "a")).ShouldBe("FCMS1802");
        // A former name is for a stored state, and not for the code.
        Broken(flow => flow.Stage("a", "A", stage => stage.FormerNames("old")).Stage("b", "B").Transition("go", "old", "b")).ShouldBe("FCMS1802");
    }

    // A draft of an agent would be approved as it is saved.
    [Fact]
    public void TheStageOfAnAgentsDraftIsAStageAndNotTheRequiredOne()
    {
        Broken(flow => Valid(flow.AgentDraftStage("missing"))).ShouldBe("FCMS1802");
        Broken(flow => Valid(flow.AgentDraftStage("done"))).ShouldBe("FCMS1803");
        Build(flow => Valid(flow.AgentDraftStage("open"))).AgentDraftStage!.Name.ShouldBe("open");
        Build(Valid).AgentDraftStage.ShouldBeNull();
    }

    // A draft would be approved as it is made or edited, or never.
    [Fact]
    public void AtMostOneStageIsRequiredAndADraftReachesItByATransitionAlone()
    {
        Broken(flow => flow.Stage("a", "A").Stage("b", "B", stage => stage.RequiredForPublish()).Stage("c", "C", stage => stage.RequiredForPublish()).Transition("go", "a", "b").Transition("on", "a", "c")).ShouldBe("FCMS1803");
        Broken(flow => flow.Stage("a", "A", stage => stage.RequiredForPublish()).Stage("b", "B").Transition("go", "b", "a")).ShouldBe("FCMS1803");
        Broken(flow => Valid(flow.OnEdit("done"))).ShouldBe("FCMS1803");
        Broken(flow => flow.Stage("a", "A").Stage("b", "B", stage => stage.RequiredForPublish())).ShouldBe("FCMS1803");
    }

    [Fact]
    public void ATypeIsInOneWorkflow() =>
        Broken(plugin => plugin.Add("one", "One", flow => Valid(flow.ForTypes("article", "page"))).Add("two", "Two", flow => Valid(flow.ForTypes("page")))).ShouldBe("FCMS1805");

    [Theory]
    [InlineData("assign")]
    [InlineData("bypass")]
    public void NoTransitionHasAKeptName(string name) =>
        Broken(flow => flow.Stage("a", "A").Stage("b", "B").Transition(name, "a", "b")).ShouldBe("FCMS1806");

    [Fact]
    public void AWorkflowHasAStageAndNoTransitionToWhereItIsAndNoneForAnAgentIntoTheRequiredStage()
    {
        Broken(flow => flow.OnEdit("a")).ShouldBe("FCMS1807");
        Broken(flow => flow.Stage("a", "A").Transition("stay", "a", "a")).ShouldBe("FCMS1807");
        Broken(flow => flow.Stage("a", "A").Stage("b", "B", stage => stage.RequiredForPublish()).Transition("go", "a", "b", transition => transition.AllowAgents())).ShouldBe("FCMS1807");
    }

    [Fact]
    public async Task ATypeThatTheSchemaDoesNotHaveStopsTheHost()
    {
        await using var workflows = new WorkflowHost(plugin => plugin.Add("one", "One", flow => Valid(flow.ForTypes("article", "missing"))));

        var broken = Should.Throw<PluginException>(() => workflows.Services);

        broken.Code.ShouldBe("FCMS1804");
        broken.Message.ShouldBe("FCMS1804: the workflow 'one' is for the type 'missing', which the schema does not have.");
    }

    [Fact]
    public async Task AHostWithNoWorkflowGatesNothing()
    {
        await using var workflows = new WorkflowHost(_ => { });
        var editor = await workflows.UserAsync("Editor");
        var id = await editor.CreateAsync();

        await editor.PublishAsync(id);

        (await editor.RunAsync<IWorkflowService, IReadOnlyList<WorkflowInfo>>(service => service.ListAsync(TestContext.Current.CancellationToken))).ShouldBeEmpty();
    }

    [Fact]
    public void FourEyesIsOnIntoTheRequiredStageUnlessTheDefinitionTurnsItOff()
    {
        var workflow = Build(flow => flow
            .Stage("a", "A").Stage("b", "B").Stage("c", "C", stage => stage.RequiredForPublish())
            .Transition("first", "a", "b")
            .Transition("second", "a", "b", transition => transition.FourEyes())
            .Transition("third", "b", "c")
            .Transition("fourth", "b", "c", transition => transition.FourEyes(false)));

        workflow.Transitions.Select(transition => transition.FourEyes).ShouldBe([false, true, true, false]);
        workflow.OnEdit.ShouldBe(workflow.First);
    }

    [Fact]
    public async Task EachTransitionIsAPermissionWithItsDefaultRolesBesideAssignAndBypass()
    {
        await using var workflows = new WorkflowHost();

        var declared = workflows.Services.GetServices<IPermissionProvider>().OfType<WorkflowPermissions>().ShouldHaveSingleItem().GetPermissions().Select(permission => (permission.Name, string.Join(',', permission.DefaultRoles)));

        declared.ShouldBe(
        [
            ("workflows.editorial.submit", "Editor,Author"),
            ("workflows.editorial.approve", "Editor"),
            ("workflows.editorial.reject", "Editor"),
            ("workflows.editorial.reopen", "Editor"),
            ("workflows.editorial.assign", "Editor"),
            ("workflows.editorial.bypass", ""),
            ("workflows.legal.clear", "Editor"),
            ("workflows.legal.assign", "Editor"),
            ("workflows.legal.bypass", ""),
        ]);
    }

    private static void Valid(WorkflowBuilder flow) => flow
        .Stage("open", "Open").Stage("done", "Done", stage => stage.RequiredForPublish())
        .Transition("finish", "open", "done");

    private static Workflow Build(Action<WorkflowBuilder> define)
    {
        var builder = new WorkflowBuilder("one", "One");
        define(builder);
        return builder.Build();
    }

    private static string Broken(Action<WorkflowBuilder> define) => Broken(plugin => plugin.Add("one", "One", define));

    private static string Broken(Func<WorkflowsPlugin, WorkflowsPlugin> define)
    {
        var broken = Should.Throw<PluginException>(() => define(new WorkflowsPlugin()));
        broken.Message.ShouldStartWith(broken.Code + ": ");
        return broken.Code;
    }
}
