using System.Text.Json.Nodes;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// A type as it is edited: its settings and its active fields in their order, as JSON the API takes (FieldDraft). Its retired
// fields are only shown, since a save leaves them out and they stay.
public sealed class TypeDraft
{
    public const string GlobalScope = "global";

    private TypeDraft(string kind, JsonObject settings, List<FieldDraft> fields, IReadOnlyList<FieldDraft> retired)
    {
        (Kind, Settings, Fields, RetiredFields) = (kind, settings, fields, retired);
    }

    public string Kind { get; }

    public JsonObject Settings { get; }

    public List<FieldDraft> Fields { get; }

    public IReadOnlyList<FieldDraft> RetiredFields { get; private set; }

    public string Name
    {
        get => Text("name") ?? "";
        set => Settings["name"] = value;
    }

    // Empty while the user has cleared it, which is not saved.
    public string? DisplayName
    {
        get => Text("displayName");
        set => Set("displayName", value is null ? null : JsonValue.Create(value));
    }

    public bool Localized
    {
        get => Settings["localized"] is JsonValue value && value.TryGetValue(out bool on) && on;
        set => Set("localized", value ? JsonValue.Create(true) : null);
    }

    public bool Global
    {
        get => string.Equals(Text("scope"), GlobalScope, StringComparison.OrdinalIgnoreCase);
        set => Set("scope", value ? JsonValue.Create(GlobalScope) : null);
    }

    public bool BlocksUnpublishedReferences
    {
        get => string.Equals(Text("unpublishedReferences"), "block", StringComparison.OrdinalIgnoreCase);
        set => Set("unpublishedReferences", value ? JsonValue.Create("block") : null);
    }

    public string? TitleField
    {
        get => Text("titleField");
        set => Set("titleField", string.IsNullOrEmpty(value) ? null : JsonValue.Create(value));
    }

    public int? MaxVersions
    {
        get => Whole("maxVersions");
        set => Set("maxVersions", value is null ? null : JsonValue.Create(value.Value));
    }

    public int? TrashRetentionDays
    {
        get => Whole("trashRetentionDays");
        set => Set("trashRetentionDays", value is null ? null : JsonValue.Create(value.Value));
    }

    public static TypeDraft Create(string kind) => new(kind, new JsonObject { ["name"] = "" }, [], []);

    // The type of definitions that hold one, as a read, a save and a merge give them.
    public static TypeDraft Read(JsonObject definitions, string kind) => ReadType((definitions[TypeKinds.Key(kind)] as JsonArray)?.FirstOrDefault() as JsonObject ?? [], kind);

    public static IReadOnlyList<TypeDraft> ReadAll(JsonObject definitions) =>
    [
        .. TypeKinds.All.SelectMany(kind => (definitions[TypeKinds.Key(kind)] as JsonArray ?? []).OfType<JsonObject>().Select(type => ReadType(type, kind))),
    ];

    public TypeDraft Clone() => new(Kind, Settings.DeepClone().AsObject(), [.. Fields.Select(field => field.Clone())], RetiredFields);

    public FieldDraft? Field(string key) => Fields.FirstOrDefault(field => field.Key == key);

    public void Replace(FieldDraft field)
    {
        var index = Fields.FindIndex(other => other.Key == field.Key);
        if (index < 0)
        {
            Fields.Add(field);
        }
        else
        {
            Fields[index] = field;
        }
    }

    // Takes over what the user retired, restored or deleted from the version that has it, and no other change of that version.
    public void Follow(TypeDraft now, string? key)
    {
        if (key is not null && now.Field(key) is null)
        {
            Fields.RemoveAll(field => field.Key == key);
        }
        else if (key is not null && Field(key) is null)
        {
            DraftMerge.Insert(Fields, now.Fields, now.Field(key)!.Clone());
        }

        RetiredFields = [.. now.RetiredFields.Where(field => Field(field.Key) is null)];
    }

    public JsonObject ToDefinitions()
    {
        var type = Settings.DeepClone().AsObject();
        type["fields"] = new JsonArray([.. Fields.Select(field => field.Json.DeepClone())]);
        return new JsonObject { [TypeKinds.Key(Kind)] = new JsonArray(type) };
    }

    private static TypeDraft ReadType(JsonObject type, string kind)
    {
        var settings = type.DeepClone().AsObject();
        settings.Remove("fields");
        List<FieldDraft> fields = [];
        List<FieldDraft> retired = [];
        foreach (var json in (type["fields"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var copy = json.DeepClone().AsObject();
            var id = copy["id"] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
            var name = copy["name"] is JsonValue named && named.TryGetValue(out string? field) ? field : "";
            var draft = new FieldDraft(id ?? name ?? "", copy, isNew: false);
            (draft.Retired ? retired : fields).Add(draft);
        }

        return new TypeDraft(kind, settings, fields, retired);
    }

    private string? Text(string key) => Settings[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private int? Whole(string key) => Settings[key] is JsonValue value && FieldDraft.NumberOf(value) is { } number ? (int)number : null;

    private void Set(string key, JsonNode? value)
    {
        if (value is null)
        {
            Settings.Remove(key);
        }
        else
        {
            Settings[key] = value;
        }
    }
}
