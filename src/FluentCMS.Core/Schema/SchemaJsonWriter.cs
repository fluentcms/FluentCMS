using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Publishing;
using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

// The canonical form of a model, in the shape SchemaJsonReader reads. Defaults are left out, so
// equal models give equal text and an unchanged schema gives an unchanged file.
internal static class SchemaJsonWriter
{
    public const string HeldLongText = "heldLongText";

    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // What the model serves, which is what the schema hash is taken of: a retired type or field is not in it.
    public static string Write(SchemaModel model) => Write(model.ContentTypes.Concat(model.Components).Concat(model.Blocks), type => type.Fields);

    // The types defined at run time with what is retired, as SchemaBuilder.AddRuntimeDefinitions reads them back.
    public static string WriteDefinitions(SchemaModel model) => WriteDefinitions(model, stored: false);

    // The same as the database keeps them, with what no client is told of a field.
    public static string WriteStored(SchemaModel model) => WriteDefinitions(model, stored: true);

    // What WriteStored gave, as WriteDefinitions gives it. This build need not be able to take the definitions.
    public static string WithoutStoredFacts(string stored)
    {
        if (!stored.Contains($"\"{HeldLongText}\"", StringComparison.Ordinal))
        {
            return stored;
        }

        var root = JsonNode.Parse(stored)!;
        foreach (var field in root.AsObject().SelectMany(group => group.Value is JsonArray types ? types : []).SelectMany(type => type?["fields"] is JsonArray fields ? fields : []))
        {
            (field as JsonObject)?.Remove(HeldLongText);
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options))
        {
            root.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string WriteDefinitions(SchemaModel model, bool stored) => Write(
        model.ContentTypes.Concat(model.Components).Concat(model.Blocks).Concat(model.RetiredTypes)
            .Where(type => type.Origin == SchemaOrigin.Runtime)
            .OrderBy(type => type.Name, StringComparer.Ordinal),
        type => type.DeclaredFields,
        stored);

    // What a definition says of one type, without its fields, and of one field, by the keys of the JSON.
    public static JsonObject Properties(SchemaType type)
    {
        var properties = JsonNode.Parse(Write([type], _ => []))!.AsObject().Single().Value!.AsArray()[0]!.AsObject();
        properties.Remove("fields");
        return properties;
    }

    public static JsonObject Properties(SchemaField field)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options))
        {
            WriteField(writer, field, stored: false);
        }

        return JsonNode.Parse(stream.ToArray())!.AsObject();
    }

    private static string Write(IEnumerable<SchemaType> types, Func<SchemaType, IReadOnlyList<SchemaField>> fieldsOf, bool stored = false)
    {
        var byKind = types.ToLookup(type => type.Kind);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options))
        {
            writer.WriteStartObject();
            WriteTypes(writer, "collections", byKind[SchemaTypeKind.Collection], fieldsOf, stored);
            WriteTypes(writer, "singletons", byKind[SchemaTypeKind.Singleton], fieldsOf, stored);
            WriteTypes(writer, "components", byKind[SchemaTypeKind.Component], fieldsOf, stored);
            WriteTypes(writer, "blocks", byKind[SchemaTypeKind.Block], fieldsOf, stored);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteTypes(Utf8JsonWriter writer, string group, IEnumerable<SchemaType> types, Func<SchemaType, IReadOnlyList<SchemaField>> fieldsOf, bool stored)
    {
        var list = types.ToList();
        if (list.Count == 0)
        {
            return;
        }

        writer.WriteStartArray(group);
        foreach (var type in list)
        {
            writer.WriteStartObject();
            writer.WriteString("name", type.Name);
            WriteText(writer, "id", type.Id);
            WriteFlag(writer, "retired", type.Retired);
            WriteFlag(writer, "purging", type.Purging);
            if (type.Localized)
            {
                writer.WriteBoolean("localized", true);
            }

            if (type.Scope == ContentScope.Global)
            {
                writer.WriteString("scope", "global");
            }

            if (type.UnpublishedReferences == UnpublishedReferencePolicy.Block)
            {
                writer.WriteString("unpublishedReferences", "block");
            }

            if (type.MaxVersions != PublishPolicyAttribute.DefaultMaxVersions)
            {
                writer.WriteNumber("maxVersions", type.MaxVersions);
            }

            if (type.TrashRetentionDays != PublishPolicyAttribute.DefaultTrashRetentionDays)
            {
                writer.WriteNumber("trashRetentionDays", type.TrashRetentionDays);
            }

            WriteText(writer, "displayName", type.DisplayName);
            WriteText(writer, "titleField", type.TitleField);

            writer.WriteStartArray("fields");
            foreach (var field in fieldsOf(type))
            {
                WriteField(writer, field, stored);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteField(Utf8JsonWriter writer, SchemaField field, bool stored)
    {
        writer.WriteStartObject();
        writer.WriteString("name", field.Name);
        writer.WriteString("type", field.FieldType);
        WriteText(writer, "id", field.Id);
        WriteFlag(writer, "retired", field.Retired);
        WriteFlag(writer, "multiple", field.Multiple);
        WriteFlag(writer, "required", field.Required);
        WriteFlag(writer, "unique", field.Unique);
        WriteFlag(writer, "indexed", field.Indexed);
        WriteFlag(writer, "searchable", field.Searchable);
        WriteFlag(writer, "readOnly", field.ReadOnly);
        WriteFlag(writer, "hidden", field.Hidden);
        WriteFlag(writer, "localizable", field.Localizable);

        if (field.FormerNames.Count > 0)
        {
            WriteValue(writer, "formerNames", field.FormerNames);
        }

        if (field.Display is { } display)
        {
            writer.WriteStartObject("display");
            WriteText(writer, "label", display.Label);
            WriteText(writer, "help", display.Help);
            WriteText(writer, "placeholder", display.Placeholder);
            WriteText(writer, "group", display.Group);
            WriteText(writer, "tab", display.Tab);
            if (display.Width != 0)
            {
                writer.WriteNumber("width", display.Width);
            }

            writer.WriteEndObject();
        }

        if (field.DefaultValue is not null)
        {
            WriteValue(writer, "defaultValue", field.DefaultValue);
        }

        WriteNumber(writer, "minLength", field.MinLength);
        WriteNumber(writer, "maxLength", field.MaxLength);
        WriteFlag(writer, HeldLongText, stored && field.HeldLongText);
        WriteNumber(writer, "minimum", field.Minimum);
        WriteNumber(writer, "maximum", field.Maximum);
        WriteText(writer, "pattern", field.Pattern);

        if (field.VisibleWhen is not null)
        {
            writer.WritePropertyName("visibleWhen");
            WriteCondition(writer, field.VisibleWhen);
        }

        if (field.RequiredWhen is not null)
        {
            writer.WritePropertyName("requiredWhen");
            WriteCondition(writer, field.RequiredWhen);
        }

        if (field.Relation is { } relation)
        {
            writer.WriteString("target", relation.Target);
            WriteText(writer, "reverse", relation.Reverse);
            WriteFlag(writer, "ordered", relation.Ordered);
        }

        foreach (var (key, value) in field.Settings)
        {
            WriteValue(writer, key, value);
        }

        writer.WriteEndObject();
    }

    internal static void WriteCondition(Utf8JsonWriter writer, Condition condition)
    {
        writer.WriteStartObject();
        switch (condition.Operator)
        {
            case ConditionOperator.Equal:
                writer.WriteString("field", condition.FieldName);
                WriteValue(writer, "equals", condition.Values[0]);
                break;
            case ConditionOperator.In:
                writer.WriteString("field", condition.FieldName);
                writer.WriteStartArray("in");
                foreach (var value in condition.Values)
                {
                    WriteValue(writer, null, value);
                }

                writer.WriteEndArray();
                break;
            case ConditionOperator.IsEmpty:
                writer.WriteString("field", condition.FieldName);
                writer.WriteBoolean("isEmpty", true);
                break;
            case ConditionOperator.Not:
                writer.WritePropertyName("not");
                WriteCondition(writer, condition.Operands[0]);
                break;
            default:
                writer.WriteStartArray(condition.Operator == ConditionOperator.And ? "and" : "or");
                foreach (var operand in condition.Operands)
                {
                    WriteCondition(writer, operand);
                }

                writer.WriteEndArray();
                break;
        }

        writer.WriteEndObject();
    }

    private static void WriteFlag(Utf8JsonWriter writer, string name, bool value)
    {
        if (value)
        {
            writer.WriteBoolean(name, true);
        }
    }

    private static void WriteText(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is not null)
        {
            writer.WriteNumber(name, value.Value);
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, string name, decimal? value)
    {
        if (value is not null)
        {
            writer.WriteNumber(name, value.Value);
        }
    }

    // A null name writes an array element; a property name writes a property.
    private static void WriteValue(Utf8JsonWriter writer, string? name, object? value)
    {
        if (name is not null)
        {
            writer.WritePropertyName(name);
        }

        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case long whole:
                writer.WriteNumberValue(whole);
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            case IEnumerable<string> list:
                writer.WriteStartArray();
                foreach (var item in list)
                {
                    writer.WriteStringValue(item);
                }

                writer.WriteEndArray();
                break;
            default:
                throw new InvalidOperationException($"A schema value of type {value.GetType().Name} cannot be written.");
        }
    }
}
