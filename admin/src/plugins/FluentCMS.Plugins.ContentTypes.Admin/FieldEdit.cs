using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// An option of a select while it is edited, which keeps its identity while its text changes and it moves.
public sealed class OptionRow(string text)
{
    public string Id { get; } = Guid.NewGuid().ToString("N");

    public string Text { get; set; } = text;
}

// A setting of a plugin's field type, as the kinds of input its descriptor asks for.
public sealed class SettingInput(FieldDraft edited, Api.FieldTypeSetting setting)
{
    public string Key => setting.Key;

    public bool Required => setting.Required;

    public string Kind => setting.Kind.ToLowerInvariant();

    public string? Text
    {
        get => edited.Text(setting.Key);
        set => edited.SetText(setting.Key, value);
    }

    public bool IsSet => edited.Json[setting.Key] is not null;

    // Off is said too, since what the plugin takes for a setting that is not there may be on.
    public bool Flag
    {
        get => edited.Flag(setting.Key);
        set => edited.Set(setting.Key, JsonValue.Create(value));
    }

    public long? Whole
    {
        get => (long?)edited.Number(setting.Key);
        set => edited.SetNumber(setting.Key, value);
    }

    public decimal? Number
    {
        get => edited.Number(setting.Key);
        set => edited.SetNumber(setting.Key, value);
    }

    public string? List
    {
        get => string.Join(", ", edited.List(setting.Key));
        set => edited.SetList(setting.Key, Split(value));
    }

    public static IReadOnlyList<string> Split(string? text) => [.. (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct()];
}

// The part of the form a problem is in, the id of its input after the prefix of the form, and what is wrong.
public sealed record FieldProblem(string Part, string Input, string Text);

// One field while its form is open: a copy, so that Cancel leaves the type as it was.
public sealed class FieldEdit
{
    public const string General = "general";
    public const string Rules = "rules";
    public const string Form = "form";

    private static readonly string[] MediaTypes = ["image/*", "video/*", "audio/*", "application/pdf"];

    // The settings the parts of the form have an input for; a field type of a plugin says its own.
    private static readonly HashSet<string> Known =
    [
        "name", "type", "id", "retired", "multiple", "required", "unique", "indexed", "searchable", "readOnly", "hidden", "localizable", "formerNames",
        "display", "visibleWhen", "requiredWhen", "minLength", "maxLength", "minimum", "maximum", "pattern", "defaultValue", "options", "source",
        "component", "blocks", "target", "ordered", "reverse", "accept", "precision", "scale",
    ];

    private string? label;
    private string? otherMedia;

    public FieldEdit(FieldDraft field, TypeDraft type, FieldTypeInfo info)
    {
        (Original, Field, Type, Info) = (field, field.Clone(), type, info);
        Options = [.. Field.List("options").Select(option => new OptionRow(option))];
        VisibleWhen = ConditionModel.Read(Field.Json["visibleWhen"]);
        RequiredWhen = ConditionModel.Read(Field.Json["requiredWhen"]);
        Settings = info.BuiltIn ? [] : [.. info.Settings.Select(setting => new SettingInput(Field, setting))];
        NameTouched = !field.IsNew || field.Name.Length > 0;
        otherMedia = string.Join(", ", Field.List("accept").Except(MediaTypes));
        (Tab, Group) = (FormParts.Tab(field), FormParts.Group(field));
    }

    public FieldDraft Original { get; }

    public FieldDraft Field { get; }

    // Another version of the type once one is read under the open form.
    public TypeDraft Type { get; set; }

    public FieldTypeInfo Info { get; }

    public IReadOnlyList<FieldDraft> Others => [.. Type.Fields.Where(other => other.Key != Field.Key)];

    public List<OptionRow> Options { get; set; }

    public ConditionModel VisibleWhen { get; }

    public ConditionModel RequiredWhen { get; }

    public IReadOnlyList<SettingInput> Settings { get; }

    // What the field has that no input here stands for. It is kept as it is.
    public IReadOnlyList<KeyValuePair<string, JsonNode?>> Unknown =>
        [.. Field.Json.Where(pair => !Known.Contains(pair.Key) && Settings.All(setting => setting.Key != pair.Key))];

    public bool NameTouched { get; private set; }

    public string? Tab { get; set; }

    public string? Group { get; set; }

    public string? OtherMedia
    {
        get => otherMedia;
        set
        {
            otherMedia = value;
            Accept(MediaTypes.Where(type => Field.List("accept").Contains(type)));
        }
    }

    // A field without a label shows its name as words until the user types one, and stays empty when the user clears it.
    public string? Label
    {
        get => label ?? Field.Label ?? (Field.IsNew ? "" : TypeNames.Field(Field));
        set
        {
            label = value ?? "";
            Field.Label = value;
            if (!NameTouched)
            {
                Field.Name = NameRules.FieldNameOf(value ?? "");
            }
        }
    }

    public string? Name
    {
        get => Field.Name;
        set => (Field.Name, NameTouched) = (value?.Trim() ?? "", !string.IsNullOrWhiteSpace(value));
    }

    public bool IsRenamed => !Field.IsNew && Original.Name != Field.Name && Field.Name.Length > 0;

    // The retired field of the type that keeps the name until it is deleted for good.
    public FieldDraft? RetiredWithName => Type.RetiredFields.FirstOrDefault(other => string.Equals(other.Name, Field.Name, StringComparison.OrdinalIgnoreCase));

