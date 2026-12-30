using System.Text.Json.Nodes;
using FluentCMS.Core.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Providers;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.RuntimeSchemaDatabase;

namespace FluentCMS.Data.Tests.Content;

// Plan and apply of the types defined at run time: the rules of section 7 of decision record 0017.
public class RuntimeSchemaRulesTests
{
    [Fact]
    public async Task AFirstChangeGivesIdsAndIsInForceAtOnce()
    {
        using var database = new RuntimeSchemaDatabase();
        (await database.ReadAsync()).Version.ShouldBe(0);
        (await database.ReadAsync()).UpdatedAt.ShouldBeNull();
        var accessor = database.Database.Database.Services.GetRequiredService<ISchemaAccessor>();
        var heard = 0;
        using var listener = accessor.OnChange(_ => heard++);

        var plan = await database.PlanAsync(Page);
        var result = await database.ApplyAsync(Page, 0);

        plan.Version.ShouldBe(0);
        plan.Problems.ShouldBeEmpty();
        plan.Changes.Select(change => (change.Kind, change.Type, change.TypeId)).ShouldContain((RuntimeSchemaChangeKind.TypeAdded, "page", null));
        accessor.Version.ShouldBe(2);
        heard.ShouldBe(1);
        result.State.Version.ShouldBe(1);
        result.State.UpdatedAt.ShouldNotBeNull();
        result.Changes.Count.ShouldBe(4);
        result.Changes.ShouldAllBe(change => SchemaIds.IsValid(change.TypeId));
        (await database.ReadAsync()).ShouldBe(result.State);
        accessor.Current.FindContentType("page")!.Fields.ShouldAllBe(field => SchemaIds.IsValid(field.Id));
        accessor.Current.FindContentType("article").ShouldNotBeNull();

        var row = database.Database.Read(context => context.Set<SchemaHistoryRow>().AsNoTracking().Single(row => row.Source != null));
        row.Snapshot.ShouldBe(result.State.Definitions);
        row.Hash.ShouldBe(SchemaSnapshot.HashOf(row.Snapshot));
        (await database.Database.Database.Services.GetRequiredService<MigrationRunner>().GetAppliedSnapshotAsync(Token)).ShouldBeNull();
    }

    [Fact]
    public async Task TheScopeThatAppliesWorksOnTheNewModelAndAnotherKeepsItsOwn()
    {
        using var database = new RuntimeSchemaDatabase();
        using var other = database.Database.Database.NewScope();
        var pinned = other.ServiceProvider.GetRequiredService<SchemaModel>();

        await database.AsSystemAsync<object?>(async services =>
        {
            await services.GetRequiredService<IRuntimeSchema>().ApplyAsync(Page, 0, Token);
            services.GetRequiredService<SchemaModel>().FindContentType("page").ShouldNotBeNull();
            await services.GetRequiredService<FluentCMS.Content.IContentService>().CreateAsync("page", new FluentCMS.Content.ContentDocument { ["title"] = "A" }, Token);
            return null;
        });

        other.ServiceProvider.GetRequiredService<SchemaModel>().ShouldBeSameAs(pinned);
    }

