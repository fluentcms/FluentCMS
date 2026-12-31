using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Plugins.ContentTypes.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.ContentTypes.Admin.Tests;

// What is written for a field of a plugin's type, which the host may say the kind of value of.
public sealed class ConditionTests
{
    private static readonly FieldDraft Stars = new("f-stars", JsonNode.Parse("""{"name":"stars","type":"acme.rating","id":"f-stars"}""")!.AsObject(), false);

    private static readonly FieldCatalogue Unsaid = Rating(null);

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

        model.ToJson([Stars], Unsaid)!["equals"]!.ToJsonString().ShouldBe(written);
    }

    [Theory]
    [InlineData("integer", "5", "5")]
    [InlineData("integer", "4.5", "\"4.5\"")]
    [InlineData("decimal", "4.5", "4.5")]
    [InlineData("boolean", "true", "true")]
    [InlineData("string", "5", "\"5\"")]
    [InlineData(null, "5", "\"5\"")]
    public void AValueIsOfTheKindTheHostSaysOfTheType(string? kind, string typed, string written)
    {
        var model = new ConditionModel();
        model.Rows.Add(new ConditionRow { Field = "stars", Value = typed });

        model.ToJson([Stars], Rating(kind))!["equals"]!.ToJsonString().ShouldBe(written);
    }

    [Fact]
    public void AnotherFieldDoesNotTakeTheKindAlong()
    {
        var model = ConditionModel.Read(JsonNode.Parse("""{"field":"stars","equals":5}"""));
        (model.Rows[0].Field, model.Rows[0].Value) = ("code", "7");

        model.ToJson([Stars], Unsaid)!["equals"]!.GetValueKind().ShouldBe(JsonValueKind.String);
    }

    // Off is no value the plugin would take from somewhere else, and one that is not set stays so.
    [Fact]
    public void ASwitchOfAPluginSaysOff()
    {
        var field = Stars.Clone();
        var type = TypeDraft.Create("collection");
        var edit = new FieldEdit(field, type, Rating(null, new("half", "boolean", true), new("shown", "boolean", false)));

        edit.Finished().Json.ToJsonString().ShouldBe("""{"name":"stars","type":"acme.rating","id":"f-stars","half":false}""");
        (edit.Settings[1].Flag, edit.Settings[1].Flag) = (true, false);

        edit.Finished().Json["shown"]!.GetValue<bool>().ShouldBeFalse();
    }

    // A comma that is typed stays in the input, though the list has no item after it yet.
    [Fact]
    public void AListStaysAsItIsTyped()
    {
        var edit = new FieldEdit(Stars, TypeDraft.Create("collection"), Rating(null, new FieldTypeSetting("labels", "stringList", false)));

        edit.Settings[0].List = "low, ";
        (edit.Settings[0].List, edit.IsChanged).ShouldBe(("low, ", true));
        edit.Finished().List("labels").ShouldBe(["low"]);
        edit.Settings[0].List = "";
        edit.IsChanged.ShouldBeFalse();
    }

    // A line the form cannot complete by itself is there as the field is opened, and nobody typed it.
    [Fact]
    public void AConditionWithAnEmptyTextIsNotAChange()
    {
        var field = Stars.Clone();
        field.Set("visibleWhen", JsonNode.Parse("""{"field":"code","equals":""}"""));
        var edit = new FieldEdit(field, TypeDraft.Create("collection"), Unsaid);

        edit.IsChanged.ShouldBeFalse();
        edit.VisibleWhen.Rows[0].Field = "title";
        edit.IsChanged.ShouldBeTrue();
    }

    // What is typed goes over the field as it is now, key by key, and names the other fields as they are called there.
    [Fact]
    public void WhatIsTypedGoesOverAnotherStateOfTheField()
    {
        var type = TypeDraft.Read(JsonNode.Parse("""
            { "collections": [{ "name": "event", "fields": [
              { "name": "town", "type": "text", "id": "f-title" },
              { "name": "place", "type": "text", "id": "f-city", "required": true, "display": { "label": "Place", "help": "Mine", "tab": "More" } }] }] }
            """)!.AsObject(), "collection");
        var now = TypeDraft.Read(JsonNode.Parse("""
            { "collections": [{ "name": "event", "fields": [
              { "name": "title", "type": "text", "id": "f-title" },
              { "name": "city", "type": "text", "id": "f-city", "pattern": "x", "display": { "label": "City", "width": 6 } }] }] }
            """)!.AsObject(), "collection");
        var edit = new FieldEdit(type.Field("f-city")!, type, Unsaid) { Group = "Where" };
        edit.Field.MaxLength = 40;
        edit.VisibleWhen.Rows.Add(new ConditionRow { Field = "town", Value = "Oslo" });
        edit.RequiredWhen.Rows.Add(new ConditionRow { Field = "town" });

        var over = edit.Over(now.Field("f-city")!, now);

        JsonNode.DeepEquals(over.Finished().Json, JsonNode.Parse("""
            { "name": "city", "type": "text", "id": "f-city", "pattern": "x", "maxLength": 40, "visibleWhen": { "field": "title", "equals": "Oslo" },
              "display": { "label": "City", "width": 6, "group": "Where" } }
            """)).ShouldBeTrue(over.Finished().Json.ToJsonString());
        (over.RequiredWhen.Rows.ShouldHaveSingleItem().Field, over.IsChanged, over.IsRenamed).ShouldBe(("title", true, false));
    }

    private static FieldCatalogue Rating(string? kind, params FieldTypeSetting[] settings) => new([new FieldTypeItem { Name = "acme.rating", ValueKind = kind, Settings = settings }]);
}
