using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

public enum Comparison
{
    Is,
    IsNot,
    OneOf,
    Empty,
    NotEmpty,
}

// One line of a condition. Value is what the user typed or chose; OneOf takes several with commas between them.
public sealed class ConditionRow
{
    public string Id { get; } = Guid.NewGuid().ToString("N");

    // The values the condition came with, which say what a field stores whose type does not. Another field stores its own.
    public IReadOnlyList<JsonValue> Came { get; set; } = [];

    public string Field
    {
        get;
        set => (Came, field) = (value == field ? Came : [], value);
    } = "";

    public Comparison Comparison { get; set; }

    public string Value { get; set; } = "";

    public bool NeedsValue => Comparison is Comparison.Is or Comparison.IsNot or Comparison.OneOf;

    public bool IsComplete => Field.Length > 0 && (!NeedsValue || !string.IsNullOrWhiteSpace(Value));

    // Something is chosen or typed in the line, and not all it needs.
    public bool IsOpen => !IsComplete && (Field.Length > 0 || !string.IsNullOrWhiteSpace(Value));
}

// A condition as the form edits it: lines that all hold, or of which one does. A condition the form cannot show as lines is
// kept as it came in Nested until the user replaces it.
public sealed class ConditionModel
{
    public bool Any { get; set; }

    public List<ConditionRow> Rows { get; private init; } = [];

    public JsonNode? Nested { get; set; }

    // The lines that ToJson has no place for, to tell whether they are still those the condition came with.
    public string OpenRows => string.Join('|', Rows.Where(row => row.IsOpen).Select(row => $"{row.Field} {row.Comparison} {row.Value}"));

    public static ConditionModel Read(JsonNode? json)
    {
        if (json is not JsonObject condition)
        {
            return new ConditionModel();
        }

        var any = condition["or"] is JsonArray;
        IEnumerable<JsonNode?> parts = (condition["and"] ?? condition["or"]) as JsonArray ?? Enumerable.Repeat<JsonNode?>(condition, 1);
        var rows = parts.Select(Row).ToList();
        return rows.Contains(null) || rows.Count == 0
            ? new ConditionModel { Nested = condition.DeepClone() }
            : new ConditionModel { Any = any, Rows = [.. rows.OfType<ConditionRow>()] };
    }

    // The fields it reads, as far as they are chosen.
    public IEnumerable<string> Fields => Nested is null ? Rows.Select(row => row.Field).Where(name => name.Length > 0) : Conditions.Fields(Nested);

    // The same fields under other names, whose values are still of the kind they came in.
    public void Rename(Func<string, string> renamed)
    {
        Conditions.Rename(Nested, renamed);
        foreach (var row in Rows)
        {
            (row.Field, row.Came) = (renamed(row.Field), row.Came);
        }
    }

    // Null when there is no condition. Every line is complete.
    public JsonNode? ToJson(IReadOnlyList<FieldDraft> fields, FieldCatalogue catalogue)
    {
        if (Nested is not null)
        {
            return Nested.DeepClone();
        }

        var parts = Rows.Select(row => Json(row, fields.FirstOrDefault(field => field.Name == row.Field) is { } field ? catalogue.Of(field.Type).ValueKind : null)).ToList();
        return parts.Count switch
        {
            0 => null,
            1 => parts[0],
            _ => new JsonObject { [Any ? "or" : "and"] = new JsonArray([.. parts]) },
        };
    }

    private static ConditionRow? Row(JsonNode? node)
    {
        if (node is not JsonObject condition)
        {
            return null;
        }

        var negated = condition["not"] is JsonObject;
        var leaf = negated ? condition["not"]!.AsObject() : condition;
        if (Text(leaf["field"]) is not { } field)
        {
            return null;
        }

        if (leaf["equals"] is JsonValue value)
        {
            return new ConditionRow { Field = field, Came = [value], Comparison = negated ? Comparison.IsNot : Comparison.Is, Value = Shown(value) };
        }

        if (leaf["in"] is JsonArray values && !negated && values.All(item => item is JsonValue one && !Shown(one).Contains(',', StringComparison.Ordinal)))
        {
            return new ConditionRow { Field = field, Came = [.. values.Select(item => (JsonValue)item!)], Comparison = Comparison.OneOf, Value = string.Join(", ", values.Select(item => Shown((JsonValue)item!))) };
        }

        return leaf["isEmpty"] is JsonValue flag && flag.TryGetValue(out bool empty)
            ? new ConditionRow { Field = field, Comparison = empty == negated ? Comparison.NotEmpty : Comparison.Empty }
            : null;
    }

