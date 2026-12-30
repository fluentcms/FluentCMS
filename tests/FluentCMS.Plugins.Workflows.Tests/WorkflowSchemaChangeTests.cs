using FluentCMS.Content;
using FluentCMS.Schema;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

// The workflow of a type that a running host gets, which only the settings can attach.
public sealed class WorkflowSchemaChangeTests
{
    private const string Event = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }] }""";

    private const string RetiredEvent = """{ "collections": [{ "name": "event", "id": "tevent01", "retired": true, "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";

    private const string RuntimeEvent = """{ "collections": [{ "name": "event", "id": "tevent01", "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";

    [Fact]
    public async Task ATypeThatAppearsTakesAWorkflowFromTheSettingsAndKeepsItsStatesWhileItIsRetired()
    {
        await using var workflows = new WorkflowHost();
        await workflows.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        var admin = await workflows.UserAsync("Super Admin");
        await workflows.AttachAsync(null, ("event", "legal"));
        await workflows.PumpAsync();
        var id = await admin.CreateAsync("event");
        (await GateAsync(() => admin.PublishAsync(id, "event"))).ShouldBe("FCMS1820");
        (await admin.TakeAsync(workflows, id, "clear", type: "event")).Stage.Name.ShouldBe("cleared");
        await workflows.PumpAsync();

        // Another change of the settings, which removes the states of what is no longer attached.
        await workflows.Host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RetiredEvent), Token);
        await workflows.AttachAsync(null, ("event", "legal"), ("note", "legal"));
        await workflows.PumpAsync();
        await Should.ThrowAsync<ValidationException>(() => admin.WorkflowAsync(id, "event"));
        (await workflows.StateAsync(id, ""))!.Stage.ShouldBe("cleared");

        await workflows.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        (await admin.WorkflowAsync(id, "event")).Stage.Name.ShouldBe("cleared");
        await admin.PublishAsync(id, "event");
    }

    [Fact]
    public async Task ATypeThatTheSchemaDoesNotHaveKeepsItsStatesAndOneOfARetiredBlocksNameLosesThoseOfADetachedWorkflow()
    {
        const string block = """{ "blocks": [{ "name": "event", "id": "tevent01", "retired": true, "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";
        await using var workflows = new WorkflowHost();
        await workflows.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        var admin = await workflows.UserAsync("Super Admin");
        await workflows.AttachAsync(null, ("event", "legal"));
        await workflows.PumpAsync();
        var id = await admin.CreateAsync("event");
        await admin.TakeAsync(workflows, id, "clear", type: "event");
        await workflows.PumpAsync();

        await workflows.Host.SwapSchemaAsync(_ => { }, Token);
        await workflows.AttachAsync(null, ("note", "legal"));
        await workflows.PumpAsync();
        (await workflows.StateAsync(id, ""))!.Stage.ShouldBe("cleared");

        await workflows.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event).AddRuntimeDefinitions(block), Token);
        await workflows.AttachAsync(null);
        await workflows.PumpAsync();
        (await workflows.StateAsync(id, "")).ShouldBeNull();
    }

    [Fact]
    public async Task CodeAttachesNoTypeThatIsDefinedAtRunTime()
    {
        await using var workflows = new WorkflowHost();
        var definitions = Naming("event");

        foreach (var definition in (string[])[RuntimeEvent, RetiredEvent])
        {
            await workflows.Host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(definition), Token);
            var broken = Should.Throw<PluginException>(() => definitions.RequireTypes(workflows.Services.GetRequiredService<ISchemaAccessor>().Current));
            broken.Code.ShouldBe("FCMS1804");
            broken.Message.ShouldBe("FCMS1804: the workflow 'one' is for the type 'event', which is defined at run time; attach it in the workflows settings.");
        }

        Should.NotThrow(() => Naming("article").RequireTypes(workflows.Services.GetRequiredService<ISchemaAccessor>().Current));
    }

    private static WorkflowDefinitions Naming(string type) => new([new WorkflowBuilder("one", "One")
        .Stage("open", "Open").Stage("done", "Done", stage => stage.RequiredForPublish())
        .Transition("finish", "open", "done").ForTypes(type).Build()]);
}
