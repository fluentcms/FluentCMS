using System.Text.Json.Nodes;
using FluentCMS.Authorization;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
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
            await services.GetRequiredService<IRuntimeSchema>().ApplyAsync(Page, 0, cancellationToken: Token);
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

        // The card has a reference under the path of the list, and is no strip.
        (await database.CountedAsync("page", page => Field(page, "sections")["blocks"] = new JsonArray("card"))).ShouldBe(0);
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

    [Theory]
    [InlineData("""{ "collections": [{ "name": "", "fields": [{ "name": "title", "type": "text" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "", "type": "text" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "pattern": "" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "author", "type": "relation", "target": "" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "author", "type": "relation", "target": "author", "reverse": "" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "": "x" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "titleField": "", "fields": [{ "name": "title", "type": "text", "formerNames": [""], "id": "" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "extra", "type": "component", "component": "" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "extra", "type": "component", "component": 5 }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "parts", "type": "blocks", "blocks": "card" }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "displayName": "\ud800", "fields": [{ "name": "title", "type": "text" }] }] }""")]
    [InlineData("""{ "collections": [null, { "fields": null }] }""")]
    [InlineData("[]")]
    [InlineData("")]
    public async Task DefinitionsThatSayNothingUsefulAreRefusedWithACode(string definitions)
    {
        using var database = new RuntimeSchemaDatabase();

        (await database.PlanAsync(definitions)).Problems.ShouldNotBeEmpty();
        (await Should.ThrowAsync<RuntimeSchemaException>(() => database.ApplyAsync(definitions))).Problems.ShouldAllBe(problem => problem.Code.StartsWith("FCMS12"));
        (await database.ReadAsync()).Version.ShouldBe(0);
    }

    [Fact]
    public async Task DefinitionsWithHalfOfASurrogatePairAreRefusedWithACode()
    {
        using var database = new RuntimeSchemaDatabase();
        var definitions = WithType("event" + (char)0xD800);

        (await database.PlanAsync(definitions)).Problems.ShouldHaveSingleItem().Code.ShouldBe(SchemaErrorCodes.InvalidSchemaFile);
        await RefusedAsync(() => database.ApplyAsync(definitions), SchemaErrorCodes.InvalidSchemaFile);
    }

    [Fact]
    public async Task StoredDefinitionsThatThisBuildCannotTakeAreRefusedWithACode()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        database.Database.Read(context => context.Set<SchemaSourceRow>().ExecuteUpdate(set => set.SetProperty(
            row => row.Definitions,
            """{ "collections": [{ "name": "article", "id": "abcdefg1", "fields": [{ "name": "title", "type": "text", "id": "abcdefg2" }] }] }""")));

        await RefusedAsync(() => database.PlanAsync(Page), SchemaErrorCodes.DefinitionsNotTaken);
        await RefusedAsync(() => database.ApplyAsync(Page), SchemaErrorCodes.DefinitionsNotTaken);
    }

    [Fact]
    public async Task ATypeBeingDeletedTakesNoChangeAndKeepsItsName()
    {
        using var database = await WithEntryAsync();
        await database.ChangeAsync("page", page => page["retired"] = true);
        await database.PurgeTypeAsync(database.IdOf("page"));
        var state = await database.ReadAsync();

        (await database.PlanAsync(state.Definitions)).Problems.ShouldBeEmpty();
        (await database.ApplyAsync(state.Definitions)).State.ShouldBe(state);
        foreach (var definitions in new[]
        {
            """{ "collections": [{ "name": "page", "fields": [{ "name": "title", "type": "text" }] }] }""",
            """{ "singletons": [{ "name": "page", "fields": [{ "name": "title", "type": "text" }] }] }""",
            await database.ChangedAsync("page", page => page["displayName"] = "Pages"),
            await database.ChangedAsync("page", page => Field(page, "code")["required"] = true),
            await database.ChangedAsync("page", page => page["name"] = "sheet"),
            await database.ChangedAsync("page", page => page["retired"] = false),
        })
        {
            (await database.PlanAsync(definitions)).Problems.ShouldContain(problem => problem.Code == SchemaErrorCodes.BeingDeleted);
            await RefusedAsync(() => database.ApplyAsync(definitions), SchemaErrorCodes.BeingDeleted);
        }
    }

    [Fact]
    public async Task AnEntryThatComesWhileAChangeIsWorkedOutRefusesIt()
    {
        var clock = new Interrupted();
        using var database = new RuntimeSchemaDatabase(builder => builder.Services.AddSingleton<TimeProvider>(clock));
        await database.ApplyAsync(Page);
        var version = (await database.ReadAsync()).Version;

        foreach (var (type, change) in new (string, Action<JsonObject>)[] { ("page", page => Field(page, "code")["type"] = "integer"), ("page", page => page["name"] = "sheet"), ("details", details => details["name"] = "facts") })
        {
            var definitions = await database.ChangedAsync(type, change);
            if (type == "details")
            {
                definitions = definitions.Replace("\"component\":\"details\"", "\"component\":\"facts\"", StringComparison.Ordinal);
            }

            Guid id = default;
            clock.OnNextLook = () => id = ServiceDatabase.IdOf(Task.Run(() => database.CreateAsync("page", """{ "title": "A", "code": "c1" }""")).GetAwaiter().GetResult());
            (await RefusedAsync(() => database.ApplyAsync(definitions, version), SchemaErrorCodes.FixedByEntries)).Entries.ShouldBe(1);
            (await database.ReadAsync()).Version.ShouldBe(version);
            await database.ContentAsync<object?>(async content =>
            {
                await content.DeleteAsync("page", id, Token);
                await content.PurgeAsync("page", id, Token);
                return null;
            });
        }
    }

    [Fact]
    public async Task OfTwoChangesThatRaceOneIsStored()
    {
        var clock = new Interrupted();
        using var database = new RuntimeSchemaDatabase(builder => builder.Services
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton<IDistributedLock, OpenLock>());

        foreach (var made in new[] { 0L, 1L })
        {
            RuntimeSchemaState? first = null;
            clock.OnNextLook = () => first = Task.Run(() => database.ApplyAsync(WithType($"first{made}"), made)).GetAwaiter().GetResult().State;

            var refused = await Should.ThrowAsync<RuntimeSchemaException>(() => database.ApplyAsync(WithType($"second{made}"), made));

            refused.Problems.ShouldHaveSingleItem().Code.ShouldBe(SchemaErrorCodes.DefinitionsMoved);
            refused.Current.ShouldBe(first);
            (await database.ReadAsync()).ShouldBe(first);
            database.InForce.FindContentType($"second{made}").ShouldBeNull();
        }
    }

    // Another instance may still store an entry on the model before the change, whose values must not be read under the new one.
    [Fact]
    public async Task AFieldThatChangesItsFormGetsANewIdSoThatAValueOfTheOldFormIsNotRead()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        using var other = database.Database.Database.NewScope();
        other.ServiceProvider.GetRequiredService<SchemaModel>().FindContentType("page").ShouldNotBeNull();
        var before = database.IdOf("page", "code");

        var changed = (await database.ChangeAsync("page", page => Field(page, "code")["type"] = "integer")).Changes.ShouldHaveSingleItem();

        var after = database.IdOf("page", "code");
        after.ShouldNotBe(before);
        changed.FieldId.ShouldBe(after);
        var id = ServiceDatabase.IdOf(await CreateInAsync(other, "page", """{ "title": "A", "code": "c1" }"""));
        (await database.DraftAsync("page", id))!["code"].ShouldBeNull();
        await database.PatchAsync("page", id, """{ "code": 7 }""");
        (await database.DraftAsync("page", id))!["code"].ShouldBe(7L);
        JsonNode.Parse(database.Data(id))![before]!.GetValue<string>().ShouldBe("c1");
        await RefusedAsync(() => database.ChangeAsync("page", page => page["fields"]!.AsArray().Add(new JsonObject { ["name"] = "old", ["type"] = "text", ["id"] = before })), SchemaErrorCodes.InvalidId);
        await database.PurgeFieldAsync(before);
        await database.RunJobsAsync();
        database.Data(id).ShouldNotContain(before);
        (await database.DraftAsync("page", id))!["code"].ShouldBe(7L);
    }

    [Fact]
    public async Task ANameWithEntriesLeftUnderItGoesOnlyToTheTypeThatHadIt()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        using var other = database.Database.Database.NewScope();
        other.ServiceProvider.GetRequiredService<SchemaModel>().FindContentType("page").ShouldNotBeNull();
        await database.ChangeAsync("page", page => page["name"] = "sheet");
        var id = ServiceDatabase.IdOf(await CreateInAsync(other, "page", """{ "title": "A" }"""));
        await database.ApplyAsync(WithType("event"));

        (await RefusedAsync(() => database.ApplyAsync(WithType("page")), SchemaErrorCodes.NameHasEntries)).Entries.ShouldBe(1);
        await RefusedAsync(() => database.ChangeAsync("event", type => type["name"] = "page"), SchemaErrorCodes.NameHasEntries);
        await database.ChangeAsync("sheet", sheet => sheet["name"] = "page");

        (await database.DraftAsync("page", id))!["title"].ShouldBe("A");
    }

    [Fact]
    public async Task ATypeThatSomethingRetiredNamesIsNotRenamed()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync("""
            {
              "collections": [
                { "name": "writer", "fields": [{ "name": "name", "type": "text" }] },
                { "name": "story", "fields": [{ "name": "title", "type": "text" }, { "name": "by", "type": "relation", "target": "writer" }, { "name": "facts", "type": "component", "component": "facts" }] }
              ],
              "components": [{ "name": "facts", "fields": [{ "name": "label", "type": "text" }] }]
            }
            """);
        await database.RetireFieldAsync("story", "facts");
        await RefusedAsync(() => database.ChangeAsync("facts", facts => facts["name"] = "details"), SchemaErrorCodes.StillNamed);
        await database.ChangeAsync("story", story => story["retired"] = true);

        await RefusedAsync(() => database.ChangeAsync("writer", writer => writer["name"] = "poet"), SchemaErrorCodes.StillNamed);

        await database.ChangeAsync("story", story => story["retired"] = false);
    }

    [Fact]
    public async Task APlanShowsAFormerNameThatIsAdded()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        var definitions = await database.ChangedAsync("page", page => Field(page, "code")["formerNames"] = new JsonArray("number"));

        var change = (await database.PlanAsync(definitions)).Changes.ShouldHaveSingleItem();

        (change.Kind, change.Field, change.Property).ShouldBe((RuntimeSchemaChangeKind.FieldChanged, "code", "formerNames"));
        (await database.ApplyAsync(definitions)).Changes.ShouldHaveSingleItem().ShouldBe(change);
    }

    [Fact]
    public async Task TheKindOfATypeIsFixedOnceItHasAnEntry()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(WithType("event"));
        var singleton = WithType("event").Replace("collections", "singletons", StringComparison.Ordinal);
        (await database.PlanAsync(singleton)).Problems.ShouldBeEmpty();
        await database.CreateAsync("event", """{ "title": "A" }""");

        await RefusedAsync(() => database.ApplyAsync(singleton), SchemaErrorCodes.FixedByEntries);
    }

    [Fact]
    public async Task AUniqueFieldIsHeldPerSiteAndPerLocale()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        var id = ServiceDatabase.IdOf(await database.CreateAsync("page", """{ "title": "A", "code": "c1" }"""));
        await database.Database.AsAsync(
            FluentCMS.Content.Principal.System,
            services => services.GetRequiredService<FluentCMS.Content.IContentService>().CreateAsync("page", new FluentCMS.Content.ContentDocument { ["title"] = "A", ["code"] = "c1" }, Token),
            site: ServiceDatabase.SiteB,
            origin: FluentCMS.Content.Origin.Job);
        await database.CreateAsync("page", """{ "title": "A" }""", "fr");
        var code = await database.ChangedAsync("page", page => Field(page, "code")["unique"] = true);
        var title = await database.ChangedAsync("page", page => Field(page, "title")["unique"] = true);

        (await database.PlanAsync(code)).Problems.ShouldBeEmpty();
        (await database.PlanAsync(title)).Problems.ShouldBeEmpty();
        await database.CreateAsync("page", """{ "title": "A" }""");
        (await RefusedAsync(() => database.ApplyAsync(title), SchemaErrorCodes.UniqueBroken)).Entries.ShouldBe(2);
        await database.ApplyAsync(code);
    }

    [Fact]
    public async Task AModelThatThePermissionCatalogueRefusesIsNotApplied()
    {
        var permissions = new Refusing();
        using var database = new RuntimeSchemaDatabase(builder => builder.Services.AddSingleton<IPermissionProvider>(permissions));
        await database.ApplyAsync(WithType("event"));
        permissions.Name = "content.place.read";
        var history = database.Database.Read(context => context.Set<SchemaHistoryRow>().Count());

        (await database.PlanAsync(WithType("place"))).Problems.ShouldHaveSingleItem().Code.ShouldBe(AuthorizationErrorCodes.ReservedPermission);
        await RefusedAsync(() => database.ApplyAsync(WithType("place")), AuthorizationErrorCodes.ReservedPermission);

        (await database.ReadAsync()).Version.ShouldBe(1);
        database.InForce.FindContentType("place").ShouldBeNull();
        database.Database.Read(context => context.Set<SchemaHistoryRow>().Count()).ShouldBe(history);
    }

    private static List<SchemaType> TypesOf(RuntimeSchemaDatabase database) =>
        [.. database.InForce.ContentTypes.Concat(database.InForce.Components).Concat(database.InForce.Blocks).Concat(database.InForce.RetiredTypes).Where(type => type.Origin == SchemaOrigin.Runtime)];

    // The fields that the stored definitions mark, with a check that what is in force and what a client is told agree.
    private static async Task<List<string>> MarkedAsync(RuntimeSchemaDatabase database)
    {
        const string Mark = "heldLongText";
        var stored = database.Database.Read(context => context.Set<SchemaSourceRow>().AsNoTracking().Single(row => row.Name == RuntimeSchemaKeeper.Source).Definitions);
        List<string> marked =
        [
            .. JsonNode.Parse(stored)!.AsObject().SelectMany(group => group.Value!.AsArray())
                .SelectMany(type => type!["fields"]!.AsArray().Where(field => field![Mark] is { } mark && mark.GetValue<bool>()).Select(field => $"{type["name"]}.{field!["name"]}")),
        ];
        var inForce = TypesOf(database).SelectMany(type => type.Fields.Concat(type.RetiredFields).Select(field => (Name: $"{type.Name}.{field.Name}", Field: field))).ToDictionary(item => item.Name, item => item.Field);
        marked.ShouldAllBe(name => FieldLengths.MayHoldLongText(inForce[name]));
        foreach (var (name, field) in inForce.Where(item => item.Value.FieldType != FieldTypeNames.Blocks && FieldLengths.Max(item.Value) <= 4000 && !marked.Contains(item.Key)))
        {
            FieldLengths.MayHoldLongText(field).ShouldBeFalse(name);
        }

        (await database.ReadAsync()).Definitions.ShouldNotContain(Mark);
        SchemaSnapshot.Of(database.InForce).Json.ShouldNotContain(Mark);
        return marked;
    }

    private static Task<RuntimeSchemaResult> LengthAsync(RuntimeSchemaDatabase database, string type, string field, int? length) => database.ChangeAsync(type, one =>
    {
        Field(one, field).Remove("maxLength");
        if (length is not null)
        {
            Field(one, field)["maxLength"] = length;
        }
    });

    // An entry keeps the text it was saved with, so the maximum length alone does not say how long a text may be.
    [Theory]
    [InlineData("\"type\": \"text\"", null, 100, true)]
    [InlineData("\"type\": \"text\"", null, 4000, true)]
    [InlineData("\"type\": \"longText\"", 4001, 4000, true)]
    [InlineData("\"type\": \"url\"", 5000, null, true)]
    [InlineData("\"type\": \"text\"", null, 4001, false)]
    [InlineData("\"type\": \"text\"", 4000, 100, false)]
    [InlineData("\"type\": \"text\"", 100, null, false)]
    [InlineData("\"type\": \"url\"", null, 100, false)]
    [InlineData("\"type\": \"select\", \"options\": [\"a\"], \"multiple\": true", null, 5, false)]
    [InlineData("\"type\": \"blocks\", \"blocks\": [\"card\"]", null, 5, false)]
    public async Task AFieldThatMayHoldLongerTextsThanItsNewMaximumIsMarked(string type, int? before, int? after, bool isMarked)
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync($$"""
            {
              "collections": [{ "name": "one", "fields": [{ "name": "value", {{type}}{{(before is null ? "" : $", \"maxLength\": {before}")}} }] }],
              "blocks": [{ "name": "card", "fields": [{ "name": "value", "type": "text", "maxLength": 100 }] }]
            }
            """);

        (await MarkedAsync(database)).ShouldBeEmpty();
        await LengthAsync(database, "one", "value", after);

        (await MarkedAsync(database)).ShouldBe(isMarked ? ["one.value"] : []);
    }

    [Fact]
    public async Task TheMarkOfAFieldStaysThroughEveryLaterChange()
    {
        using var database = await WithEntryAsync();
        await LengthAsync(database, "page", "code", 100);
        await LengthAsync(database, "details", "note", 100);
        await LengthAsync(database, "card", "source", 100);
        List<string> marked = ["page.code", "details.note", "card.source"];
        (await MarkedAsync(database)).ShouldBe(marked);

        await LengthAsync(database, "page", "code", 50);
        await LengthAsync(database, "page", "code", null);
        (await MarkedAsync(database)).ShouldBe(marked);
        await LengthAsync(database, "page", "code", 200);
        await database.RetireFieldAsync("page", "code");
        (await MarkedAsync(database)).ShouldBe(marked);
        await database.RetireFieldAsync("page", "code", retired: false);
        await database.ChangeAsync("page", page => page["retired"] = true);
        (await MarkedAsync(database)).ShouldBe(marked);
        await database.ChangeAsync("page", page => page["retired"] = false);
        await database.ApplyAsync("""{ "collections": [{ "name": "page", "localized": true, "fields": [{ "name": "title", "type": "text", "localizable": true, "required": true }] }] }""");

        // As the file of another host names it, by its name and without an id.
        await database.ApplyAsync("""{ "collections": [{ "name": "page", "localized": true, "fields": [{ "name": "code", "type": "text", "maxLength": 300 }] }] }""");
        (await MarkedAsync(database)).ShouldBe(marked);
        await database.ChangeAsync("page", page => Field(page, "code")["name"] = "sku");
        (await MarkedAsync(database)).ShouldBe(["page.sku", "details.note", "card.source"]);

        await database.ChangeAsync("page", page => page["retired"] = true);
        await database.PurgeTypeAsync(database.IdOf("page"));
        var state = await database.ReadAsync();
        (await database.ApplyAsync(state.Definitions)).State.ShouldBe(state);
        (await MarkedAsync(database)).ShouldBe(["page.sku", "details.note", "card.source"]);
    }

    // So does a field whose maximum length was lowered by a build before the mark.
    [Fact]
    public async Task AMaximumLengthThatIsRaisedAndLoweredAgainMarksTheField()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync("""{ "collections": [{ "name": "one", "fields": [{ "name": "value", "type": "text", "maxLength": 100 }] }] }""");
        var before = SchemaSnapshot.Of(database.InForce).Hash;
        (await MarkedAsync(database)).ShouldBeEmpty();

        await LengthAsync(database, "one", "value", null);
        await LengthAsync(database, "one", "value", 100);

        (await MarkedAsync(database)).ShouldBe(["one.value"]);
        SchemaSnapshot.Of(database.InForce).Hash.ShouldBe(before);
    }

    [Fact]
    public async Task AChangeCannotSayThatAFieldIsMarked()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync("""{ "collections": [{ "name": "one", "fields": [{ "name": "short", "type": "text", "maxLength": 100, "heldLongText": true }, { "name": "cut", "type": "text" }] }] }""");
        await LengthAsync(database, "one", "cut", 100);
        (await MarkedAsync(database)).ShouldBe(["one.cut"]);

        var state = await database.ReadAsync();
        var said = await database.ChangedAsync("one", one =>
        {
            Field(one, "short")["heldLongText"] = true;
            Field(one, "cut")["heldLongText"] = false;
            one["fields"]!.AsArray().Add(new JsonObject { ["name"] = "added", ["type"] = "text", ["maxLength"] = 100, ["heldLongText"] = true });
        });
        (await database.PlanAsync(said)).Changes.ShouldHaveSingleItem().Field.ShouldBe("added");
        (await database.ApplyAsync(said)).State.Version.ShouldBe(state.Version + 1);

        (await MarkedAsync(database)).ShouldBe(["one.cut"]);
        var unchanged = (await database.ApplyAsync(said)).State;
        unchanged.Version.ShouldBe(state.Version + 1);
        unchanged.Definitions.ShouldNotContain("heldLongText");
    }

    // No value is stored under the id it gets.
    [Fact]
    public async Task AFieldThatChangesItsFormIsNotMarked()
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync("""{ "collections": [{ "name": "one", "fields": [{ "name": "value", "type": "text" }] }] }""");
        var before = database.IdOf("one", "value");

        await database.ChangeAsync("one", one => (Field(one, "value")["type"], Field(one, "value")["maxLength"]) = ("url", 100));

        database.IdOf("one", "value").ShouldNotBe(before);
        (await MarkedAsync(database)).ShouldBeEmpty();
    }

    private static string WithType(string name) => $$"""{ "collections": [{ "name": "{{name}}", "fields": [{ "name": "title", "type": "text" }] }] }""";

    // A save of a request that is under way since before the change.
    private static async Task<FluentCMS.Content.ContentDocument> CreateInAsync(IServiceScope scope, string type, string json)
    {
        var accessor = scope.ServiceProvider.GetRequiredService<FluentCMS.Content.IOperationContextAccessor>();
        accessor.Current = new FluentCMS.Content.OperationContext(FluentCMS.Content.Principal.System, FluentCMS.Content.Origin.Job, ServiceDatabase.SiteA, "en", "client", "correlation", DateTimeOffset.UtcNow);
        try
        {
            var entry = new FluentCMS.Content.ContentDocument(JsonNode.Parse(json)!.AsObject().ToDictionary(pair => pair.Key, pair => (object?)pair.Value?.DeepClone()));
            return await scope.ServiceProvider.GetRequiredService<FluentCMS.Content.IContentService>().CreateAsync(type, entry, Token);
        }
        finally
        {
            accessor.Current = null;
        }
    }

    // Does something at the moment a change that is worked out looks at the clock, which is before it is stored.
    private sealed class Interrupted : TimeProvider
    {
        public Action? OnNextLook { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            if (OnNextLook is { } action && Environment.StackTrace.Contains("ChangeHeldAsync", StringComparison.Ordinal))
            {
                OnNextLook = null;
                action();
            }

            return base.GetUtcNow();
        }
    }

    private sealed class OpenLock : IDistributedLock
    {
        public Task<IDistributedLockHandle?> TryAcquireAsync(string name, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult<IDistributedLockHandle?>(new Handle(name));

        private sealed record Handle(string Name) : IDistributedLockHandle
        {
            public CancellationToken Lost => CancellationToken.None;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class Refusing : IPermissionProvider
    {
        public string? Name { get; set; }

        public IEnumerable<Permission> GetPermissions() => Name is { } name ? [new Permission(name, "Refused.")] : [];
    }

    private static async Task<RuntimeSchemaDatabase> WithEntryAsync()
    {
        var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(Page);
        var author = ServiceDatabase.IdOf(await database.CreateAsync("author", """{ "name": "Ann" }"""));
        await database.CreateAsync("page", $$"""
            {
              "title": "Title", "code": "c1", "kind": "a",
              "sections": [{ "type": "card", "id": "p1", "heading": "H", "writer": "{{author}}" }],
              "body": { "type": "doc", "content": [{ "type": "inlineBlock", "attrs": { "blockType": "card", "id": "i1", "data": { "heading": "I", "source": "S" } } }] }
            }
            """);
        await database.CreateAsync("page", """{ "title": "B" }""");
        return database;
    }
}
