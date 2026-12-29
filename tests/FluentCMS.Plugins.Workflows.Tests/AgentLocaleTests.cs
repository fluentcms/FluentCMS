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

        // An approval ends with the next locale. A person took that draft out of the stage, so only a save of the agent in its
        // locale sends it there again; the other one still waits for the reviewers.
        await editor.TakeAsync(_workflows, id, "approve");
        await agent.In("de").Content().PatchAsync("article", id, new ContentDocument { ["title"] = "Eins" }, 0, Token);
        await _workflows.PumpAsync();
        (await AtAsync(id, "en")).ShouldBe(("draft", 3));
        (await AtAsync(id, "fr")).ShouldBe(("review", 2));
        await agent.EditAsync(id, 3, "Two");
        await _workflows.PumpAsync();
        (await AtAsync(id, "en")).ShouldBe(("review", 4));
    }

    // The agent alone wrote it, and a reviewer gave it to a person, who has it until the agent writes that locale again.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ADraftOfAnAgentThatAPersonWasGivenStaysWithThem(bool sentBackByAnAgent, bool assigned)
    {
        var (agent, _) = AgentOf(_workflows, await _workflows.UserAsync("Super Admin"));
        var (editor, ann) = (await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await agent.CreateAsync();
        await _workflows.PumpAsync();
        await (sentBackByAnAgent ? agent : editor).TakeAsync(_workflows, id, "reject", comment: "No.", assignees: assigned ? [ann] : []);

        await agent.AddFrenchAsync(id);
        await _workflows.PumpAsync();

        (await AtAsync(id, "en")).ShouldBe(("draft", 2));
        (await AtAsync(id, "fr")).ShouldBe(("review", 1));
        (await editor.WorkflowAsync(id)).Assignees.Select(user => user.Id).ShouldBe(assigned ? [ann.Principal.Id] : []);

        await agent.EditAsync(id, 2, "Two");
        await _workflows.PumpAsync();
        (await AtAsync(id, "en")).ShouldBe(("review", 3));
    }

    // Sent back by an agent and given to nobody, it is still the agent's.
    [Fact]
    public async Task ADraftThatAnAgentSentBackGoesToTheStageWithItsTranslation()
    {
        var (agent, _) = AgentOf(_workflows, await _workflows.UserAsync("Super Admin"));
        var id = await agent.CreateAsync();
        await _workflows.PumpAsync();
        await agent.TakeAsync(_workflows, id, "reject", comment: "No.");

        await agent.AddFrenchAsync(id);
        await _workflows.PumpAsync();

        (await AtAsync(id, "en")).ShouldBe(("review", 2));
    }

    // It waits for the reviewer it is assigned to, and leaves neither the stage nor the queue.
    [Fact]
    public async Task ADraftOfAnAgentThatIsInReviewStaysThereWhoeverItIsAssignedTo()
    {
        var (agent, _) = AgentOf(_workflows, await _workflows.UserAsync("Super Admin"));
        var (editor, other) = (await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await agent.CreateAsync();
        await _workflows.PumpAsync();
        await editor.AssignAsync(_workflows, id, editor);
        await other.RunAsync<WorkflowInbox, bool>(async inbox =>
        {
            await inbox.MarkReadAsync(new WorkflowReadRequest(null, All: true), Token);
            return true;
        });

        await agent.AddFrenchAsync(id);
        await _workflows.PumpAsync();

        (await AtAsync(id, "en")).ShouldBe(("review", 2));
        (await editor.WorkflowAsync(id)).Assignees.ShouldHaveSingleItem().Id.ShouldBe(editor.Principal.Id);
        (await editor.QueueAsync()).Items.Select(item => (item.EntryId, item.Locale)).ShouldBe([(id, "en"), (id, "fr")], ignoreOrder: true);
        // It waits for its assignee, so nobody else is told of it again.
        (await _workflows.NotificationsAsync(other)).Count(row => row.Locale == "en").ShouldBe(1);

        // What the agent saves in the locale itself is another text to review.
        await agent.EditAsync(id, 2, "Two");
        await _workflows.PumpAsync();
        (await AtAsync(id, "en")).ShouldBe(("review", 3));
        (await editor.WorkflowAsync(id)).Assignees.ShouldBeEmpty();
    }

    // Each writes the state at a version after the one the agent saved, and none is a review of it.
    [Theory]
    [InlineData("three writes")]
    [InlineData("assignment")]
    [InlineData("retry")]
    public async Task ASaveWhoseStateIsOfALaterVersionGoesToTheStageStill(string before)
    {
        var (agent, client) = AgentOf(_workflows, await _workflows.UserAsync("Super Admin"));
        var (author, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");
        await editor.TakeAsync(_workflows, id, "approve");
        await _workflows.PumpAsync();
        var saved = 2;
        if (before == "three writes")
        {
            await author.AddFrenchAsync(id);
            saved = 3;
        }

        await agent.EditAsync(id, saved - 1, "Two");
        await agent.In("de").Content().PatchAsync("article", id, new ContentDocument { ["title"] = "Eins" }, 0, Token);
        switch (before)
        {
            case "assignment":
                (await editor.AssignAsync(_workflows, id, editor)).Stage.Name.ShouldBe("draft");
                break;
            case "retry":
                // The event of the locale that was added overtakes that of the save, whose first delivery failed.
                await _workflows.DeliverSavedAsync(agent, client, id, 1, "de");
                break;
        }

        if (before != "three writes")
        {
            (await AtAsync(id, "en")).ShouldBe(("draft", saved + 1));
        }

        await _workflows.PumpAsync();

        (await AtAsync(id, "en")).ShouldBe(("review", saved + 1));
        (await editor.QueueAsync(new() { Locale = "en" })).Items.ShouldHaveSingleItem().EntryId.ShouldBe(id);

        // Taken back by a person, it stays there when the event of the save comes again.
        await editor.TakeAsync(_workflows, id, "reject", comment: "No.");
        await _workflows.DeliverSavedAsync(agent, client, id, saved);
        (await AtAsync(id, "en")).ShouldBe(("draft", saved + 1));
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
