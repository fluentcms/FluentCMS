using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Schema;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Schema;

// The host's types and one document of runtime definitions as one model (decision record 0017).
public class RuntimeSchemaTests
{
    private const string Definitions = """
        {
          "collections": [
            {
              "name": "event", "id": "tevent01", "displayName": "Event",
              "fields": [
                { "name": "title", "type": "text", "id": "ftitle01", "required": true },
                { "name": "place", "type": "text", "id": "fplace01", "retired": true, "maxLength": 80 },
                { "name": "writer", "type": "relation", "id": "fwriter1", "target": "author", "reverse": "events" },
                { "name": "speaker", "type": "component", "id": "fspeak01", "component": "person" }
              ]
            },
            { "name": "venue", "id": "tvenue01", "retired": true, "fields": [ { "name": "city", "type": "text", "id": "fcity001" } ] }
          ],
          "components": [ { "name": "person", "id": "tperson1", "fields": [ { "name": "name", "type": "text", "id": "fname001" } ] } ]
        }
        """;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static readonly string[] MapBlock = ["map"];

    private static SchemaModel Host() => SampleSchema.FromClasses().Build();

    private static IReadOnlyList<SchemaError> Errors(SchemaBuilder builder) => Should.Throw<SchemaValidationException>(() => builder.Build()).Errors;

    private static void ShouldReportOnly(string definitions, string code, params string[] messageParts) =>
        ShouldReportOnly(SampleSchema.FromClasses().AddRuntimeDefinitions(definitions), code, messageParts);

    private static void ShouldReportOnly(SchemaBuilder builder, string code, params string[] messageParts)
    {
        var errors = Errors(builder);

        errors.Select(error => error.Code).ShouldBe([code], string.Join("; ", errors));
        foreach (var part in messageParts)
        {
            errors[0].Message.ShouldContain(part);
        }
    }

    // One collection with a title and the fields given.
    private static string Event(string fields, string more = "") =>
        $$"""{ "collections": [ { "name": "event", "id": "tevent01"{{more}}, "fields": [ { "name": "title", "type": "text", "id": "ftitle01" }, {{fields}} ] } ] }""";

    [Fact]
    public void AComposedModelHasTheTypesOfBothWithTheirOriginAndStorage()
    {
        var host = Host();

        var model = SchemaComposition.Compose(host, Definitions);

        model.ContentTypes.Select(type => type.Name).ShouldBe(host.ContentTypes.Select(type => type.Name).Append("event").Order(StringComparer.Ordinal));
        var runtime = model.FindContentType("event")!;
        (runtime.Origin, runtime.Storage, runtime.Id, runtime.ClrType).ShouldBe((SchemaOrigin.Runtime, SchemaStorage.Document, "tevent01", null));
        runtime.FindField("title")!.Id.ShouldBe("ftitle01");
        var article = model.FindContentType("article")!;
        (article.Origin, article.Storage, article.Id, article.ClrType).ShouldBe((SchemaOrigin.Host, SchemaStorage.Table, null, host.FindContentType("article")!.ClrType));
        article.Fields.ShouldAllBe(field => field.Id == null && !field.Retired);
    }

    [Fact]
    public void TheTypesOfTheHostAreWhatTheyWere()
    {
        var host = Host();

        var none = SchemaComposition.Compose(host, "{}");
        var some = SchemaComposition.Compose(host, Definitions);

        SchemaSnapshot.Of(none).ShouldBe(SchemaSnapshot.Of(host));
        JsonSerializer.Serialize(SchemaDescriber.Describe(none), Web).ShouldBe(JsonSerializer.Serialize(SchemaDescriber.Describe(host), Web));
        TableTypes.Of(host).ShouldBeSameAs(host);
        TableTypes.SnapshotOf(some).ShouldBe(SchemaSnapshot.Of(host));
        SchemaSnapshot.Of(some).Hash.ShouldNotBe(SchemaSnapshot.Of(host).Hash);
    }

    [Fact]
    public void AComposedModelIsComposedAgainWithOtherDefinitions()
    {
        var host = Host();
        var first = SchemaComposition.Compose(host, Definitions);

        SchemaSnapshot.Of(SchemaComposition.Compose(first, "{}")).ShouldBe(SchemaSnapshot.Of(host));
        SchemaSnapshot.Of(SchemaComposition.Compose(first, SchemaJsonWriter.WriteDefinitions(first))).ShouldBe(SchemaSnapshot.Of(first));
    }

