using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.IntegrationTests.Delivery;
using FluentCMS.Testing;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Schema;

// The surfaces of core on a type that a running host gets, and on one that is retired. The types with entries have a table.
public class SchemaSurfaceTests
{
    private const string Event = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "required": true }] }] }""";

    private const string RetiredEvent = """{ "collections": [{ "name": "event", "id": "tevent01", "retired": true, "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";

    private static readonly string[] EventOnly = ["event"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ATypeThatAppearsIsCoveredByAWildcardGrantAndByNoOther()
    {
        await using var host = Host();
        await host.CreateRoleAsync("all", ["content.*.*"], Token);
        await host.CreateRoleAsync("notes", ["content.note.*"], Token);
        using var all = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "all", cancellationToken: Token));
        using var notes = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "notes", cancellationToken: Token));
        using var admin = await AdminAsync(host);
        using var anonymous = host.CreateClient();
        (await RoleAsync(admin, "early")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);

        var id = await PublishedAsync(all);
        (await notes.GetAsync(Content("event"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await notes.GetAsync(Content("note"), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync(Delivery($"event/{id}"), Token)).IsSuccessStatusCode.ShouldBeFalse();
        (await RoleAsync(admin, "events")).StatusCode.ShouldBe(HttpStatusCode.Created);
        using var events = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Delivery, "events", cancellationToken: Token));
        (await events.GetAsync(Delivery($"event/{id}"), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        Types(await ReadAsync(all, Api("me/access"))).ShouldContain("event");
        Types(await ReadAsync(notes, Api("me/access"))).ShouldNotContain("event");

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RetiredEvent), Token);

        (await all.GetAsync(Content("event"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await events.GetAsync(Delivery($"event/{id}"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        Types(await ReadAsync(all, Api("me/access"))).ShouldNotContain("event");
        (await RoleAsync(admin, "late")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task TheTypesOfAnApiKeyAreCheckedAgainstTheSchemaInForce()
    {
        await using var host = Host();
        using var admin = await AdminAsync(host);
        await CodeAsync(await KeyAsync(admin), "FCMS3012");

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);

        var id = await PublishedAsync(admin);
        using var created = await KeyAsync(admin);
        var text = await created.Content.ReadAsStringAsync(Token);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, text);
        using var key = host.CreateClient();
        key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", JsonNode.Parse(text)!["secret"]!.GetValue<string>());
        (await key.GetAsync(Delivery($"event/{id}"), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RetiredEvent), Token);

        (await key.GetAsync(Delivery($"event/{id}"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await CodeAsync(await KeyAsync(admin), "FCMS3012");

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        (await key.GetAsync(Delivery($"event/{id}"), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task APreviewTokenAndThePreviewTemplatesFollowTheSchema()
    {
        await using var host = Host();
        using var admin = await AdminAsync(host);
        await CodeAsync(await TemplateAsync(admin), "FCMS3032");

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);

        using var saved = await TemplateAsync(admin);
        saved.IsSuccessStatusCode.ShouldBeTrue(await saved.Content.ReadAsStringAsync(Token));
        var id = await CreatedAsync(admin);
        using var minted = await admin.PostAsync(Content($"event/{id}/preview-token"), null, Token);
        var issued = JsonNode.Parse(await minted.Content.ReadAsStringAsync(Token))!;
        minted.IsSuccessStatusCode.ShouldBeTrue(issued.ToJsonString());
        issued["url"]!.GetValue<string>().ShouldStartWith($"https://www.example.com/{id}?");
        using var preview = host.CreateClient();
        preview.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Preview", issued["token"]!.GetValue<string>());
        (await ReadAsync(preview, Delivery($"event/{id}?status=draft")))["title"]!.GetValue<string>().ShouldBe("Launch");

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RetiredEvent), Token);

        (await preview.GetAsync(Delivery($"event/{id}?status=draft"), Token)).IsSuccessStatusCode.ShouldBeFalse();
        (await admin.PostAsync(Content($"event/{id}/preview-token"), null, Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ACachedAnswerOfARetiredTypeIsNotServed()
    {
        await using var host = Host();
        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        using var admin = await AdminAsync(host);
        using var delivery = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Delivery, BuiltInRoles.SuperAdminName, cancellationToken: Token));
        var id = await PublishedAsync(admin);
        await ReadAsync(delivery, Delivery($"event/{id}"));
        await ReadAsync(delivery, Delivery($"event/{id}"));

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RetiredEvent), Token);

        (await delivery.GetAsync(Delivery($"event/{id}"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static FluentCmsTestHost Host() => new FluentCmsTestHost().WithContentTypes<Note, Topic>();

    private static async Task<HttpClient> AdminAsync(FluentCmsTestHost host) =>
        host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.SuperAdminName, cancellationToken: Token));

    private static Task<HttpResponseMessage> RoleAsync(HttpClient admin, string name) =>
        admin.PostAsJsonAsync(Api("roles"), new { name, grants = new[] { new { permission = "content.event.read" } } }, Token);

    private static Task<HttpResponseMessage> KeyAsync(HttpClient admin) =>
        admin.PostAsJsonAsync(Api("api-keys"), new { name = "events", @class = "delivery", roleId = BuiltInRoles.SuperAdmin, typeNames = EventOnly }, Token);

    private static async Task<HttpResponseMessage> TemplateAsync(HttpClient admin)
    {
        using var read = await admin.GetAsync(Api("settings/preview/defaults"), Token);
        using var request = new HttpRequestMessage(HttpMethod.Put, Api("settings/preview/defaults"))
        {
            Content = JsonContent.Create(new { templates = new Dictionary<string, string> { ["event"] = "https://www.example.com/{id}?token={token}" } }),
        };
        if (read.Headers.ETag is { } tag)
        {
            request.Headers.IfMatch.Add(tag);
        }

        return await admin.SendAsync(request, Token);
    }

    private static async Task CodeAsync(HttpResponseMessage response, string code)
    {
        using (response)
        {
            response.IsSuccessStatusCode.ShouldBeFalse();
            (await response.Content.ReadAsStringAsync(Token)).ShouldContain(code);
        }
    }

    private static async Task<string> CreatedAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(Content("event"), new JsonObject { ["title"] = "Launch" }, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, text);
        return JsonNode.Parse(text)!["id"]!.GetValue<string>();
    }

    private static async Task<string> PublishedAsync(HttpClient client)
    {
        var id = await CreatedAsync(client);
        (await client.PostAsync(Content($"event/{id}/publish"), null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return id;
    }

    private static async Task<JsonObject> ReadAsync(HttpClient client, Uri address)
    {
        using var response = await client.GetAsync(address, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!.AsObject();
    }

    private static List<string> Types(JsonObject access) => [.. access["types"]!.AsObject().Select(type => type.Key)];

    private static Uri Api(string path) => new($"/api/management/v1/{path}", UriKind.Relative);

    private static Uri Content(string path) => Api($"content/{path}");

    private static Uri Delivery(string path) => new($"/api/delivery/v1/{path}", UriKind.Relative);
}
