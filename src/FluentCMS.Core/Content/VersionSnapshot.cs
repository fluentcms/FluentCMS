using System.Text.Json.Nodes;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.ProseMirror;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Schema;

namespace FluentCMS.Core.Content;

// A version holds an entry's fields under the names they had when it was written. A field renamed since, and a field of a
// single component renamed since, is read under its name, else under each of its former names in order, as a content
// migration renames their columns. A field kept in JSON inside another field keeps its former name, as the stored entry does,
// but for one of a component or block defined at run time, whose values the entry has by id. A block of a retired type is
// left out, as it is from the entry.
internal static class VersionSnapshot
{
    // The ids of the fields inside components and blocks that were retired when the version was made. It holds none of their
    // values, and without their names here it would say that they had been removed.
    private const string RetiredKey = "$retired";

    public static string Of(SchemaModel schema, SchemaType type, JsonObject fields)
    {
        List<string> retired = type.Storage != SchemaStorage.Document
            ? []
            : [.. schema.Components.Concat(schema.Blocks).SelectMany(owner => owner.RetiredFields).Select(field => field.Id!).Order(StringComparer.Ordinal)];
        if (retired.Count == 0)
        {
            return EntryJson.Text(fields);
        }

        var marked = (JsonObject)fields.DeepClone();
        marked[RetiredKey] = new JsonArray([.. retired.Select(id => JsonValue.Create(id))]);
        return EntryJson.Text(marked);
    }

    public static HashSet<string> RetiredIn(string snapshot) => snapshot.Contains(RetiredKey, StringComparison.Ordinal)
        && JsonDepth.Parse(snapshot) is JsonObject stored && stored[RetiredKey] is JsonArray ids
            ? [.. ids.Select(id => id!.GetValue<string>())]
            : [];

    // A URL in rich text that a write would now refuse is dropped, as from a stored entry (RichTextLinks).
    public static JsonObject Parse(SchemaModel schema, SchemaType type, string snapshot, SafeUrl links)
    {
        if (JsonDepth.Parse(snapshot) is not JsonObject stored)
        {
            return [];
        }

        stored.Remove(RetiredKey);
        var fields = UnderCurrentNames(schema, type, stored);
        if (!RichTextLinks.MayHoldUnsafe(snapshot, links))
        {
            return fields;
        }

        foreach (var field in type.Fields)
        {
            if (fields[field.Name] is { } value)
            {
                HiddenFields.DropUnsafeLinks(schema, value, field, links);
            }
        }

        return fields;
    }

    // Keeps the order of the keys, and the keys no field takes.
    private static JsonObject UnderCurrentNames(SchemaModel schema, SchemaType owner, JsonObject stored)
    {
        Dictionary<string, string> renamed = new(StringComparer.Ordinal);
        foreach (var field in owner.Fields.Where(field => !stored.ContainsKey(field.Name)))
        {
            // A rename may have changed the case only, which is no former name.
            foreach (var name in field.FormerNames.Prepend(field.Name))
            {
                if (stored.Select(pair => pair.Key).FirstOrDefault(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase) && owner.FindField(key) is null) is { } former
                    && renamed.TryAdd(former, field.Name))
                {
                    break;
                }
            }
        }

        List<KeyValuePair<string, JsonNode?>> pairs = [.. stored];
        stored.Clear();
        JsonObject fields = [];
        foreach (var (key, value) in pairs)
        {
            var name = renamed.GetValueOrDefault(key, key);
            fields[name] = value is JsonObject group && Flattened(schema, owner.FindField(name)) is { } component
                ? UnderCurrentNames(schema, component, group)
                : InJson(schema, owner.FindField(name), value);
        }

        return fields;
    }

    private static JsonNode? InJson(SchemaModel schema, SchemaField? field, JsonNode? value)
    {
        switch (field?.FieldType)
        {
            case FieldTypeNames.Component when schema.FindComponent((string)field.Settings[FieldSettings.Component]) is { Origin: SchemaOrigin.Runtime } component:
                return value switch
                {
                    JsonObject single => UnderCurrentNames(schema, component, single),
                    JsonArray items => Each(items, item => UnderCurrentNames(schema, component, item)),
                    _ => value,
                };
            case FieldTypeNames.Blocks when value is JsonArray blocks:
                blocks.RemoveAll(item => BlockName(item) is { } name && IsRetired(schema, name));
                return Each(blocks, item => BlockName(item) is { } name && schema.FindBlock(name) is { Origin: SchemaOrigin.Runtime } block ? UnderCurrentNames(schema, block, item) : item);
            case FieldTypeNames.RichText:
                foreach (var inline in InlineBlockJson.Find(value))
                {
                    if (IsRetired(schema, inline.BlockType))
                    {
                        inline.Attributes.Remove(DocumentCodec.InlineData);
                    }
                    else if (inline.Data is { } data && schema.FindBlock(inline.BlockType) is { Origin: SchemaOrigin.Runtime } block)
                    {
                        inline.Attributes.Remove(DocumentCodec.InlineData);
                        inline.Attributes[DocumentCodec.InlineData] = UnderCurrentNames(schema, block, data);
                    }
                }

                return value;
            default:
                return value;
        }
    }

    private static JsonArray Each(JsonArray items, Func<JsonObject, JsonNode?> map)
    {
        List<JsonNode?> all = [.. items];
        items.Clear();
        return new JsonArray([.. all.Select(item => item is JsonObject one ? map(one) : item)]);
    }

    private static string? BlockName(JsonNode? item) =>
        item is JsonObject block && block["type"] is JsonValue value && value.TryGetValue<string>(out var name) ? name : null;

    private static bool IsRetired(SchemaModel schema, string block) =>
        schema.FindBlock(block) is null && schema.RetiredTypes.Any(type => type.Kind == SchemaTypeKind.Block && type.Name == block);

    private static SchemaType? Flattened(SchemaModel schema, SchemaField? field) =>
        field is { FieldType: FieldTypeNames.Component } && schema.FieldTypes.Find(field.FieldType)?.StorageKind(field) == FieldStorageKind.Column
            ? schema.FindComponent((string)field.Settings[FieldSettings.Component])
            : null;
}
