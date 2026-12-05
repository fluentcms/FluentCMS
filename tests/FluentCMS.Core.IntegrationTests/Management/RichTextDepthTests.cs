using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Testing;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Management;

// A document as deep as the rich text field accepts is answered by every route that writes the entry out, where the default
// depth of 64 of the host's JSON options answered 500 FCMS3199 after the write was stored (#3608).
public sealed class RichTextDepthTests : IAsyncLifetime
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;
    private static readonly JsonDocumentOptions Deep = new() { MaxDepth = 512 };

    private readonly FluentCmsTestHost _host = new FluentCmsTestHost().WithContentTypes<Bulletin>();
    private HttpClient _editor = null!;
    private HttpClient _delivery = null!;

    public async ValueTask InitializeAsync()
    {
        _editor = await _host.AsUserAsync(await _host.CreateUserAsync("Editor"));
        _delivery = _host.AsKey(await _host.CreateApiKeyAsync(ApiKeyClass.Delivery, "Editor", cancellationToken: Token));
    }

    public async ValueTask DisposeAsync()
    {
        _editor.Dispose();
        _delivery.Dispose();
        await _host.DisposeAsync();
    }

    // Nested blockquotes round a paragraph: a JSON depth of 2 * quotes + 3, so 62 is the deepest the field accepts.
    private static string Quoted(int quotes) =>
        """{"type":"doc","content":[""" + string.Concat(Enumerable.Repeat("""{"type":"blockquote","content":[""", quotes))
        + """{"type":"paragraph"}""" + string.Concat(Enumerable.Repeat("]}", quotes)) + "]}";

    private static string Body(int quotes, string? related = null) =>
        $$"""{"title":"Deep","body":{{Quoted(quotes)}},"related":{{(related is null ? "null" : $"\"{related}\"")}}}""";

    private static void ShouldHoldTheDocument(JsonNode? entry, int quotes) =>
        JsonNode.DeepEquals(entry!["body"], JsonNode.Parse(Quoted(quotes), documentOptions: Deep)).ShouldBeTrue();

    private static async Task<JsonNode> SendAsync(HttpClient client, HttpMethod method, string path, HttpStatusCode expected, string? json = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(expected, text);
        return JsonNode.Parse(text, documentOptions: Deep)!;
    }

    private Task<JsonNode> ManageAsync(HttpMethod method, string path, HttpStatusCode expected, string? json = null, string? ifMatch = null) =>
        SendAsync(_editor, method, "/api/management/v1/content/" + path, expected, json, ifMatch);

    private Task<JsonNode> DeliverAsync(string path) => SendAsync(_delivery, HttpMethod.Get, "/api/delivery/v1/" + path, HttpStatusCode.OK);

    [Fact]
    public async Task EveryRouteAnswersAnEntryAsDeepAsItIsStored()
    {
        var created = await ManageAsync(HttpMethod.Post, "bulletin", HttpStatusCode.Created, Body(62));
        ShouldHoldTheDocument(created, 62);
        var id = created["id"]!.GetValue<string>();

        ShouldHoldTheDocument(await ManageAsync(HttpMethod.Get, $"bulletin/{id}", HttpStatusCode.OK), 62);
        ShouldHoldTheDocument((await ManageAsync(HttpMethod.Get, "bulletin", HttpStatusCode.OK))["items"]![0], 62);
        ShouldHoldTheDocument(await ManageAsync(HttpMethod.Put, $"bulletin/{id}", HttpStatusCode.OK, Body(61), "\"1\""), 61);

        var stale = await ManageAsync(HttpMethod.Put, $"bulletin/{id}", HttpStatusCode.PreconditionFailed, Body(62), "\"1\"");
        ShouldHoldTheDocument(stale["current"], 61);

        var bulk = await ManageAsync(HttpMethod.Post, "bulletin/bulk", HttpStatusCode.OK, $$"""{ "operation": "update", "items": [ { "id": "{{id}}", "patch": { "title": "Stale" }, "expectedVersion": 1 } ] }""");
        bulk["items"]![0]!["problem"]!["status"]!.GetValue<int>().ShouldBe(412);

        ShouldHoldTheDocument((await ManageAsync(HttpMethod.Post, $"bulletin/{id}/publish", HttpStatusCode.OK, ifMatch: "\"2\""))["entry"], 61);
        ShouldHoldTheDocument(await ManageAsync(HttpMethod.Get, $"bulletin/{id}/versions/1", HttpStatusCode.OK), 62);
        (await ManageAsync(HttpMethod.Get, $"bulletin/{id}/versions/1/diff/2", HttpStatusCode.OK))["changes"]!.AsArray().ShouldNotBeEmpty();

        ShouldHoldTheDocument(await DeliverAsync($"bulletin/{id}"), 61);
        ShouldHoldTheDocument((await DeliverAsync("bulletin"))["items"]![0], 61);

        var linking = (await ManageAsync(HttpMethod.Post, "bulletin", HttpStatusCode.Created, Body(62, id)))["id"]!.GetValue<string>();
        await ManageAsync(HttpMethod.Post, $"bulletin/{linking}/publish", HttpStatusCode.OK, ifMatch: "\"1\"");
        ShouldHoldTheDocument((await DeliverAsync($"bulletin/{linking}?populate=related"))["related"], 61);
    }
}
