using System.Text.Json.Nodes;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// A field as it is edited, over the JSON the API takes: what the half does not know, such as a setting of a plugin's field type,
// stays as it came. A setter takes a key out at its default, as the server writes a definition, so that equal fields are equal
// JSON. Key is the field's id, or one made here while the server has given none.
public sealed class FieldDraft
{
    private const string DisplayKey = "display";

    public FieldDraft(string key, JsonObject json, bool isNew)
    {
        (Key, Json, IsNew) = (key, json, isNew);
    }

    public string Key { get; }

    public JsonObject Json { get; }

    public bool IsNew { get; }

    public string Name
    {
        get => Text("name") ?? "";
        set => Json["name"] = value;
    }

    public string Type => Text("type") ?? "";

    public string? Id => Text("id");

    public bool Retired => Flag("retired");

    public bool Multiple
    {
        get => Flag("multiple");
        set => SetFlag("multiple", value);
    }

    public bool Required
    {
        get => Flag("required");
        set => SetFlag("required", value);
    }

    public bool Unique
    {
        get => Flag("unique");
        set => SetFlag("unique", value);
    }

    public bool Indexed
    {
        get => Flag("indexed");
        set => SetFlag("indexed", value);
    }

    public bool Searchable
    {
        get => Flag("searchable");
        set => SetFlag("searchable", value);
    }

    public bool ReadOnly
    {
        get => Flag("readOnly");
        set => SetFlag("readOnly", value);
    }

    public bool Hidden
    {
        get => Flag("hidden");
        set => SetFlag("hidden", value);
    }

    public bool Localizable
    {
        get => Flag("localizable");
        set => SetFlag("localizable", value);
    }

    public bool Ordered
    {
        get => Flag("ordered");
        set => SetFlag("ordered", value);
    }

    public string? Pattern
    {
        get => Text("pattern");
        set => SetText("pattern", value);
    }

    public string? Source
    {
        get => Text("source");
        set => SetText("source", value);
    }

    public string? Target
    {
        get => Text("target");
        set => SetText("target", value);
    }

    public string? Reverse
    {
        get => Text("reverse");
        set => SetText("reverse", value);
    }

    public string? Component
    {
        get => Text("component");
        set => SetText("component", value);
    }

    public int? MinLength
    {
        get => (int?)Number("minLength");
        set => SetNumber("minLength", value);
    }

    public int? MaxLength
    {
        get => (int?)Number("maxLength");
        set => SetNumber("maxLength", value);
    }

    public int? Precision
    {
        get => (int?)Number("precision");
        set => SetNumber("precision", value);
    }

    public int? Scale
    {
        get => (int?)Number("scale");
        set => SetNumber("scale", value);
    }

    public decimal? Minimum
    {
        get => Number("minimum");
        set => SetNumber("minimum", value);
    }

    public decimal? Maximum
    {
        get => Number("maximum");
        set => SetNumber("maximum", value);
    }

    public string? Help
    {
        get => DisplayText("help");
        set => SetDisplay("help", value);
    }

    public string? Placeholder
    {
        get => DisplayText("placeholder");
        set => SetDisplay("placeholder", value);
    }

    public string? Label
    {
        get => DisplayText("label");
        set => SetDisplay("label", value);
    }

    public string? Tab
    {
        get => DisplayText("tab");
        set => SetDisplay("tab", value);
    }

    public string? Group
    {
        get => DisplayText("group");
        set => SetDisplay("group", value);
    }

    // From 1 to 12 of the form's columns, or null for the whole row.
    public int? Width
    {
        get => (Json[DisplayKey] as JsonObject)?["width"] is JsonValue value && value.TryGetValue(out int width) && width is > 0 and <= 12 ? width : null;
        set => SetDisplay("width", value is null ? null : JsonValue.Create(value.Value));
    }

    public static FieldDraft Create(string type)
    {
        var json = new JsonObject { ["name"] = "", ["type"] = type };
        return new FieldDraft($"new-{Guid.NewGuid():N}", json, isNew: true);
    }

    public FieldDraft Clone() => new(Key, Json.DeepClone().AsObject(), IsNew);

    public bool SameAs(FieldDraft other) => JsonNode.DeepEquals(Json, other.Json);

    public string? Text(string key) => Json[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    public void SetText(string key, string? value) => Set(key, string.IsNullOrEmpty(value) ? null : JsonValue.Create(value));

    public bool Flag(string key) => Json[key] is JsonValue value && value.TryGetValue(out bool flag) && flag;

    public void SetFlag(string key, bool value) => Set(key, value ? JsonValue.Create(true) : null);

    public decimal? Number(string key) => Json[key] is JsonValue value ? NumberOf(value) : null;

    public void SetNumber(string key, decimal? value) =>
        Set(key, value is not { } number ? null : number == decimal.Truncate(number) && Math.Abs(number) < long.MaxValue ? JsonValue.Create((long)number) : JsonValue.Create(number));

    public IReadOnlyList<string> List(string key) =>
        Json[key] is JsonArray items ? [.. items.OfType<JsonValue>().Select(item => item.TryGetValue(out string? text) ? text : null).OfType<string>()] : [];

    // An empty list leaves the key out, which is how a rich text takes no block and a media field any file.
    public void SetList(string key, IReadOnlyList<string> values) =>
        Set(key, values.Count == 0 ? null : new JsonArray([.. values.Select(value => JsonValue.Create(value))]));

    public void Set(string key, JsonNode? value)
    {
        if (value is null)
        {
            Json.Remove(key);
        }
        else
        {
            Json[key] = value;
        }
    }

    public string? DisplayText(string key) => (Json[DisplayKey] as JsonObject)?[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    public void SetDisplay(string key, string? value) => SetDisplay(key, string.IsNullOrEmpty(value) ? null : JsonValue.Create(value));

    internal static decimal? NumberOf(JsonValue value) =>
        value.TryGetValue(out decimal number) ? number : value.TryGetValue(out long whole) ? whole : value.TryGetValue(out int small) ? small : value.TryGetValue(out double real) ? (decimal)real : null;

    internal void SetDisplay(string key, JsonValue? value)
    {
        var display = Json[DisplayKey] as JsonObject;
        if (value is not null)
        {
            if (display is null)
            {
                display = [];
                Json[DisplayKey] = display;
            }

            display[key] = value;
        }
        else if (display is not null)
        {
            display.Remove(key);
            if (display.Count == 0)
            {
                Json.Remove(DisplayKey);
            }
        }
    }
}
