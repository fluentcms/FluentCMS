using System.Text.Json;
using FluentCMS.Agents;
using FluentCMS.Content;
using FluentCMS.Core.Sites;
using FluentCMS.Events;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

// What an agent meets: the stage its drafts go to, and the tools it calls. The host has no MCP plugin, so the provider of
// the tools is registered and nobody asks it; McpWorkflowTests calls it through the server.
public sealed class AgentTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new(plugin => plugin.Add("editorial", "Editorial review", flow => flow
        .Stage("draft", "Draft")
        .Stage("review", "In review")
        .Stage("approved", "Approved", stage => stage.RequiredForPublish())
        .Transition("submit", "draft", "review", transition => transition.ForAuthors().AllowAgents())
        .Transition("approve", "review", "approved")
        .Transition("reject", "review", "draft", transition => transition.AllowAgents().CommentRequired())
        .AgentDraftStage("review")
        .ForTypes("article", "term")));

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Theory]
    [InlineData("article", "en")]
    [InlineData("term", "")]
    public async Task ADraftOfAnAgentGoesToTheStageThatTheWorkflowNamesForIt(string type, string locale)
    {
        var (agent, client) = await AgentAsync();
        var id = await agent.CreateAsync(type);
        (await agent.WorkflowAsync(id, type)).Stage.Name.ShouldBe("draft");

        await _workflows.PumpAsync();

        var state = (await _workflows.StateAsync(id, locale))!;
        (state.Stage, state.Version, state.EnteredById).ShouldBe(("review", 1, agent.Principal.Id));
        var editor = await _workflows.UserAsync("Editor");
        var read = await editor.WorkflowAsync(id, type);
        (read.Stale, read.Gate.Open, read.Tasks.Count).ShouldBe((false, false, 1));
        var move = read.History.ShouldHaveSingleItem();
        (move.Transition, move.From, move.To, move.Origin, move.ClientId, move.Comment).ShouldBe((null, "draft", "review", Origin.Mcp, client, null));
        (await GateAsync(() => editor.PublishAsync(id, type))).ShouldBe("FCMS1820");
        var row = (await _workflows.ActivityAsync("workflows.stage_changed")).ShouldHaveSingleItem();
        (row.Origin, row.ClientId).ShouldBe((Origin.Mcp, client));

        await editor.TakeAsync(_workflows, id, "approve", type: type);
        await editor.PublishAsync(id, type);
    }

    [Fact]
    public async Task ADraftOfAPersonStaysWhereItIs()
    {
        var author = await _workflows.UserAsync("Author");
        var id = await author.CreateAsync();

        await _workflows.PumpAsync();

        (await _workflows.StateAsync(id)).ShouldBeNull();
    }

    // Whatever moved the entry since the save was of the same version, or of a later one.
    [Fact]
    public async Task ASaveDeliveredAgainChangesNothing()
    {
        var (agent, client) = await AgentAsync();
        var editor = await _workflows.UserAsync("Editor");
        var id = await agent.CreateAsync();
        await _workflows.PumpAsync();
        await RedeliverAsync(agent, client, id, 1);
        (await _workflows.RowsAsync(id)).ShouldBe((1, 1, 1));
        await editor.TakeAsync(_workflows, id, "approve");

        await RedeliverAsync(agent, client, id, 1);

        ((await _workflows.StateAsync(id))!.Stage, (await _workflows.RowsAsync(id)).Moves).ShouldBe(("approved", 2));
        await editor.PublishAsync(id);
    }

    [Fact]
    public async Task ADraftThatSomebodySavedAgainIsNotMoved()
    {
        var (agent, _) = await AgentAsync();
        var author = await _workflows.UserAsync("Super Admin");
        var (fresh, approved) = (await agent.CreateAsync(), await author.CreateAsync());
        await author.EditAsync(fresh, 1, "Two");
        await author.TakeAsync(_workflows, approved, "submit");
        await (await _workflows.UserAsync("Editor")).TakeAsync(_workflows, approved, "approve");
        await agent.EditAsync(approved, 1, "Two");
        await author.EditAsync(approved, 2, "Three");

        await _workflows.PumpAsync();

        (await _workflows.StateAsync(fresh)).ShouldBeNull();
        var state = (await _workflows.StateAsync(approved))!;
        (state.Stage, state.Version).ShouldBe(("draft", 3));
        (await author.WorkflowAsync(approved)).History.ShouldNotContain(move => move.Transition == null && move.To == "review");
    }

    // An approval ends with the save, and the draft waits for the next one, also when it was at the stage already.
    [Theory]
    [InlineData("approved")]
    [InlineData("review")]
    public async Task ASaveOfAnAgentSendsTheEntryBackToItsStage(string stage)
    {
        var user = await _workflows.UserAsync("Editor");
        var (agent, client) = AgentOf(user);
        var (author, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");
        if (stage == "approved")
        {
            await editor.TakeAsync(_workflows, id, "approve");
        }

        await _workflows.PumpAsync();
        _workflows.Host.Time.Advance(TimeSpan.FromSeconds(1));
        await agent.EditAsync(id, 1, "Two");
        (await GateAsync(() => editor.PublishAsync(id))).ShouldBe("FCMS1820");
        await _workflows.PumpAsync();

        var read = await editor.WorkflowAsync(id);
        (read.Stage.Name, read.EnteredVersion, read.Stale, read.Gate.Open).ShouldBe(("review", 2, false, false));
        (read.History[0].To, read.History[0].ClientId).ShouldBe(("review", client));

        // Its user wrote the version, so somebody else approves it.
        (await RefusedAsync(() => user.TakeAsync(_workflows, id, "approve"))).ShouldBe("FCMS1827");
        (await editor.TakeAsync(_workflows, id, "approve")).Stage.Name.ShouldBe("approved");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADraftThatIsGoneGetsNoRows(bool purged)
    {
        var (agent, client) = await AgentAsync();
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await agent.CreateAsync();
        await admin.Content().DeleteAsync("article", id, Token);
        if (purged)
        {
            await admin.Content().PurgeAsync("article", id, Token);
        }

        await _workflows.PumpAsync();
        await RedeliverAsync(agent, client, id, 1);

        (await _workflows.RowsAsync(id)).ShouldBe((0, 0, 0));
    }

    [Fact]
    public async Task TheToolsAreThoseTheCallerMayUse()
    {
        var (agent, _) = await AgentAsync();
        var reader = AgentOf(await _workflows.UserAsync(("content.article.read", null), ("content.article.update", null))).Agent;
        var none = AgentOf(await _workflows.UserAsync(("content.note.read", null))).Agent;

        var tools = await ListAsync(agent);
        tools.Select(tool => tool.Name).ShouldBe(["workflow_state", "workflow_transition"]);
        (tools[0].Annotations!.ReadOnly, tools[1].Annotations!.ReadOnly, tools[1].Annotations!.Destructive).ShouldBe((true, false, false));
        var properties = tools[1].InputSchema.GetProperty("properties");
        Values(properties, "type").ShouldBe(["article", "term"]);
        // An approval is for a person, so no tool names it.
        Values(properties, "transition").ShouldBe(["reject", "submit"]);
        tools[1].Description.ShouldNotContain("approve ");
        (await ListAsync(reader)).ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            tool => tool.Name.ShouldBe("workflow_state"),
            tool => Values(tool.InputSchema.GetProperty("properties"), "type").ShouldBe(["article"]));
        (await ListAsync(none)).ShouldBeEmpty();
        (await CallAsync(agent, "somebody_elses", new { })).ShouldBeNull();

        static string?[] Values(JsonElement properties, string name) => [.. properties.GetProperty(name).GetProperty("enum").EnumerateArray().Select(value => value.GetString())];
    }

    [Fact]
    public async Task AnAgentReadsWhereADraftIsAndSubmitsIt()
    {
        var (agent, client) = await AgentAsync();
        var author = await _workflows.UserAsync("Author");
        var id = await author.CreateAsync();

        var before = (await CallAsync(agent, "workflow_state", new { type = "article", id }))!.Value;
        before.GetProperty("stage").GetProperty("name").GetString().ShouldBe("draft");
        before.GetProperty("transitions").EnumerateArray().Select(item => item.GetProperty("name").GetString()).ShouldBe(["submit"]);
        before.GetProperty("next").GetString()!.ShouldContain("expectedVersion 1");
        before.GetProperty("gate").GetProperty("open").GetBoolean().ShouldBeFalse();
        before.GetProperty("gate").TryGetProperty("canBypass", out _).ShouldBeFalse();

        var after = (await CallAsync(agent, "workflow_transition", new { type = "article", id, transition = "submit", expectedVersion = 1, comment = "Checked the links." }))!.Value;
        after.GetProperty("stage").GetProperty("name").GetString().ShouldBe("review");
        after.GetProperty("transitions").EnumerateArray().Select(item => item.GetProperty("name").GetString()).ShouldBe(["reject"]);
        var move = after.GetProperty("history").EnumerateArray().ShouldHaveSingleItem();
        (move.GetProperty("comment").GetString(), move.GetProperty("origin").GetString(), move.GetProperty("clientId").GetString()).ShouldBe(("Checked the links.", "mcp", client));

        await author.EditAsync(id, 1, "Two");
        (await RefusedAsync(() => CallAsync(agent, "workflow_transition", new { type = "article", id, transition = "submit", expectedVersion = 1 }))).ShouldBe("FCMS1824");
    }

    [Fact]
    public async Task NoToolGetsRoundTheRulesOfAnAgent()
    {
        var (agent, _) = await AgentAsync();
        var author = await _workflows.UserAsync("Author");
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");

        (await RefusedAsync(() => CallAsync(agent, "workflow_transition", new { type = "article", id, transition = "approve", expectedVersion = 1 }))).ShouldBe("FCMS1831");
        (await InvalidAsync(() => CallAsync(agent, "workflow_transition", new { type = "article", id, transition = "reject", expectedVersion = 1 }))).ShouldBe("FCMS1825");
        (await InvalidAsync(() => CallAsync(agent, "workflow_transition", new { type = "article", id, transition = "reject", comment = "No." }))).ShouldBe("FCMS1830");
        (await InvalidAsync(() => CallAsync(agent, "workflow_transition", new { type = "article", id, transition = "reject", expectedVersion = 1, bypassGate = true }))).ShouldBe(ValidationErrorCodes.InvalidValue);
        (await InvalidAsync(() => CallAsync(agent, "workflow_state", new { type = "article", id = "one" }))).ShouldBe(ValidationErrorCodes.InvalidValue);
        (await InvalidAsync(() => CallAsync(agent, "workflow_state", new { id }))).ShouldBe(ValidationErrorCodes.Required);
        (await _workflows.StateAsync(id))!.Stage.ShouldBe("review");
    }

    private async Task<(TestActor Agent, string Client)> AgentAsync() => AgentOf(await _workflows.UserAsync("Super Admin"));

    // An agent that acts as the user, through a client with an id.
    private (TestActor Agent, string Client) AgentOf(TestActor user)
    {
        var client = Guid.CreateVersion7();
        return (_workflows.Host.As(new TestApiKey(client, "agent", ApiKeyClass.Management, "", Guid.Empty, "", user.Principal), Origin.Mcp), client.ToString());
    }

    private async Task RedeliverAsync(TestActor agent, string client, Guid id, int version)
    {
        var actor = agent.Principal;
        var saved = new EntryDraftSavedEvent("article", id, "en", version)
        {
            Source = new EventSource(_workflows.Host.Time.GetUtcNow(), DefaultSite.Id, actor.Id, actor.Name, actor.Kind, Origin.Mcp, "", client),
        };
        await _workflows.AsSystemAsync<WorkflowService>(service => service.RewriteStaleAsync(saved, Token));
    }

    private static Task<IReadOnlyList<McpToolDescriptor>> ListAsync(TestActor actor) =>
        actor.RunAsync<WorkflowTools, IReadOnlyList<McpToolDescriptor>>(async tools => await tools.ListToolsAsync(new McpListRequest(null!), Token));

    private static async Task<JsonElement?> CallAsync(TestActor actor, string tool, object arguments) =>
        (await actor.RunAsync<WorkflowTools, McpToolResult?>(async tools => await tools.CallToolAsync(new McpToolCall(null!, tool, JsonSerializer.SerializeToElement(arguments)), Token)))?.StructuredContent;
}
