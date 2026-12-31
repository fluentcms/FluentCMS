using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.RuntimeSchemaDatabase;

namespace FluentCMS.Data.Tests.Content;

// What happens to stored values when a type or field is retired, restored and deleted for good: section 8 of decision record 0017.
public class RuntimeSchemaValuesTests
{
    private const string Inline = """{ "type": "doc", "content": [{ "type": "paragraph", "content": [{ "type": "text", "text": "Hello" }] }, { "type": "inlineBlock", "attrs": { "blockType": "card", "id": "i1", "data": { "heading": "I", "source": "Deep" } } }] }""";

    [Fact]
    public async Task ARetiredFieldKeepsItsValuesAndItsNamesUntilItIsRestored()
    {
        using var database = await StartAsync();
        await database.ChangeAsync("page", page => Field(page, "code")["name"] = "number");
        var id = ServiceDatabase.IdOf(await database.CreateAsync("page", """{ "title": "A", "number": "n1" }"""));

        var retired = await database.RetireFieldAsync("page", "number");

        var change = retired.Changes.ShouldHaveSingleItem();
        (change.Kind, change.Effect, change.Entries).ShouldBe((RuntimeSchemaChangeKind.FieldRetired, RuntimeSchemaEffect.Hidden, 1L));
        (await database.DraftAsync("page", id))!.ContainsKey("number").ShouldBeFalse();
        await RefusedAsync(() => database.ApplyAsync(WithField("number")), SchemaErrorCodes.NameOfRetired);
        (await Should.ThrowAsync<RuntimeSchemaException>(() => database.ApplyAsync(WithField("code")))).Problems.ShouldNotBeEmpty();
        await database.PatchAsync("page", id, """{ "title": "B" }""");

        (await database.RetireFieldAsync("page", "number", retired: false)).Changes.ShouldHaveSingleItem().Kind.ShouldBe(RuntimeSchemaChangeKind.FieldRestored);

        (await database.DraftAsync("page", id))!["number"].ShouldBe("n1");
    }

    [Fact]
    public async Task ARestoredVersionDoesNotBringBackAValueThatWasRemovedFromIt()
    {
        using var database = await StartAsync();
        var id = await WithCardAsync(database, """{ "heading": "1", "source": "First" }""");
        await database.PublishAsync("page", id);
        await PatchCardAsync(database, id, """{ "heading": "1" }""");
        await database.RetireFieldAsync("card", "source");
        await PatchCardAsync(database, id, """{ "heading": "3" }""");

        await database.ContentAsync(content => content.RestoreVersionAsync("page", id, 2, cancellationToken: Token));

        database.Data(id).ShouldNotContain("First");
        await database.RetireFieldAsync("card", "source", retired: false);
        Cards(await database.DraftAsync("page", id)).ShouldHaveSingleItem().ContainsKey("source").ShouldBeFalse();
    }

    [Fact]
    public async Task ADiscardBringsBackARetiredValueThatOnlyThePublishedStateHas()
    {
        using var database = await StartAsync();
        var id = await WithCardAsync(database, """{ "heading": "1", "source": "First" }""");
        await database.PublishAsync("page", id);
        await database.RetireFieldAsync("card", "source");
        await database.PatchAsync("page", id, """{ "sections": [] }""");
        await PatchCardAsync(database, id, """{ "heading": "1" }""");
        database.Data(id).ShouldNotContain("First");

        await database.ContentAsync(content => content.DiscardDraftAsync("page", id, cancellationToken: Token));

        database.Data(id).ShouldContain("First");
        var version = database.Document(id).DraftVersion;
        await database.ContentAsync(content => content.DiscardDraftAsync("page", id, cancellationToken: Token));
        database.Document(id).DraftVersion.ShouldBe(version);
        await database.PublishAsync("page", id);
        await database.RetireFieldAsync("card", "source", retired: false);
        Cards(await database.DraftAsync("page", id)).ShouldHaveSingleItem()["source"]!.GetValue<string>().ShouldBe("First");
    }

    [Fact]
    public async Task ARestoredVersionTakesARetiredValueFromTheSharedRowThatAnotherLocalePublished()
    {
        using var database = await StartAsync();
        var id = await WithCardAsync(database, """{ "heading": "1", "source": "First" }""");
        await database.ContentAsync(content => content.UpdateAsync("page", id, new ContentDocument { ["title"] = "F" }, 0, Token), "fr");
        await database.PublishAsync("page", id, "fr");
        await database.RetireFieldAsync("card", "source");
        var before = database.Document(id).DraftVersion;
        await database.PatchAsync("page", id, """{ "title": "Before" }""");
        await database.PatchAsync("page", id, """{ "sections": [] }""");
        database.Document(id).PublishedVersion.ShouldBeNull();

        await database.ContentAsync(content => content.RestoreVersionAsync("page", id, before + 1, cancellationToken: Token));

        database.Data(id).ShouldContain("First");
    }