    private static JsonObject Json(ConditionRow row, string? kind)
    {
        JsonObject Leaf(string key, JsonNode? value) => new() { ["field"] = row.Field, [key] = value };
        return row.Comparison switch
        {
            Comparison.Is => Leaf("equals", Value(row, row.Value, kind)),
            Comparison.IsNot => new JsonObject { ["not"] = Leaf("equals", Value(row, row.Value, kind)) },
            Comparison.OneOf => Leaf("in", new JsonArray([.. row.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(item => Value(row, item, kind))])),
            Comparison.Empty => Leaf("isEmpty", true),
            _ => new JsonObject { ["not"] = Leaf("isEmpty", true) },
        };
    }

    // The value in the kind the field stores, or as text when it is none, which the server then refuses with its reason. Where
    // the type of the field does not say its kind, the values that were there do.
    private static JsonValue Value(ConditionRow row, string typed, string? kind)
    {
        var text = typed.Trim();
        if (row.Came.FirstOrDefault(value => Shown(value).Trim() == text) is { } same)
        {
            return same.DeepClone().AsValue();
        }

        return (kind ?? (row.Came.Count == 0 ? null : KindOf(row.Came))) switch
        {
            FieldCatalogue.Boolean when bool.TryParse(text, out var flag) => JsonValue.Create(flag),
            FieldCatalogue.Integer when long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) => JsonValue.Create(whole),
            FieldCatalogue.Decimal when decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => JsonValue.Create(number),
            _ => JsonValue.Create(text),
        };
    }

    private static string? KindOf(IReadOnlyList<JsonValue> values) =>
        values.All(value => value.GetValueKind() is JsonValueKind.True or JsonValueKind.False) ? FieldCatalogue.Boolean
        : values.All(value => value.GetValueKind() == JsonValueKind.Number) ? FieldCatalogue.Decimal
        : null;

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string Shown(JsonValue value) => value.TryGetValue(out string? text) ? text : value.ToJsonString();
}

internal static class Conditions
{
    // The condition in words, for one the form cannot edit and for a plan: "Industry is Retail and Client is not empty".
    public static string Words(JsonNode? node, IReadOnlyList<FieldDraft> fields, IStringLocalizer<ContentTypesResources> L)
    {
        if (node is not JsonObject condition)
        {
            return "";
        }

        if ((condition["and"] ?? condition["or"]) is JsonArray several)
        {
            var parts = several.Select(part => part is JsonObject inner && (inner["and"] ?? inner["or"]) is not null ? $"({Words(inner, fields, L)})" : Words(part, fields, L));
            return string.Join(L[condition["and"] is null ? "Types.Condition.Or" : "Types.Condition.And"], parts);
        }

        if (condition["not"] is JsonObject negated && negated["field"] is null)
        {
            return L["Types.Condition.Not", Words(negated, fields, L)];
        }

        var leaf = condition["not"] as JsonObject ?? condition;
        var not = condition["not"] is not null;
        var name = leaf["field"]?.ToString() ?? "";
        var label = fields.FirstOrDefault(field => field.Name == name) is { } known ? TypeNames.Field(known) : name;
        if (leaf["isEmpty"] is JsonValue flag)
        {
            var empty = !flag.TryGetValue(out bool set) || set;
            return L[empty != not ? "Types.Condition.WordsEmpty" : "Types.Condition.WordsNotEmpty", label];
        }

        return leaf["in"] is { } values
            ? L[not ? "Types.Condition.WordsNotOneOf" : "Types.Condition.WordsOneOf", label, FieldTexts.ValueText(values, L)]
            : L[not ? "Types.Condition.WordsIsNot" : "Types.Condition.WordsIs", label, FieldTexts.ValueText(leaf["equals"], L)];
    }

    // The fields a condition reads.
    public static IEnumerable<string> Fields(JsonNode? node) => node switch
    {
        JsonObject condition => condition.SelectMany(pair => pair is { Key: "field", Value: JsonValue value } ? [value.ToString()] : Fields(pair.Value)),
        JsonArray several => several.SelectMany(Fields),
        _ => [],
    };

    public static void Rename(JsonNode? node, string from, string to) => Rename(node, name => name == from ? to : name);

    public static void Rename(JsonNode? node, Func<string, string> renamed)
    {
        if (node is JsonArray several)
        {
            foreach (var part in several)
            {
                Rename(part, renamed);
            }
        }
        else if (node is JsonObject condition)
        {
            if (condition["field"] is JsonValue value)
            {
                condition["field"] = renamed(value.ToString());
            }

            foreach (var part in condition.Select(pair => pair.Value).ToList())
            {
                Rename(part, renamed);
            }
        }
    }
}
