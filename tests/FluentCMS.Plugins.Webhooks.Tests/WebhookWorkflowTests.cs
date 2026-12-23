using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Sites;
using FluentCMS.Events;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Schema;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Webhooks.Tests.WebhookTesting;

namespace FluentCMS.Plugins.Webhooks.Tests;

// The events of a workflow are the SDK's, so a webhook subscribes to them whether or not the workflows plugin is in the host.
public sealed class WebhookWorkflowTests(WebhookFixture hosts) : IClassFixture<WebhookFixture>
{
    private static readonly string[] Events = ["content.stage_changed", "content.assigned"];

    [Fact]
    public async Task AMoveIsDeliveredWithItsStagesAndNothingElseOfTheReview()
    {
        await using var receiver = await TestReceiver.StartAsync();
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        await CreateAsync(client, new { name = "reviews", url = receiver.Url().ToString(), events = Events.Take(1) });
        var entry = Guid.CreateVersion7();

        await RaiseAsync(host, new SiteId(DefaultSite.Id), new EntryStageChangedEvent("article", entry, "fr", 3, "editorial", "submit", "draft", "review"));

        var body = JsonNode.Parse(receiver.Requests.ShouldHaveSingleItem().Body)!;
        ((string)body["event"]!).ShouldBe("content.stage_changed");
        JsonNode.DeepEquals(body["data"], JsonNode.Parse($$"""
            { "type": "article", "documentId": "{{entry}}", "locale": "fr", "version": 3, "workflow": "editorial", "transition": "submit", "fromStage": "draft", "toStage": "review" }
            """)).ShouldBeTrue(body["data"]!.ToJsonString());
        ((string)body["links"]!["management"]!).ShouldBe($"api/management/v1/content/article/{entry:D}");
    }

    // An edit takes no transition, and one that assigns an entry to nobody says so.
    [Fact]
    public async Task AnAssignmentIsDeliveredWithTheIdsOfTheUsersAlone()
    {
        await using var receiver = await TestReceiver.StartAsync();
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        await CreateAsync(client, new { name = "reviews", url = receiver.Url().ToString(), events = Events });
        var (entry, user) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        await RaiseAsync(
            host,
            new SiteId(DefaultSite.Id),
            new EntryAssignedEvent("article", entry, "", 3, "editorial", [user]),
            new EntryAssignedEvent("article", entry, "", 3, "editorial", []),
            new EntryStageChangedEvent("article", entry, "", 4, "editorial", null, "review", "draft"));

        var data = receiver.Requests.Select(request => JsonNode.Parse(request.Body)!["data"]!.AsObject()).ToList();
        data.Count.ShouldBe(3);
        data.Count(item => JsonNode.DeepEquals(item, JsonNode.Parse($$"""{ "type": "article", "documentId": "{{entry}}", "locale": "", "version": 3, "workflow": "editorial", "assigneeIds": ["{{user}}"] }"""))).ShouldBe(1);
        data.Count(item => item["assigneeIds"] is JsonArray { Count: 0 }).ShouldBe(1);
        data.Single(item => item.ContainsKey("transition"))["transition"].ShouldBeNull();
    }

    // From the request that assigns an entry to the body the webhook gets.
    [Fact]
    public async Task AnAssignmentInAWorkflowReachesTheWebhook()
    {
        await using var receiver = await TestReceiver.StartAsync();
        await using var host = Host(configure: cms =>
        {
            cms.Jobs.Options.Queues["mail"] = 0;
            cms.AddPlugin<WorkflowsPlugin>(workflows => workflows.Add("editorial", "Editorial review", workflow => workflow
                .Stage("draft", "Draft")
                .Stage("approved", "Approved", stage => stage.RequiredForPublish())
                .Transition("approve", "draft", "approved")
                .ForTypes("article")));
        });
        using var client = await AdminAsync(host);
        await CreateAsync(client, new { name = "reviews", url = receiver.Url().ToString(), events = Events });
        var editor = await host.CreateUserAsync(BuiltInRoles.EditorName, cancellationToken: Token);
        using var created = await client.PostAsJsonAsync(new Uri("/api/management/v1/content/article", UriKind.Relative), new { title = "One" }, Token);
        var entry = Id(JsonNode.Parse(await TextAsync(created))!);

        using var assigned = await client.PutAsJsonAsync(new Uri($"/api/management/v1/workflows/entries/article/{entry}/assignees", UriKind.Relative), new { assignees = new[] { editor.Id } }, Token);
        assigned.IsSuccessStatusCode.ShouldBeTrue(await TextAsync(assigned));
        await PumpAsync(host);

        var request = receiver.Requests.ShouldHaveSingleItem();
        request.Body.ShouldNotContain("@");
        var body = JsonNode.Parse(request.Body)!;
        ((string)body["event"]!, (string)body["origin"]!, (string)body["actor"]!["kind"]!).ShouldBe(("content.assigned", "api", "apiKey"));
        JsonNode.DeepEquals(body["data"], JsonNode.Parse($$"""
            { "type": "article", "documentId": "{{entry}}", "locale": "", "version": 1, "workflow": "editorial", "assigneeIds": ["{{editor.Id}}"] }
            """)).ShouldBeTrue(body["data"]!.ToJsonString());
    }

