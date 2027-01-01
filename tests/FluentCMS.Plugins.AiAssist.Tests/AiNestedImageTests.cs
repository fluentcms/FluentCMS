using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Schema;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.AiAssist.Tests.AiTesting;

namespace FluentCMS.Plugins.AiAssist.Tests;

// altText for a field takes an image that the draft refers to inside a component, a block or an inline block, at any depth,
// for a type written in C# and one defined at run time (#3997).
public sealed class AiNestedImageTests : IAsyncLifetime
{
    private const string Leaflet = """
        {
          "collections": [{ "name": "leaflet", "id": "tleaf001", "fields": [
            { "name": "title", "id": "fleaf002", "type": "text" },
            { "name": "summary", "id": "fleaf003", "type": "longText" },
            { "name": "cover", "id": "fleaf004", "type": "component", "component": "leaflet-card" },
            { "name": "cards", "id": "fleaf005", "type": "component", "component": "leaflet-card", "multiple": true },
            { "name": "sections", "id": "fleaf006", "type": "blocks", "blocks": ["leaflet-panel"] },
            { "name": "body", "id": "fleaf007", "type": "richText", "blocks": ["leaflet-panel"] }
          ] }],
          "components": [
            { "name": "leaflet-card", "id": "tleaf008", "fields": [
              { "name": "image", "id": "fleaf009", "type": "media" },
              { "name": "images", "id": "fleaf010", "type": "media", "multiple": true },
              { "name": "text", "id": "fleaf011", "type": "richText" },
              { "name": "data", "id": "fleaf012", "type": "json" },
              { "name": "caption", "id": "fleaf013", "type": "component", "component": "leaflet-caption" },
              { "name": "captions", "id": "fleaf014", "type": "component", "component": "leaflet-caption", "multiple": true }
            ] },
            { "name": "leaflet-caption", "id": "tleaf015", "fields": [{ "name": "logo", "id": "fleaf016", "type": "media" }, { "name": "note", "id": "fleaf017", "type": "richText" }] }
          ],
          "blocks": [{ "name": "leaflet-panel", "id": "tleaf018", "fields": [
            { "name": "image", "id": "fleaf019", "type": "media" },
            { "name": "note", "id": "fleaf020", "type": "richText" },
            { "name": "card", "id": "fleaf021", "type": "component", "component": "leaflet-card" }
          ] }]
        }
        """;

    private readonly AiHost _ai = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> Types => new() { { "brochure", "panel" }, { "leaflet", "leaflet-panel" } };

    public ValueTask InitializeAsync()
    {
        var schema = _ai.Services.GetRequiredService<SchemaAccessor>();
        schema.Swap(SchemaComposition.Compose(schema.Current, Leaflet));
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _ai.DisposeAsync();

    // Each place holds an image of its own; taken out of the draft, the image is no longer the entry's.
    [Theory]
    [MemberData(nameof(Types))]
    public async Task AltTextFindsAnImageInEachPlaceBelowAFieldUntilItIsRemoved(string type, string panel)
    {
        var site = await _ai.SiteAsync(settings => (settings.AssetAltText, settings.Fields[type]) = (true, ["summary"]));
        using var admin = await _ai.AdminAsync(site);
        Dictionary<string, Guid> images = [];
        async Task<Guid> ImageAsync(string place) => images[place] = await UploadAsync(admin, $"{images.Count}.png", Picture(40, 20));

        var fields = new JsonObject
        {
            ["title"] = "Harbour",
            ["cover"] = new JsonObject
            {
                ["image"] = await ImageAsync("a component"),
                ["images"] = new JsonArray(await ImageAsync("a list in a component"), await ImageAsync("the end of a list in a component")),
                ["text"] = Showing(await ImageAsync("rich text in a component")),
                ["caption"] = new JsonObject { ["logo"] = await ImageAsync("a component in a component") },
                ["captions"] = new JsonArray(new JsonObject { ["note"] = Showing(await ImageAsync("rich text in a repeated component in a component")) }),
            },
            ["cards"] = new JsonArray(
                new JsonObject { ["text"] = Showing(await ImageAsync("rich text in a repeated component")) },
                new JsonObject { ["image"] = await ImageAsync("a repeated component") }),
            ["sections"] = new JsonArray(new JsonObject
            {
                ["type"] = panel,
                ["image"] = await ImageAsync("a block"),
                ["note"] = Showing(await ImageAsync("rich text in a block")),
                ["card"] = new JsonObject
                {
                    ["images"] = new JsonArray(await ImageAsync("a list in a component in a block")),
                    ["caption"] = new JsonObject { ["logo"] = await ImageAsync("a component in a component in a block") },
                },
            }),
            ["body"] = Inline(panel, new JsonObject
            {
                ["image"] = await ImageAsync("an inline block"),
                ["note"] = Showing(await ImageAsync("rich text in an inline block")),
                ["card"] = new JsonObject
                {
                    ["captions"] = new JsonArray(new JsonObject { ["logo"] = await ImageAsync("a repeated component in a component in an inline block") }),
                },
            }),
        };
        var entry = await CreateAsync(admin, type, fields);

        foreach (var (place, image) in images)
        {
            using var found = await ForSummaryAsync(admin, type, entry, image);
            found.StatusCode.ShouldBe(HttpStatusCode.OK, $"{place}: {await found.Content.ReadAsStringAsync(Token)}");
        }

        await ReplaceAsync(admin, type, entry, new JsonObject { ["title"] = "Harbour", ["cover"] = new JsonObject(), ["cards"] = new JsonArray(), ["sections"] = new JsonArray(), ["body"] = null });
        foreach (var (place, image) in images)
        {
            using var removed = await ForSummaryAsync(admin, type, entry, image);
            removed.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, place);
            (await RefusedAsync(removed, HttpStatusCode.UnprocessableEntity)).ShouldBe("FCMS1680");
        }

        _ai.Chat.Calls.Count.ShouldBe(images.Count);
    }

