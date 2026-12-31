using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Host.Tests;

// The OpenAPI document of the reference host describes every Delivery and Management route of the first-party plugins, so
// a client generated from it has the types of their bodies. A route that answers nothing declares 204 with no content.
public sealed partial class PluginOpenApiTests : IAsyncDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The writes that read no body: their handlers take no body parameter, and HttpRequest or HttpContext only when they
    // are listed below as reading headers alone.
    private static readonly string[] TakeNoBody =
    [
        "post /api/management/v1/media/{id}/download-url",
        "post /api/management/v1/webhooks/{id}/enable",
        "post /api/management/v1/webhooks/{id}/disable",
        "post /api/management/v1/webhooks/{id}/deliveries/{delivery}/redeliver",
        "post /api/management/v1/webhooks/{id}/ping",
        "post /api/management/v1/mcp/clients/{id}/reject",
    ];

    // Handlers that take HttpRequest or HttpContext without Takes<T>, and why the document misses nothing they read.
    private static readonly Dictionary<string, string> ReadTheRequestOnlyForHeaders = new(StringComparer.Ordinal)
    {
        ["post /api/management/v1/ai/actions/{action}"] = "it reads Accept to choose the event stream; the body is its AiActionRequest parameter",
        ["patch /api/management/v1/media/{id}"] = "it reads If-Match, which TakesIfMatch describes; the body is its MediaAssetChanges parameter",
        ["post /api/management/v1/media/{id}/move"] = "it reads If-Match, which TakesIfMatch describes; the body is its AssetMove parameter",
        ["delete /api/management/v1/media/{id}"] = "it reads If-Match, which TakesIfMatch describes, and takes no body",
        ["put /api/management/v1/webhooks/{id}"] = "it reads If-Match, which RequiresIfMatch describes; the body is its WebhookRequest parameter",
        ["post /api/management/v1/webhooks/{id}/enable"] = "it reads If-Match, which TakesIfMatch describes, and takes no body",
        ["post /api/management/v1/webhooks/{id}/disable"] = "it reads If-Match, which TakesIfMatch describes, and takes no body",
        ["put /api/management/v1/mcp/prompts/{id}"] = "it reads If-Match, which RequiresIfMatch describes; the body is its McpPromptRequest parameter",
        ["put /api/management/v1/mcp/instructions"] = "it reads If-Match, which RequiresIfMatch describes; the body is its McpInstructionRequest parameter",
        ["put /api/management/v1/mcp/instructions/{type}"] = "it reads If-Match, which RequiresIfMatch describes; the body is its McpInstructionRequest parameter",
        ["delete /api/management/v1/mcp/prompts/{id}"] = "it reads If-Match, which TakesIfMatch describes, and takes no body",
        ["delete /api/management/v1/mcp/instructions"] = "it reads If-Match, which TakesIfMatch describes, and takes no body",
        ["delete /api/management/v1/mcp/instructions/{type}"] = "it reads If-Match, which TakesIfMatch describes, and takes no body",
    };

    private readonly HostUnderTest _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task EveryRouteOfAFirstPartyPluginDeclaresItsBodies()
    {
        var app = await _host.StartAsync(new() { ["FluentCms:OpenApi:Enabled"] = "true" });
        using var client = _host.Client();
        using var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Token);
        var (status, document) = await HostUnderTest.ReadAsync(response);
        status.ShouldBe(HttpStatusCode.OK);
        var paths = document!["paths"]!.AsObject();

        var operations = PluginOperations(app.Services.GetRequiredService<EndpointDataSource>()).ToList();
        operations.Select(operation => operation.Plugin).Distinct()
            .ShouldBe(["FluentCMS.Plugins.AiAssist", "FluentCMS.Plugins.ContentTypes", "FluentCMS.Plugins.Mcp", "FluentCMS.Plugins.Media", "FluentCMS.Plugins.MultiSite", "FluentCMS.Plugins.Search", "FluentCMS.Plugins.Webhooks", "FluentCMS.Plugins.Workflows"], ignoreOrder: true);

        List<string> gaps = [];
        foreach (var (_, method, path, endpoint) in operations)
        {
            var name = $"{method} {path}";
            var handler = endpoint.Metadata.OfType<MethodInfo>().First();
            var readsTheRequest = handler.GetParameters().Any(parameter => parameter.ParameterType == typeof(HttpRequest) || parameter.ParameterType == typeof(HttpContext));

            // Takes<T> is the one IAcceptsMetadata that names no content type to routing; a bound body names application/json.
            var takes = endpoint.Metadata.OfType<IAcceptsMetadata>().Any(accepts => accepts.RequestType is not null && accepts.ContentTypes.Count == 0);
            if (readsTheRequest && !takes && !ReadTheRequestOnlyForHeaders.ContainsKey(name))
            {
                gaps.Add($"{name} reads the request by itself and declares no Takes<T>");
            }

            if (TakeNoBody.Contains(name) && ((readsTheRequest && !ReadTheRequestOnlyForHeaders.ContainsKey(name)) || endpoint.Metadata.OfType<IAcceptsMetadata>().Any()))
            {
                gaps.Add($"{name} is listed as taking no body but its handler can read one");
            }

            if (paths[path]?[method] is not { } operation)
            {
                gaps.Add($"{name} is not in the document");
                continue;
            }

            var successes = operation["responses"]!.AsObject().Where(pair => pair.Key.StartsWith('2')).ToList();
            if (successes.Count == 0)
            {
                gaps.Add($"{name} declares no success");
            }

            foreach (var (code, answer) in successes)
            {
                var described = HasSchema(answer?["content"]);
                if (code == "204" ? answer?["content"] is not null : !described)
                {
                    gaps.Add(code == "204" ? $"{name} declares a body on 204" : $"{name} declares {code} with no body");
                }
            }

            var writes = method is "post" or "put" or "patch";
            if (writes && !TakeNoBody.Contains(name) && !HasSchema(operation["requestBody"]?["content"]))
            {
                gaps.Add($"{name} declares no request body");
            }
        }

        var names = operations.Select(operation => $"{operation.Method} {operation.Path}").ToHashSet(StringComparer.Ordinal);
        gaps.AddRange(TakeNoBody.Concat(ReadTheRequestOnlyForHeaders.Keys).Where(listed => !names.Contains(listed)).Select(listed => $"{listed} is listed but not mapped"));
        gaps.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheMediaUploadAndReplaceDeclareAFormAndTheQueuedDeliveriesTheirId()
    {
        await _host.StartAsync(new() { ["FluentCms:OpenApi:Enabled"] = "true" });
        using var client = _host.Client();
        using var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Token);
        var (_, document) = await HostUnderTest.ReadAsync(response);
        var paths = document!["paths"]!;
        var schemas = document["components"]!["schemas"]!;

        var upload = paths["/api/management/v1/media"]!["post"]!;
        upload["requestBody"]!["content"]!.AsObject().Select(pair => pair.Key).ShouldBe(["multipart/form-data"]);
        upload["responses"]!["201"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>().ShouldBe("#/components/schemas/MediaAssetList");
        schemas["MediaUploadForm"]!["required"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["files"]);
        paths["/api/management/v1/media/{id}/replace"]!["post"]!["requestBody"]!["content"]!["multipart/form-data"].ShouldNotBeNull();
        schemas["IFormFile"]!.ToJsonString().ShouldBe("""{"type":"string","format":"binary"}""");

        var preset = paths["/api/management/v1/media/presets/{name}"]!["put"]!;
        preset["requestBody"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>().ShouldBe("#/components/schemas/MediaImageOptions");

        var ping = paths["/api/management/v1/webhooks/{id}/ping"]!["post"]!;
        ping["responses"]!["202"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>().ShouldBe("#/components/schemas/WebhookDeliveryQueued");
        schemas["WebhookDeliveryQueued"]!["properties"]!.AsObject().Select(pair => pair.Key).ShouldBe(["deliveryId"]);

        // The writes of an asset take If-Match as the writes of an entry may, and its read and the writes that answer it give
        // the version as the ETag.
        foreach (var (path, method) in (ReadOnlySpan<(string, string)>)[("/api/management/v1/media/{id}", "patch"), ("/api/management/v1/media/{id}/move", "post"), ("/api/management/v1/media/{id}/replace", "post"), ("/api/management/v1/media/{id}", "delete")])
        {
            paths[path]![method]!["parameters"]!.AsArray().Select(parameter => parameter!["$ref"]?.GetValue<string>()).ShouldContain("#/components/parameters/if-match-optional", $"{method} {path}");
            paths[path]![method]!["responses"]!.AsObject().Where(pair => pair.Key.StartsWith('2'))
                .ShouldAllBe(pair => (pair.Value!["headers"] != null && pair.Value["headers"]!["ETag"] != null) == (method != "delete"), $"{method} {path}");
        }

        paths["/api/management/v1/media/{id}"]!["get"]!["responses"]!["200"]!["headers"]!["ETag"].ShouldNotBeNull();

        // The change of a webhook needs If-Match, as a save of an entry does; its switches take it as a publish does. Each of
        // them, the read and the create give the version as the ETag (#3920).
        static IEnumerable<string?> References(JsonNode operation) => operation["parameters"]!.AsArray().Select(parameter => parameter!["$ref"]?.GetValue<string>());
        References(paths["/api/management/v1/webhooks/{id}"]!["put"]!).ShouldContain("#/components/parameters/version-if-match");
        document["components"]!["parameters"]!["version-if-match"]!["required"]!.GetValue<bool>().ShouldBeTrue();
        foreach (var action in (string[])["enable", "disable"])
        {
            References(paths[$"/api/management/v1/webhooks/{{id}}/{action}"]!["post"]!).ShouldContain("#/components/parameters/if-match-optional", action);
            paths[$"/api/management/v1/webhooks/{{id}}/{action}"]!["post"]!["responses"]!["200"]!["headers"]!["ETag"].ShouldNotBeNull(action);
        }

        paths["/api/management/v1/webhooks/{id}"]!["get"]!["responses"]!["200"]!["headers"]!["ETag"].ShouldNotBeNull();
        paths["/api/management/v1/webhooks/{id}"]!["put"]!["responses"]!["200"]!["headers"]!["ETag"].ShouldNotBeNull();
        paths["/api/management/v1/webhooks"]!["post"]!["responses"]!["201"]!["headers"]!["ETag"].ShouldNotBeNull();
        schemas["WebhookInfo"]!["properties"]!["version"].ShouldNotBeNull();

        // A save of a stored prompt and of the guidelines or a type's instructions needs If-Match too, and gives the ETag, as
        // the read and the create of a prompt do (#3921).
        foreach (var save in (string[])["/api/management/v1/mcp/prompts/{id}", "/api/management/v1/mcp/instructions", "/api/management/v1/mcp/instructions/{type}"])
        {
            References(paths[save]!["put"]!).ShouldContain("#/components/parameters/version-if-match", save);
            paths[save]!["put"]!["responses"]!["200"]!["headers"]!["ETag"].ShouldNotBeNull(save);
        }

        paths["/api/management/v1/mcp/prompts/{id}"]!["get"]!["responses"]!["200"]!["headers"]!["ETag"].ShouldNotBeNull();
        paths["/api/management/v1/mcp/prompts"]!["post"]!["responses"]!["201"]!["headers"]!["ETag"].ShouldNotBeNull();
        schemas["McpPromptInfo"]!["properties"]!["version"].ShouldNotBeNull();
        schemas["McpInstructionInfo"]!["properties"]!["version"].ShouldNotBeNull();
        paths["/api/management/v1/media/{id}"]!["get"]!["parameters"]!.AsArray().Select(parameter => parameter!["$ref"]?.GetValue<string>()).ShouldNotContain("#/components/parameters/if-match-optional");
        paths["/api/delivery/v1/media/{id}"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/DeliveredAsset");
        paths["/api/management/v1/ai/actions/{action}"]!["post"]!["description"]!.GetValue<string>().ShouldContain("text/event-stream");
    }

    // The routes under /api that a plugin's own code maps, by the method that handles them, as the document names their paths.
    private static IEnumerable<(string Plugin, string Method, string Path, RouteEndpoint Endpoint)> PluginOperations(EndpointDataSource endpoints)
    {
        foreach (var endpoint in endpoints.Endpoints.OfType<RouteEndpoint>())
        {
            var plugin = endpoint.Metadata.OfType<MethodInfo>().Select(method => method.DeclaringType?.Assembly.GetName().Name).FirstOrDefault();
            var pattern = "/" + (endpoint.RoutePattern.RawText ?? "").Trim('/');
            if (plugin?.StartsWith("FluentCMS.Plugins.", StringComparison.Ordinal) != true || !pattern.StartsWith("/api/", StringComparison.Ordinal))
            {
                continue;
            }

            var path = Parameter().Replace(pattern, match => "{" + match.Groups[1].Value + "}");
            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
            {
                if (!HttpMethods.IsHead(method))
                {
                    yield return (plugin, method.ToLowerInvariant(), path, endpoint);
                }
            }
        }
    }

    private static bool HasSchema(JsonNode? content) =>
        content is JsonObject types && types.Count > 0 && types.All(pair => pair.Value?["schema"] is not null);

    // A route parameter without its constraint, so {id:guid} is {id}.
    [GeneratedRegex(@"\{([^}:=?*]+)[^}]*\}")]
    private static partial Regex Parameter();
}