    [Fact]
    public async Task ADeletedFieldLeavesEveryRowAndDoesNotComeBack()
    {
        using var database = await StartAsync();
        var author = ServiceDatabase.IdOf(await database.CreateAsync("author", """{ "name": "Ann" }"""));
        var id = ServiceDatabase.IdOf(await database.CreateAsync("page", $$"""
            {
              "title": "A", "sections": [{ "type": "card", "id": "p1", "heading": "H", "source": "Listed", "writer": { "id": "{{author}}" } }], "body": {{Inline}},
              "extra": { "label": "L", "note": "Note1" }, "items": [{ "label": "M", "note": "Note2" }]
            }
            """));
        await database.PublishAsync("page", id);
        var inline = ServiceDatabase.IdOf(await database.CreateAsync("page", $$"""{ "title": "B", "body": {{Inline.Replace("\"heading\": \"I\", ", "", StringComparison.Ordinal)}} }"""));
        var (source, note) = (database.IdOf("card", "source"), database.IdOf("details", "note"));
        await RefusedAsync(() => database.PurgeFieldAsync(source), SchemaErrorCodes.NotRetired);
        await RefusedAsync(() => database.PurgeFieldAsync("zzzzzzz1"), SchemaErrorCodes.UnknownId);
        await database.RetireFieldAsync("card", "source");
        await database.RetireFieldAsync("details", "note");
        await database.PatchAsync("page", inline, """{ "title": "C" }""");
        database.AllData(id).ShouldContain("Listed");
        database.AllData(inline).ShouldContain("Deep");
        (await database.AsSystemAsync(services => ((IRuntimeSchema)services.GetService(typeof(IRuntimeSchema))!).CountEntriesAsync(source, Token))).ShouldBe(2);

        await database.PurgeFieldAsync(source);
        await database.PurgeFieldAsync(note);
        database.InForce.FindBlock("card")!.RetiredFields.ShouldBeEmpty();
        await database.RunJobsAsync();

        foreach (var data in new[] { database.AllData(id), database.AllData(inline) })
        {
            data.ShouldNotContain("Listed");
            data.ShouldNotContain("Deep");
            data.ShouldNotContain("Note1");
            data.ShouldNotContain("Note2");
        }

        database.Data(id).ShouldContain("\"H\"");
        database.Database.Read(context => context.References.Count(reference => reference.SourceDocumentId == id)).ShouldBe(2);
        await database.ContentAsync(content => content.DiscardDraftAsync("page", id, cancellationToken: Token));
        await database.ContentAsync(content => content.RestoreVersionAsync("page", id, 1, cancellationToken: Token));
        database.AllData(id).ShouldNotContain("Listed");
        await RefusedAsync(() => database.ChangeAsync("card", card => card["fields"]!.AsArray().Add(new JsonObject { ["name"] = "source", ["type"] = "text", ["id"] = source })), SchemaErrorCodes.InvalidId);
        await database.ChangeAsync("card", card => card["fields"]!.AsArray().Add(new JsonObject { ["name"] = "source", ["type"] = "integer" }));
        database.IdOf("card", "source").ShouldNotBe(source);
    }

    [Fact]
    public async Task ABlockThatNoFieldTakesAnyMoreStillCounts()
    {
        using var database = await StartAsync();
        var id = await WithCardAsync(database, """{ "heading": "1", "source": "First" }""");
        await database.ChangeAsync("page", page =>
        {
            Field(page, "sections")["blocks"] = new JsonArray("strip");
            Field(page, "body").Remove("blocks");
        });

        await RefusedAsync(() => database.ChangeAsync("card", card => Field(card, "heading")["type"] = "integer"), SchemaErrorCodes.FixedByEntries);
        (await database.RetireFieldAsync("card", "source")).Changes.ShouldHaveSingleItem().Entries.ShouldBe(1);
        await database.PurgeFieldAsync(database.IdOf("card", "source"));
        await database.RunJobsAsync();

        database.AllData(id).ShouldNotContain("First");
    }

