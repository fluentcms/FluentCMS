using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Fields;

namespace FluentCMS.Admin.Content;

internal enum TypeChange
{
    None,

    // Only new fields.
    Added,

    // A field is gone, whatever else changed; a rename is one.
    Removed,

    // Any other change of what the form draws.
    Changed,

    // The type is.
    Gone,
}

// What a newer schema did to a type an open form was drawn from. Two reads of one version differ only by what the user may
// read, which is no change of the type.
internal static class SchemaChanges
{
    public static TypeChange Of(string type, SchemaDescription before, SchemaDescription after)
    {
        if (!Differ(before, after))
        {
            return TypeChange.None;
        }

        if (after.Types.FirstOrDefault(item => item.Name == type) is not { } now)
        {
            return TypeChange.Gone;
        }

        if (before.Types.FirstOrDefault(item => item.Name == type) is not { } then)
        {
            return TypeChange.Changed;
        }

        var (drawn, current) = (Parts(before, then), Parts(after, now));
        var (added, changed) = (false, false);
        foreach (var (key, part) in drawn)
        {
            if (!current.TryGetValue(key, out var other))
            {
                // Nothing holds it any more, which the part that held it shows as a field gone or another setting.
                continue;
            }

            var (names, otherNames) = (Names(part), Names(other));
            if (!names.IsSubsetOf(otherNames))
            {
                return TypeChange.Removed;
            }

            added |= otherNames.Count > names.Count;
            changed |= Shape(part, names) != Shape(other, names);
        }

        return changed ? TypeChange.Changed : added ? TypeChange.Added : TypeChange.None;
    }

    public static bool Differ(SchemaDescription before, SchemaDescription after) =>
        before.Version is not null && after.Version is not null && before.Version != after.Version;

    // The values of a form drawn from one schema as a save under another may send them: a name that the type, or a component
    // or block in it, no longer has or shows would have the server refuse the whole save. A block of a type that is gone stays,
    // since that is content and not a name; the user can take it out.
    public static JsonObject Sendable(string type, JsonObject values, SchemaDescription before, SchemaDescription after)
    {
        var sent = values.DeepClone().AsObject();
        if (after.Types.FirstOrDefault(item => item.Name == type) is { } now)
        {
            Drop(before.Types.FirstOrDefault(item => item.Name == type), now, sent);
        }

        return sent;

        void Drop(SchemaTypeDescription? then, SchemaTypeDescription now, JsonObject item)
        {
            foreach (var name in item.Select(member => member.Key).ToList())
            {
                if (now.Kind == "block" && NestedValues.IsBlockKey(name))
                {
                    continue;
                }

                var field = now.Fields.FirstOrDefault(field => field.Name == name);
                if (field is null || (field.Hidden && then?.Fields.Any(was => was.Name == name && !was.Hidden) == true))
                {
                    item.Remove(name);
                    continue;
                }

                switch (field.Type, item[name])
                {
                    case ("blocks", JsonArray blocks):
                        foreach (var block in blocks.OfType<JsonObject>())
                        {
                            DropBlock(NestedValues.TypeOf(block), block);
                        }

                        break;
                    case ("component", JsonNode component) when NestedValues.ComponentOf(after, field) is { } part:
                        var was = before.Components.FirstOrDefault(candidate => candidate.Name == part.Name);
                        foreach (var one in component is JsonArray items ? items.OfType<JsonObject>() : component is JsonObject single ? [single] : [])
                        {
                            Drop(was, part, one);
                        }

                        break;
                    case ("richText", JsonObject document):
                        DropInline(document);
                        break;
                }
            }
        }

        void DropBlock(string? name, JsonObject block)
        {
            if (after.Blocks.FirstOrDefault(candidate => candidate.Name == name) is { } part)
            {
                Drop(before.Blocks.FirstOrDefault(candidate => candidate.Name == name), part, block);
            }
        }

        void DropInline(JsonObject node)
        {
            if (NestedValues.TypeOf(node) == "inlineBlock" && node["attrs"] is JsonObject attributes && attributes["data"] is JsonObject data)
            {
                DropBlock(NestedValues.Text(attributes, "blockType"), data);
            }

            foreach (var child in node["content"] is JsonArray content ? content.OfType<JsonObject>() : [])
            {
                DropInline(child);
            }
        }
    }

