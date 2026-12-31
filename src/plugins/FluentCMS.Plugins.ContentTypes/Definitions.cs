using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.ContentTypes;

// Definitions as JSON, in the form of a schema file with ids and what is retired (decision record 0017, section 4). The types
// stand in a list for each kind, so the kind of a type is the list it is in.
internal static partial class Definitions
{
    public const int NameMaxLength = 64;

    private const int IdLength = 8;

    private static readonly (string Group, SchemaTypeKind Kind)[] Groups =
    [
        ("collections", SchemaTypeKind.Collection),
        ("singletons", SchemaTypeKind.Singleton),
        ("components", SchemaTypeKind.Component),
        ("blocks", SchemaTypeKind.Block),
    ];

    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    public static JsonObject Parse(string definitions) => JsonNode.Parse(definitions, documentOptions: Strict)!.AsObject();

    // What a client sent, with the shape that the plugin reads and a list of fields for every type. Core checks the rest.
    public static List<TypeNode> Read(JsonElement sent)
    {
        if (sent.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("definitions must be an object with collections, singletons, components or blocks");
        }

        var root = ParseSent(sent, "definitions");
        foreach (var (key, _) in root)
        {
            if (key != "$schema" && !Groups.Any(group => group.Group == key))
            {
                throw Invalid($"key '{key}' is not a kind of type; use collections, singletons, components or blocks");
            }
        }

        foreach (var (group, _) in Groups)
        {
            if (root.TryGetPropertyValue(group, out var list))
            {
                CheckTypes(group, list);
            }
        }

        return Types(root);
    }

    public static JsonObject ReadField(JsonElement sent)
    {
        if (sent.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("field must be an object");
        }

        var field = ParseSent(sent, "field");
        CheckField("field", field);
        return field;
    }

    public static List<TypeNode> Types(JsonObject root) =>
        [.. Groups.SelectMany(group => root[group.Group] is JsonArray list ? list.Select(type => new TypeNode(group.Kind, type!.AsObject())) : [])];

    public static JsonObject Of(IEnumerable<TypeNode> types)
    {
        JsonObject root = [];
        var byKind = types.ToLookup(type => type.Kind);
        foreach (var (group, kind) in Groups)
        {
            if (byKind[kind].Any())
            {
                root[group] = new JsonArray([.. byKind[kind].Select(type => type.Json.DeepClone())]);
            }
        }

        return root;
    }

    // Collections and singletons share their names; a component and a block have names of their own.
    public static bool SameSpace(SchemaTypeKind one, SchemaTypeKind other) => one == other || (UsedNames.Covers(one) && UsedNames.Covers(other));

    public static bool IsName(string name) => name.Length <= NameMaxLength && NamePattern().IsMatch(name);