    [Fact]
    public void RelationsCrossBothWays()
    {
        var model = SampleSchema.FromClasses()
            .AddCollection("ticket", type => type.Field("event", "relation", field => field.Relation("event", "tickets", false)))
            .AddRuntimeDefinitions(Definitions)
            .Build();

        model.FindContentType("author")!.ReverseRelations.ShouldContain(relation => relation.Name == "events" && relation.SourceType == "event" && relation.SourceField == "writer");
        var reverse = model.FindContentType("event")!.ReverseRelations.ShouldHaveSingleItem();
        (reverse.Name, reverse.SourceType).ShouldBe(("tickets", "ticket"));
    }

    [Fact]
    public void ARetiredFieldIsLeftOutAndStillReachable()
    {
        var type = SchemaComposition.Compose(Host(), Definitions).FindContentType("event")!;

        type.Fields.Select(field => field.Name).ShouldBe(["title", "writer", "speaker"]);
        type.FindField("place").ShouldBeNull();
        var retired = type.RetiredFields.ShouldHaveSingleItem();
        (retired.Name, retired.Id, retired.Retired, retired.MaxLength).ShouldBe(("place", "fplace01", true, 80));
    }

    [Fact]
    public void ARetiredTypeIsLeftOutAndStillReachable()
    {
        var model = SchemaComposition.Compose(Host(), Definitions);

        model.ContentTypes.ShouldNotContain(type => type.Name == "venue");
        model.FindContentType("venue").ShouldBeNull();
        var retired = model.RetiredTypes.ShouldHaveSingleItem();
        (retired.Name, retired.Retired, retired.Fields.Count).ShouldBe(("venue", true, 1));
    }

    [Fact]
    public void WhatIsRetiredShowsInNoSnapshotAndNoDescription()
    {
        var model = SchemaComposition.Compose(Host(), Definitions);

        foreach (var text in new[] { SchemaSnapshot.Of(model).Json, JsonSerializer.Serialize(SchemaDescriber.Describe(model), Web) })
        {
            text.ShouldContain("tevent01");
            text.ShouldNotContain("place");
            text.ShouldNotContain("venue");
            text.ShouldNotContain("retired");
        }
    }

    [Fact]
    public void ARetiredRelationHasNoReverseSide()
    {
        var model = SchemaComposition.Compose(Host(), Event("""{ "name": "writer", "type": "relation", "id": "fwriter1", "retired": true, "target": "author", "reverse": "events" }"""));

        model.FindContentType("author")!.ReverseRelations.ShouldNotContain(relation => relation.SourceType == "event");
    }

    [Fact]
    public void TheDefinitionsSurviveTheCanonicalForm()
    {
        var written = SchemaJsonWriter.WriteDefinitions(SchemaComposition.Compose(Host(), Definitions));

        SchemaJsonWriter.WriteDefinitions(SchemaComposition.Compose(Host(), written)).ShouldBe(written);
        using var document = JsonDocument.Parse(written);
        using var original = JsonDocument.Parse(Definitions);
        JsonElement.DeepEquals(document.RootElement, original.RootElement).ShouldBeTrue(written);
    }

