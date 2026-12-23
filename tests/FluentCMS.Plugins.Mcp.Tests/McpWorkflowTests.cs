using FluentCMS.Core.Authorization;
using FluentCMS.Core.Events;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Sites;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Testing;
using ModelContextProtocol;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Mcp.Tests.McpTesting;
using static FluentCMS.Plugins.Mcp.Tests.McpToolsTesting;

namespace FluentCMS.Plugins.Mcp.Tests;

// An agent on a type with a workflow: the tools of the workflows plugin beside the content tools of this one, through the
// server and with the origin and the client that it gives a call.
public sealed class McpWorkflowTests : IAsyncDisposable
{
    private readonly FluentCmsTestHost _host = new FluentCmsTestHost()
        .WithContentTypes(typeof(Post), typeof(Writer), typeof(Masthead))
        .Configure(cms =>
        {
            cms.Jobs.Options.Queues[JobRunnerOptions.DefaultQueue] = 0;
            cms.Jobs.Options.Queues[OutboxDrainJob.Queue] = 0;
            cms.AddPlugin<WorkflowsPlugin>(workflows => workflows.Add("editorial", "Editorial review", workflow => workflow
                .Stage("draft", "Draft")
                .Stage("agent", "Drafted by an agent")
                .Stage("review", "In review")
                .Stage("approved", "Approved", stage => stage.RequiredForPublish())
                .Transition("submit", "agent", "review", transition => transition.AllowAgents())
                .Transition("approve", "review", "approved")
                .AgentDraftStage("agent")
                .ForTypes("post")));
        });

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task AnAgentDraftsAndSubmitsAnEntryAndCannotApproveOrPublishIt()
    {
        var (http, _) = await UserAsync(_host);
        using (http)
        {
            await using var client = await ConnectAsync(http, protocolVersion: InitializeProtocol);
            Of(await ToolsAsync(client), "workflow_").ShouldBe(["workflow_state", "workflow_transition"]);

            var id = (await OkAsync(client, "post_create_draft", new { fields = new { title = "Hello" } })).GetProperty("id").GetGuid();
            await DrainOutboxAsync(_host);

            var state = await OkAsync(client, "workflow_state", new { type = "post", id });
            state.GetProperty("stage").GetProperty("name").GetString().ShouldBe("agent");
            var move = state.GetProperty("history").EnumerateArray().ShouldHaveSingleItem();
            (move.GetProperty("by").GetString(), move.GetProperty("origin").GetString(), move.GetProperty("clientId").GetString()).ShouldBe(("a user without a name", "mcp", FluentCmsTestHost.OAuthClientId));
            state.GetRawText().ShouldNotContain("@");

            Code(await CallAsync(client, "workflow_transition", new { type = "post", id, transition = "submit", expectedVersion = 7 })).ShouldBe("FCMS1824");
            (await OkAsync(client, "workflow_transition", new { type = "post", id, transition = "submit", expectedVersion = state.GetProperty("version").GetInt32() }))
                .GetProperty("stage").GetProperty("name").GetString().ShouldBe("review");

            Code(await CallAsync(client, "workflow_transition", new { type = "post", id, transition = "approve", expectedVersion = 1 })).ShouldBe("FCMS1831");
            Code(await CallAsync(client, "workflow_state", new { type = "post", id = Guid.CreateVersion7() })).ShouldBe("FCMS3104");
            var publish = await CallAsync(client, "publish", new { type = "post", id });
            publish.IsError.ShouldBe(true, Text(publish));
            Text(publish).ShouldContain("FCMS1820");
        }
    }

    // A site that turned the plugin off has none of its tools, and a caller whose types have no workflow is offered none.
    [Fact]
    public async Task TheToolsAreGoneWhereThereIsNoWorkflow()
    {
        using var writer = await RoleAsync(_host, Grant("content.writer.read"), Grant("content.writer.update"));
        using var admin = await KeyAsync(_host);
        await using (var client = await ConnectAsync(writer, protocolVersion: InitializeProtocol))
        {
            Of(await ToolsAsync(client), "workflow_").ShouldBeEmpty();
        }

        await SetEnabledAsync(_host, "workflows", DefaultSite.Id, enabled: false);

        await using var off = await ConnectAsync(admin, protocolVersion: InitializeProtocol);
        Of(await ToolsAsync(off), "workflow_").ShouldBeEmpty();
        (await Should.ThrowAsync<McpProtocolException>(() => CallAsync(off, "workflow_state", new { type = "post", id = Guid.CreateVersion7() }))).Message.ShouldContain("FCMS1600");
    }
}
