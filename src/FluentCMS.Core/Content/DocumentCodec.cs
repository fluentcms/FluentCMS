using System.Globalization;
using System.Text.Json.Nodes;
using FluentCMS.Core.ProseMirror;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Schema;

namespace FluentCMS.Core.Content;

// The row codec of a type whose storage is Document (decision record 0017): the data of its rows, a JSON object, from and to
// the values the columns of a table would hold, so that what reads and writes columns serves both. A value is keyed by the
// id of its field at every depth, or by its name for a field of a component or block of the host, which has no id. A
// decimal of the entry is a sort key and a date and time has seven places, since a query compares both as text; inside a
// list, which nothing compares, a value keeps the form it has in a table.
internal sealed class DocumentCodec(SchemaModel schema)
{
    private const string Discriminator = "type";
    private const string BlockType = "blockType";
    private const string InlineData = "data";
    private const string DateFormat = "yyyy-MM-dd";
    private const string MomentFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    public static JsonObject Parse(string data) => JsonDepth.Parse(data)!.AsObject();

    // A shared row or a locale row as the row of a table: its fields by the column each would have.
    public Dictionary<string, object>? Columns(SchemaType type, Dictionary<string, object>? row, bool localized)
    {
        if (row is null)
        {
            return null;
        }

        var data = Parse((string)row[StorageNames.Data]);
        Dictionary<string, object> columns = new(StringComparer.Ordinal);
        foreach (var stored in FieldStorage.Of(schema, type).Where(item => item.Localized == localized && item.Kind != FieldStorageKind.Reference))
        {
            if (Read(data, stored) is { } value)
            {
                columns[stored.Column] = value;
            }
        }

        return columns;
    }

    // The value a column would hold. A field added since the entry was written has the placeholder its column would.
    public object? Read(JsonObject data, StoredField stored)
    {
        JsonNode? node = data;
        foreach (var key in stored.Keys)
        {
            node = (node as JsonObject)?[key];
        }

        if (node is null)
        {
            return stored.Required ? EntryStore.Placeholder(stored) : null;
        }

        if (stored.Kind == FieldStorageKind.Json)
        {
            return EntryJson.Text(Named(stored.Field, node)!);
        }

        var target = Nullable.GetUnderlyingType(stored.ClrType!) ?? stored.ClrType!;
        if (target == typeof(long))
        {
            return node.GetValue<long>();
        }

        if (target == typeof(bool))
        {
            return node.GetValue<bool>();
        }

        var text = node.GetValue<string>();
        return target == typeof(decimal) ? DecimalKey.Read(text)
            : target == typeof(DateOnly) ? DateOnly.ParseExact(text, DateFormat, CultureInfo.InvariantCulture)
            : target == typeof(DateTimeOffset) ? DateTimeOffset.ParseExact(text, MomentFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
            : text;
    }

    // The data with these fields set to what valueOf gives for a column, over the data the row has. The keys of no field, such
    // as those of a retired one, stay as they are, inside components and blocks too.
    public string Write(string? over, IEnumerable<StoredField> fields, Func<StoredField, object?> valueOf)
    {
        var data = over is null ? [] : Parse(over);
        foreach (var stored in fields)
        {
            Set(data, stored, valueOf(stored));
        }

        return EntryJson.Text(data);
    }

    private void Set(JsonObject data, StoredField stored, object? value)
    {
        var group = data;
        foreach (var key in stored.Keys.Take(stored.Keys.Count - 1))
        {
            if (group[key] is not JsonObject inner)
            {
                if (value is null)
                {
                    return;
                }

                inner = [];
                group[key] = inner;
            }

            group = inner;
        }

        var last = stored.Keys[^1];
        if (ToNode(stored, value, group[last]) is { } node)
        {
            group[last] = node;
        }
        else
        {
            group.Remove(last);
        }
    }

    private JsonNode? ToNode(StoredField stored, object? value, JsonNode? over) => value switch
    {
        null => null,
        string json when stored.Kind == FieldStorageKind.Json => Keyed(stored.Field, JsonDepth.Parse(json), over, BlocksOf(over)),
        decimal number => JsonValue.Create(DecimalKey.Of(number)),
        DateTimeOffset moment => JsonValue.Create(StorageConventions.ToMicroseconds(moment.ToUniversalTime()).ToString(MomentFormat, CultureInfo.InvariantCulture)),
        _ => EntryJson.ToNode(value),
    };