    // A field the caller may not read ties nothing, whatever it holds, nor does JSON that names an image.
    [Theory]
    [MemberData(nameof(Types))]
    public async Task AnImageBelowAFieldTheCallerMayNotReadOrInJsonIsNotTheEntrys(string type, string panel)
    {
        var site = await _ai.SiteAsync(settings => (settings.AssetAltText, settings.Fields[type]) = (true, ["summary"]));
        using var admin = await _ai.AdminAsync(site);
        var inComponent = await UploadAsync(admin, "component.png", Picture(40, 20));
        var inBlock = await UploadAsync(admin, "block.png", Picture(40, 20));
        var inline = await UploadAsync(admin, "inline.png", Picture(40, 20));
        var inJson = await UploadAsync(admin, "json.png", Picture(40, 20));
        var entry = await CreateAsync(admin, type, new JsonObject
        {
            ["title"] = "Harbour",
            ["cover"] = new JsonObject { ["image"] = inComponent, ["data"] = new JsonObject { ["id"] = inJson, ["image"] = inJson } },
            ["sections"] = new JsonArray(new JsonObject { ["type"] = panel, ["image"] = inBlock }),
            ["body"] = Inline(panel, new JsonObject { ["image"] = inline }),
        });
        using var bodies = await _ai.CallerAsync(
            site,
            (AiPermissions.Use, null),
            ($"content.{type}.read", new PermissionConstraints { Fields = ["title", "summary", "body"] }),
            ($"content.{type}.update", new PermissionConstraints { Fields = ["summary"] }),
            ("media.read", null),
            ("media.update", null));

        using (var read = await ForSummaryAsync(bodies, type, entry, inline))
        {
            read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync(Token));
        }

        foreach (var image in new[] { inComponent, inBlock })
        {
            using var unread = await ForSummaryAsync(bodies, type, entry, image);
            (await RefusedAsync(unread, HttpStatusCode.UnprocessableEntity)).ShouldBe("FCMS1680");
        }

        using var named = await ForSummaryAsync(admin, type, entry, inJson);
        (await RefusedAsync(named, HttpStatusCode.UnprocessableEntity)).ShouldBe("FCMS1680");
        _ai.Chat.Calls.ShouldHaveSingleItem();
    }

    private static Task<HttpResponseMessage> ForSummaryAsync(HttpClient client, string type, Guid entry, Guid image) =>
        ActAsync(client, "altText", new { type, field = "summary", documentId = entry, options = new { mediaId = image } });

    private static async Task<Guid> CreateAsync(HttpClient client, string type, JsonObject fields)
    {
        using var response = await client.PostAsJsonAsync(new Uri($"/api/management/v1/content/{type}", UriKind.Relative), fields, Token);
        return Guid.Parse((await JsonAsync(response, HttpStatusCode.Created))["id"]!.GetValue<string>());
    }

    private static async Task ReplaceAsync(HttpClient client, string type, Guid entry, JsonObject fields)
    {
        var path = new Uri($"/api/management/v1/content/{type}/{entry:D}", UriKind.Relative);
        using var read = await client.GetAsync(path, Token);
        using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(fields) };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue(read.Headers.ETag!.Tag));
        using var replaced = await client.SendAsync(request, Token);
        replaced.StatusCode.ShouldBe(HttpStatusCode.OK, await replaced.Content.ReadAsStringAsync(Token));
    }

    private static JsonObject Inline(string block, JsonObject data) => new()
    {
        ["type"] = "doc",
        ["content"] = new JsonArray(new JsonObject
        {
            ["type"] = "paragraph",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "inlineBlock", ["attrs"] = new JsonObject { ["blockType"] = block, ["data"] = data } }),
        }),
    };

    private static JsonNode Showing(Guid image) =>
        JsonNode.Parse($$$"""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"media","attrs":{"mediaId":"{{{image:D}}}"}}]}]}""")!;
}
