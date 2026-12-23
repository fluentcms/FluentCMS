using System.Net;
using System.Text.Json.Nodes;
using FluentCMS.Core.Sites;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

public sealed class ApiTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new();

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task TheEndpointsReadAnEntryAndTakeItsTransitions()
    {
        using var client = await _workflows.ClientAsync();
        var id = await (await _workflows.UserAsync("Author")).CreateAsync();
        var entry = $"{Api}/entries/article/{id:D}";

        var list = await JsonAsync(await SendAsync(client, HttpMethod.Get, Api), HttpStatusCode.OK);
        list["items"]!.AsArray().Select(item => (string)item!["name"]!).ShouldBe(["editorial"]);
        var read = await JsonAsync(await SendAsync(client, HttpMethod.Get, entry + "?locale=en"), HttpStatusCode.OK);
        ((string)read["stage"]!["name"]!, (int)read["version"]!, (bool)read["gate"]!["open"]!).ShouldBe(("draft", 1, false));

        var moved = await JsonAsync(await SendAsync(client, HttpMethod.Post, entry + "/transitions/submit", new { expectedVersion = 1, comment = "Ready." }), HttpStatusCode.OK);
        ((string)moved["stage"]!["name"]!, (string)moved["history"]![0]!["comment"]!, (string)moved["history"]![0]!["origin"]!).ShouldBe(("review", "Ready.", "api"));

        await ProblemAsync(client, entry + "/transitions/submit", new { expectedVersion = 1 }, HttpStatusCode.Conflict, "FCMS1823");
        await ProblemAsync(client, entry + "/transitions/approve", new { expectedVersion = 9 }, HttpStatusCode.Conflict, "FCMS1824");
        await ProblemAsync(client, entry + "/transitions/approve", new { expectedVersion = 1 }, HttpStatusCode.Forbidden, "FCMS1827");
        await ProblemAsync(client, entry + "/transitions/reject", new { expectedVersion = 1 }, HttpStatusCode.UnprocessableEntity, "FCMS1825");
        await ProblemAsync(client, entry + "/transitions/other", new { expectedVersion = 1 }, HttpStatusCode.NotFound, "FCMS1822");
        await ProblemAsync(client, entry + "/transitions/reject", new { comment = "No." }, HttpStatusCode.UnprocessableEntity, "FCMS1830");
        await ProblemAsync(client, $"{Api}/entries/article/{Guid.CreateVersion7():D}/transitions/submit", new { expectedVersion = 1 }, HttpStatusCode.NotFound, "FCMS3104");
    }

    // Over HTTP as a signed-in user, whose notifications these are, and as a key, which has none.
    [Fact]
    public async Task TheEndpointsAssignAndReadTheQueueAndTheNotifications()
    {
        var editor = await _workflows.Host.CreateUserAsync("Editor", cancellationToken: Token);
        using var user = await _workflows.Host.AsUserAsync(editor);
        using var key = await _workflows.ClientAsync();
        var id = await (await _workflows.UserAsync("Author")).CreateAsync();
        var entry = $"{Api}/entries/article/{id:D}";

        await JsonAsync(await SendAsync(key, HttpMethod.Post, entry + "/transitions/submit", new { expectedVersion = 1 }), HttpStatusCode.OK);
        var assigned = await JsonAsync(await SendAsync(key, HttpMethod.Put, entry + "/assignees", new { assignees = new[] { editor.Id } }), HttpStatusCode.OK);
        ((Guid)assigned["assignees"]![0]!["id"]!).ShouldBe(editor.Id);

        var queue = await JsonAsync(await SendAsync(user, HttpMethod.Get, Api + "/queue?assignee=me&stage=review&type=article&locale=en&pageSize=5"), HttpStatusCode.OK);
        ((Guid)queue["items"]![0]!["entryId"]!, (string)queue["items"]![0]!["enteredBy"]!["kind"]!, queue["nextCursor"]).ShouldBe((id, "apiKey", null));
        var inbox = await JsonAsync(await SendAsync(user, HttpMethod.Get, Api + "/notifications"), HttpStatusCode.OK);
        ((string)inbox["items"]![0]!["kind"]!, (string)inbox["items"]![0]!["label"]!).ShouldBe(("assigned", "One"));
        (await SendAsync(user, HttpMethod.Post, Api + "/notifications/read", new { all = true })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await JsonAsync(await SendAsync(user, HttpMethod.Get, Api + "/notifications"), HttpStatusCode.OK))["items"]!.AsArray().ShouldAllBe(item => item!["readAt"] != null);
        ((bool)(await JsonAsync(await SendAsync(user, HttpMethod.Put, Api + "/me/preferences", new { email = false }), HttpStatusCode.OK))["email"]!).ShouldBeFalse();
        ((bool)(await JsonAsync(await SendAsync(user, HttpMethod.Get, Api + "/me/preferences"), HttpStatusCode.OK))["email"]!).ShouldBeFalse();

        ((string)(await JsonAsync(await SendAsync(key, HttpMethod.Get, Api + "/notifications"), HttpStatusCode.Forbidden))["code"]!).ShouldBe("FCMS1833");
        ((string)(await JsonAsync(await SendAsync(key, HttpMethod.Put, entry + "/assignees", new { assignees = new[] { Guid.CreateVersion7() } }), HttpStatusCode.UnprocessableEntity))["errors"]![0]!["code"]!).ShouldBe("FCMS1832");
    }

    [Fact]
    public async Task TheDefinitionsNameTheStageOfAnAgentsDraftAndTheRulesOfEachStep()
    {
        await using var workflows = new WorkflowHost(plugin => plugin
            .Add("editorial", "Editorial review", flow => flow
                .Stage("draft", "Draft").Stage("review", "In review").Stage("approved", "Approved", stage => stage.RequiredForPublish())
                .Transition("submit", "draft", "review", transition => transition.AllowAgents())
                .Transition("approve", "review", "approved")
                .AgentDraftStage("review")
                .ForTypes("article"))
            .Add("plain", "Plain", flow => flow.Stage("open", "Open")));
        using var manager = await workflows.ClientAsync();
        using var editor = await workflows.ClientAsync("Editor");

        var definitions = await JsonAsync(await SendAsync(manager, HttpMethod.Get, Api + "/definitions"), HttpStatusCode.OK);

        JsonNode.DeepEquals(definitions, JsonNode.Parse("""
            {
              "items": [
                {
                  "name": "editorial", "displayName": "Editorial review",
                  "stages": [
                    { "name": "draft", "displayName": "Draft", "requiredForPublish": false },
                    { "name": "review", "displayName": "In review", "requiredForPublish": false },
                    { "name": "approved", "displayName": "Approved", "requiredForPublish": true }
                  ],
                  "transitions": [
                    { "name": "submit", "from": "draft", "to": "review", "commentRequired": false, "fourEyes": false, "allowAgents": true },
                    { "name": "approve", "from": "review", "to": "approved", "commentRequired": false, "fourEyes": true, "allowAgents": false }
                  ],
                  "onEdit": "draft", "agentDraftStage": "review", "types": ["article"]
                },
                { "name": "plain", "displayName": "Plain", "stages": [{ "name": "open", "displayName": "Open", "requiredForPublish": false }], "transitions": [], "onEdit": "open", "agentDraftStage": null, "types": [] }
              ]
            }
            """)).ShouldBeTrue(definitions.ToJsonString());
        (await SendAsync(editor, HttpMethod.Get, Api + "/definitions")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // The gate reaches a client of the entry itself, with the code of the plugin beside core's.
    [Fact]
    public async Task APublishOfADraftWithoutItsReviewAnswersTheProblemOfTheGate()
    {
        using var client = await _workflows.ClientAsync("Editor");
        var id = await (await _workflows.UserAsync("Author")).CreateAsync();

        var problem = await JsonAsync(await SendAsync(client, HttpMethod.Post, $"/api/management/v1/content/article/{id:D}/publish"), HttpStatusCode.Conflict);
        ((string)problem["code"]!, (string)problem["errors"]![0]!["code"]!).ShouldBe(("FCMS2413", "FCMS1820"));
    }

    [Fact]
    public async Task AnonymousCallersAreTurnedAwayAndADisabledSiteHasNoEndpoints()
    {
        using var anonymous = _workflows.Host.CreateClient();
        using var delivery = await _workflows.ClientAsync(keyClass: Testing.ApiKeyClass.Delivery);
        using var client = await _workflows.ClientAsync();

        (await SendAsync(anonymous, HttpMethod.Get, Api)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(delivery, HttpMethod.Get, Api)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await _workflows.SetEnabledAsync(false);
        (await SendAsync(client, HttpMethod.Get, Api)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheActivityLogNamesTheMoveAndNotItsComment()
    {
        var author = await _workflows.UserAsync("Author");
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit", comment: "Between us.");

        var row = (await _workflows.ActivityAsync("workflows.stage_changed")).ShouldHaveSingleItem();

        (row.ActorId, row.SiteId, row.TargetType, row.TargetId, row.Locale).ShouldBe((author.Principal.Id, DefaultSite.Id, "article", id.ToString("D"), "en"));
        JsonNode.DeepEquals(
            JsonNode.Parse(row.Details!),
            JsonNode.Parse("""{ "version": "1", "workflow": "editorial", "transition": "submit", "from": "draft", "to": "review" }""")).ShouldBeTrue(row.Details);
    }

    [Fact]
    public async Task TheSettingsAreaTakesTheWorkflowOfAType()
    {
        using var client = await _workflows.ClientAsync();

        using var put = new HttpRequestMessage(HttpMethod.Put, new Uri("/api/management/v1/settings/workflows", UriKind.Relative)) { Content = System.Net.Http.Json.JsonContent.Create(new { types = new { page = "legal" } }) };
        put.Headers.TryAddWithoutValidation("If-Match", "\"0\"");
        await JsonAsync(await client.SendAsync(put, Token), HttpStatusCode.OK);

        var list = await JsonAsync(await SendAsync(client, HttpMethod.Get, Api), HttpStatusCode.OK);
        list["items"]!.AsArray().Select(item => ((string)item!["name"]!, string.Join(',', item["types"]!.AsArray()))).ShouldBe([("editorial", "article,term"), ("legal", "page")]);
    }

    private static async Task ProblemAsync(HttpClient client, string path, object body, HttpStatusCode status, string code)
    {
        var problem = await JsonAsync(await SendAsync(client, HttpMethod.Post, path, body), status);
        var codes = (problem["errors"]?.AsArray() ?? []).Select(error => (string?)error!["code"]).Prepend((string?)problem["code"]);
        codes.ShouldContain(code);
    }
}
