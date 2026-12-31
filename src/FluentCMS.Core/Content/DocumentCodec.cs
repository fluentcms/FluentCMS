using System.Globalization;
using System.Text.Json;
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
    private const string InlineData = "data";

    // The attribute of an inline block that has no data of its own but values of retired fields. Only the codec writes it, and
    // what a client sends under this name is dropped, since it could set a field past its access and its rules.
    public const string InlineKept = "$data";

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

        return Value(stored, node) ?? (stored.Required ? EntryStore.Placeholder(stored) : null);
    }

    // A field of a component of the host may change its type, which leaves values of another kind under its name. Such a
    // value is none.
    private object? Value(StoredField stored, JsonNode? node)
    {
        if (stored.Kind == FieldStorageKind.Json)
        {
            return IsOfKind(stored.Field, node) ? EntryJson.Text(Named(stored.Field, node)!) : null;
        }

        if (node is not JsonValue value)
        {
            return null;
        }

        var target = Nullable.GetUnderlyingType(stored.ClrType!) ?? stored.ClrType!;
        if (target == typeof(long))
        {
            return value.TryGetValue<long>(out var number) ? number : null;
        }

        if (target == typeof(bool))
        {
            return value.TryGetValue<bool>(out var flag) ? flag : null;
        }

        return value.TryGetValue<string>(out var text) ? OfText(text, target) : null;
    }

    // What InData wrote as text, null when it is not of the type.
    public static object? OfText(string text, Type target)
    {
        if (target == typeof(decimal))
        {
            return DecimalKey.Read(text);
        }

        if (target == typeof(DateOnly))
        {
            return DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
        }

        if (target == typeof(DateTimeOffset))
        {
            return DateTimeOffset.TryParseExact(text, MomentFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment) ? moment : null;
        }

        return text;
    }

    // Whether JSON is a value of the field, in the form it has inside a list.
    private static bool IsOfKind(SchemaField field, JsonNode? node)
    {
        if (node is null)
        {
            return false;
        }

        if (field.Multiple || field.FieldType == FieldTypeNames.Blocks)
        {
            return node is JsonArray;
        }

        var value = node as JsonValue;
        string? text = null;
        value?.TryGetValue(out text);
        return field.FieldType switch
        {
            FieldTypeNames.RichText or FieldTypeNames.Component => node is JsonObject,
            FieldTypeNames.Text or FieldTypeNames.LongText or FieldTypeNames.Slug => text is not null,
            FieldTypeNames.Integer => value is not null && value.TryGetValue<long>(out _),
            FieldTypeNames.Decimal => value is not null && value.TryGetValue<decimal>(out _),
            FieldTypeNames.Boolean => value is not null && value.TryGetValue<bool>(out _),
            FieldTypeNames.Date => DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            FieldTypeNames.DateTime => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _),
            _ => true,
        };
    }

    // The data with these fields set to what valueOf gives for a column, over the data the row has. The keys of no field, such
    // as those of a retired one, stay as they are, inside components and blocks too. sources is other data of the entry, the
    // first to go by first, which a block or an item that the row no longer has may come back from.
    public string Write(SchemaType type, string? over, IReadOnlyList<JsonObject> sources, IEnumerable<StoredField> fields, Func<StoredField, object?> valueOf)
    {
        var data = over is null ? [] : Parse(over);
        List<JsonNode> kept = [data, .. sources];
        Dictionary<string, Dictionary<string, List<JsonNode>>> blocks = new(StringComparer.Ordinal);
        foreach (var stored in fields)
        {
            var value = valueOf(stored);
            if (stored.Kind != FieldStorageKind.Json || value is not string json)
            {
                Set(data, stored, ToNode(value));
                continue;
            }

            // A block may move between the lists of one single component, so the blocks are those of the whole of it, found
            // before the first of its lists is set.
            var root = stored.Keys[0];
            if (!blocks.TryGetValue(root, out var byId))
            {
                blocks[root] = byId = BlocksOf(type.Fields.First(field => KeyOf(field) == root), Inside(kept, root));
            }

            var overs = stored.Keys.Aggregate(kept, Inside);
            Set(data, stored, Keyed(stored.Field, JsonDepth.Parse(json), overs, byId));
        }

        return EntryJson.Text(data);
    }

    // The fields of a version, which are under their names, as data: a source of Write.
    public JsonObject FromSnapshot(SchemaType type, JsonObject fields) => Keyed(type, fields, [], null, isBlock: false);

    private static List<JsonNode> Inside(List<JsonNode> nodes, string key) =>
        [.. nodes.OfType<JsonObject>().Select(node => node[key]).OfType<JsonNode>()];

    private static void Set(JsonObject data, StoredField stored, JsonNode? node)
    {
        var group = data;
        foreach (var key in stored.Keys.Take(stored.Keys.Count - 1))
        {
            if (group[key] is not JsonObject inner)
            {
                if (node is null)
                {
                    return;
                }

                inner = [];
                group[key] = inner;
            }

            group = inner;
        }

        var last = stored.Keys[^1];
        if (node is not null)
        {
            group[last] = node;
        }
        else
        {
            group.Remove(last);
        }
    }

    private static JsonNode? ToNode(object? value) => value is null ? null : EntryJson.ToNode(InData(value));

    // A value of a column in the form it has in data, which is also what a query compares it with.
    public static object InData(object value) => value switch
    {
        decimal number => DecimalKey.Of(number),
        DateOnly day => day.ToString(DateFormat, CultureInfo.InvariantCulture),
        DateTimeOffset moment => StorageConventions.ToMicroseconds(moment.ToUniversalTime()).ToString(MomentFormat, CultureInfo.InvariantCulture),
        _ => value,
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
                return InlineNamed(value);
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
            if (item.TryGetPropertyValue(KeyOf(field), out var value) && (value is null || IsOfKind(field, value)))
            {
                named[field.Name] = Named(field, value);
            }
        }

        return named;
    }

    // The way back. overs is what the row and then the sources hold at the same place, whose keys of no field are kept. With
    // no stored blocks the value is one of a version, whose retired fields are translated as the others.
    private JsonNode? Keyed(SchemaField field, JsonNode? value, List<JsonNode> overs, Dictionary<string, List<JsonNode>>? stored)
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
                    JsonArray items => KeyedItems(component, items, overs, stored),
                    JsonObject single => Keyed(component, single, overs, stored, isBlock: false),
                    _ => value?.DeepClone(),
                };
            case FieldTypeNames.RichText:
                return InlineKeyed(value, stored);
            default:
                return value?.DeepClone();
        }
    }

    private JsonObject Keyed(SchemaType owner, JsonObject item, List<JsonNode> overs, Dictionary<string, List<JsonNode>>? stored, bool isBlock)
    {
        JsonObject keyed = [];
        HashSet<string> known = new(StringComparer.Ordinal);
        if (isBlock)
        {
            CopyBlockKeys(item, keyed);
            known.UnionWith([Discriminator, BlockIds.Key]);
        }

        foreach (var field in stored is null ? owner.Fields.Concat(owner.RetiredFields) : owner.Fields)
        {
            var key = KeyOf(field);
            known.Add(key);
            if (item.TryGetPropertyValue(field.Name, out var value))
            {
                keyed[key] = Keyed(field, value, Inside(overs, key), stored);
            }
        }

        foreach (var (key, value) in overs.OfType<JsonObject>().SelectMany(over => over))
        {
            if (!known.Contains(key) && !keyed.ContainsKey(key))
            {
                keyed[key] = value?.DeepClone();
            }
        }

        return keyed;
    }

    // The items of a repeated component have no id, so one is found by its content, wherever it went. One that changed keeps
    // nothing: a value kept with the wrong item would be worse than one that is gone.
    private JsonArray KeyedItems(SchemaType component, JsonArray items, List<JsonNode> overs, Dictionary<string, List<JsonNode>>? stored)
    {
        var paired = items.Select(_ => new List<JsonNode>()).ToList();
        List<JsonObject?>? sent = null;
        foreach (var over in overs.OfType<JsonArray>().Where(over => over.OfType<JsonObject>().Any(item => HoldsUnknown(component, item))))
        {
            sent ??= [.. items.Select(item => item is JsonObject one ? Comparable(one) : null)];
            Pair(component, over, sent, paired);
        }

        return new JsonArray([.. items.Select((item, index) => item is JsonObject one ? Keyed(component, one, paired[index], stored, isBlock: false) : item?.DeepClone())]);
    }

    private void Pair(SchemaType component, JsonArray over, List<JsonObject?> sent, List<List<JsonNode>> paired)
    {
        var before = over.Select(item => item is JsonObject one ? Comparable(Named(component, one, isBlock: false)) : null).ToList();
        for (var index = 0; index < sent.Count; index++)
        {
            if (sent[index] is not { } item)
            {
                continue;
            }

            var alike = Alike(sent, item);
            if (alike[0] < index)
            {
                continue;
            }

            // Of items that differ only in what a retired field holds, nothing tells which one went.
            var stored = Alike(before, item);
            if (alike.Count != stored.Count && stored.Exists(at => !JsonNode.DeepEquals(over[at], over[stored[0]])))
            {
                continue;
            }

            foreach (var (now, then) in alike.Zip(stored))
            {
                paired[now].Add(over[then]!);
            }
        }
    }

    private static List<int> Alike(List<JsonObject?> items, JsonObject item) =>
        [.. Enumerable.Range(0, items.Count).Where(index => JsonNode.DeepEquals(items[index], item))];

    // A key that holds nothing is the same as no key, as it is to EntryComposer.
    private static JsonObject Comparable(JsonObject item)
    {
        JsonObject result = [];
        foreach (var (key, value) in item)
        {
            if (ComparableValue(value) is { } inner and not JsonObject { Count: 0 })
            {
                result[key] = inner;
            }
        }

        return result;
    }

    private static JsonNode? ComparableValue(JsonNode? value) => value switch
    {
        JsonObject inner => Comparable(inner),
        JsonArray items => new JsonArray([.. items.Select(ComparableValue)]),
        _ => value?.DeepClone(),
    };

    private static bool HoldsUnknown(SchemaType owner, JsonObject item)
    {
        var known = owner.Fields.Select(KeyOf).ToHashSet(StringComparer.Ordinal);
        return item.Any(pair => !known.Contains(pair.Key) || pair.Value is JsonObject or JsonArray);
    }

    // A rich text document with the data of its inline blocks by name.
    private JsonNode? InlineNamed(JsonNode? document)
    {
        var copy = document?.DeepClone();
        foreach (var inline in InlineBlockJson.Find(copy))
        {
            var kept = inline.Attributes[InlineKept] as JsonObject;
            inline.Attributes.Remove(InlineKept);
            if (FindBlock(inline.BlockType) is not { } block)
            {
                continue;
            }

            // A field that was restored since has its value in what was kept.
            if (inline.Data is { } data)
            {
                inline.Attributes[InlineData] = Named(block, data, isBlock: false);
            }
            else if (kept is not null && Named(block, kept, isBlock: false) is { Count: > 0 } restored)
            {
                inline.Attributes[InlineData] = restored;
            }
        }

        return copy;
    }

    private JsonNode? InlineKeyed(JsonNode? document, Dictionary<string, List<JsonNode>>? stored)
    {
        var copy = document?.DeepClone();
        foreach (var inline in InlineBlockJson.Find(copy))
        {
            inline.Attributes.Remove(InlineKept);
            if (FindBlock(inline.BlockType) is not { } block)
            {
                continue;
            }

            var keyed = Keyed(block, inline.Data ?? [], Paired(stored, block.Name, inline.Attributes), stored, isBlock: false);
            if (inline.Data is not null)
            {
                inline.Attributes[InlineData] = keyed;
            }
            else if (keyed.Count > 0)
            {
                inline.Attributes[InlineKept] = keyed;
            }
        }

        return copy;
    }

    // Every block and inline block that these values of a top-level field hold in fields of their own and that has an id, which
    // is unique in the field at every depth, so that a block that moved to another list keeps what its data held. A json
    // field may hold what looks like a block and is none.
    private Dictionary<string, List<JsonNode>> BlocksOf(SchemaField top, List<JsonNode> values)
    {
        Dictionary<string, List<JsonNode>> found = new(StringComparer.Ordinal);
        values.ForEach(value => Visit(top, value));
        return found;

        void Visit(SchemaField field, JsonNode? node)
        {
            switch (field.FieldType)
            {
                case FieldTypeNames.Blocks when node is JsonArray items:
                    foreach (var item in items)
                    {
                        if (BlockOf(item) is { } block)
                        {
                            Add(block, (JsonObject)item!, (JsonObject)item!);
                        }
                    }

                    break;
                case FieldTypeNames.Component when ComponentOf(field) is { } component:
                    foreach (var item in node is JsonArray list ? list.ToList() : [node])
                    {
                        VisitFields(component, item as JsonObject);
                    }

                    break;
                case FieldTypeNames.RichText:
                    foreach (var inline in InlineBlockJson.Find(node))
                    {
                        if (FindBlock(inline.BlockType) is { } block && (inline.Data ?? inline.Attributes[InlineKept]) is JsonObject data)
                        {
                            Add(block, inline.Attributes, data);
                        }
                    }

                    break;
            }
        }

        void VisitFields(SchemaType owner, JsonObject? item)
        {
            foreach (var field in owner.Fields)
            {
                Visit(field, item?[KeyOf(field)]);
            }
        }

        void Add(SchemaType block, JsonObject holder, JsonObject item)
        {
            if (BlockIds.Of(holder) is { } id)
            {
                var key = $"{block.Name}:{id}";
                if (!found.TryGetValue(key, out var blocks))
                {
                    found[key] = blocks = [];
                }

                blocks.Add(item);
            }

            VisitFields(block, item);
        }
    }

    private static List<JsonNode> Paired(Dictionary<string, List<JsonNode>>? stored, string block, JsonObject holder) =>
        BlockIds.Of(holder) is { } id && stored?.GetValueOrDefault($"{block}:{id}") is { } found ? found : [];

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
    private SchemaType? FindBlock(string name) => schema.FindBlock(name) ?? FindRetired(SchemaTypeKind.Block, name);

    // A retired component is one of a retired field, which a version may hold.
    private SchemaType? ComponentOf(SchemaField field) =>
        field.Settings.TryGetValue(FieldSettings.Component, out var name) && name is string component
            ? schema.FindComponent(component) ?? FindRetired(SchemaTypeKind.Component, component)
            : null;

    private SchemaType? FindRetired(SchemaTypeKind kind, string name) =>
        schema.RetiredTypes.FirstOrDefault(type => type.Kind == kind && type.Name == name);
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