    [Fact]
    public async Task ADeletedRelationLeavesNoReference()
    {
        using var database = await StartAsync();
        var author = ServiceDatabase.IdOf(await database.CreateAsync("author", """{ "name": "Ann" }"""));
        var id = ServiceDatabase.IdOf(await database.CreateAsync("page", $$"""{ "title": "A", "author": "{{author}}", "sections": [{ "type": "card", "id": "p1", "writer": "{{author}}" }] }"""));
        var (direct, nested) = (database.IdOf("page", "author"), database.IdOf("card", "writer"));
        await database.RetireFieldAsync("page", "author");
        (await database.RetireFieldAsync("card", "writer")).Changes.ShouldHaveSingleItem().Entries.ShouldBe(1);

        await database.PurgeFieldAsync(direct);
        await database.PurgeFieldAsync(nested);
        await database.RunJobsAsync();

        database.Database.Read(context => context.References.Count(reference => reference.SourceDocumentId == id)).ShouldBe(0);
    }

    [Fact]
    public async Task ARestoredFieldBringsItsReferencesAndTheStatusOfTheEntryBack()
    {
        using var database = await StartAsync();
        var author = ServiceDatabase.IdOf(await database.CreateAsync("author", """{ "name": "Ann" }"""));
        var id = await WithCardAsync(database, $$"""{ "heading": "1", "source": "First", "writer": "{{author}}" }""");
        await database.PublishAsync("page", id);
        await PatchCardAsync(database, id, $$"""{ "heading": "1", "source": "Second", "writer": "{{author}}" }""");
        await database.RetireFieldAsync("card", "source");
        await database.RetireFieldAsync("card", "writer");
        await database.PatchAsync("page", id, """{ "title": "B" }""");
        await database.PatchAsync("page", id, """{ "title": "A" }""");
        database.Document(id).Status.ShouldBe(EntryStatus.Published);
        Drafts(database, id).ShouldBe(0);

        await database.RetireFieldAsync("card", "source", retired: false);
        await database.RetireFieldAsync("card", "writer", retired: false);
        await database.RunJobsAsync();

        database.Document(id).Status.ShouldBe(EntryStatus.Modified);
        Drafts(database, id).ShouldBe(1);
        Cards(await database.DraftAsync("page", id)).ShouldHaveSingleItem()["source"]!.GetValue<string>().ShouldBe("Second");
    }

    [Fact]
    public async Task ABlockOfARetiredTypeIsHiddenAndStaysWhereItIs()
    {
        using var database = await StartAsync();
        var id = ServiceDatabase.IdOf(await database.CreateAsync("page", $$"""
            { "title": "A", "body": {{Inline}}, "sections": [{ "type": "strip", "id": "s1", "text": "1" }, { "type": "card", "id": "p1", "heading": "Kept" }, { "type": "strip", "id": "s2", "text": "2" }] }
            """));
        await RetireCardAsync(database);

        var shown = await database.DraftAsync("page", id);
        Cards(shown).Select(block => block["id"]!.GetValue<string>()).ShouldBe(["s1", "s2"]);
        ((RichText)shown!["body"]!).Json.ShouldNotContain("Deep");
        await database.PatchAsync("page", id, $$"""{ "title": "B", "body": {{((RichText)shown["body"]!).Json.Replace("Hello", "Bye", StringComparison.Ordinal)}} }""");
        await database.PatchAsync("page", id, """{ "sections": [{ "type": "strip", "id": "s2", "text": "2" }, { "type": "strip", "id": "s1", "text": "1b" }] }""");
        await database.PublishAsync("page", id);

        await database.ChangeAsync("card", card => card["retired"] = false);
        await database.ChangeAsync("page", page =>
        {
            Field(page, "sections")["blocks"] = new JsonArray("card", "strip");
            Field(page, "body")["blocks"] = new JsonArray("card");
        });
        var back = await database.DraftAsync("page", id);
        Cards(back).Select(block => block["id"]!.GetValue<string>()).ShouldBe(["s2", "s1", "p1"]);
        ((RichText)back!["body"]!).Json.ShouldContain("\"Deep\"");
    }

    [Fact]
    public async Task ADeletedBlockLeavesTheEntriesThatHoldIt()
    {
        using var database = await StartAsync();
        var id = ServiceDatabase.IdOf(await database.CreateAsync("page", $$"""{ "title": "A", "body": {{Inline}}, "sections": [{ "type": "strip", "id": "s1", "text": "1" }, { "type": "card", "id": "p1", "heading": "Gone" }] }"""));
        await database.PublishAsync("page", id);
        var card = database.IdOf("card");
        await RetireCardAsync(database);

        await database.PurgeTypeAsync(card);
        await RefusedAsync(() => database.ChangeAsync("card", one => one["retired"] = false), SchemaErrorCodes.BeingDeleted);
        await RefusedAsync(() => database.ApplyAsync("""{ "blocks": [{ "name": "card", "retired": false, "fields": [{ "name": "x", "type": "text" }] }] }"""), SchemaErrorCodes.BeingDeleted);
        await database.RunJobsAsync();

        database.AllData(id).ShouldNotContain("card");
        database.AllData(id).ShouldContain("Hello");
        database.InForce.RetiredTypes.ShouldBeEmpty();
        await database.ApplyAsync("""{ "blocks": [{ "name": "card", "fields": [{ "name": "x", "type": "text" }] }] }""");
        database.IdOf("card").ShouldNotBe(card);
    }