    public bool Accepts(string mediaType) => Field.List("accept").Contains(mediaType);

    public void SetAccepts(string mediaType, bool accepted) => Accept(MediaTypes.Where(type => type == mediaType ? accepted : Accepts(type)));

    // The field as Done takes it, with the parts of the form that are held apart while they are typed.
    public FieldDraft Finished()
    {
        var done = Field.Clone();
        if (Field.Type == FieldCatalogue.Select)
        {
            done.SetList("options", [.. Options.Select(option => option.Text.Trim()).Where(text => text.Length > 0)]);
        }

        foreach (var setting in Settings.Where(setting => setting is { Required: true, Kind: "boolean", IsSet: false }))
        {
            done.Set(setting.Key, JsonValue.Create(false));
        }

        done.Set("visibleWhen", Complete(VisibleWhen).ToJson(Type.Fields));
        done.Set("requiredWhen", Complete(RequiredWhen).ToJson(Type.Fields));
        return done;
    }

    // What the form can tell by itself. The server checks all of it again.
    internal IReadOnlyList<FieldProblem> Problems(IStringLocalizer<ContentTypesResources> L)
    {
        List<FieldProblem> problems = [];
        void Say(string part, string input, string text) => problems.Add(new(part, input, text));

        if (string.IsNullOrWhiteSpace(Label))
        {
            Say(General, "label", L["Types.Field.NeedsLabel"]);
        }

        if (!NameRules.IsFieldName(Field.Name))
        {
            Say(General, "name", L["Types.Field.NameShape"]);
        }
        else if (NameRules.IsReserved(Field.Name, Type.Kind))
        {
            Say(General, "name", L[Type.Kind == TypeKinds.Block ? "Types.Field.NameReservedBlock" : "Types.Field.NameReserved", Field.Name]);
        }
        else if (Others.Any(field => string.Equals(field.Name, Field.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Say(General, "name", L["Types.Field.NameTaken", Field.Name]);
        }
        else if (RetiredWithName is { } retired && retired.Key != Field.Key)
        {
            Say(General, "name", L["Types.Field.NameRetired", TypeNames.Field(retired)]);
        }

        var options = Options.Select(option => option.Text.Trim()).Where(text => text.Length > 0).ToList();
        switch (Field.Type)
        {
            case FieldCatalogue.Select when options.Count == 0:
                Say(General, "options", L["Types.Field.NeedsOption"]);
                break;
            case FieldCatalogue.Select when options.Distinct(StringComparer.Ordinal).Count() != options.Count:
                Say(General, "options", L["Types.Field.OptionTwice", options.GroupBy(option => option).First(group => group.Count() > 1).Key]);
                break;
            case FieldCatalogue.Component when string.IsNullOrEmpty(Field.Component):
                Say(General, "component", L["Types.Field.NeedsComponent"]);
                break;
            case FieldCatalogue.Relation when string.IsNullOrEmpty(Field.Target):
                Say(General, "target", L["Types.Field.NeedsTarget"]);
                break;
            case FieldCatalogue.Relation when Field.Reverse is { } reverse && !NameRules.IsFieldName(reverse):
                Say(General, "reverse", L["Types.Field.NameShape"]);
                break;
            case FieldCatalogue.Blocks when Field.List("blocks").Count == 0:
                Say(General, "blocks", L["Types.Field.NeedsBlock"]);
                break;
            case FieldCatalogue.Decimal when Field.Scale > (Field.Precision ?? 28):
                Say(General, "scale", L["Types.Field.ScaleOver", Field.Precision ?? 28]);
                break;
        }

        foreach (var setting in Settings.Where(setting => setting.Required && Field.Json[setting.Key] is null && setting.Kind != "boolean"))
        {
            Say(General, $"setting-{setting.Key}", L["Types.Field.NeedsSetting", setting.Key]);
        }

        if (Field.MinLength > Field.MaxLength)
        {
            Say(Rules, "max-length", L["Types.Field.MostUnderLeast", Field.MinLength]);
        }

        if (Field.Minimum > Field.Maximum)
        {
            Say(Rules, "maximum", L["Types.Field.MostUnderLeast", Field.Minimum]);
        }

        if (Field.Pattern is { } pattern)
        {
            try
            {
                _ = new Regex(pattern);
            }
            catch (ArgumentException exception)
            {
                Say(Rules, "pattern", L["Types.Field.PatternBroken", exception.Message]);
            }
        }

        if (VisibleWhen.Nested is null && VisibleWhen.Rows.Any(row => !row.IsComplete))
        {
            Say(Form, "visible", L["Types.Field.ConditionOpen"]);
        }

        if (RequiredWhen.Nested is null && RequiredWhen.Rows.Any(row => !row.IsComplete))
        {
            Say(Form, "required-when", L["Types.Field.ConditionOpen"]);
        }

        return problems;
    }

    private static ConditionModel Complete(ConditionModel model)
    {
        var complete = new ConditionModel { Any = model.Any, Nested = model.Nested };
        complete.Rows.AddRange(model.Rows.Where(row => row.IsComplete));
        return complete;
    }

    private void Accept(IEnumerable<string> known) => Field.SetList("accept", [.. known, .. SettingInput.Split(OtherMedia).Except(MediaTypes)]);
}