    // The blocks the values hold whose types the schema has no longer. The server refuses a save with one until it is taken out.
    // One the form was drawn without came with changes that were put back into it, and has only its name left. What the entry
    // itself was read with is not such a one: the server shows what is left of a retired block, and takes it back.
    public static IReadOnlyList<SchemaTypeDescription> GoneBlocks(string type, JsonObject values, JsonObject read, SchemaDescription before, SchemaDescription after)
    {
        var known = Held(type, read, before);
        return
        [
            .. Held(type, values, before).Where(block => after.Blocks.All(now => now.Name != block.Type))
                .Select(block => before.Blocks.FirstOrDefault(was => was.Name == block.Type) ?? (known.Contains(block) ? null : new SchemaTypeDescription { Name = block.Type, Kind = "block", Fields = [] }))
                .OfType<SchemaTypeDescription>()
                .DistinctBy(block => block.Name),
        ];
    }

    // The type and the id of each block in the values.
    private static HashSet<(string Type, string? Id)> Held(string type, JsonObject values, SchemaDescription schema)
    {
        HashSet<(string, string?)> held = [];
        if (schema.Types.FirstOrDefault(item => item.Name == type) is { } drawn)
        {
            Collect(drawn, values);
        }

        return held;

        // By the fields that hold blocks alone, since a json field may hold what only looks like one.
        void Collect(SchemaTypeDescription part, JsonObject item)
        {
            foreach (var field in part.Fields)
            {
                switch (field.Type, item[field.Name])
                {
                    case ("blocks", JsonArray blocks):
                        foreach (var block in blocks.OfType<JsonObject>())
                        {
                            Hold(NestedValues.TypeOf(block), NestedValues.IdOf(block), block);
                        }

                        break;
                    case ("component", JsonNode component) when NestedValues.ComponentOf(schema, field) is { } inner:
                        foreach (var one in component is JsonArray items ? items.OfType<JsonObject>() : component is JsonObject single ? [single] : [])
                        {
                            Collect(inner, one);
                        }

                        break;
                    case ("richText", JsonObject document):
                        CollectInline(document);
                        break;
                }
            }
        }

        void Hold(string? name, string? id, JsonObject? block)
        {
            if (name is null)
            {
                return;
            }

            held.Add((name, id));
            if (block is not null && schema.Blocks.FirstOrDefault(candidate => candidate.Name == name) is { } part)
            {
                Collect(part, block);
            }
        }

        void CollectInline(JsonObject node)
        {
            if (NestedValues.TypeOf(node) == "inlineBlock" && node["attrs"] is JsonObject attributes)
            {
                Hold(NestedValues.Text(attributes, "blockType"), NestedValues.IdOf(attributes), attributes["data"] as JsonObject);
            }

            foreach (var child in node["content"] is JsonArray content ? content.OfType<JsonObject>() : [])
            {
                CollectInline(child);
            }
        }
    }

    private static HashSet<string> Names(SchemaTypeDescription part) =>
        part.Fields.Where(field => !field.Hidden).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);

    // What the form draws and sends of the fields named: not the other sides of relations, nor how the server stores, searches
    // and keeps the entries.
    private static string Shape(SchemaTypeDescription part, HashSet<string> names) => JsonSerializer.Serialize(
        new SchemaTypeDescription
        {
            Name = part.Name,
            Kind = part.Kind,
            Localized = part.Localized,
            Fields =
            [
                .. part.Fields.Where(field => names.Contains(field.Name)).Select(field => field with
                {
                    Indexed = false,
                    Searchable = false,
                    FormerNames = [],
                    Relation = field.Relation is { } relation ? relation with { Reverse = null } : null,
                }),
            ],
        },
        ManagementJsonContext.Default.SchemaTypeDescription);

    // The type and the components and blocks its fields hold, at any depth.
    private static Dictionary<string, SchemaTypeDescription> Parts(SchemaDescription schema, SchemaTypeDescription type)
    {
        var parts = new Dictionary<string, SchemaTypeDescription>(StringComparer.Ordinal);
        Queue<SchemaTypeDescription> pending = new([type]);
        while (pending.TryDequeue(out var next))
        {
            if (!parts.TryAdd($"{next.Kind}/{next.Name}", next))
            {
                continue;
            }

            foreach (var field in next.Fields)
            {
                foreach (var part in NestedValues.BlocksOf(schema, field).Append(NestedValues.ComponentOf(schema, field)).OfType<SchemaTypeDescription>())
                {
                    pending.Enqueue(part);
                }
            }
        }

        return parts;
    }
}