    // The database keeps it for the queries, and a client, the schema hash and the file of another host do without.
    [Fact]
    public void WhatAFieldHeldIsInTheStoredDefinitionsAlone()
    {
        var model = SchemaComposition.Compose(Host(), Definitions.Replace("\"maxLength\": 80", "\"maxLength\": 80, \"heldLongText\": true", StringComparison.Ordinal));
        var without = SchemaComposition.Compose(Host(), Definitions);

        var stored = SchemaJsonWriter.WriteStored(model);

        stored.ShouldContain("\"heldLongText\": true");
        SchemaJsonWriter.WriteStored(SchemaComposition.Compose(Host(), stored)).ShouldBe(stored);
        SchemaJsonWriter.WriteStored(without).ShouldBe(SchemaJsonWriter.WriteDefinitions(without));
        SchemaJsonWriter.WriteDefinitions(model).ShouldBe(SchemaJsonWriter.WriteDefinitions(without));
        SchemaJsonWriter.WithoutStoredFacts(stored).ShouldBe(SchemaJsonWriter.WriteDefinitions(without));
        SchemaJsonWriter.Properties(model.FindContentType("event")!.RetiredFields[0]).ContainsKey("heldLongText").ShouldBeFalse();
        var shown = SchemaComposition.Compose(Host(), stored.Replace("\"retired\": true,", "", StringComparison.Ordinal));
        SchemaSnapshot.Of(shown).Json.ShouldContain("\"maxLength\": 80");
        SchemaSnapshot.Of(shown).Json.ShouldNotContain("heldLongText");
        JsonSerializer.Serialize(SchemaDescriber.Describe(shown), Web).ShouldNotContain("heldLongText", Case.Insensitive);
        Errors(SampleSchema.NewBuilder().AddSchemaJson("""{ "collections": [{ "name": "a", "fields": [{ "name": "b", "type": "text", "heldLongText": true }] }] }""")).ShouldHaveSingleItem().Message.ShouldContain("heldLongText");
    }

    [Fact]
    public void TheDescriptionOfARuntimeTypeSaysWhereItIsFrom()
    {
        var model = SchemaComposition.Compose(Host(), Definitions);

        var described = SchemaDescriber.Describe(model.FindContentType("event")!);

        (described.Origin, described.Storage, described.Id).ShouldBe((SchemaOrigin.Runtime, SchemaStorage.Document, "tevent01"));
        described.Fields.Single(field => field.Name == "title").Id.ShouldBe("ftitle01");
        JsonSerializer.Deserialize<SchemaTypeDescription>(JsonSerializer.Serialize(described, Web), Web)!.Origin.ShouldBe(SchemaOrigin.Runtime);
    }

    [Fact]
    public void ANameTakenByBothIsFCMS1223AndNamesBoth()
    {
        ShouldReportOnly(
            """{ "singletons": [ { "name": "article", "id": "tartic01", "fields": [ { "name": "extra", "type": "text", "id": "fextra01" } ] } ] }""",
            "FCMS1223",
            "singleton 'article' is defined at run time",
            "collection 'article' of the host (FluentCMS.Core.Tests.Schema.Samples.Article)");
    }

    [Fact]
    public void ARetiredTypeKeepsItsName()
    {
        ShouldReportOnly("""{ "collections": [ { "name": "article", "id": "tartic01", "retired": true } ] }""", "FCMS1223", "article");
        ShouldReportOnly("""{ "collections": [ { "name": "event", "id": "tevent01", "retired": true }, { "name": "event", "id": "tevent02" } ] }""", "FCMS1201", "event");
    }

    [Theory]
    [InlineData("""{ "name": "event" }""", "collection 'event' is defined at run time and has no id")]
    [InlineData("""{ "name": "event", "id": "tevent01", "fields": [ { "name": "title", "type": "text" } ] }""", "field event.title is defined at run time and has no id")]
    [InlineData("""{ "name": "event", "id": "tevent01", "fields": [ { "name": "title", "type": "text", "retired": true } ] }""", "field event.title is defined at run time and has no id")]
    [InlineData("""{ "name": "event", "id": "event" }""", "id 'event'")]
    [InlineData("""{ "name": "event", "id": "1event01" }""", "id '1event01'")]
    [InlineData("""{ "name": "event", "id": "tEvent01" }""", "id 'tEvent01'")]
    [InlineData("""{ "name": "event", "id": "tevent01", "fields": [ { "name": "a", "type": "text", "id": "fsame001" }, { "name": "b", "type": "text", "id": "fsame001", "retired": true } ] }""", "also the id of field event.a")]
    [InlineData("""{ "name": "event", "id": "tevent01" }, { "name": "talk", "id": "tevent01" }""", "also the id of collection 'event'")]
    public void AMissingMalformedOrRepeatedIdIsFCMS1221(string types, string messagePart) =>
        ShouldReportOnly($$"""{ "collections": [ {{types}} ] }""", "FCMS1221", messagePart);

