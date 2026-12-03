using System.Text.Json.Nodes;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Fields;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Content;

// What an action on a field answers and which value fits a field (spec 5.5). The menu of the actions in the form is checked
// again once the form is rebuilt (#3743).
public sealed class FieldActionTests
{
    // The contract's result for another locale (#3513): it names the locale, and the results of before name none.
    [Fact]
    public void ReplaceInNamesItsLocaleAndTheOtherResultsNameNone()
    {
        var value = JsonValue.Create("ailleurs");

        var elsewhere = FluentCMS.Admin.Actions.FieldActionResult.ReplaceIn("fr", value);

        (elsewhere.Replaces, elsewhere.Locale, elsewhere.Value).ShouldBe((true, "fr", (JsonNode?)value));
        FluentCMS.Admin.Actions.FieldActionResult.Replace(value).Locale.ShouldBeNull();
        FluentCMS.Admin.Actions.FieldActionResult.Unchanged.Locale.ShouldBeNull();
        Should.Throw<ArgumentException>(() => FluentCMS.Admin.Actions.FieldActionResult.ReplaceIn(" ", value));
    }

    // The shape a field action's value must have for the field: a field of several takes an array of values of its type, and
    // a number field a number.
    [Theory]
    [InlineData("text", false, "\"a\"", true)]
    [InlineData("text", false, "[\"a\"]", false)]
    [InlineData("text", true, "[\"a\", \"b\"]", true)]
    [InlineData("text", true, "\"a\"", false)]
    [InlineData("text", true, "[\"a\", 1]", false)]
    [InlineData("text", true, "[\"a\", null]", false)]
    [InlineData("integer", false, "4", true)]
    [InlineData("integer", false, "\"4\"", false)]
    [InlineData("integer", true, "[4, 5]", true)]
    [InlineData("integer", true, "4", false)]
    [InlineData("decimal", false, "4.5", true)]
    [InlineData("decimal", false, "\"4.5\"", false)]
    [InlineData("decimal", false, "true", false)]
    [InlineData("boolean", false, "false", true)]
    [InlineData("boolean", false, "\"false\"", false)]
    [InlineData("relation", false, "{ \"id\": 1 }", true)]
    [InlineData("integer", false, "null", true)]
    public void AValueFitsAFieldOnlyInTheShapeOfItsType(string type, bool multiple, string json, bool fits) =>
        FieldValues.Fits(new SchemaFieldDescription { Name = "value", Type = type, Multiple = multiple, Validation = new() }, JsonNode.Parse(json)).ShouldBe(fits);
}
