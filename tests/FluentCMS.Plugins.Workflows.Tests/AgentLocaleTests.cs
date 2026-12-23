using FluentCMS.Content;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.AgentTests;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

// What the save of an agent in one locale does to the drafts of the others, which it moves on without an event of theirs.
public sealed class AgentLocaleTests : IAsyncLifetime
{
    private readonly WorkflowHost _workflows = new(Define);

    public async ValueTask InitializeAsync()
    {
        await _workflows.AddLocaleAsync("fr");
        await _workflows.AddLocaleAsync("de");
    }

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EachLocaleAnAgentWritesIsFoundByTheReviewers(bool deliveredInBetween)
    {
        var (agent, client) = AgentOf(_workflows, await _workflows.UserAsync("Super Admin"));
        var editor = await _workflows.UserAsync("Editor");
        var id = await agent.CreateAsync();
        if (deliveredInBetween)
        {
            await _workflows.PumpAsync();
        }

        _workflows.Host.Time.Advance(TimeSpan.FromSeconds(1));
        await agent.AddFrenchAsync(id);
        await _workflows.PumpAsync();

        (await AtAsync(id, "en")).ShouldBe(("review", 2));
        (await AtAsync(id, "fr")).ShouldBe(("review", 1));
        (await editor.QueueAsync()).Items.Select(item => (item.EntryId, item.Locale, item.Stage.Name)).ShouldBe([(id, "en", "review"), (id, "fr", "review")], ignoreOrder: true);
        var move = (await editor.WorkflowAsync(id)).History[0];
        (move.Transition, move.From, move.To, move.Version, move.Origin, move.ClientId, move.Actor.Id).ShouldBe((null, "draft", "review", 2, Origin.Mcp, client, agent.Principal.Id));

        // An approval ends with the next locale, and the draft waits for the reviewers again.
        await editor.TakeAsync(_workflows, id, "approve");
        await agent.In("de").Content().PatchAsync("article", id, new ContentDocument { ["title"] = "Eins" }, 0, Token);
        await _workflows.PumpAsync();
        (await AtAsync(id, "en")).ShouldBe(("review", 3));
        (await AtAsync(id, "fr")).ShouldBe(("review", 2));
    }

    // Every version the agent makes of the draft has the origin of the agent, and none of them is the agent's work.
    [Theory]
    [InlineData("untouched")]
    [InlineData("assigned")]
    [InlineData("rejected")]
    [InlineData("approved")]
    public async Task ADraftOfAPersonIsNotSentToAReviewByItsTranslation(string before)
    {
        var (agent, _) = AgentOf(_workflows, await _workflows.UserAsync("Super Admin"));
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        switch (before)
        {
            case "assigned":
                await editor.AssignAsync(_workflows, id, author);
                break;
            case "rejected":
                await author.TakeAsync(_workflows, id, "submit");
                await editor.TakeAsync(_workflows, id, "reject", comment: "No.");
                break;
            case "approved":
                await author.TakeAsync(_workflows, id, "submit");
                await editor.TakeAsync(_workflows, id, "approve");
                break;
        }

        await agent.AddFrenchAsync(id);
        await _workflows.PumpAsync();
        await AssertAsync(2);
        foreach (var at in (int[])[1, 2])
        {
            await agent.In("fr").Content().PatchAsync("article", id, new ContentDocument { ["tagline"] = $"Tag {at}" }, at, Token);
        }

        await _workflows.PumpAsync();
        await AssertAsync(4);
        (await AtAsync(id, "fr")).ShouldBe(("review", 3));

        async Task AssertAsync(int version)
        {
            var read = await author.WorkflowAsync(id);
            (read.Stage.Name, read.Version, read.Gate.Open).ShouldBe(("draft", version, false));
            read.History.ShouldNotContain(move => move.Origin == Origin.Mcp);
            read.Assignees.Count.ShouldBe(before == "assigned" ? 1 : 0);
            (await _workflows.StateAsync(id))?.Stage.ShouldBe("draft");
        }
    }

    // It was in a review as a person had asked for, and is what the reviewers wait for with the change too.
    [Fact]
    public async Task ADraftThatIsInTheStageOfAgentsStaysInIt()
    {
        var (agent, _) = AgentOf(_workflows, await _workflows.UserAsync("Super Admin"));
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");

        await agent.AddFrenchAsync(id);
        await _workflows.PumpAsync();

        (await AtAsync(id, "en")).ShouldBe(("review", 2));

        // Sent back, it is the author's again, whoever changes a field that the locales share.
        await editor.TakeAsync(_workflows, id, "reject", comment: "No.");
        await agent.In("fr").Content().PatchAsync("article", id, new ContentDocument { ["tagline"] = "For all" }, 1, Token);
        await _workflows.PumpAsync();
        (await AtAsync(id, "en")).ShouldBe(("draft", 3));
    }

    // The event of the save finds the draft moved on by an agent alone, and by a person.
    [Theory]
    [InlineData(false, "review")]
    [InlineData(true, null)]
    public async Task ADraftSomebodyMovedOnIsNoLongerTheAgents(bool byAPerson, string? stage)
    {
        var (agent, _) = AgentOf(_workflows, await _workflows.UserAsync("Super Admin"));
        var id = await agent.CreateAsync();

        await (byAPerson ? await _workflows.UserAsync("Super Admin") : agent).AddFrenchAsync(id);
        await _workflows.PumpAsync();

        (await _workflows.StateAsync(id))?.Stage.ShouldBe(stage);
    }

    // Its version is over one of a person, so it does not tell whose the draft is once it has left the stage.
    [Fact]
    public async Task AnAgentsRewriteOfAPersonsDraftGoesBackToTheFirstStageOnceItLeftItsOwn()
    {
        var (agent, _) = AgentOf(_workflows, await _workflows.UserAsync("Super Admin"));
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await agent.EditAsync(id, 1, "Two");
        await _workflows.PumpAsync();
        await editor.TakeAsync(_workflows, id, "approve");

        await agent.AddFrenchAsync(id);
        await _workflows.PumpAsync();

        (await AtAsync(id, "en")).ShouldBe(("draft", 3));
    }

    private async Task<(string Stage, int Version)> AtAsync(Guid id, string locale)
    {
        var state = (await _workflows.StateAsync(id, locale)).ShouldNotBeNull();
        return (state.Stage, state.Version);
    }
}