    [Theory]
    [InlineData("""{ "name": "note", "type": "text", "id": "fnote001", "visibleWhen": { "field": "kind", "equals": "a" } }""", "visibleWhen of event.note")]
    [InlineData("""{ "name": "note", "type": "text", "id": "fnote001", "requiredWhen": { "not": { "field": "kind", "isEmpty": true } } }""", "requiredWhen of event.note")]
    [InlineData("""{ "name": "path", "type": "slug", "id": "fpath001", "source": "kind" }""", "the slug source of event.path")]
    public void ARetiredFieldThatAnotherFieldNamesIsFCMS1222(string field, string messagePart) =>
        ShouldReportOnly(Event($$"""{ "name": "kind", "type": "text", "id": "fkind001", "retired": true }, {{field}}"""), "FCMS1222", messagePart, "'kind', which is a retired field");

    [Fact]
    public void ARetiredTitleFieldIsFCMS1222() =>
        ShouldReportOnly(Event("""{ "name": "kind", "type": "text", "id": "fkind001", "retired": true }""", ", \"titleField\": \"kind\""), "FCMS1222", "the title field of collection 'event'");

    [Fact]
    public void ARetiredTypeThatAFieldUsesIsFCMS1222()
    {
        const string retired = """
            {
              "collections": [ { "name": "venue", "id": "tvenue01", "retired": true } @ ],
              "components": [ { "name": "person", "id": "tperson1", "retired": true } ],
              "blocks": [ { "name": "map", "id": "tmap0001", "retired": true } ]
            }
            """;
        string With(string field) => retired.Replace("@", $$""", { "name": "event", "id": "tevent01", "fields": [ {{field}} ] }""", StringComparison.Ordinal);

        ShouldReportOnly(With("""{ "name": "where", "type": "relation", "id": "fwhere01", "target": "venue" }"""), "FCMS1222", "relation event.where", "'venue'");
        ShouldReportOnly(With("""{ "name": "who", "type": "component", "id": "fwho0001", "component": "person" }"""), "FCMS1222", "event.who", "component 'person'");
        ShouldReportOnly(With("""{ "name": "body", "type": "blocks", "id": "fbody001", "blocks": ["map"] }"""), "FCMS1222", "event.body", "block 'map'");
        ShouldReportOnly(
            SampleSchema.FromClasses()
                .AddCollection("ticket", type => type.Field("venue", "relation", field => field.Relation("venue", null, false)))
                .AddRuntimeDefinitions(retired.Replace("@", "", StringComparison.Ordinal)),
            "FCMS1222",
            "relation ticket.venue");
    }

    [Fact]
    public void ARetiredFieldIsHeldToItsNameAndIdOnly()
    {
        var model = SchemaComposition.Compose(Host(), Event("""
            { "name": "gone", "type": "acme.gone", "id": "fgone001", "retired": true },
            { "name": "where", "type": "relation", "id": "fwhere01", "retired": true, "target": "deleted" }
            """));

        model.FindContentType("event")!.RetiredFields.Count.ShouldBe(2);
        ShouldReportOnly(Event("""{ "name": "title", "type": "text", "id": "fother01", "retired": true }"""), "FCMS1202", "'title'");
    }

    [Fact]
    public void AHostTypeThatUsesARuntimeComponentOrBlockIsFCMS1224()
    {
        const string parts = """
            {
              "components": [ { "name": "person", "id": "tperson1" } ],
              "blocks": [ { "name": "map", "id": "tmap0001" } ]
            }
            """;

        ShouldReportOnly(
            SampleSchema.NewBuilder().AddCollection("page", type => type.Field("who", "component", field => field.Setting(FieldSettings.Component, "person"))).AddRuntimeDefinitions(parts),
            "FCMS1224",
            "page.who",
            "component 'person'");
        ShouldReportOnly(
            SampleSchema.NewBuilder().AddCollection("page", type => type.Field("body", "blocks", field => field.Setting(FieldSettings.Blocks, MapBlock))).AddRuntimeDefinitions(parts),
            "FCMS1224",
            "page.body",
            "block 'map'");
    }

    // No field type needs a class: each is defined by data alone.
    [Fact]
    public void EveryCoreFieldTypeIsAFieldOfARuntimeType()
    {
        var fields = FieldTypeRegistry.Core.All.Select((type, index) => $$"""
            { "name": "f{{index}}", "type": "{{type.Name}}", "id": "ffield{{index:00}}"{{type.Name switch
            {
                "select" => ", \"options\": [\"a\"]",
                "relation" => ", \"target\": \"author\"",
                "component" => ", \"component\": \"seo\"",
                "blocks" => ", \"blocks\": [\"hero\"]",
                _ => "",
            }}} }
            """);

        SchemaComposition.Compose(Host(), Event(string.Join(", ", fields))).FindContentType("event")!.Fields.Count.ShouldBe(FieldTypeRegistry.Core.All.Count + 1);
    }

