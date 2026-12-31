using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Hooks;
using FluentCMS.Jobs;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

        (await database.CountedAsync("page", page => Field(page, "number")["retired"] = true)).ShouldBe(1);
        var retired = await database.RetireFieldAsync("page", "number");

        var change = retired.Changes.ShouldHaveSingleItem();
        (change.Kind, change.Effect, change.Entries).ShouldBe((RuntimeSchemaChangeKind.FieldRetired, RuntimeSchemaEffect.Hidden, null));
        (await database.DraftAsync("page", id))!.ContainsKey("number").ShouldBeFalse();
        await RefusedAsync(() => database.ApplyAsync(WithField("number")), SchemaErrorCodes.NameOfRetired);
        (await Should.ThrowAsync<RuntimeSchemaException>(() => database.ApplyAsync(WithField("code")))).Problems.ShouldHaveSingleItem().Code.ShouldBe(SchemaErrorCodes.NameOfRetired);
        (await Should.ThrowAsync<RuntimeSchemaException>(() => database.ChangeAsync("page", page => Field(page, "kind")["name"] = "code"))).Problems.ShouldHaveSingleItem().Code.ShouldBe(SchemaErrorCodes.NameOfRetired);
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
        (await LeftAsync(database, source), await LeftAsync(database, note)).ShouldBe((2, 1));
        await database.RunJobsAsync();
        (await LeftAsync(database, source), await LeftAsync(database, note)).ShouldBe((0, 0));
        await RefusedAsync(() => LeftAsync(database, "zzzzzzz1"), SchemaErrorCodes.UnknownId);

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
        (await database.CountedAsync("card", card => Field(card, "source")["retired"] = true)).ShouldBe(1);
        await database.RetireFieldAsync("card", "source");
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
        (await database.CountedAsync("card", card => Field(card, "writer")["retired"] = true)).ShouldBe(1);
        await database.RetireFieldAsync("card", "writer");

        await database.PurgeFieldAsync(direct);
        await database.PurgeFieldAsync(nested);
        (await LeftAsync(database, direct), await LeftAsync(database, nested)).ShouldBe((1, 1));
        await database.RunJobsAsync();

        (await LeftAsync(database, direct), await LeftAsync(database, nested)).ShouldBe((0, 0));
        database.Database.Read(context => context.References.Count(reference => reference.SourceDocumentId == id)).ShouldBe(0);
    }

    [Fact]
    public async Task ADeletedComponentThatHeldOnlyARelationIsCountedUntilItIsGone()
    {
        using var database = await StartAsync();
        await database.ApplyAsync("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }, { "name": "host", "type": "component", "component": "person" }] }], "components": [{ "name": "person", "fields": [{ "name": "who", "type": "relation", "target": "author" }] }] }""");
        var author = ServiceDatabase.IdOf(await database.CreateAsync("author", """{ "name": "Ann" }"""));
        await database.CreateAsync("event", $$"""{ "title": "A", "host": { "who": "{{author}}" } }""");
        var host = database.IdOf("event", "host");
        await database.RetireFieldAsync("event", "host");
        await database.PurgeFieldAsync(host);

        (await LeftAsync(database, host)).ShouldBe(1);
        await database.RunJobsAsync();
        (await LeftAsync(database, host)).ShouldBe(0);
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

        (await database.CountedAsync("page", one => one["retired"] = true)).ShouldBe(2);
        await database.ChangeAsync("page", one => one["retired"] = true);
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

    public static TheoryData<string, string> Referring => new()
    {
        { "book", "author" },
        { "book", "cover" },
        { "facts", "editor" },
        { "facts", "logo" },
    };

    // The references of such a field are its value: nothing of it is in the data.
    [Theory]
    [MemberData(nameof(Referring))]
    public async Task ADiscardGivesTheDraftThePublishedReferencesOfARetiredField(string owner, string field)
    {
        using var database = await WithBookAsync();
        var (published, draft) = (await AuthorAsync(database), await AuthorAsync(database));
        var cleared = ServiceDatabase.IdOf(await database.CreateAsync("book", Book(owner, field, published)));
        var changed = ServiceDatabase.IdOf(await database.CreateAsync("book", Book(owner, field, published)));
        await database.PublishAsync("book", cleared);
        await database.PublishAsync("book", changed);
        await database.PatchAsync("book", cleared, Book(owner, field, null));
        await database.PatchAsync("book", changed, Book(owner, field, draft));
        await database.RetireFieldAsync(owner, field);

        foreach (var id in new[] { cleared, changed })
        {
            await database.ContentAsync(content => content.DiscardDraftAsync("book", id, cancellationToken: Token));
            var version = database.Document(id).DraftVersion;
            await database.ContentAsync(content => content.DiscardDraftAsync("book", id, cancellationToken: Token));
            database.Document(id).DraftVersion.ShouldBe(version);
            await database.PatchAsync("book", id, """{ "title": "B" }""");
            await database.PublishAsync("book", id);
        }

        await database.RetireFieldAsync(owner, field, retired: false);
        await database.RunJobsAsync();
        foreach (var id in new[] { cleared, changed })
        {
            TargetsOf(database, id).ShouldBe([(ContentState.Published, published), (ContentState.Draft, published)], ignoreOrder: true);
        }
    }

    [Theory]
    [MemberData(nameof(Referring))]
    public async Task ARestoreAPublishAndAnUnpublishKeepTheReferencesOfARetiredField(string owner, string field)
    {
        using var database = await WithBookAsync();
        var (published, draft) = (await AuthorAsync(database), await AuthorAsync(database));
        var id = ServiceDatabase.IdOf(await database.CreateAsync("book", Book(owner, field, published)));
        await database.PublishAsync("book", id);
        await database.PatchAsync("book", id, Book(owner, field, draft));
        await database.RetireFieldAsync(owner, field);

        await database.ContentAsync(content => content.RestoreVersionAsync("book", id, 1, cancellationToken: Token));
        TargetsOf(database, id).ShouldBe([(ContentState.Published, published), (ContentState.Draft, draft)], ignoreOrder: true);
        await database.PublishAsync("book", id);
        TargetsOf(database, id).ShouldBe([(ContentState.Published, draft), (ContentState.Draft, draft)], ignoreOrder: true);
        await database.ContentAsync(content => content.UnpublishAsync("book", id, cancellationToken: Token));
        TargetsOf(database, id).ShouldBe([(ContentState.Draft, draft)]);
        await database.ContentAsync(content => content.UpdateAsync("book", id, new ContentDocument { ["title"] = "F" }, 0, Token), "fr");
        TargetsOf(database, id).ShouldBe([(ContentState.Draft, draft)]);
    }

    [Fact]
    public async Task ANewInlineBlockOfARetiredTypeIsRefusedAndAStoredOneComesBackWithItsVersion()
    {
        using var database = await StartAsync();
        var id = ServiceDatabase.IdOf(await database.CreateAsync("page", $$"""{ "title": "A", "body": {{Inline}} }"""));
        var other = ServiceDatabase.IdOf(await database.CreateAsync("page", """{ "title": "B" }"""));
        await RetireCardAsync(database);
        var shown = ((RichText)(await database.DraftAsync("page", id))!["body"]!).Json;

        foreach (var body in new[] { shown, shown.Replace("\"i1\"", "\"i2\"", StringComparison.Ordinal) })
        {
            var refused = await Should.ThrowAsync<ValidationException>(() => database.PatchAsync("page", other, $$"""{ "body": {{body}} }"""));
            refused.Errors.ShouldHaveSingleItem().Path.ShouldBe("body.content[1].attrs.blockType");
        }

        await Should.ThrowAsync<ValidationException>(() => database.CreateAsync("article", $$"""{ "title": "C", "body": {{shown}} }"""));
        await database.PublishAsync("page", id);
        await database.PatchAsync("page", id, """{ "body": null }""");
        database.Data(id, locale: "en").ShouldNotContain("Deep");
        await database.ContentAsync(content => content.RestoreVersionAsync("page", id, 1, cancellationToken: Token));
        database.Data(id, locale: "en").ShouldContain("Deep");
        await database.PatchAsync("page", id, """{ "body": null }""");
        await database.ContentAsync(content => content.DiscardDraftAsync("page", id, cancellationToken: Token));
        database.Data(id, locale: "en").ShouldContain("Deep");
    }

    [Fact]
    public async Task AVersionFromBeforeARenameThatChangedOnlyTheCaseKeepsTheValue()
    {
        using var database = await StartAsync();
        var id = await WithCardAsync(database, """{ "heading": "1", "source": "First" }""");
        await database.PatchAsync("page", id, """{ "code": "c1" }""");
        await database.PatchAsync("page", id, """{ "code": "c2", "sections": [] }""");
        await database.ChangeAsync("page", page => Field(page, "code")["name"] = "cODE");
        await database.ChangeAsync("card", card => Field(card, "source")["name"] = "sOURCE");

        await database.ContentAsync(content => content.RestoreVersionAsync("page", id, 2, cancellationToken: Token));

        var back = await database.DraftAsync("page", id);
        back!["cODE"].ShouldBe("c1");
        Cards(back).ShouldHaveSingleItem()["sOURCE"]!.GetValue<string>().ShouldBe("First");
    }

    [Fact]
    public async Task AJobThatRunsOutOfTimeHandsTheRestToTheNext()
    {
        using var database = new RuntimeSchemaDatabase(pass: TimeSpan.Zero);
        await database.ApplyAsync(Page);
        List<Guid> ids = [];
        for (var index = 0; index < 3; index++)
        {
            ids.Add(await WithCardAsync(database, """{ "heading": "1", "source": "First" }"""));
        }

        var source = database.IdOf("card", "source");
        await database.RetireFieldAsync("card", "source");
        await database.PurgeFieldAsync(source);
        await database.RunJobsAsync();

        ids.ShouldAllBe(id => !database.AllData(id).Contains("First", StringComparison.Ordinal));
        await database.RetireFieldAsync("card", "writer");
        await database.RetireFieldAsync("card", "writer", retired: false);
        (await database.RunJobsAsync()).ShouldBeGreaterThan(ids.Count);

        var card = database.IdOf("card");
        await database.ChangeAsync("page", page =>
        {
            Field(page, "sections")["blocks"] = new JsonArray("strip");
            Field(page, "body").Remove("blocks");
        });
        await database.ChangeAsync("card", one => one["retired"] = true);
        await database.PurgeTypeAsync(card);
        await database.RunJobsAsync();
        ids.ShouldAllBe(id => !database.AllData(id).Contains("heading", StringComparison.Ordinal));
        database.InForce.RetiredTypes.ShouldBeEmpty();
        await database.ChangeAsync("page", page => page["retired"] = true);
        await database.PurgeTypeAsync(database.IdOf("page"));
        await database.RunJobsAsync();
        database.Database.Read(context => context.Documents.IgnoreQueryFilters().Count()).ShouldBe(0);
        database.InForce.RetiredTypes.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEntryThatCannotBeDeletedHoldsUpNoOtherAndTheDeletionCanBeStartedAgain()
    {
        var held = new HeldEntry();
        using var database = new RuntimeSchemaDatabase(builder => builder.Services.AddSingleton<IBeforeDeleteHook<ContentDocument>>(held));
        await database.ApplyAsync(Page);
        List<Guid> ids = [];
        for (var index = 0; index < 3; index++)
        {
            ids.Add(await WithCardAsync(database, """{ "heading": "1" }"""));
        }

        held.Id = ids.Min();
        var page = database.IdOf("page");
        await database.ChangeAsync("page", one => one["retired"] = true);
        (await database.CountsAsync()).ShouldBe(new Dictionary<string, long> { [page] = 3 });
        var job = (await database.PurgeTypeAsync(page)).JobId.ShouldNotBeNull();
        (await database.PurgeTypeAsync(page)).JobId.ShouldBe(job);
        database.Waiting().ShouldHaveSingleItem().Id.ShouldBe(job);
        (await database.PurgesAsync()).ShouldBe([new RuntimeSchemaPurge(page, null, job, RuntimeSchemaPurgeStatus.Waiting)]);

        await Should.ThrowAsync<JobInvocationException>(database.RunJobsAsync);

        database.Database.Read(context => context.Documents.IgnoreQueryFilters().Select(document => document.DocumentId).ToList()).ShouldBe([held.Id.Value]);
        held.Id = null;
        var version = (await database.ReadAsync()).Version;
        var again = await database.PurgeTypeAsync(page);
        again.State.Version.ShouldBe(version);
        again.JobId.ShouldBe(database.Waiting().ShouldHaveSingleItem().Id);
        await database.RunJobsAsync();
        database.InForce.RetiredTypes.ShouldBeEmpty();
    }

    [Fact]
    public async Task ADeletionInPartsThatAHookHoldsUpFailsAndIsRetriedFromTheFirstEntry()
    {
        var held = new HeldEntry();
        using var database = new RuntimeSchemaDatabase(builder => builder.Services.AddSingleton<IBeforeDeleteHook<ContentDocument>>(held), TimeSpan.Zero);
        await database.ApplyAsync(Page);
        List<Guid> ids = [];
        for (var index = 0; index < 3; index++)
        {
            ids.Add(await WithCardAsync(database, """{ "heading": "1" }"""));
        }

        held.Id = ids.Min();
        var page = database.IdOf("page");
        await database.ChangeAsync("page", one => one["retired"] = true);
        await database.PurgeTypeAsync(page);

        var failed = (await database.RunThroughRunnerAsync()).ShouldHaveSingleItem();

        failed.LastError!.ShouldContain("1 entries of the type 'page'");
        (await database.PurgesAsync()).ShouldBe([new RuntimeSchemaPurge(page, null, failed.Id, RuntimeSchemaPurgeStatus.Failed) { Error = failed.LastError }]);
        database.Database.Read(context => context.Documents.IgnoreQueryFilters().Select(document => document.DocumentId).Distinct().ToList()).ShouldBe([held.Id.Value]);
        database.InForce.RetiredTypes.ShouldHaveSingleItem();

        held.Id = null;
        (await database.Database.Database.Services.GetRequiredService<IJobDeadLetters>().RetryAsync(failed.Id, Token)).ShouldBeTrue();
        (await database.PurgesAsync()).ShouldHaveSingleItem().Status.ShouldBe(RuntimeSchemaPurgeStatus.Waiting);
        (await database.RunThroughRunnerAsync()).ShouldBeEmpty();
        (await database.PurgesAsync()).ShouldAllBe(purge => purge.Status == RuntimeSchemaPurgeStatus.Done && purge.Error == null);
        database.Database.Read(context => context.Documents.IgnoreQueryFilters().Count()).ShouldBe(0);
        database.InForce.RetiredTypes.ShouldBeEmpty();
    }

    [Fact]
    public async Task AHookLeftRunningHoldsUpOnlyItsOwnEntry()
    {
        var held = new HeldEntry { Hangs = true };
        using var database = new RuntimeSchemaDatabase(builder => builder.Services.AddSingleton<IBeforeDeleteHook<ContentDocument>>(held));
        database.Database.Database.Services.GetRequiredService<ContentWriteOptions>().HookTimeout = TimeSpan.FromSeconds(2);
        await database.ApplyAsync(Page);
        List<Guid> ids = [];
        for (var index = 0; index < 3; index++)
        {
            ids.Add(await WithCardAsync(database, """{ "heading": "1" }"""));
        }

        held.Id = ids.Min();
        await database.ChangeAsync("page", one => one["retired"] = true);
        await database.PurgeTypeAsync(database.IdOf("page"));

        await Should.ThrowAsync<JobInvocationException>(database.RunJobsAsync);

        database.Database.Read(context => context.Documents.IgnoreQueryFilters().Select(document => document.DocumentId).Distinct().ToList()).ShouldBe([held.Id.Value]);
    }

    [Fact]
    public async Task ADeletionWaitsUntilEveryInstanceHasFollowedAndIsStartedAgainWhenItsJobIsLost()
    {
        using var database = await StartAsync();
        var id = await WithCardAsync(database, """{ "heading": "1", "source": "First" }""");
        var source = database.IdOf("card", "source");
        await database.RetireFieldAsync("card", "source");
        var before = DateTimeOffset.UtcNow;
        var queued = await database.PurgeFieldAsync(source);

        var job = database.Waiting().ShouldHaveSingleItem();
        job.Id.ShouldBe(queued.JobId.ShouldNotBeNull());
        job.RunAt.ShouldBeGreaterThan(before.AddSeconds(59));
        (await database.PurgeFieldAsync(source)).ShouldBe(queued);
        database.Waiting().Count.ShouldBe(1);
        (await database.PurgesAsync()).ShouldBe([new RuntimeSchemaPurge(database.IdOf("card"), source, job.Id, RuntimeSchemaPurgeStatus.Waiting)]);
        database.LoseJob(job.Id);
        await database.PurgeFieldAsync(source);
        await database.RunJobsAsync();

        database.AllData(id).ShouldNotContain("First");
    }

    // A deletion may have several jobs: the one that runs or waits counts, else the one that ended last.
    [Fact]
    public async Task TheDeletionsOfATypeAndOfAFieldAreListedAsTheirJobsStand()
    {
        using var database = await StartAsync();
        await database.ApplyAsync("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }] }""");
        var (card, source, type) = (database.IdOf("card"), database.IdOf("card", "source"), database.IdOf("event"));
        await database.RetireFieldAsync("card", "source");
        await database.ChangeAsync("event", one => one["retired"] = true);
        var ofField = (await database.PurgeFieldAsync(source)).JobId!.Value;
        var ofType = (await database.PurgeTypeAsync(type)).JobId!.Value;
        await ShouldStandAsync(RuntimeSchemaPurgeStatus.Waiting, null);

        Set(JobStatus.Running, null);
        await ShouldStandAsync(RuntimeSchemaPurgeStatus.Running, null);
        (await database.PurgeFieldAsync(source)).JobId.ShouldBe(ofField);
        (await database.PurgeTypeAsync(type)).JobId.ShouldBe(ofType);

        Set(JobStatus.DeadLettered, "Went away.");
        await ShouldStandAsync(RuntimeSchemaPurgeStatus.Failed, "Went away.");

        var (failedField, failedType) = (ofField, ofType);
        ofField = (await database.PurgeFieldAsync(source)).JobId!.Value;
        ofType = (await database.PurgeTypeAsync(type)).JobId!.Value;
        new[] { failedField, failedType }.ShouldNotContain(id => id == ofField || id == ofType);
        await ShouldStandAsync(RuntimeSchemaPurgeStatus.Waiting, null);
        (await database.RunThroughRunnerAsync()).Select(job => job.Id).ShouldBe([failedField, failedType], ignoreOrder: true);
        (await database.PurgesAsync()).Select(purge => (purge.TypeId, purge.FieldId, purge.Status, purge.Error))
            .ShouldBe([(card, source, RuntimeSchemaPurgeStatus.Done, null), (type, null, RuntimeSchemaPurgeStatus.Done, null)], ignoreOrder: true);

        void Set(string status, string? error)
        {
            Guid[] ids = [ofField, ofType];
            database.Database.Read(context => context.Set<Job>().Where(job => ids.Contains(job.Id))
                .ExecuteUpdate(set => set.SetProperty(job => job.Status, status).SetProperty(job => job.LastError, error))).ShouldBe(2);
        }

        async Task ShouldStandAsync(RuntimeSchemaPurgeStatus status, string? error) => (await database.PurgesAsync()).ShouldBe(
            [new RuntimeSchemaPurge(card, source, ofField, status) { Error = error }, new RuntimeSchemaPurge(type, null, ofType, status) { Error = error }],
            ignoreOrder: true);
    }

    [Fact]
    public async Task TheEntriesOfEveryTypeAreCountedOnceOverSitesLocalesAndStates()
    {
        using var database = await StartAsync();
        await database.ApplyAsync("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }] }""");
        var (page, happening) = (database.IdOf("page"), database.IdOf("event"));
        var before = await database.CountsAsync();
        (before[page], before[happening]).ShouldBe((0, 0));
        before.Keys.ShouldNotContain(database.IdOf("card"));

        // On one site a draft, one published in two locales and one in the trash; on the other a draft and a published one.
        await database.CreateAsync("page", """{ "title": "Draft" }""");
        var published = ServiceDatabase.IdOf(await database.CreateAsync("page", """{ "title": "Published" }"""));
        await database.PublishAsync("page", published);
        await database.ContentAsync(content => content.PatchAsync("page", published, new ContentDocument { ["title"] = "Publié" }, 0, Token), "fr");
        await database.PublishAsync("page", published, "fr");
        var trashed = ServiceDatabase.IdOf(await database.CreateAsync("page", """{ "title": "Trashed" }"""));
        await database.ContentAsync<object?>(async content =>
        {
            await content.DeleteAsync("page", trashed, Token);
            return null;
        });
        await OnSiteBAsync("page", publish: false);
        await OnSiteBAsync("page", publish: true);
        await OnSiteBAsync("event", publish: true);

        var counts = await database.CountsAsync();
        (counts[page], counts[happening]).ShouldBe((5, 1));

        // The entries of a retired type are still there.
        await database.ChangeAsync("event", one => one["retired"] = true);
        (await database.CountsAsync())[happening].ShouldBe(1);

        async Task OnSiteBAsync(string type, bool publish) => await database.Database.AsAsync<object?>(
            Principal.System,
            async services =>
            {
                var content = services.GetRequiredService<IContentService>();
                var id = ServiceDatabase.IdOf(await content.CreateAsync(type, new ContentDocument { ["title"] = "B" }, Token));
                if (publish)
                {
                    await content.PublishAsync(type, id, cancellationToken: Token);
                }

                return null;
            },
            site: ServiceDatabase.SiteB,
            origin: Origin.Job);
    }

    [Fact]
    public async Task ARestoredTypeCountsTheTrashThatTheNextPurgeTakes()
    {
        using var database = await StartAsync();
        var id = await WithCardAsync(database, """{ "heading": "1" }""");
        await database.CreateAsync("page", """{ "title": "B" }""");
        await database.ContentAsync<object?>(async content =>
        {
            await content.DeleteAsync("page", id, Token);
            return null;
        });
        var old = DateTimeOffset.UtcNow.AddDays(-400);
        database.Database.Read(context => context.Documents.IgnoreQueryFilters().Where(document => document.DocumentId == id).ExecuteUpdate(set => set.SetProperty(document => document.DeletedAt, old)));
        await database.ChangeAsync("page", page => page["retired"] = true);

        var restore = (await database.PlanAsync(await database.ChangedAsync("page", page => page["retired"] = false))).Changes.ShouldHaveSingleItem();

        (restore.Entries, restore.TrashedPastRetention).ShouldBe((2L, 1L));
    }

    private sealed class HeldEntry : IBeforeDeleteHook<ContentDocument>
    {
        public Guid? Id { get; set; }

        public bool Hangs { get; init; }

        public ValueTask BeforeDeleteAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken) =>
            Id is not { } held || (Guid)context.Entry["id"]! != held ? ValueTask.CompletedTask
            : Hangs ? new ValueTask(new TaskCompletionSource().Task)
            : throw new HookRejectedException("HELD", "It is held.");
    }

    private static async Task<RuntimeSchemaDatabase> WithBookAsync()
    {
        var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync("""
            {
              "collections": [{ "name": "book", "localized": true, "fields": [
                { "name": "title", "type": "text", "localizable": true }, { "name": "author", "type": "relation", "target": "author" }, { "name": "cover", "type": "media" },
                { "name": "facts", "type": "component", "component": "facts" }
              ] }],
              "components": [{ "name": "facts", "fields": [
                { "name": "label", "type": "text" }, { "name": "editor", "type": "relation", "target": "author" }, { "name": "logo", "type": "media" }
              ] }]
            }
            """);
        return database;
    }

    private static async Task<Guid> AuthorAsync(RuntimeSchemaDatabase database) => ServiceDatabase.IdOf(await database.CreateAsync("author", """{ "name": "Ann" }"""));

    private static string Book(string owner, string field, Guid? target)
    {
        JsonObject values = new() { [field] = target?.ToString() };
        if (owner == "facts")
        {
            values["label"] = "L";
            values = new() { ["facts"] = values };
        }

        values["title"] = "A";
        return values.ToJsonString();
    }

    private static List<(short State, Guid Target)> TargetsOf(RuntimeSchemaDatabase database, Guid id) => database.Database.Read(context =>
        context.References.AsNoTracking().Where(reference => reference.SourceDocumentId == id).ToList().Select(reference => (reference.State, reference.TargetId)).ToList());

    private static int Drafts(RuntimeSchemaDatabase database, Guid id) => database.Database.Read(context =>
        context.References.Count(reference => reference.SourceDocumentId == id && reference.State == ContentState.Draft));

    private static async Task<RuntimeSchemaDatabase> StartAsync()
    {
        var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        return database;
    }

    private static Task<long> LeftAsync(RuntimeSchemaDatabase database, string field) =>
        database.AsSystemAsync(services => services.GetRequiredService<IRuntimeSchema>().CountEntriesAsync(field, Token));

    private static async Task RetireCardAsync(RuntimeSchemaDatabase database)
    {
        await database.ChangeAsync("page", page =>
        {
            Field(page, "sections")["blocks"] = new JsonArray("strip");
            Field(page, "body").Remove("blocks");
        });
        (await database.CountedAsync("card", card => card["retired"] = true)).ShouldBe(1);
        await database.ChangeAsync("card", card => card["retired"] = true);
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
