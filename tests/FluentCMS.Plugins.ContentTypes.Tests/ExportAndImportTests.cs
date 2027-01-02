using System.Net;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Schema;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.ContentTypes.Tests.TypesHost;

namespace FluentCMS.Plugins.ContentTypes.Tests;

// A type of a host that has none of the others.
[FluentCMS.Schema.Collection("product")]
public sealed class Product : ContentItem
{
    [Text]
    public string? Name { get; set; }
}

public sealed class ExportAndImportTests
{
    private const string Event = """{ "name": "event", "fields": [{ "name": "title", "type": "text" }, { "name": "place", "type": "text" }] }""";

    [Fact]
    public async Task TheExportOfOneHostIsImportedIntoAnother()
    {
        await using var one = new TypesHost();
        await using var other = new TypesHost();
        using var from = await one.AdminAsync();
        using var to = await other.AdminAsync();
        await CreateAsync(from, """{ "name": "quote", "fields": [{ "name": "text", "type": "text" }] }""", "blocks");
        var place = FieldId((await CreateAsync(from, Event))["type"]!, "place");
        (await PostAsync(from, $"types/event/fields/{place}/retire", Version(2))).Ok();
        var file = (await GetAsync(from, "types/export")).Ok();

        var plan = (await PostAsync(to, "types/plan", new JsonObject { ["import"] = true, ["definitions"] = file.DeepClone() })).Ok();
        plan["problems"]!.AsArray().ShouldBeEmpty();
        plan["changes"]!.AsArray().Count.ShouldBe(2);
        var imported = (await PostAsync(to, "types/import", new JsonObject { ["version"] = 0, ["definitions"] = file.DeepClone() })).Ok();

        imported["version"]!.GetValue<long>().ShouldBe(1);
        JsonNode.DeepEquals((await GetAsync(to, "types/export")).Ok(), file).ShouldBeTrue();
        await EntryAsync(to, "event", """{ "title": "Launch" }""", publish: true);
        var row = (await other.ActivityAsync(to)).ShouldHaveSingleItem();
        (row["action"]!.GetValue<string>(), row["details"]!["types"]!.GetValue<string>()).ShouldBe(("type.imported", "event, quote"));

        // Again, it changes nothing.
        (await PostAsync(to, "types/import", new JsonObject { ["version"] = 1, ["definitions"] = file.DeepClone() })).Ok()["changes"]!.AsArray().ShouldBeEmpty();
    }

    // What names a type holds for the type that has the name, so none is handed on inside one file either.
    [Fact]
    public async Task ANameThatTheSameImportGivesUpIsTakenOnlyOnPurpose()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        var one = (await CreateAsync(admin, Event))["type"]!["id"]!.GetValue<string>();
        var other = (await CreateAsync(admin, """{ "name": "talk", "fields": [{ "name": "a", "type": "text" }] }"""))["type"]!["id"]!.GetValue<string>();