    // JSON as an entry has it, by name, from the JSON of data. A key of no field is left out.
    private JsonNode? Named(SchemaField field, JsonNode? value)
    {
        switch (field.FieldType)
        {
            case FieldTypeNames.Blocks when value is JsonArray blocks:
                return new JsonArray([.. blocks.Select(item => BlockOf(item) is { } block ? Named(block, (JsonObject)item!, isBlock: true) : item?.DeepClone())]);
            case FieldTypeNames.Component when ComponentOf(field) is { } component:
                return value switch
                {
                    JsonArray items => new JsonArray([.. items.Select(item => item is JsonObject one ? Named(component, one, isBlock: false) : item?.DeepClone())]),
                    JsonObject single => Named(component, single, isBlock: false),
                    _ => value?.DeepClone(),
                };
            case FieldTypeNames.RichText:
                return Inline(value, (block, _, data) => Named(block, data, isBlock: false));
            default:
                return value?.DeepClone();
        }
    }

    private JsonObject Named(SchemaType owner, JsonObject item, bool isBlock)
    {
        JsonObject named = [];
        if (isBlock)
        {
            CopyBlockKeys(item, named);
        }

        foreach (var field in owner.Fields)
        {
            if (item.TryGetPropertyValue(KeyOf(field), out var value))
            {
                named[field.Name] = Named(field, value);
            }
        }

        return named;
    }

    // The way back. over is the value stored at the same place, whose keys of no field are kept.
    private JsonNode? Keyed(SchemaField field, JsonNode? value, JsonNode? over, Dictionary<string, JsonObject> stored)
    {
        switch (field.FieldType)
        {
            case FieldTypeNames.Blocks when value is JsonArray blocks:
                return new JsonArray([.. blocks.Select(item => BlockOf(item) is { } block
                    ? Keyed(block, (JsonObject)item!, Paired(stored, block.Name, (JsonObject)item!), stored, isBlock: true)
                    : item?.DeepClone())]);
            case FieldTypeNames.Component when ComponentOf(field) is { } component:
                return value switch
                {
                    JsonArray items => KeyedItems(component, items, over as JsonArray, stored),
                    JsonObject single => Keyed(component, single, over as JsonObject, stored, isBlock: false),
                    _ => value?.DeepClone(),
                };
            case FieldTypeNames.RichText:
                return Inline(value, (block, attributes, data) => Keyed(block, data, Paired(stored, block.Name, attributes), stored, isBlock: false));
            default:
                return value?.DeepClone();
        }
    }

    private JsonObject Keyed(SchemaType owner, JsonObject item, JsonObject? over, Dictionary<string, JsonObject> stored, bool isBlock)
    {
        JsonObject keyed = [];
        HashSet<string> known = new(StringComparer.Ordinal);
        if (isBlock)
        {
            CopyBlockKeys(item, keyed);
            known.UnionWith([Discriminator, BlockIds.Key]);
        }

        foreach (var field in owner.Fields)
        {
            var key = KeyOf(field);
            known.Add(key);
            if (item.TryGetPropertyValue(field.Name, out var value))
            {
                keyed[key] = Keyed(field, value, over?[key], stored);
            }
        }

        foreach (var (key, value) in over ?? [])
        {
            if (!known.Contains(key))
            {
                keyed[key] = value?.DeepClone();
            }
        }

        return keyed;
    }

    // The items of a repeated component have no id. One that did not change is found wherever it went, and one that did is
    // the one in its place, as long as the list has as many items as before: a value kept with the wrong item would be worse
    // than one that is gone.
    private JsonArray KeyedItems(SchemaType component, JsonArray items, JsonArray? over, Dictionary<string, JsonObject> stored)
    {
        var before = over?.Select(item => item as JsonObject).ToList() ?? [];
        var paired = new JsonObject?[items.Count];
        if (before.Exists(item => item is not null && HoldsUnknown(component, item)))
        {
            var names = before.ConvertAll(item => item is null ? null : Named(component, item, isBlock: false));
            var taken = new bool[before.Count];
            for (var index = 0; index < items.Count; index++)
            {
                var same = names.FindIndex(0, name => name is not null && JsonNode.DeepEquals(name, items[index]));
                while (same >= 0 && taken[same])
                {
                    same = same + 1 < names.Count ? names.FindIndex(same + 1, name => name is not null && JsonNode.DeepEquals(name, items[index])) : -1;
                }

                if (same >= 0)
                {
                    taken[same] = true;
                    paired[index] = before[same];
                }
            }

            for (var index = 0; index < items.Count && items.Count == before.Count; index++)
            {
                if (paired[index] is null && !taken[index])
                {
                    paired[index] = before[index];
                }
            }
        }

        return new JsonArray([.. items.Select((item, index) => item is JsonObject one ? Keyed(component, one, paired[index], stored, isBlock: false) : item?.DeepClone())]);
    }

