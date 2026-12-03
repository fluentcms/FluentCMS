using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Administration.Settings;

// The fields a generated settings page makes from the schema of its area (spec 4.16, A-34). The pages themselves are checked
// again once they are rebuilt (#3743).
public sealed class SettingsPageTests
{
    [Fact]
    public void EachKindOfSchemaPropertyIsReadIntoTheFieldOfItsEditor()
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 100, ["pattern"] = "^[a-z]+$", ["description"] = "The name." },
                ["count"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 9223372036854775807 },
                ["optional"] = new JsonObject { ["type"] = new JsonArray("integer", "null") },
                ["ratio"] = new JsonObject { ["type"] = "number" },
                ["on"] = new JsonObject { ["type"] = "boolean" },
                ["provider"] = new JsonObject { ["enum"] = new JsonArray("none", "openAi", null) },
                ["kinds"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["enum"] = new JsonArray("a", "b") } },
                ["when"] = new JsonObject { ["type"] = "string", ["format"] = "date-time" },
                ["day"] = new JsonObject { ["type"] = "string", ["format"] = "date" },
                ["mail"] = new JsonObject { ["type"] = "string", ["format"] = "email" },
                ["site"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["format"] = "uri" },
                ["types"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                ["fields"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "array" } },
                ["mixed"] = new JsonObject { ["type"] = new JsonArray("string", "integer") },
                ["token"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["writeOnly"] = true },
            },
            ["required"] = new JsonArray("name"),
        };

        var fields = FluentCMS.Admin.Administration.Settings.SettingsFields.Of(schema);

        fields.Select(field => (field.Field.Name, field.Field.Type, field.Field.Multiple, field.Secret)).ShouldBe(
        [
            ("name", "text", false, false), ("count", "integer", false, false), ("optional", "integer", false, false), ("ratio", "decimal", false, false),
            ("on", "boolean", false, false), ("provider", "select", false, false), ("kinds", "select", true, false), ("when", "dateTime", false, false),
            ("day", "date", false, false), ("mail", "email", false, false), ("site", "url", false, false), ("types", "json", false, false),
            ("fields", "json", false, false), ("mixed", "json", false, false), ("token", "text", false, true),
        ]);
        var name = fields[0].Field;
        (name.Validation.Required, name.Validation.MinLength, name.Validation.MaxLength, name.Validation.Pattern, name.Display?.Help).ShouldBe((true, 1, 100, "^[a-z]+$", "The name."));
        (fields[1].Field.Validation.Minimum, fields[1].Field.Validation.Maximum, fields[1].Field.Validation.Required).ShouldBe((1m, 9223372036854775807m, false));
        fields[5].Field.Settings["options"]!.AsArray().Select(option => option!.GetValue<string>()).ShouldBe(["none", "openAi"]);
        fields[6].Field.Settings["options"]!.AsArray().Select(option => option!.GetValue<string>()).ShouldBe(["a", "b"]);
    }
}
