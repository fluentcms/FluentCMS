using System.Text.Json.Nodes;
using FluentCMS.Core.ProseMirror;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Schema;

namespace FluentCMS.Core.Content;

// Goes through the data of a document type as it is stored: every object that holds fields, with the type whose fields they
// are, what is retired included. Path is the keys of the fields down to a single component of the entry, as cms_reference has
// them, and null inside a list or a block.
internal sealed class DocumentWalk(SchemaModel schema)
{
    private const string Discriminator = "type";

    private readonly List<SchemaType> _types = [.. schema.ContentTypes, .. schema.Components, .. schema.Blocks, .. schema.RetiredTypes];

    public static string KeyOf(SchemaField field) => field.Id ?? field.Name;

    public SchemaType? FindById(string id) => _types.Find(type => type.Id == id);

    // The document types an entry of which can hold a field of the type: itself, or those that use the component or the block
    // at some depth.
    public List<SchemaType> HoldersOf(SchemaType type) =>
        [.. _types.Where(holder => IsContentType(holder) && holder.Storage == SchemaStorage.Document && Reaches(holder, type, []))];

    // Those, and where a block is that its field no longer names, which any entry with room for blocks may still hold.
    public List<SchemaType> MayHold(SchemaType type) => IsContentType(type) ? HoldersOf(type) : [.. HoldersOf(type).Union(WithRoomForBlocks())];

    public List<SchemaType> WithRoomForBlocks() =>
        [.. _types.Where(holder => IsContentType(holder) && holder.Storage == SchemaStorage.Document && HasRoom(holder, []))];

    public void Visit(SchemaType type, JsonObject data, Action<SchemaType, JsonObject, string?> seen) => Object(type, data, "", seen);

    // The objects of a list of blocks whose type is one of these, and the inline blocks of a rich text, at this place only.
    public static IEnumerable<string> BlockTypesIn(JsonNode? value) => value is JsonArray blocks
        ? blocks.Select(BlockTypeOf).OfType<string>()
        : InlineBlockJson.Find(value).Select(inline => inline.BlockType);

    // Takes every block of the type out, inline ones too. True when there was one.
    public bool RemoveBlocks(SchemaType type, JsonObject data, string block)
    {
        var removed = false;
        Visit(type, data, (owner, item, _) =>
        {
            foreach (var field in owner.DeclaredFields)
            {
                switch (field.FieldType)
                {
                    case FieldTypeNames.Blocks when item[KeyOf(field)] is JsonArray blocks:
                        removed |= blocks.RemoveAll(one => BlockTypeOf(one) == block) > 0;
                        break;
                    case FieldTypeNames.RichText:
                        removed |= RemoveInline(item[KeyOf(field)], block);
                        break;
                }
            }
        });
        return removed;
    }

    private static bool RemoveInline(JsonNode? node, string block)
    {
        if (node is not JsonObject item || item["content"] is not JsonArray content)
        {
            return false;
        }

        var removed = content.RemoveAll(child => TextAt(child, Discriminator) == RichTextNodeTypes.InlineBlock && TextAt(child!["attrs"], "blockType") == block) > 0;
        foreach (var child in content)
        {
            removed |= RemoveInline(child, block);
        }

        return removed;
    }

    private void Object(SchemaType owner, JsonObject item, string? path, Action<SchemaType, JsonObject, string?> seen)
    {
        seen(owner, item, path);
        foreach (var field in owner.DeclaredFields)
        {
            var value = item[KeyOf(field)];
            switch (field.FieldType)
            {
                case FieldTypeNames.Component when ComponentOf(field) is { } component:
                    if (value is JsonObject single)
                    {
                        Object(component, single, path is null || field.Multiple ? null : $"{path}{KeyOf(field)}.", seen);
                    }

                    foreach (var one in (value as JsonArray ?? []).OfType<JsonObject>())
                    {
                        Object(component, one, null, seen);
                    }

                    break;
                case FieldTypeNames.Blocks:
                    foreach (var one in (value as JsonArray ?? []).OfType<JsonObject>().ToList())
                    {
                        if (BlockTypeOf(one) is { } name && BlockNamed(name) is { } block)
                        {
                            Object(block, one, null, seen);
                        }
                    }

                    break;
                case FieldTypeNames.RichText:
                    foreach (var inline in InlineBlockJson.Find(value))
                    {
                        foreach (var key in new[] { DocumentCodec.InlineData, DocumentCodec.InlineKept })
                        {
                            if (inline.Attributes[key] is JsonObject data && BlockNamed(inline.BlockType) is { } block)
                            {
                                Object(block, data, null, seen);
                            }
                        }
                    }

                    break;
            }
        }
    }

    private bool Reaches(SchemaType from, SchemaType to, HashSet<SchemaType> seen) =>
        from == to || (seen.Add(from) && PartsOf(from).Any(part => Reaches(part, to, seen)));

    private bool HasRoom(SchemaType from, HashSet<SchemaType> seen) =>
        seen.Add(from) && (from.DeclaredFields.Any(field => field.FieldType is FieldTypeNames.Blocks or FieldTypeNames.RichText) || PartsOf(from).Any(part => HasRoom(part, seen)));

    private IEnumerable<SchemaType> PartsOf(SchemaType type) => type.DeclaredFields.SelectMany(field => field.FieldType switch
    {
        FieldTypeNames.Component => ComponentOf(field) is { } component ? [component] : [],
        FieldTypeNames.Blocks or FieldTypeNames.RichText => SettingValues.List(field, FieldSettings.Blocks).Select(BlockNamed).OfType<SchemaType>(),
        _ => Enumerable.Empty<SchemaType>(),
    });

    private SchemaType? ComponentOf(SchemaField field) =>
        field.Settings.TryGetValue(FieldSettings.Component, out var name) ? _types.Find(type => type.Kind == SchemaTypeKind.Component && type.Name == name as string) : null;

    private SchemaType? BlockNamed(string name) => _types.Find(type => type.Kind == SchemaTypeKind.Block && type.Name == name);

    private static bool IsContentType(SchemaType type) => type.Kind is SchemaTypeKind.Collection or SchemaTypeKind.Singleton;

    private static string? BlockTypeOf(JsonNode? item) => TextAt(item, Discriminator);

    private static string? TextAt(JsonNode? item, string key) =>
        item is JsonObject one && one[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