    [Fact]
    public async Task AVersionThatMovedIsRefusedWithWhatIsInForce()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page, 0);

        var refused = await Should.ThrowAsync<RuntimeSchemaException>(() => database.ApplyAsync(Page, 0));

        refused.Problems.ShouldHaveSingleItem().Code.ShouldBe(SchemaErrorCodes.DefinitionsMoved);
        refused.Current.ShouldBe(await database.ReadAsync());
    }

    [Fact]
    public async Task AChangeWaitsForTheLockAndIsRefusedWhenItStaysTaken()
    {
        using var database = new RuntimeSchemaDatabase();
        await using (await database.Database.Database.Services.GetRequiredService<IDistributedLock>().TryAcquireAsync(MigrationRunner.SchemaSyncLock, TimeSpan.FromSeconds(5), Token))
        {
            await RefusedAsync(() => database.ApplyAsync(Page, 0), SchemaErrorCodes.DefinitionsBusy);
        }

        (await database.ApplyAsync(Page, 0)).State.Version.ShouldBe(1);
    }

    [Fact]
    public async Task WhatAChangeLeavesOutStays()
    {
        using var database = new RuntimeSchemaDatabase();
        var before = (await database.ApplyAsync(Page)).State;

        (await database.ApplyAsync(before.Definitions)).State.ShouldBe(before);
        var result = await database.ApplyAsync("""{ "blocks": [{ "name": "strip", "fields": [{ "name": "color", "type": "text" }] }] }""");

        result.State.Version.ShouldBe(before.Version + 1);
        result.Changes.ShouldHaveSingleItem().Field.ShouldBe("color");
        database.InForce.FindBlock("strip")!.Fields.Select(field => field.Name).ShouldBe(["text", "color"], ignoreOrder: true);
        database.InForce.FindContentType("page").ShouldNotBeNull();
    }

    [Fact]
    public async Task FreeChangesAreAppliedToATypeWithEntries()
    {
        using var database = await WithEntryAsync();

        var result = await database.ChangeAsync("page", page =>
        {
            page["displayName"] = "Pages";
            page["maxVersions"] = 5;
            var code = Field(page, "code");
            code["display"] = new JsonObject { ["label"] = "Code" };
            code["defaultValue"] = "x";
            code["indexed"] = true;
            Field(page, "kind")["options"] = new JsonArray("a", "b", "c");
            page["fields"]!.AsArray().Add(new JsonObject { ["name"] = "added", ["type"] = "integer" });
        });

        result.Changes.Select(change => (change.Kind, change.Field, change.Property, change.Effect)).ShouldBe(
            [
                (RuntimeSchemaChangeKind.TypeChanged, null, "displayName", RuntimeSchemaEffect.None),
                (RuntimeSchemaChangeKind.TypeChanged, null, "maxVersions", RuntimeSchemaEffect.KeptShorter),
                (RuntimeSchemaChangeKind.FieldChanged, "code", "display", RuntimeSchemaEffect.None),
                (RuntimeSchemaChangeKind.FieldChanged, "code", "defaultValue", RuntimeSchemaEffect.None),
                (RuntimeSchemaChangeKind.FieldChanged, "code", "indexed", RuntimeSchemaEffect.None),
                (RuntimeSchemaChangeKind.FieldChanged, "kind", "options", RuntimeSchemaEffect.None),
                (RuntimeSchemaChangeKind.FieldAdded, "added", null, RuntimeSchemaEffect.None),
            ],
            ignoreOrder: true);
    }

    [Fact]
    public async Task TightenedRulesAreAppliedWithTheCountOfWhatBreaksThem()
    {
        using var database = await WithEntryAsync();
        var definitions = await database.ChangedAsync("page", page =>
        {
            Field(page, "code")["required"] = true;
            Field(page, "title")["required"] = true;
            Field(page, "author")["required"] = true;
            Field(page, "title")["maxLength"] = 3;
            Field(page, "kind")["options"] = new JsonArray("b");
            Field(page, "sections")["blocks"] = new JsonArray("strip");
            Field(page, "body")["blocks"] = new JsonArray("strip");
            page["fields"]!.AsArray().Add(new JsonObject { ["name"] = "must", ["type"] = "text", ["required"] = true });
        });

        var plan = await database.PlanAsync(definitions);

        plan.Problems.ShouldBeEmpty();
        plan.Changes.ShouldAllBe(change => change.Effect == RuntimeSchemaEffect.AtNextSave);
        plan.Changes.Select(change => (change.Field, change.Property, change.Entries)).ShouldBe(
            [("code", "required", 1L), ("title", "required", 0L), ("author", "required", 2L), ("title", "maxLength", null), ("kind", "options", 1L), ("sections", "blocks", 1L), ("body", "blocks", 1L), ("must", null, 2L)],
            ignoreOrder: true);
        (await database.ReadAsync()).Version.ShouldBe(plan.Version);
        (await database.ApplyAsync(definitions, plan.Version)).Changes.Count.ShouldBe(8);
    }

    [Fact]
    public async Task ARequiredFieldOfABlockCountsTheEntriesThatHoldOneWithoutAValue()
    {
        using var database = await WithEntryAsync();

        var plan = await database.PlanAsync(await database.ChangedAsync("card", card => Field(card, "source")["required"] = true));
        var other = await database.PlanAsync(await database.ChangedAsync("card", card => Field(card, "heading")["required"] = true));

        plan.Changes.ShouldHaveSingleItem().Entries.ShouldBe(1);
        other.Changes.ShouldHaveSingleItem().Entries.ShouldBe(0);
    }

    [Fact]
    public async Task ARenameKeepsTheValueAndTheFormerName()
    {
        using var database = await WithEntryAsync();
        var id = database.IdOf("page", "code");

        var result = await database.ChangeAsync("page", page => Field(page, "code")["name"] = "number");

        var change = result.Changes.ShouldHaveSingleItem();
        (change.Kind, change.Field, change.FormerName, change.FieldId).ShouldBe((RuntimeSchemaChangeKind.FieldRenamed, "number", "code", id));
        database.InForce.FindContentType("page")!.FindField("number")!.FormerNames.ShouldBe(["code"]);
        var entry = (await database.ContentAsync(content => content.QueryAsync("page", new FluentCMS.Content.ContentQuery { Status = FluentCMS.Content.QueryStatus.Draft }, Token))).Items;
        entry.ShouldContain(item => (string?)item["number"] == "c1");

        await database.ApplyAsync("""{ "collections": [{ "name": "page", "localized": true, "fields": [{ "name": "ref", "type": "text", "formerNames": ["number"] }] }] }""");
        database.IdOf("page", "ref").ShouldBe(id);
        database.InForce.FindContentType("page")!.FindField("ref")!.FormerNames.ShouldBe(["code", "number"]);
    }

    public static TheoryData<string, string> Fixed => new()
    {
        { "code", """{ "type": "integer" }""" },
        { "code", """{ "multiple": true, "type": "select", "options": ["c1"] }""" },
        { "title", """{ "localizable": false }""" },
        { "author", """{ "target": "tag" }""" },
        { "extra", """{ "component": "seo" }""" },
        { "items", """{ "multiple": false }""" },
    };

    [Theory]
    [MemberData(nameof(Fixed))]
    public async Task WhatAnEntryIsStoredByIsFixedOnceThereIsOne(string field, string change)
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        void Change(JsonObject page)
        {
            foreach (var (key, value) in JsonNode.Parse(change)!.AsObject())
            {
                Field(page, field)[key] = value?.DeepClone();
            }
        }

        var definitions = await database.ChangedAsync("page", Change);
        (await database.PlanAsync(definitions)).Problems.ShouldBeEmpty();
        var id = ServiceDatabase.IdOf(await database.CreateAsync("page", """{ "title": "A" }"""));
        await database.ContentAsync<object?>(async content =>
        {
            await content.DeleteAsync("page", id, Token);
            return null;
        });

        var problem = await RefusedAsync(() => database.ApplyAsync(definitions), SchemaErrorCodes.FixedByEntries);

        (problem.Type, problem.Field, problem.Entries).ShouldBe(("page", field, 1L));
        (await database.PlanAsync(definitions)).Problems.ShouldContain(problem);
    }

    [Fact]
    public async Task TheNameTheScopeAndTheLocalesOfATypeAreFixedOnceItHasAnEntry()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        await database.ChangeAsync("page", page => page["name"] = "sheet");
        database.InForce.FindContentType("page").ShouldBeNull();
        await database.CreateAsync("sheet", """{ "title": "A" }""");

        foreach (var change in new Action<JsonObject>[] { type => type["name"] = "page", type => type["scope"] = "global", type => type["localized"] = false })
        {
            await RefusedAsync(() => database.ChangeAsync("sheet", change), SchemaErrorCodes.FixedByEntries);
        }

        await RefusedAsync(() => database.ChangeAsync("card", card => card["name"] = "tile"), SchemaErrorCodes.FixedByEntries);
        var problem = await RefusedAsync(() => database.ChangeAsync("details", details => Field(details, "label")["type"] = "integer"), SchemaErrorCodes.FixedByEntries);
        problem.Entries.ShouldBe(1);
        await database.ChangeAsync("details", details => Field(details, "label")["display"] = new JsonObject { ["label"] = "Name" });
    }

    [Fact]
    public async Task AFieldIsMadeUniqueOnlyWhenNoTwoEntriesShareAValue()
    {
        using var database = await WithEntryAsync();
        var definitions = await database.ChangedAsync("page", page => Field(page, "code")["unique"] = true);
        (await database.PlanAsync(definitions)).Problems.ShouldBeEmpty();
        await database.CreateAsync("page", """{ "title": "C", "code": "c1" }""");

        var problem = await RefusedAsync(() => database.ApplyAsync(definitions), SchemaErrorCodes.UniqueBroken);

        problem.Entries.ShouldBe(2);
    }

    [Fact]
    public async Task ATypeOrFieldIsNotReplacedByAnotherOfItsName()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);

        await RefusedAsync(() => database.ChangeAsync("page", page => page["id"] = "zzzzzzz1"), SchemaErrorCodes.InvalidId);
        await RefusedAsync(() => database.ChangeAsync("page", page => Field(page, "code")["id"] = "zzzzzzz1"), SchemaErrorCodes.InvalidId);
    }

    [Fact]
    public async Task ARuleOfTheSchemaOrOfWhatCoreBuildsRefusesAChangeWithItsCode()
    {
        using var database = new RuntimeSchemaDatabase();
        await RefusedAsync(() => database.ApplyAsync("{"), SchemaErrorCodes.InvalidSchemaFile);
        await RefusedAsync(() => database.ApplyAsync("""{ "collections": [{ "name": "article", "fields": [{ "name": "title", "type": "text" }] }] }"""), SchemaErrorCodes.NameOfHostType);
        database.Database.Database.Services.GetRequiredService<PluginDeliveryNames>().Add("search", "search");
        await RefusedAsync(() => database.ApplyAsync("""{ "collections": [{ "name": "search", "fields": [{ "name": "title", "type": "text" }] }] }"""), SchemaErrorCodes.NameOfPluginRoute);

        // Its table would be that of core's own cms_job, and it has none.
        await database.ApplyAsync("""{ "collections": [{ "name": "job", "fields": [{ "name": "title", "type": "text" }] }] }""");
        (await database.ReadAsync()).Version.ShouldBe(1);
    }

    private static async Task<RuntimeSchemaDatabase> WithEntryAsync()
    {
        var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        await database.CreateAsync("page", """
            {
              "title": "Title", "code": "c1", "kind": "a",
              "sections": [{ "type": "card", "id": "p1", "heading": "H" }],
              "body": { "type": "doc", "content": [{ "type": "inlineBlock", "attrs": { "blockType": "card", "id": "i1", "data": { "heading": "I", "source": "S" } } }] }
            }
            """);
        await database.CreateAsync("page", """{ "title": "B" }""");
        return database;
    }
}
