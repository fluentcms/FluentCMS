using System.Net;
using System.Text.Json.Nodes;
using FluentCMS.Core.Schema;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.ContentTypes.Tests.TypesHost;

namespace FluentCMS.Plugins.ContentTypes.Tests;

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
}