        var handed = Import(2, $$"""{ "collections": [{ "id": "{{one}}", "name": "occasion", "fields": [] }, { "name": "event", "fields": [{ "name": "a", "type": "text" }] }] }""");
        (await PostAsync(admin, "types/import", handed)).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.NameUsedBefore);
        var swap = Import(2, $$"""{ "collections": [{ "id": "{{one}}", "name": "talk", "fields": [] }, { "id": "{{other}}", "name": "event", "fields": [] }] }""");
        var refused = await PostAsync(admin, "types/import", swap);
        refused.Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.NameUsedBefore);
        refused.Body!["detail"]!.GetValue<string>().ShouldContain("'talk'");
        refused.Body["detail"]!.GetValue<string>().ShouldContain("'event'");
        var planned = swap.DeepClone();
        planned["import"] = true;
        (await PostAsync(admin, "types/plan", planned)).Ok()["problems"]!.AsArray().Count(problem => problem!["code"]!.GetValue<string>() == ContentTypesErrorCodes.NameUsedBefore).ShouldBe(2);
        (await VersionAsync(admin)).ShouldBe(2);

        swap["reuseNames"] = new JsonArray("event", "talk");
        (await PostAsync(admin, "types/import", swap)).Ok();
        (await GetAsync(admin, "types/event")).Ok()["id"]!.GetValue<string>().ShouldBe(other);

        // The type that had the name last may take it back, and the one that had it before may not.
        (await PatchAsync(admin, "types/event", Save(3, """{ "name": "party", "fields": [] }"""))).Ok();
        (await PatchAsync(admin, "types/talk", Save(4, """{ "name": "event", "fields": [] }"""))).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.NameUsedBefore);
        (await PatchAsync(admin, "types/party", Save(4, """{ "name": "event", "fields": [] }"""))).Ok();
        var row = (await host.ActivityAsync(admin)).Single(item => item["action"]!.GetValue<string>() == "type.imported")["details"]!;
        row["types"]!.GetValue<string>().ShouldContain("event (was talk)");
        row["reusedNames"]!.GetValue<string>().ShouldBe("talk, event");
    }

    // A file by name alone has other ids than those in force, or none.
    [Fact]
    public async Task AnImportAnswersTheDefinitionsInForce()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        var before = (await CreateAsync(admin, Event))["type"]!;

        var imported = (await PostAsync(admin, "types/import", Save(1, """{ "name": "event", "fields": [{ "name": "title", "type": "text" }, { "name": "place", "type": "integer" }] }"""))).Ok();

        JsonNode.DeepEquals(imported["definitions"], (await GetAsync(admin, "types/export")).Ok()).ShouldBeTrue();
        var type = imported["definitions"]!["collections"]![0]!;
        type["id"]!.GetValue<string>().ShouldBe(before["id"]!.GetValue<string>());
        type["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == "place")!["id"]!.GetValue<string>().ShouldNotBe(FieldId(before, "place"));
    }

    // The database notes of a field that it may hold longer texts than its maximum, which is for the queries alone.
    [Fact]
    public async Task WhatTheDatabaseNotesOfAFieldIsToldToNoClientAndTakenFromNone()
    {
        const string Note = "heldLongText";
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        await CreateAsync(admin, Event);
        const string Shorter = """{ "name": "event", "fields": [{ "name": "title", "type": "text", "maxLength": 100 }] }""";

        var answers = new List<Answer> { await PostAsync(admin, "types/plan", new JsonObject { ["definitions"] = Of(Shorter) }), await PatchAsync(admin, "types/event", Save(1, Shorter)) };
        answers.AddRange([await GetAsync(admin, "types"), await GetAsync(admin, "types/event"), await GetAsync(admin, "types/export"), await GetAsync(admin, "schema")]);
        answers.ShouldAllBe(answer => !answer.Ok().ToJsonString().Contains(Note, StringComparison.OrdinalIgnoreCase));

        var said = Save(2, Shorter.Replace("100", $"100, \"{Note}\": true", StringComparison.Ordinal));
        var imported = (await PostAsync(admin, "types/import", said)).Ok();
        imported["changes"]!.AsArray().ShouldBeEmpty();
        imported["version"]!.GetValue<long>().ShouldBe(2);
        imported.ToJsonString().ShouldNotContain(Note);
    }

    [Fact]
    public async Task AnImportIntoAHostWithOtherTypesOfItsOwnIsRefusedForWhatIsMissingThere()
    {
        await using var one = new TypesHost();
        await using var other = new TypesHost(host: new FluentCmsTestHost().WithContentTypes<Product>());
        using var from = await one.AdminAsync();
        using var to = await other.AdminAsync();
        await CreateAsync(from, """{ "name": "product", "fields": [{ "name": "a", "type": "text" }] }""");
        (await PostAsync(to, "types/import", new JsonObject { ["version"] = 0, ["definitions"] = (await GetAsync(from, "types/export")).Ok() })).Refused(HttpStatusCode.BadRequest, SchemaErrorCodes.NameOfHostType);
        await CreateAsync(from, """{ "name": "event", "fields": [{ "name": "title", "type": "text" }, { "name": "about", "type": "relation", "target": "article" }] }""");
        var file = (await GetAsync(from, "types/export")).Ok();
        file["collections"] = new JsonArray(file["collections"]!.AsArray().Single(type => type!["name"]!.GetValue<string>() == "event")!.DeepClone());

        var planned = (await PostAsync(to, "types/plan", new JsonObject { ["import"] = true, ["definitions"] = file.DeepClone() })).Ok();
        planned["problems"]!.AsArray().ShouldHaveSingleItem()!["code"]!.GetValue<string>().ShouldBe(SchemaErrorCodes.RelationTargetMissing);
        (await PostAsync(to, "types/import", new JsonObject { ["version"] = 0, ["definitions"] = file.DeepClone() })).Refused(HttpStatusCode.BadRequest, SchemaErrorCodes.RelationTargetMissing);
        (await VersionAsync(to)).ShouldBe(0);

        file["collections"]![0]!["fields"]!.AsArray().RemoveAt(1);
        (await PostAsync(to, "types/import", new JsonObject { ["version"] = 0, ["definitions"] = file.DeepClone() })).Ok();
        await EntryAsync(to, "event", """{ "title": "Launch" }""", publish: true);
    }

    [Fact]
    public async Task TheActivityOfALargeImportCountsItsTypesAndNamesTheVersion()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        var types = Enumerable.Range(0, 40).Select(number => (JsonNode)new JsonObject { ["name"] = $"type-number-{number}", ["fields"] = new JsonArray(new JsonObject { ["name"] = "a", ["type"] = "text" }) });

        (await PostAsync(admin, "types/import", new JsonObject { ["version"] = 0, ["definitions"] = new JsonObject { ["collections"] = new JsonArray([.. types]) } })).Ok();

        (await host.ActivityAsync(admin)).ShouldHaveSingleItem()["details"]!["types"]!.GetValue<string>().ShouldBe("40 types; see version 1 in the schema history");
    }

    [Fact]
    public async Task AnImportNeitherRetiresNorRestoresNorDeletes()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        var type = (await CreateAsync(admin, Event))["type"]!;
        await CreateAsync(admin, """{ "name": "talk", "fields": [{ "name": "a", "type": "text" }] }""");
        (await PostAsync(admin, $"types/event/fields/{FieldId(type, "place")}/retire", Version(2))).Ok();
        var id = type["id"]!.GetValue<string>();

        var file = $$"""{ "id": "{{id}}", "name": "event", "retired": true, "fields": [{ "id": "{{FieldId(type, "title")}}", "name": "title", "type": "text", "retired": true }, { "id": "{{FieldId(type, "place")}}", "name": "place", "type": "text", "retired": false }, { "name": "seats", "type": "integer" }] }""";
        (await PostAsync(admin, "types/import", Save(3, file))).Ok()["changes"]!.AsArray().ShouldHaveSingleItem()!["kind"]!.GetValue<string>().ShouldBe("fieldAdded");

        Fields((await GetAsync(admin, "types/event")).Ok()).Select(field => field["name"]!.GetValue<string>()).ShouldBe(["title", "seats"], ignoreOrder: true);
        (await GetAsync(admin, "types/talk")).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnImportIsHeldToTheRulesOfACreateAndTakenWholeOrNotAtAll()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        var type = (await CreateAsync(admin, Event))["type"]!;
        await EntryAsync(admin, "event", """{ "title": "Launch" }""");

        await RefusedAsync("""{ "collections": [{ "name": "good", "fields": [{ "name": "a", "type": "text" }] }, { "name": "import", "fields": [{ "name": "a", "type": "text" }] }] }""", ContentTypesErrorCodes.ReservedName);
        await RefusedAsync("""{ "collections": [{ "name": "good", "fields": [{ "name": "a", "type": "text" }] }, { "name": "event", "fields": [{ "name": "title", "type": "integer" }] }] }""", SchemaErrorCodes.FixedByEntries);
        await RefusedAsync("""{ "collections": [{ "id": "abcdefgh", "name": "event", "fields": [] }] }""", SchemaErrorCodes.InvalidId);
        await RefusedAsync("""{ "collections": [{ "id": "NOT-AN-ID", "name": "talk", "fields": [] }] }""", ContentTypesErrorCodes.InvalidDefinitions);
        await RefusedAsync("""{ "tables": [] }""", ContentTypesErrorCodes.InvalidDefinitions);
        await RefusedAsync($$"""{ "collections": [{ "id": "{{type["id"]}}", "name": "new", "fields": [] }] }""", ContentTypesErrorCodes.ReservedName);
        (await PostAsync(admin, "types/import", new JsonObject { ["version"] = 0, ["definitions"] = Of(Event) })).Refused(HttpStatusCode.Conflict, SchemaErrorCodes.DefinitionsMoved);
        (await VersionAsync(admin)).ShouldBe(1);

        async Task RefusedAsync(string definitions, string code)
        {
            var refused = await PostAsync(admin, "types/import", new JsonObject { ["version"] = 1, ["definitions"] = JsonNode.Parse(definitions) });
            ((int)refused.Status).ShouldBeInRange(400, 499);
            refused.Code.ShouldBe(code, refused.Body?.ToJsonString());
        }
    }

    private static JsonObject Import(long version, string definitions) => new() { ["version"] = version, ["definitions"] = JsonNode.Parse(definitions) };
}