    [Fact]
    public async Task ARetiredTypeKeepsItsEntriesAndADeletedOneTakesThemAll()
    {
        using var database = await StartAsync();
        var id = await WithCardAsync(database, """{ "heading": "1" }""");
        await database.PublishAsync("page", id);
        var trashed = ServiceDatabase.IdOf(await database.CreateAsync("page", """{ "title": "T" }"""));
        await database.ContentAsync<object?>(async content =>
        {
            await content.DeleteAsync("page", trashed, Token);
            return null;
        });
        var (page, details) = (database.IdOf("page"), database.IdOf("details"));
        await RefusedAsync(() => database.PurgeTypeAsync(page), SchemaErrorCodes.NotRetired);

        var retired = await database.ChangeAsync("page", one => one["retired"] = true);
        retired.Changes.ShouldHaveSingleItem().Entries.ShouldBe(2);
        await Should.ThrowAsync<Exception>(() => database.DraftAsync("page", id));
        await RefusedAsync(() => database.ApplyAsync("""{ "collections": [{ "name": "page", "fields": [{ "name": "x", "type": "text" }] }] }"""), SchemaErrorCodes.NameOfRetired);
        await database.ChangeAsync("page", one => one["retired"] = false);
        (await database.DraftAsync("page", id))!["title"].ShouldBe("A");

        await database.ChangeAsync("page", one => one["retired"] = true);
        await database.ChangeAsync("details", one => one["retired"] = true);
        await RefusedAsync(() => database.PurgeTypeAsync(details), SchemaErrorCodes.StillNamed);
        await database.PurgeTypeAsync(page);
        database.Database.Read(context => context.Documents.IgnoreQueryFilters().Count()).ShouldBe(2);
        await database.RunJobsAsync();

        database.Database.Read(context => (
            context.Documents.IgnoreQueryFilters().Count(),
            context.Rows(StorageNames.Entry).Count(),
            context.Rows(StorageNames.EntryLocale).Count(),
            context.Versions.Count(),
            context.References.Count())).ShouldBe((0, 0, 0, 0, 0));
        await database.PurgeTypeAsync(details);
        database.InForce.RetiredTypes.ShouldBeEmpty();
        await database.ApplyAsync(Page);
        database.IdOf("page").ShouldNotBe(page);
    }

    private static int Drafts(RuntimeSchemaDatabase database, Guid id) => database.Database.Read(context =>
        context.References.Count(reference => reference.SourceDocumentId == id && reference.State == ContentState.Draft));

    private static async Task<RuntimeSchemaDatabase> StartAsync()
    {
        var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        return database;
    }

    private static async Task RetireCardAsync(RuntimeSchemaDatabase database)
    {
        await database.ChangeAsync("page", page =>
        {
            Field(page, "sections")["blocks"] = new JsonArray("strip");
            Field(page, "body").Remove("blocks");
        });
        (await database.ChangeAsync("card", card => card["retired"] = true)).Changes.ShouldHaveSingleItem().Entries.ShouldBe(1);
    }

    private static async Task<Guid> WithCardAsync(RuntimeSchemaDatabase database, string card) =>
        ServiceDatabase.IdOf(await database.CreateAsync("page", $$"""{ "title": "A", "sections": {{Card(card)}} }"""));

    private static Task<ContentDocument> PatchCardAsync(RuntimeSchemaDatabase database, Guid id, string card) =>
        database.PatchAsync("page", id, $$"""{ "sections": {{Card(card)}} }""");

    private static string Card(string values)
    {
        var card = JsonNode.Parse(values)!.AsObject();
        card["type"] = "card";
        card["id"] = "p1";
        return new JsonArray(card).ToJsonString();
    }

    private static List<JsonObject> Cards(ContentDocument? entry) => [.. JsonNode.Parse(EntryJson.ToNode(entry!["sections"])!.ToJsonString())!.AsArray().Select(block => block!.AsObject())];

    private static string WithField(string name) => $$"""{ "collections": [{ "name": "page", "localized": true, "fields": [{ "name": "{{name}}", "type": "text" }] }] }""";
}