    private static bool HoldsUnknown(SchemaType owner, JsonObject item)
    {
        var known = owner.Fields.Select(KeyOf).ToHashSet(StringComparer.Ordinal);
        return item.Any(pair => !known.Contains(pair.Key) || pair.Value is JsonObject or JsonArray);
    }

    // The data of each inline block of a rich text document, replaced.
    private JsonNode? Inline(JsonNode? document, Func<SchemaType, JsonObject, JsonObject, JsonObject> replace)
    {
        var copy = document?.DeepClone();
        foreach (var inline in InlineBlockJson.Find(copy))
        {
            if (inline.Data is { } data && FindBlock(inline.BlockType) is { } block)
            {
                inline.Attributes[InlineData] = replace(block, inline.Attributes, data);
            }
        }

        return copy;
    }

    // Every block and inline block of a stored value that has an id, which is unique in its field at every depth, so that a
    // block that moved to another list keeps what its data held.
    private static Dictionary<string, JsonObject> BlocksOf(JsonNode? value)
    {
        Dictionary<string, JsonObject> found = new(StringComparer.Ordinal);
        Visit(value);
        return found;

        void Visit(JsonNode? node)
        {
            switch (node)
            {
                case JsonArray items:
                    foreach (var item in items)
                    {
                        Visit(item);
                    }

                    break;
                case JsonObject item:
                    if (BlockIds.Of(item) is { } id)
                    {
                        if (TextAt(item, Discriminator) is { } type)
                        {
                            found.TryAdd($"{type}:{id}", item);
                        }
                        else if (TextAt(item, BlockType) is { } inline && item[InlineData] is JsonObject data)
                        {
                            found.TryAdd($"{inline}:{id}", data);
                        }
                    }

                    foreach (var (_, inner) in item)
                    {
                        Visit(inner);
                    }

                    break;
            }
        }
    }

    private static JsonObject? Paired(Dictionary<string, JsonObject> stored, string block, JsonObject holder) =>
        BlockIds.Of(holder) is { } id ? stored.GetValueOrDefault($"{block}:{id}") : null;

    private static void CopyBlockKeys(JsonObject from, JsonObject to)
    {
        foreach (var key in new[] { Discriminator, BlockIds.Key })
        {
            if (from.TryGetPropertyValue(key, out var value))
            {
                to[key] = value?.DeepClone();
            }
        }
    }

    private static string KeyOf(SchemaField field) => field.Id ?? field.Name;

    private static string? TextAt(JsonObject item, string key) => item[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private SchemaType? BlockOf(JsonNode? item) => item is JsonObject block && TextAt(block, Discriminator) is { } name ? FindBlock(name) : null;

    // A retired block too, whose values an entry may still hold.
    private SchemaType? FindBlock(string name) =>
        schema.FindBlock(name) ?? schema.RetiredTypes.FirstOrDefault(type => type.Kind == SchemaTypeKind.Block && type.Name == name);

    private SchemaType? ComponentOf(SchemaField field) =>
        field.Settings.TryGetValue(FieldSettings.Component, out var name) && name is string component ? schema.FindComponent(component) : null;
}

// Reads the fields of one row after another, and parses the data of each row once.
internal sealed class DocumentReader(DocumentCodec codec)
{
    private string? _text;
    private JsonObject _data = [];

    public object? Read(object? data, StoredField stored)
    {
        if (data is not string text)
        {
            return null;
        }

        if (!ReferenceEquals(text, _text))
        {
            _data = DocumentCodec.Parse(text);
            _text = text;
        }

        return codec.Read(_data, stored);
    }
}
