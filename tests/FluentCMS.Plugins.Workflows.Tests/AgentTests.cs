using System.Text.Json;
using FluentCMS.Agents;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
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
    private readonly WorkflowHost _workflows = new(Define);

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    internal static void Define(WorkflowsPlugin plugin) => plugin.Add("editorial", "Editorial review", flow => flow
        .Stage("draft", "Draft")
        .Stage("review", "In review")
        .Stage("approved", "Approved", stage => stage.RequiredForPublish())
        .Transition("submit", "draft", "review", transition => transition.ForAuthors().AllowAgents())
        .Transition("approve", "review", "approved")
        .Transition("reject", "review", "draft", transition => transition.AllowAgents().CommentRequired())
        .AgentDraftStage("review")
        .ForTypes("article", "term"));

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

    // The save is delivered once its version is no longer the draft, and finds that of the discard or the restore.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADraftThatAnAgentTookBackGoesToTheStageOfAnEdit(bool restored)
    {
        var (agent, client) = await AgentAsync();
        var (author, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");
        await editor.TakeAsync(_workflows, id, "approve");
        await editor.PublishAsync(id);
        await _workflows.PumpAsync();
        await agent.EditAsync(id, 1, "Two");
        if (restored)
        {
            await agent.Content().RestoreVersionAsync("article", id, 1, cancellationToken: Token);
        }
        else
        {
            await agent.Content().DiscardDraftAsync("article", id, cancellationToken: Token);
        }

        await _workflows.PumpAsync();
        var state = (await _workflows.StateAsync(id))!;
        (state.Stage, state.Version).ShouldBe(("draft", 3));

        // Neither event sends the entry anywhere when it comes again, before a person submitted it and after.
        await RedeliverAsync(agent, client, id, 2);
        (await _workflows.StateAsync(id))!.Stage.ShouldBe("draft");
        await author.TakeAsync(_workflows, id, "submit");
        await _workflows.AsSystemAsync<WorkflowService>(service => service.RewriteStaleAsync(new EntryDraftDiscardedEvent("article", id, "en", 3), Token));
        (await _workflows.StateAsync(id))!.Stage.ShouldBe("review");
    }

    // Those who may take it further hear of it once, in the admin alone. The user of the agent, or the person whose key it
    // has, did it themselves.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheReviewersAreToldOnceOfADraftOfAnAgent(bool withAKey)
    {
        var (user, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        await _workflows.UserAsync("Author");
        var (agent, client) = AgentOf(_workflows, withAKey ? await _workflows.KeyOfAsync(user) : user);
        var id = await agent.CreateAsync();

        await _workflows.PumpAsync();
        await RedeliverAsync(agent, client, id, 1);

        var row = (await _workflows.NotificationsAsync()).ShouldHaveSingleItem();
        (row.UserId, row.Kind, row.DocumentId, row.Locale).ShouldBe((editor.Principal.Id, NotificationKind.Waiting, id, "en"));
        var item = (await editor.InboxAsync()).Items.ShouldHaveSingleItem();
        (item.Transition, item.From, item.To, item.Actor!.Id).ShouldBe((null, "draft", "review", agent.Principal.Id));
        (await _workflows.RunMailAsync()).ShouldBe(0);

        // A draft that goes to the stage of an edit waits for nobody.
        await user.EditAsync(id, 1, "Two");
        await _workflows.PumpAsync();
        (await _workflows.StateAsync(id))!.Stage.ShouldBe("draft");
        (await _workflows.NotificationsAsync()).Count.ShouldBe(1);
    }

    // The assignment came before the event of the save, and gave the entry a state that never moved.
    [Fact]
    public async Task ADraftThatWasAssignedBeforeItMovedGoesToTheStageToo()
    {
        var (agent, client) = await AgentAsync();
        var editor = await _workflows.UserAsync("Editor");
        var ann = await _workflows.NamedUserAsync("Editor", "ann");
        var id = await agent.CreateAsync();
        await editor.AssignAsync(_workflows, id, ann, editor);

        var before = (await CallAsync(agent, "workflow_state", new { type = "article", id }))!.Value;
        (before.GetProperty("stage").GetProperty("name").GetString(), before.GetProperty("enteredVersion").ValueKind, before.GetProperty("stale").GetBoolean()).ShouldBe(("draft", JsonValueKind.Null, false));
        before.GetProperty("history").GetArrayLength().ShouldBe(0);
        // The user name of the other is an email address.
        before.GetProperty("assignedTo").EnumerateArray().Select(name => name.GetString()).ShouldBe(["ann", "a user without a name"], ignoreOrder: true);
        before.GetRawText().ShouldNotContain("@");
        before.GetRawText().ShouldNotContain(ann.Principal.Id.ToString("D"));

        await _workflows.PumpAsync();

        var after = (await CallAsync(agent, "workflow_state", new { type = "article", id }))!.Value;
        (after.GetProperty("stage").GetProperty("name").GetString(), after.GetProperty("enteredVersion").GetInt32(), after.GetProperty("assignedTo").GetArrayLength()).ShouldBe(("review", 1, 0));
        var move = after.GetProperty("history").EnumerateArray().ShouldHaveSingleItem();
        (move.GetProperty("from").GetString(), move.GetProperty("to").GetString(), move.GetProperty("clientId").GetString()).ShouldBe(("draft", "review", client));
        (await _workflows.AssigneeRowsAsync(id)).ShouldBeEmpty();
    }

    // The name of a person is told, and an address that stands for one is not, whoever it is.
    [Fact]
    public async Task TheHistoryOfAToolNamesNobodyByAnAddress()
    {
        var (agent, _) = AgentOf(await _workflows.NamedUserAsync("Super Admin", "bob@example.com"));
        var (ann, editor) = (await _workflows.NamedUserAsync("Editor", "ann"), await _workflows.NamedUserAsync("Editor", "eve@example.com"));
        var id = await agent.CreateAsync();
        await _workflows.PumpAsync();
        await ann.TakeAsync(_workflows, id, "reject", comment: "No.");
        await editor.TakeAsync(_workflows, id, "submit");

        var state = (await CallAsync(agent, "workflow_state", new { type = "article", id }))!.Value;

        state.GetProperty("history").EnumerateArray().Select(move => move.GetProperty("by").GetString()).ShouldBe(["a user without a name", "ann", "a user without a name"]);
        state.GetRawText().ShouldNotContain("@");
    }

    // Each save of a draft in review is a row of the history, and a reviewer who has not read that it waits is told no more.
    [Fact]
    public async Task ReviewersAreToldAgainOnlyOnceTheyReadThatTheEntryWaits()
    {
        await _workflows.AddLocaleAsync("fr");
        var (agent, _) = await AgentAsync();
        var (ann, bob) = (await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await agent.CreateAsync();
        await _workflows.PumpAsync();
        await SaveAsync(1);
        (await ToldAsync(ann, bob)).ShouldBe((1, 1));

        await ann.RunAsync<WorkflowInbox, bool>(async inbox =>
        {
            await inbox.MarkReadAsync(new WorkflowReadRequest(null, All: true), Token);
            return true;
        });
        await SaveAsync(2);
        await SaveAsync(3);

        (await ToldAsync(ann, bob)).ShouldBe((2, 1));
        (await ann.WorkflowAsync(id)).History.Count(move => move.To == "review").ShouldBe(4);

        // Another locale is another thing to review.
        await agent.AddFrenchAsync(id);
        await _workflows.PumpAsync();
        (await ToldAsync(ann, bob)).ShouldBe((3, 2));

        async Task SaveAsync(int version)
        {
            _workflows.Host.Time.Advance(TimeSpan.FromSeconds(1));
            await agent.EditAsync(id, version, $"Title {version}");
            await _workflows.PumpAsync();
        }

        async Task<(int, int)> ToldAsync(TestActor one, TestActor other) =>
            ((await _workflows.NotificationsAsync(one)).Count, (await _workflows.NotificationsAsync(other)).Count);
    }

    // The state is of the version already, as an assignment or the event of another locale wrote it, and not by a review.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASaveWhoseStateWasRewrittenFirstGoesToTheStageStill(bool byAnAssignment)
    {
        await _workflows.AddLocaleAsync("fr");
        var (agent, client) = await AgentAsync();
        var (author, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.AddFrenchAsync(id);
        await author.TakeAsync(_workflows, id, "submit");
        await editor.TakeAsync(_workflows, id, "approve");
        await _workflows.PumpAsync();
        if (!byAnAssignment)
        {
            await author.In("fr").EditAsync(id, 1, "Deux");
        }

        await agent.EditAsync(id, 2, "Two");
        if (byAnAssignment)
        {
            (await editor.AssignAsync(_workflows, id, editor)).Stage.Name.ShouldBe("draft");
        }

        await _workflows.PumpAsync();
        var state = (await _workflows.StateAsync(id))!;
        (state.Stage, state.Version).ShouldBe(("review", 3));

        // Taken back by a person, it stays there when the event comes again.
        await editor.TakeAsync(_workflows, id, "reject", comment: "No.");
        await RedeliverAsync(agent, client, id, 3);
        (await _workflows.StateAsync(id))!.Stage.ShouldBe("draft");
    }

    // The stage of an edit is that of agents too, so a save moves only an entry that was elsewhere.
    [Fact]
    public async Task ASaveOfAnEntryThatIsAtTheStageMovesNothing()
    {
        await using var workflows = new WorkflowHost(plugin => plugin.Add("editorial", "Editorial review", flow => flow
            .Stage("draft", "Draft")
            .Stage("review", "In review")
            .Stage("approved", "Approved", stage => stage.RequiredForPublish())
            .Transition("submit", "draft", "review")
            .Transition("approve", "review", "approved")
            .OnEdit("review")
            .AgentDraftStage("review")
            .ForTypes("article")));
        var (agent, client) = AgentOf(workflows, await workflows.UserAsync("Super Admin"));
        var (author, editor) = (await workflows.UserAsync("Super Admin"), await workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.TakeAsync(workflows, id, "submit", assignees: editor);

        await agent.EditAsync(id, 1, "Two");
        await workflows.PumpAsync();

        var read = await editor.WorkflowAsync(id);
        (read.Stage.Name, read.EnteredVersion, read.Stale, read.History.Count, read.Assignees.Count).ShouldBe(("review", 2, false, 1, 1));
        (await workflows.NotificationsAsync()).ShouldHaveSingleItem().Kind.ShouldBe(NotificationKind.Assigned);

        await editor.TakeAsync(workflows, id, "approve");
        workflows.Host.Time.Advance(TimeSpan.FromSeconds(1));
        await agent.EditAsync(id, 2, "Three");
        await workflows.PumpAsync();
        var move = (await editor.WorkflowAsync(id)).History[0];
        (move.From, move.To, move.ClientId).ShouldBe(("approved", "review", client));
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
        tools[1].Description.ShouldContain("FCMS1823");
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

    // A workflow that asks for no stage gates nothing, whatever transitions there are.
    [Fact]
    public async Task WhatIsNextSaysThatTheDraftMayBePublished()
    {
        await using var workflows = new WorkflowHost(plugin => plugin.Add("light", "Light", flow => flow
            .Stage("draft", "Draft")
            .Stage("done", "Done")
            .Transition("finish", "draft", "done", transition => transition.AllowAgents())
            .Transition("reopen", "done", "draft")
            .ForTypes("article")));
        var (agent, _) = AgentOf(workflows, await workflows.UserAsync("Super Admin"));
        var ann = await workflows.NamedUserAsync("Editor", "ann");
        var id = await agent.CreateAsync();

        var draft = (await CallAsync(agent, "workflow_state", new { type = "article", id }))!.Value;
        draft.GetProperty("next").GetString().ShouldBe("The draft may be published at this version. Call workflow_transition with expectedVersion 1 and one of: finish.");
        await agent.TakeAsync(workflows, id, "finish", assignees: ann);
        var done = (await CallAsync(agent, "workflow_state", new { type = "article", id }))!.Value;
        done.GetProperty("next").GetString().ShouldBe("The draft may be published at this version. You may not take a transition from here now; somebody else may take: reopen. It is assigned to ann.");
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

    // The tools are listed for a type that is read in another locale than that of the connection.
    [Fact]
    public async Task ARefusalOfTheLocaleNamesThoseTheAgentMayUse()
    {
        foreach (var locale in (string[])["fr", "de", "it"])
        {
            await _workflows.AddLocaleAsync(locale);
        }

        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();
        await admin.AddFrenchAsync(id);
        var limited = new PermissionConstraints { Locales = ["fr", "de"] };
        var (agent, _) = AgentOf(await _workflows.UserAsync(("content.article.read", limited), ("content.article.update", limited), ("workflows.editorial.submit", null)));
        (await ListAsync(agent)).Select(tool => tool.Name).ShouldBe(["workflow_state", "workflow_transition"]);

        foreach (var locale in (string?[])[null, "en", "it"])
        {
            (await RefusalAsync("workflow_state", new { type = "article", id, locale })).ShouldBe(("locale", "FCMS2202", true));
            (await RefusalAsync("workflow_transition", new { type = "article", id, locale, transition = "submit", expectedVersion = 1 })).ShouldBe(("locale", "FCMS2202", true));
        }

        // One it may read nowhere is refused as before.
        (await RefusalAsync("workflow_state", new { type = "term", id })).ShouldBe(("type", "FCMS2202", false));
        var taken = (await CallAsync(agent, "workflow_transition", new { type = "article", id, locale = "fr", transition = "submit", expectedVersion = 1 }))!.Value;
        taken.GetProperty("stage").GetProperty("name").GetString().ShouldBe("review");
        taken.GetProperty("history")[0].GetProperty("workflow").GetString().ShouldBe("editorial");

        async Task<(string Path, string Code, bool NamesThem)> RefusalAsync(string tool, object arguments)
        {
            var error = (await Should.ThrowAsync<ValidationException>(() => CallAsync(agent, tool, arguments))).Errors.ShouldHaveSingleItem();
            return (error.Path, error.Code, error.Message.EndsWith(": fr, de.", StringComparison.Ordinal));
        }
    }

    // Submit leaves the first stage, which needs the update, and reject needs the read alone.
    [Fact]
    public async Task ARefusalOfTheLocaleOfATransitionNamesThoseWhereItWorks()
    {
        foreach (var locale in (string[])["fr", "de"])
        {
            await _workflows.AddLocaleAsync(locale);
        }

        var id = await (await _workflows.UserAsync("Super Admin")).CreateAsync();
        var reads = ("content.article.read", (PermissionConstraints?)new PermissionConstraints { Locales = ["fr", "de"] });
        var (submit, reject) = (("workflows.editorial.submit", (PermissionConstraints?)null), ("workflows.editorial.reject", (PermissionConstraints?)null));
        var (agent, _) = AgentOf(await _workflows.UserAsync(reads, ("content.article.update", new PermissionConstraints { Locales = ["fr"] }), submit, reject));
        var (reader, _) = AgentOf(await _workflows.UserAsync(reads, submit, reject));

        (await RefusalAsync(agent, "submit")).ShouldBe(("locale", "FCMS2202", "You may not read 'article' in this locale. Call again with 'locale' set to one you may update it in, which 'submit' needs: fr."));
        (await RefusalAsync(agent, "reject")).ShouldBe(("locale", "FCMS2202", "You may not read 'article' in this locale. Call again with 'locale' set to one you may read it in: fr, de."));
        (await RefusalAsync(reader, "submit")).ShouldBe(("type", "FCMS2202", "You may not read 'article' in this locale, and 'submit' works in no other: it needs the permission to update 'article', which you have in no locale. You may read it in: fr, de."));

        async Task<(string Path, string Code, string Message)> RefusalAsync(TestActor actor, string transition)
        {
            var error = (await Should.ThrowAsync<ValidationException>(() => CallAsync(actor, "workflow_transition", new { type = "article", id, transition, expectedVersion = 1 }))).Errors.ShouldHaveSingleItem();
            return (error.Path, error.Code, error.Message);
        }
    }

    private async Task<(TestActor Agent, string Client)> AgentAsync() => AgentOf(await _workflows.UserAsync("Super Admin"));

    private (TestActor Agent, string Client) AgentOf(TestActor user) => AgentOf(_workflows, user);

    // An agent that acts as the user, through a client with an id.
    internal static (TestActor Agent, string Client) AgentOf(WorkflowHost workflows, TestActor user)
    {
        var client = Guid.CreateVersion7();
        return (workflows.Host.As(new TestApiKey(client, "agent", ApiKeyClass.Management, "", Guid.Empty, "", user.Principal), Origin.Mcp), client.ToString());
    }

    private Task RedeliverAsync(TestActor agent, string client, Guid id, int version) => _workflows.DeliverSavedAsync(agent, client, id, version);

    private static Task<IReadOnlyList<McpToolDescriptor>> ListAsync(TestActor actor) =>
        actor.RunAsync<WorkflowTools, IReadOnlyList<McpToolDescriptor>>(async tools => await tools.ListToolsAsync(new McpListRequest(null!), Token));

    private static async Task<JsonElement?> CallAsync(TestActor actor, string tool, object arguments) =>
        (await actor.RunAsync<WorkflowTools, McpToolResult?>(async tools => await tools.CallToolAsync(new McpToolCall(null!, tool, JsonSerializer.SerializeToElement(arguments)), Token)))?.StructuredContent;
}
