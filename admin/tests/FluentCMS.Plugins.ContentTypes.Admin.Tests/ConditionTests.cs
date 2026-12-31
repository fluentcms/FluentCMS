using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Plugins.ContentTypes.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.ContentTypes.Admin.Tests;

// What is written for a field of a plugin's type, whose kind of value the half does not know.
public sealed class ConditionTests
{
    private static readonly FieldDraft Stars = new("f-stars", JsonNode.Parse("""{"name":"stars","type":"acme.rating","id":"f-stars"}""")!.AsObject(), false);

    [Theory]
    [InlineData("""{"field":"stars","equals":5}""", "5", "5")]
    [InlineData("""{"field":"stars","equals":5}""", "4.5", "4.5")]
    [InlineData("""{"field":"stars","equals":5}""", "many", "\"many\"")]
    [InlineData("""{"field":"stars","equals":"5"}""", "4", "\"4\"")]
    [InlineData("""{"field":"stars","equals":true}""", "false", "false")]
    public void AValueKeepsTheKindItCameIn(string condition, string typed, string written)
    {
        var model = ConditionModel.Read(JsonNode.Parse(condition));
        model.Rows[0].Value = typed;

        model.ToJson([Stars])!["equals"]!.ToJsonString().ShouldBe(written);
    }

    [Fact]
    public void AnotherFieldDoesNotTakeTheKindAlong()
    {
        var model = ConditionModel.Read(JsonNode.Parse("""{"field":"stars","equals":5}"""));
        (model.Rows[0].Field, model.Rows[0].Value) = ("code", "7");

        model.ToJson([Stars])!["equals"]!.GetValueKind().ShouldBe(JsonValueKind.String);
    }

    // Off is no value the plugin would take from somewhere else, and one that is not set stays so.
    [Fact]
    public void ASwitchOfAPluginSaysOff()
    {
        var field = Stars.Clone();
        var type = TypeDraft.Create("collection");
        FieldTypeInfo info = new("acme.rating") { BuiltIn = false, Settings = [new("half", "boolean", true), new("shown", "boolean", false)] };
        var edit = new FieldEdit(field, type, info);

        edit.Finished().Json.ToJsonString().ShouldBe("""{"name":"stars","type":"acme.rating","id":"f-stars","half":false}""");
        (edit.Settings[1].Flag, edit.Settings[1].Flag) = (true, false);

        edit.Finished().Json["shown"]!.GetValue<bool>().ShouldBeFalse();
    }
}
