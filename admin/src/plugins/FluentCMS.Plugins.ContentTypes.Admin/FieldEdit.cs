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
    private string? typedList;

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

    public string? List
    {
        get => typedList ?? string.Join(", ", edited.List(setting.Key));
        set
        {
            typedList = value ?? "";
            edited.SetList(setting.Key, Split(value));
        }
    }

    internal void Follow(SettingInput typed) => typedList = typed.typedList is { } text && Split(text).SequenceEqual(edited.List(setting.Key)) ? text : typedList;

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

    // The field as Done would have taken it when the form was opened, which is not always how it came.
    private readonly FieldDraft start;
    private readonly (string Visible, string Required) startRows;

    private string? label;
    private string? otherMedia;

    public FieldEdit(FieldDraft field, TypeDraft type, FieldCatalogue catalogue)
    {
        (Original, Field, Type, Catalogue, Info) = (field, field.Clone(), type, catalogue, catalogue.Of(field.Type));
        Settings = Info.BuiltIn ? [] : [.. Info.Settings.Select(setting => new SettingInput(Field, setting))];
        NameTouched = !field.IsNew || field.Name.Length > 0;
        ReadParts();
        (start, startRows) = (Finished(), (VisibleWhen.OpenRows, RequiredWhen.OpenRows));
    }

    public FieldDraft Original { get; }

    public FieldDraft Field { get; }

    // Another version of the type once one is read under the open form.
    public TypeDraft Type { get; private set; }

    public FieldCatalogue Catalogue { get; }

    public FieldTypeInfo Info { get; }

    public IReadOnlyList<FieldDraft> Others => [.. Type.Fields.Where(other => other.Key != Field.Key)];

    public List<OptionRow> Options { get; set; } = [];

    public ConditionModel VisibleWhen { get; private set; } = new();

    public ConditionModel RequiredWhen { get; private set; } = new();

    public IReadOnlyList<SettingInput> Settings { get; }

    // By the key each stands under in the field.
    public IReadOnlyDictionary<string, NumberEntry> Numbers { get; private set; } = new Dictionary<string, NumberEntry>();

    // The input of a default that is a date, or null for a field of another type.
    public BoxEntry? DateBox { get; private set; }

    public IEnumerable<BoxEntry> Boxes => DateBox is { } date ? Numbers.Values.Append(date) : Numbers.Values;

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

    // Something is typed that a Cancel would lose. A line of a condition that is not complete counts too, though Done does not
    // take it; an option, a tab or a group without a text does not.
    public bool IsChanged => !Finished().SameAs(start) || (VisibleWhen.OpenRows, RequiredWhen.OpenRows) != startRows || Boxes.Any(box => box.IsWrong);

    public bool IsRenamed => !Field.IsNew && Original.Name != Field.Name && Field.Name.Length > 0;

    // The retired field of the type that keeps the name until it is deleted for good.
    public FieldDraft? RetiredWithName => Type.RetiredFields.FirstOrDefault(other => string.Equals(other.Name, Field.Name, StringComparison.OrdinalIgnoreCase));

    private List<string> OptionTexts => [.. Options.Select(option => option.Text.Trim()).Where(text => text.Length > 0)];

    public bool Accepts(string mediaType) => Field.List("accept").Contains(mediaType);

    public void SetAccepts(string mediaType, bool accepted) => Accept(MediaTypes.Where(type => type == mediaType ? accepted : Accepts(type)));

    // The field as Done takes it, with the parts of the form that are held apart while they are typed.
    public FieldDraft Finished()
    {
        var done = Field.Clone();
        if (Field.Type == FieldCatalogue.Select)
        {
            done.SetList("options", OptionTexts);
        }

        foreach (var setting in Settings.Where(setting => setting is { Required: true, Kind: "boolean", IsSet: false }))
        {
            done.Set(setting.Key, JsonValue.Create(false));
        }

        done.Set("visibleWhen", Complete(VisibleWhen).ToJson(Type.Fields, Catalogue));
        done.Set("requiredWhen", Complete(RequiredWhen).ToJson(Type.Fields, Catalogue));
        (done.Tab, done.Group) = (Tab?.Trim(), Group?.Trim());

        // The same kinds of files in the order of the form, and the name as words, are what the field had.
        if (Original.List("accept") is var accept && accept.Count == done.List("accept").Count && accept.ToHashSet().SetEquals(done.List("accept")))
        {
            done.Set("accept", Original.Json["accept"]?.DeepClone());
        }

        if (!Original.IsNew && Original.Label is null && done.Label is { } typed)
        {
            done.Label = null;
            done.Label = TypeNames.Field(done) == typed ? null : typed;
        }

        return done;
    }

    // The edit to go on with over another version of the type. What is typed names the other fields as that version calls them.
    // Where that has the field in another state than it was opened in, what the user did not touch is as it is there.
    public FieldEdit Follow(TypeDraft type)
    {
        var typed = Finished();
        var reads = FieldUses.References(Field, Catalogue).Where(key => Original.IsNew || typed.Text(key) != start.Text(key)).ToList();
        var visible = Original.IsNew || IsTyped("visibleWhen", VisibleWhen, startRows.Visible);
        var required = Original.IsNew || IsTyped("requiredWhen", RequiredWhen, startRows.Required);
        var over = type.Field(Original.Key) is { } now && !now.SameAs(Original) ? Over(typed, now, type) : this;

        foreach (var key in reads)
        {
            over.Field.SetText(key, Renamed(typed.Text(key)));
        }

        if (visible)
        {
            VisibleWhen.Rename(Renamed);
            over.VisibleWhen = VisibleWhen;
        }

        if (required)
        {
            RequiredWhen.Rename(Renamed);
            over.RequiredWhen = RequiredWhen;
        }

        // Nobody typed what a new field came with, so that is not a change under another name either.
        if (over == this && Original.IsNew)
        {
            foreach (var key in reads)
            {
                start.SetText(key, Renamed(start.Text(key)));
            }

            Conditions.Rename(start.Json["visibleWhen"], Renamed);
            Conditions.Rename(start.Json["requiredWhen"], Renamed);
        }

        over.Type = type;
        return over;

        string Renamed(string? name) => Type.Fields.FirstOrDefault(field => field.Name == name) is { } known && type.Field(known.Key) is { } renamed ? renamed.Name : name ?? "";

        bool IsTyped(string key, ConditionModel model, string rows) => model.OpenRows != rows || !JsonNode.DeepEquals(start.Json[key], typed.Json[key]);
    }

    private FieldEdit Over(FieldDraft typed, FieldDraft now, TypeDraft type)
    {
        var over = new FieldEdit(now, type, Catalogue) { NameTouched = NameTouched };
        foreach (var key in DraftChanges.Differing(start.Json, typed.Json).Where(key => key != "display"))
        {
            over.Field.Set(key, typed.Json[key]?.DeepClone());
        }

        var (was, shown) = (start.Json["display"] as JsonObject ?? [], typed.Json["display"] as JsonObject ?? []);
        foreach (var key in DraftChanges.Differing(was, shown))
        {
            over.Field.SetDisplay(key, shown[key]?.DeepClone().AsValue());
            over.label = key == "label" ? label : over.label;
        }

        if (typed.Name != start.Name)
        {
            over.Field.Name = typed.Name;
        }

        // The inputs are the same ones, so a text that says what the field has now is not written anew under the user's cursor.
        over.ReadParts();
        foreach (var (key, number) in Numbers)
        {
            over.Numbers[key].Follow(number);
        }

        if (DateBox is { } date)
        {
            over.DateBox!.Follow(date);

            // Another date is written over what the input showed.
            if (over.Field.Text("defaultValue") != Field.Text("defaultValue"))
            {
                over.DateBox.State = BoxState.Read;
            }
        }

        foreach (var (setting, one) in over.Settings.Zip(Settings))
        {
            setting.Follow(one);
        }

        over.Options = OptionTexts.SequenceEqual(over.OptionTexts) ? Options : over.Options;
        over.otherMedia = SettingInput.Split(otherMedia).SequenceEqual(SettingInput.Split(over.otherMedia)) ? otherMedia : over.otherMedia;
        (over.Tab, over.Group) = (Tab?.Trim() == over.Tab ? Tab : over.Tab, Group?.Trim() == over.Group ? Group : over.Group);
        return over;
    }

    // What the form can tell by itself. The server checks all of it again.
    internal IReadOnlyList<FieldProblem> Problems(IStringLocalizer<ContentTypesResources> L)
    {
        List<FieldProblem> problems = [];
        void Say(string part, string input, string text) => problems.Add(new(part, input, text));

        foreach (var box in Boxes.Where(box => box.IsWrong))
        {
            Say(box.Part, box.Input, box switch
            {
                { State: BoxState.Unchecked } => L["Types.Field.Unchecked"],
                { State: BoxState.Unreadable } => L[box is NumberEntry ? "Types.Field.Unreadable" : Field.Type == FieldCatalogue.Date ? "Types.Field.DateUnreadable" : "Types.Field.DateTimeUnreadable"],
                NumberEntry { Most: { } most, Wrong: var wrong } => L["Types.Field.NotWhole", wrong!, FieldTexts.Number(most)],
                NumberEntry { Wrong: var wrong } => L["Types.Field.NotNumber", wrong!],
                _ => "",
            });
        }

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

        var options = OptionTexts;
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

        // The server refuses a name that no other field has, which one has that was let go under the open form.
        string? Gone(IEnumerable<string> names) => names.FirstOrDefault(name => Others.All(other => other.Name != name));
        foreach (var key in FieldUses.References(Field, Catalogue))
        {
            if (Field.Text(key) is { } read && Gone([read]) is not null)
            {
                Say(General, Field.Type == FieldCatalogue.Slug ? key : $"setting-{key}", L["Types.Field.FieldGone", read]);
            }
        }

        foreach (var (input, model) in (ReadOnlySpan<(string, ConditionModel)>)[("visible", VisibleWhen), ("required-when", RequiredWhen)])
        {
            if (Gone(model.Fields) is { } name)
            {
                Say(Form, input, L["Types.Field.FieldGone", name]);
            }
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

    // The parts of the form that are held apart while they are typed, as the field has them.
    private void ReadParts()
    {
        Options = [.. Field.List("options").Select(option => new OptionRow(option))];
        VisibleWhen = ConditionModel.Read(Field.Json["visibleWhen"]);
        RequiredWhen = ConditionModel.Read(Field.Json["requiredWhen"]);
        otherMedia = string.Join(", ", Field.List("accept").Except(MediaTypes));
        (Tab, Group) = (FormParts.Tab(Field), FormParts.Group(Field));

        Dictionary<string, NumberEntry> numbers = new(StringComparer.Ordinal)
        {
            ["minLength"] = new(Field, "minLength", Rules, "min-length", int.MaxValue),
            ["maxLength"] = new(Field, "maxLength", Rules, "max-length", int.MaxValue),
            ["minimum"] = new(Field, "minimum", Rules, "minimum"),
            ["maximum"] = new(Field, "maximum", Rules, "maximum"),
            ["scale"] = new(Field, "scale", General, "scale", int.MaxValue),
            ["precision"] = new(Field, "precision", General, "precision", int.MaxValue),
        };
        if (Field.Type is FieldCatalogue.Integer or FieldCatalogue.Decimal)
        {
            numbers["defaultValue"] = new(Field, "defaultValue", Rules, "default");
        }

        foreach (var setting in Settings.Where(setting => setting.Kind is "integer" or "decimal"))
        {
            numbers[setting.Key] = new(Field, setting.Key, General, $"setting-{setting.Key}", setting.Kind == "integer" ? long.MaxValue : null);
        }

        Numbers = numbers;
        DateBox = Field.Type is FieldCatalogue.Date or FieldCatalogue.DateTime ? new BoxEntry(Rules, "default") : null;
    }

    private static ConditionModel Complete(ConditionModel model)
    {
        var complete = new ConditionModel { Any = model.Any, Nested = model.Nested };
        complete.Rows.AddRange(model.Rows.Where(row => row.IsComplete));
        return complete;
    }

    private void Accept(IEnumerable<string> known) => Field.SetList("accept", [.. known, .. SettingInput.Split(OtherMedia).Except(MediaTypes)]);
}