    // cms_reference has the ids of the fields on the way, and the name of a field of the host's component.
    [Fact]
    public void ThePathOfAReferenceIsMeasuredByIds()
    {
        const string Outer = "aNameOfFortyCharactersForAnOuterFieldXXX";
        SchemaBuilder WithComponent(string name) => SampleSchema.FromClasses()
            .AddComponent("holder", component => component.Field(name, "relation", field => field.Relation("author")));
        string Holding(string name) => Event($$"""{ "name": "{{name}}", "type": "component", "id": "fholder1", "component": "holder" }""");

        WithComponent("aNameOfFortyCharactersForAnInnerFieldXXX").AddRuntimeDefinitions(Holding(Outer)).Build().FindContentType("event").ShouldNotBeNull();
        ShouldReportOnly(WithComponent(new string('n', 56)).AddRuntimeDefinitions(Holding("a")), SchemaErrorCodes.NameTooLong, "of 65 characters");
    }

    // The snapshot of an instance is a schema file for another, whose types are the host's.
    // It has no table, column or locale table, so none of their rules hold it.
    [Fact]
    public void ARuntimeTypeIsHeldToNoRuleOfTheTables()
    {
        var name = "a" + new string('b', 62);
        SampleSchema.FromClasses().AddRuntimeDefinitions($$"""
            { "collections": [
              { "name": "job", "id": "tjob0001", "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] },
              { "name": "{{name}}", "id": "tlong001", "localized": true, "fields": [{ "name": "title", "type": "text", "id": "ftitle02", "localizable": true }] }
            ] }
            """).Build().FindContentType("job").ShouldNotBeNull();
        ShouldReportOnly(Event("""{ "name": "facts", "type": "json", "id": "ffacts01", "unique": true }"""), SchemaErrorCodes.InvalidField);
    }

    [Fact]
    public void ATypeThatIsBeingDeletedStaysSoInTheCanonicalForm()
    {
        var definitions = Definitions.Replace("\"id\": \"tvenue01\", \"retired\": true", "\"id\": \"tvenue01\", \"retired\": true, \"purging\": true", StringComparison.Ordinal);
        var canonical = SchemaJsonWriter.WriteDefinitions(SchemaComposition.Compose(Host(), definitions));

        canonical.ShouldContain("\"purging\": true");
        SchemaJsonWriter.WriteDefinitions(SchemaComposition.Compose(Host(), canonical)).ShouldBe(canonical);
    }

    [Fact]
    public void ASnapshotWithIdsReadsAsASchemaFile()
    {
        var snapshot = SchemaSnapshot.Of(SchemaComposition.Compose(Host(), Definitions)).Json;

        var model = SampleSchema.NewBuilder().AddSchemaJson(snapshot).Build();

        var type = model.FindContentType("event")!;
        (type.Origin, type.Id).ShouldBe((SchemaOrigin.Host, null));
        type.Fields.ShouldAllBe(field => field.Id == null);
        SchemaSnapshotDiff.Compare(snapshot, SchemaSnapshot.Of(model).Json).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{ "name": "event", "retired": true }""", "FCMS1213", "retired is not a known property of a type")]
    [InlineData("""{ "name": "event", "id": "Event" }""", "FCMS1213", "id is not a known property of a type")]
    [InlineData("""{ "name": "event", "fields": [ { "name": "title", "type": "text", "retired": true } ] }""", "FCMS1211", "unknown setting 'retired'")]
    [InlineData("""{ "name": "event", "fields": [ { "name": "title", "type": "text", "id": "ftitle01" } ] }""", "FCMS1211", "unknown setting 'id'")]
    public void ASchemaFileOfTheHostRetiresNothingAndGivesNoIds(string type, string code, string messagePart) =>
        ShouldReportOnly(new SchemaBuilder().AddSchemaJson($$"""{ "collections": [ {{type}} ] }"""), code, messagePart);
}
