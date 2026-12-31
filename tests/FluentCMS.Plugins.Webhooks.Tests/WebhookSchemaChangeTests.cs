using System.Net;
using System.Net.Http.Json;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Webhooks.Tests.WebhookTesting;

namespace FluentCMS.Plugins.Webhooks.Tests;

// The types of a webhook on a host whose schema is replaced while it runs.
public sealed class WebhookSchemaChangeTests
{
    private const string Event = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }] }""";

    private const string RetiredEvent = """{ "collections": [{ "name": "event", "id": "tevent01", "retired": true, "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";

    private static readonly string[] Published = ["content.published"];
    private static readonly string[] EventOnly = ["event"];

    [Fact]
    public async Task AWebhookMayNameATypeThatAppearedAndNoneThatIsRetired()
    {
        await using var receiver = await TestReceiver.StartAsync();
        await using var host = Host();
        await MaintainedAsync(host);
        using var client = await AdminAsync(host);
        var body = new { name = "events", url = receiver.Url().ToString(), events = Published, types = EventOnly };
        await RefusedAsync();

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);

        var webhook = Id(await CreateAsync(client, body));
        var content = host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).Content();
        var id = (Guid)(await content.CreateAsync("event", new ContentDocument { ["title"] = "Launch" }, Token))["id"]!;
        await content.PublishAsync("event", id, cancellationToken: Token);
        await PumpAsync(host);
        receiver.Requests.ShouldHaveSingleItem();

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RetiredEvent), Token);

        await RefusedAsync();
        var address = new Uri($"/api/management/v1/webhooks/{webhook:D}", UriKind.Relative);
        using var changed = await ChangeAsync(client, address, body);
        changed.IsSuccessStatusCode.ShouldBeFalse();
        using var read = await client.GetAsync(address, Token);
        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TextAsync(read)).ShouldContain("\"types\":[\"event\"]");

        async Task RefusedAsync()
        {
            using var response = await client.PostAsJsonAsync(new Uri("/api/management/v1/webhooks", UriKind.Relative), body, Token);
            response.IsSuccessStatusCode.ShouldBeFalse();
            (await TextAsync(response)).ShouldContain("\"path\":\"types");
        }
    }
}