    public static bool IsId(string id) => id.Length == IdLength && char.IsAsciiLetterLower(id[0]) && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c));

    public static PluginException Invalid(string message) => new(ContentTypesErrorCodes.InvalidDefinitions, $"The {message}.");

    private static void CheckTypes(string group, JsonNode? list)
    {
        if (list is not JsonArray types)
        {
            throw Invalid($"value of {group} must be a list of types");
        }

        for (var index = 0; index < types.Count; index++)
        {
            var path = $"{group}[{index}]";
            if (types[index] is not JsonObject type)
            {
                throw Invalid($"value of {path} must be an object");
            }

            CheckNamed(path, type);
            if (!type.ContainsKey("fields"))
            {
                type["fields"] = new JsonArray();
            }

            if (type["fields"] is not JsonArray fields)
            {
                throw Invalid($"value of {path}.fields must be a list of fields");
            }

            for (var position = 0; position < fields.Count; position++)
            {
                CheckField($"{path}.fields[{position}]", fields[position]);
            }
        }
    }

    private static JsonObject ParseSent(JsonElement sent, string what)
    {
        try
        {
            ThrowIfNotText(sent);
            return Parse(sent.GetRawText());
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw Invalid($"{what} must be JSON in which no key is repeated and every text is valid Unicode without U+0000");
        }
    }

    private static void CheckField(string path, JsonNode? node)
    {
        if (node is not JsonObject field)
        {
            throw Invalid($"value of {path} must be an object");
        }

        CheckNamed(path, field);
        if (field.TryGetPropertyValue("formerNames", out var names) && (names is not JsonArray list || list.Any(name => Text(name) is null)))
        {
            throw Invalid($"value of {path}.formerNames must be a list of texts");
        }

        foreach (var flag in (string[])["indexed", "unique"])
        {
            CheckFlag(path, field, flag);
        }

        if (field.TryGetPropertyValue("pattern", out var pattern) && string.IsNullOrEmpty(Text(pattern)))
        {
            throw Invalid($"value of {path}.pattern must be a text that is not empty; leave it out for none");
        }
    }

    private static void CheckNamed(string path, JsonObject node)
    {
        if (string.IsNullOrWhiteSpace(Text(node["name"])))
        {
            throw Invalid($"value of {path}.name must be a text that is not empty");
        }

        if (node.TryGetPropertyValue("id", out var id) && (Text(id) is not { } text || !IsId(text)))
        {
            throw Invalid($"value of {path}.id must be an id of a type or field, or be left out");
        }

        CheckFlag(path, node, "retired");
        CheckFlag(path, node, "purging");
    }

    private static void CheckFlag(string path, JsonObject node, string flag)
    {
        if (node.TryGetPropertyValue(flag, out var value) && value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw Invalid($"value of {path}.{flag} must be true or false");
        }
    }

    private static string? Text(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;

    // A text with half of a surrogate pair throws when it is read, and PostgreSQL stores no U+0000.
    private static void ThrowIfNotText(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    ThrowIfNull(property.Name);
                    ThrowIfNotText(property.Value);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    ThrowIfNotText(item);
                }

                break;
            case JsonValueKind.String:
                ThrowIfNull(element.GetString()!);
                break;
        }

        static void ThrowIfNull(string text)
        {
            if (text.Contains('\0', StringComparison.Ordinal))
            {
                throw new JsonException();
            }
        }
    }

    [GeneratedRegex(@"^[a-z][a-z0-9]*(-[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

internal sealed record TypeNode(SchemaTypeKind Kind, JsonObject Json, SchemaOrigin Origin = SchemaOrigin.Runtime)
{
    public string Name => Json["name"]!.GetValue<string>();

    public string? Id => Json["id"]?.GetValue<string>();

    public bool Retired => Flag(Json, "retired");

    // Being deleted for good: its job has not ended.
    public bool Purging => Flag(Json, "purging");

    public bool SaysRetired => Json.ContainsKey("retired");

    public string? DisplayName => Json["displayName"]?.GetValue<string>();

    public IEnumerable<FieldNode> Fields => Json["fields"] is JsonArray fields ? fields.Select(item => new FieldNode(item!.AsObject())) : [];

    public static bool Flag(JsonObject node, string name) => node[name]?.GetValueKind() == JsonValueKind.True;

    // The type with these fields alone. What a change leaves out stays, so it says nothing of the others.
    public TypeNode With(params JsonObject[] fields)
    {
        var json = Json.DeepClone().AsObject();
        json["fields"] = new JsonArray([.. fields.Select(field => field.DeepClone())]);
        return this with { Json = json };
    }
}

internal sealed record FieldNode(JsonObject Json)
{
    public string Name => Json["name"]!.GetValue<string>();

    public string? Id => Json["id"]?.GetValue<string>();

    public bool Retired => TypeNode.Flag(Json, "retired");

    public bool SaysRetired => Json.ContainsKey("retired");

    public bool Indexed => TypeNode.Flag(Json, "indexed") || TypeNode.Flag(Json, "unique");

    public string? Pattern => Json["pattern"]?.GetValue<string>();

    public IEnumerable<string> FormerNames => Json["formerNames"] is JsonArray names ? names.Select(name => name!.GetValue<string>()) : [];

    public bool Refers(SchemaTypeKind kind, string type) => kind switch
    {
        SchemaTypeKind.Component => Json[FieldSettings.Component] is JsonValue component && component.TryGetValue<string>(out var name) && name == type,
        SchemaTypeKind.Block => Json[FieldSettings.Blocks] is JsonArray blocks && blocks.Any(block => block is JsonValue value && value.TryGetValue<string>(out var name) && name == type),
        _ => Json["target"] is JsonValue target && target.TryGetValue<string>(out var name) && name == type,
    };
}