    // An invited user has the address of the invitation as a user name until they choose another.
    [Theory]
    [InlineData("ada@example.com", "")]
    [InlineData("Ada", "Ada")]
    public async Task ADeliveryNamesTheActorButByNoAddress(string name, string sent)
    {
        var host = await hosts.HostAsync();
        var schema = host.Services.GetRequiredService<SchemaModel>();
        var user = Guid.CreateVersion7();
        var source = new EventSource(host.Time.GetUtcNow(), DefaultSite.Id, user, name, PrincipalKind.AdminUser, Origin.Admin, "");
        EntryEvent[] raised =
        [
            new EntryStageChangedEvent("article", Guid.CreateVersion7(), "", 1, "editorial", "submit", "draft", "review") { Source = source },
            new EntryAssignedEvent("article", Guid.CreateVersion7(), "", 1, "editorial", [user]) { Source = source },
        ];

        foreach (var message in raised)
        {
            var text = WebhookPayload.Of(message, WebhookEvents.Names[message.GetType()], schema);
            text.ShouldNotContain("@");
            var actor = JsonNode.Parse(text)!["actor"]!;
            ((Guid)actor["id"]!, (string)actor["name"]!).ShouldBe((user, sent));
        }
    }

    // As with every event of an entry: the webhooks of the site it happened in, a type every site shares too, and of the
    // types the webhook names.
    [Fact]
    public async Task OnlyTheWebhooksOfTheSiteAndTheTypeGetTheEvent()
    {
        await using var receiver = await TestReceiver.StartAsync();
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        await CreateAsync(client, new { name = "terms", url = receiver.Url().ToString(), events = Events, types = new List<string> { "term" } });
        SiteId other;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            other = new SiteId((await scope.ServiceProvider.GetRequiredService<SiteManager>().CreateAsync("Docs", $"docs-{Guid.NewGuid():N}", "en", Token)).Id);
        }

        var (here, there) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await RaiseAsync(host, other, Moved("term", there), new EntryAssignedEvent("term", there, "", 1, "editorial", []));
        await RaiseAsync(host, new SiteId(DefaultSite.Id), Moved("article", there), Moved("term", here));

        var body = JsonNode.Parse(receiver.Requests.ShouldHaveSingleItem().Body)!;
        ((Guid)body["data"]!["documentId"]!, (Guid)body["site"]!).ShouldBe((here, DefaultSite.Id));

        static EntryStageChangedEvent Moved(string type, Guid entry) => new(type, entry, "", 1, "editorial", "submit", "draft", "review");
    }

    private static async Task RaiseAsync(FluentCmsTestHost host, SiteId site, params CmsEvent[] raised)
    {
        await using (var scope = host.Services.CreateAsyncScope())
        using (SystemOperation.Begin(scope.ServiceProvider.GetRequiredService<IOperationContextAccessor>(), scope.ServiceProvider.GetRequiredService<TimeProvider>(), Origin.Job, site))
        {
            var events = scope.ServiceProvider.GetRequiredService<IEventBus>();
            foreach (var message in raised)
            {
                await events.PublishAsync(message, Token);
            }
        }

        await PumpAsync(host);
    }
}
