// Splits the OpenAPI document of the reference host into the documents of the Delivery API and of the Management API, for
// the REST pages of the documentation site. Each keeps the routes under its prefix, the components those routes reach and
// the tags they name, and names an example server in place of the one that served the document.
//
//   dotnet run eng/docs-openapi.cs -- <openapi.json> <output folder>

#:property PublishAot=false

using System.Text.Json;
using System.Text.Json.Nodes;

if (args is not [var input, var output])
{
    Console.Error.WriteLine("Usage: dotnet run eng/docs-openapi.cs -- <openapi.json> <output folder>");
    return 1;
}

var source = JsonNode.Parse(File.ReadAllText(input))!.AsObject();
Directory.CreateDirectory(output);

foreach (var (name, prefix, title, description) in new[]
{
    ("delivery", "/api/delivery/", "FluentCMS Delivery API", "Published content, for frontends."),
    ("management", "/api/management/", "FluentCMS Management API", "Drafts, publishing, schema, media, users and the rest, for the admin and for tools."),
})
{
    var document = source.DeepClone().AsObject();
    var paths = document["paths"]!.AsObject();
    foreach (var path in paths.Select(p => p.Key).Where(p => !p.StartsWith(prefix, StringComparison.Ordinal)).ToList())
    {
        paths.Remove(path);
    }

    if (paths.Count == 0)
    {
        Console.Error.WriteLine($"The document has no route under {prefix}.");
        return 1;
    }

    document["info"]!["title"] = title;
    document["info"]!["description"] = $"{description} The routes of each content type are those of the Blog sample; an instance has the routes of its own content types.";
    document["servers"] = new JsonArray(new JsonObject { ["url"] = "https://cms.example.com", ["description"] = "Your instance" });
    if (document["components"] is JsonObject components)
    {
        Prune(document, components);
    }

    var tags = new HashSet<string>(paths.SelectMany(p => p.Value!.AsObject())
        .Where(o => o.Value is JsonObject)
        .SelectMany(o => o.Value!["tags"]?.AsArray().Select(t => t!.GetValue<string>()) ?? []));
    if (document["tags"] is JsonArray all)
    {
        foreach (var tag in all.Where(t => !tags.Contains(t!["name"]!.GetValue<string>())).ToList())
        {
            all.Remove(tag);
        }
    }

    var file = Path.Combine(output, $"{name}.json");
    File.WriteAllText(file, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"{file}: {paths.Count} routes.");
}

return 0;

// Keeps each component that the paths reach, directly or through other components, and the security schemes.
static void Prune(JsonObject document, JsonObject components)
{
    var reached = new HashSet<string>(StringComparer.Ordinal);
    var pending = new Stack<JsonNode>();
    pending.Push(document["paths"]!);
    if (document["security"] is { } security)
    {
        pending.Push(security);
    }

    while (pending.TryPop(out var node))
    {
        switch (node)
        {
            case JsonObject value:
                foreach (var (key, child) in value)
                {
                    if (key == "$ref" && child?.GetValue<string>() is { } reference && reference.StartsWith("#/components/", StringComparison.Ordinal)
                        && reached.Add(reference))
                    {
                        var parts = reference["#/components/".Length..].Split('/', 2);
                        if (components[parts[0]]?[parts[1]] is { } target)
                        {
                            pending.Push(target);
                        }
                    }
                    else if (child is not null)
                    {
                        pending.Push(child);
                    }
                }

                break;
            case JsonArray array:
                foreach (var child in array.OfType<JsonNode>())
                {
                    pending.Push(child);
                }

                break;
        }
    }

    foreach (var (kind, group) in components.ToList())
    {
        if (kind == "securitySchemes" || group is not JsonObject members)
        {
            continue;
        }

        foreach (var member in members.Select(m => m.Key).Where(m => !reached.Contains($"#/components/{kind}/{m}")).ToList())
        {
            members.Remove(member);
        }
    }
}
