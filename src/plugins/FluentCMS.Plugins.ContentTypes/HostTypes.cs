using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Publishing;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.ContentTypes;

// The types of the host's code in the form that core writes the types defined at run time in, so that a client reads one form.
// Core has no contract that gives it for them. What has its default is left out.
internal static class HostTypes
{
    public static IEnumerable<TypeNode> Of(SchemaModel model) => model.ContentTypes.Concat(model.Components).Concat(model.Blocks)
        .Where(type => type.Origin == SchemaOrigin.Host)
        .Select(type => new TypeNode(type.Kind, Write(type), SchemaOrigin.Host));

    private static JsonObject Write(SchemaType type)
    {
        var json = new JsonObject { ["name"] = type.Name };
        Flag(json, "localized", type.Localized);
        Text(json, "scope", type.Scope == ContentScope.Global ? "global" : null);
        Text(json, "unpublishedReferences", type.UnpublishedReferences == UnpublishedReferencePolicy.Block ? "block" : null);
        Whole(json, "maxVersions", type.MaxVersions == PublishPolicyAttribute.DefaultMaxVersions ? null : type.MaxVersions);
        Whole(json, "trashRetentionDays", type.TrashRetentionDays == PublishPolicyAttribute.DefaultTrashRetentionDays ? null : type.TrashRetentionDays);
        Text(json, "displayName", type.DisplayName);
        Text(json, "titleField", type.TitleField);
        json["fields"] = new JsonArray([.. type.Fields.Select(Write)]);
        return json;
    }

    private static JsonObject Write(SchemaField field)
    {
        var json = new JsonObject { ["name"] = field.Name, ["type"] = field.FieldType };
        Flag(json, "multiple", field.Multiple);
        Flag(json, "required", field.Required);
        Flag(json, "unique", field.Unique);
        Flag(json, "indexed", field.Indexed);
        Flag(json, "searchable", field.Searchable);
        Flag(json, "readOnly", field.ReadOnly);
        Flag(json, "hidden", field.Hidden);
        Flag(json, "localizable", field.Localizable);
        if (field.FormerNames.Count > 0)
        {
            json["formerNames"] = Value(field.FormerNames);
        }

        if (field.Display is { } display)
        {
            JsonObject shown = [];
            Text(shown, "label", display.Label);
            Text(shown, "help", display.Help);
            Text(shown, "placeholder", display.Placeholder);
            Text(shown, "group", display.Group);
            Text(shown, "tab", display.Tab);
            Whole(shown, "width", display.Width == 0 ? null : display.Width);
            json["display"] = shown;
        }

        if (field.DefaultValue is { } start)
        {
            json["defaultValue"] = Value(start);
        }

        Whole(json, "minLength", field.MinLength);
        Whole(json, "maxLength", field.MaxLength);
        Number(json, "minimum", field.Minimum);
        Number(json, "maximum", field.Maximum);
        Text(json, "pattern", field.Pattern);
        if (field.VisibleWhen is { } visible)
        {
            json["visibleWhen"] = Write(visible);
        }

        if (field.RequiredWhen is { } required)
        {
            json["requiredWhen"] = Write(required);
        }

        if (field.Relation is { } relation)
        {
            json["target"] = relation.Target;
            Text(json, "reverse", relation.Reverse);
            Flag(json, "ordered", relation.Ordered);
        }

        foreach (var (key, value) in field.Settings)
        {
            json[key] = Value(value);
        }

        return json;
    }

    private static JsonObject Write(Condition condition) => condition.Operator switch
    {
        ConditionOperator.Equal => new JsonObject { ["field"] = condition.FieldName, ["equals"] = Value(condition.Values[0]) },
        ConditionOperator.In => new JsonObject { ["field"] = condition.FieldName, ["in"] = new JsonArray([.. condition.Values.Select(Value)]) },
        ConditionOperator.IsEmpty => new JsonObject { ["field"] = condition.FieldName, ["isEmpty"] = true },
        ConditionOperator.Not => new JsonObject { ["not"] = Write(condition.Operands[0]) },
        ConditionOperator.And => new JsonObject { ["and"] = new JsonArray([.. condition.Operands.Select(Write)]) },
        _ => new JsonObject { ["or"] = new JsonArray([.. condition.Operands.Select(Write)]) },
    };

    private static JsonNode? Value(object? value) => value switch
    {
        null => null,
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        long whole => JsonValue.Create(whole),
        decimal number => JsonValue.Create(number),
        IEnumerable<string> list => new JsonArray([.. list.Select(item => JsonValue.Create(item))]),
        _ => throw new InvalidOperationException($"A schema value of type {value.GetType().Name} cannot be written."),
    };

    private static void Flag(JsonObject json, string name, bool value)
    {
        if (value)
        {
            json[name] = true;
        }
    }

    private static void Text(JsonObject json, string name, string? value)
    {
        if (value is not null)
        {
            json[name] = value;
        }
    }

    private static void Whole(JsonObject json, string name, int? value)
    {
        if (value is { } number)
        {
            json[name] = number;
        }
    }

    private static void Number(JsonObject json, string name, decimal? value)
    {
        if (value is { } number)
        {
            json[name] = number;
        }
    }
}
