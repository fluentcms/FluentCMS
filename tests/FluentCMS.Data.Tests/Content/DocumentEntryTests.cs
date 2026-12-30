using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// What the entries of a document type are in the shared tables, beside types of the host (decision record 0017). That they
// behave as those of a table does is for the classes of DocumentStorageTests.
public sealed class DocumentEntryTests : IDisposable
{
    // Retired is one id that is marked retired, wherever it is.
    private static string Definitions(string? retired = null)
    {
        const string Json = """
            {
              "collections": [
                {
                  "name": "event", "id": "tevent01", "localized": true,
                  "fields": [
                    { "name": "title", "type": "text", "id": "ftitle01", "localizable": true, "required": true },
                    { "name": "place", "type": "text", "id": "fplace01" },
                    { "name": "seats", "type": "integer", "id": "fseats01" },
                    { "name": "price", "type": "decimal", "id": "fprice01" },
                    { "name": "open", "type": "boolean", "id": "fopen001" },
                    { "name": "day", "type": "date", "id": "fday0001" },
                    { "name": "starts", "type": "dateTime", "id": "fstart01" },
                    { "name": "body", "type": "richText", "id": "fbody001", "blocks": ["quote"] },
                    { "name": "address", "type": "component", "id": "faddr001", "component": "address" },
                    { "name": "speaker", "type": "component", "id": "fspeak01", "component": "person" },
                    { "name": "guests", "type": "component", "id": "fguest01", "component": "person", "multiple": true },
                    { "name": "parts", "type": "blocks", "id": "fparts01", "blocks": ["quote", "banner"] },
                    { "name": "host", "type": "relation", "id": "fhost001", "target": "author" },
                    { "name": "poster", "type": "media", "id": "fposter1" }
                  ]
                },
                { "name": "venue", "id": "tvenue01", "fields": [
                  { "name": "name", "type": "text", "id": "fvname01" },
                  { "name": "events", "type": "relation", "id": "fvevent1", "target": "event", "multiple": true } ] }
              ],
              "singletons": [ { "name": "notice", "id": "tnotice1", "fields": [ { "name": "text", "type": "text", "id": "fntext01" } ] } ],
              "components": [ { "name": "person", "id": "tperson1", "fields": [
                { "name": "name", "type": "text", "id": "fpname01" },
                { "name": "nick", "type": "text", "id": "fpnick01" },
                { "name": "fee", "type": "decimal", "id": "fpfee001" },
                { "name": "agent", "type": "relation", "id": "fpagent1", "target": "author" } ] } ],
              "blocks": [ { "name": "quote", "id": "tquote01", "fields": [
                { "name": "text", "type": "text", "id": "fqtext01" },
                { "name": "source", "type": "text", "id": "fqsrc001" } ] } ]
            }
            """;
        return retired is null ? Json : Json.Replace($"\"id\": \"{retired}\"", $"\"id\": \"{retired}\", \"retired\": true", StringComparison.Ordinal);
    }

    private static SchemaModel Host { get; } = SampleSchema.NewBuilder()
        .AddComponent("address", component => component.Field("city", "text").Field("photo", "media"))
        .AddBlock("banner", block => block.Field("label", "text"))
        .AddCollection("author", type => type.Field("name", "text"))
        .Build();

    private readonly RoundTrips _trips = new();
    private readonly ServiceDatabase _database;

    public DocumentEntryTests() => _database = new ServiceDatabase(
        cms => cms.Services.ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(_trips)),
        SchemaComposition.Compose(Host, Definitions()));

    public void Dispose() => _database.Dispose();

    private static JsonObject Quote(string id, string text, string source) => new JsonObject { ["type"] = "quote", ["id"] = id, ["text"] = text, ["source"] = source };

    private JsonObject Data(Guid id, short state = ContentState.Draft, string? locale = null) => _database.Read(context =>
        DocumentCodec.Parse((string)context.Rows(locale is null ? StorageNames.Entry : StorageNames.EntryLocale).AsNoTracking().Single(row =>
            EF.Property<Guid>(row, StorageNames.DocumentId) == id
            && EF.Property<short>(row, StorageNames.State) == state
            && (locale == null || EF.Property<string>(row, StorageNames.Locale) == locale))[StorageNames.Data]));

    private static void ShouldHold(JsonNode? actual, string expected) =>
        JsonNode.DeepEquals(actual, JsonNode.Parse(expected)).ShouldBeTrue($"{actual?.ToJsonString()} is not {expected}");

    private Guid Purger() => _database.Database.AddRoleForTest("Purger", ("content.*.read", null), ("content.*.purge", null));

    // The same database as an instance with one field retired reads and writes it.
    private async Task PatchWithoutAsync(string retired, Guid id, ContentDocument patch, int version)
    {
        using var instance = _database.Database.NewInstance(SchemaComposition.Compose(Host, Definitions(retired)));
        await AsAsync(instance, Editor, services => services.GetRequiredService<IContentService>().PatchAsync("event", id, patch, version, Token));
    }

    [Fact]
    public async Task EveryValueIsKeyedByTheIdOfItsFieldInTheFormOfTheRecord()
    {
        var author = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Ann" }, "author"));
        var media = Guid.CreateVersion7();
        var starts = new DateTimeOffset(2027, 3, 4, 7, 30, 15, TimeSpan.FromHours(2)).AddTicks(1234567);

        var id = IdOf(await _database.CreateAsync(Editor, new()
        {
            ["title"] = "Launch",
            ["seats"] = 40,
            ["price"] = 12.5m,
            ["open"] = true,
            ["day"] = new DateOnly(2027, 3, 4),
            ["starts"] = starts,
            ["body"] = """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"inlineBlock","attrs":{"blockType":"quote","id":"q1","data":{"text":"In","source":"Line"}}}]}]}""",
            ["address"] = new JsonObject { ["city"] = "Oslo", ["photo"] = media.ToString() },
            ["speaker"] = new JsonObject { ["name"] = "Bo", ["fee"] = -12.5m, ["agent"] = author.ToString() },
            ["guests"] = new JsonArray(new JsonObject { ["name"] = "Cy", ["fee"] = 12.5m }),
            ["parts"] = new JsonArray(Quote("p1", "One", "Two"), new JsonObject { ["type"] = "banner", ["id"] = "p2", ["label"] = "Hi" }),
            ["host"] = author,
            ["poster"] = media,
        }, "event"));

        var data = Data(id);
        ShouldHold(data["fseats01"], "40");
        ShouldHold(data["fprice01"], "\"252125\"");
        ShouldHold(data["fopen001"], "true");
        ShouldHold(data["fday0001"], "\"2027-03-04\"");
        ShouldHold(data["fstart01"], "\"2027-03-04T05:30:15.1234560Z\"");
        ShouldHold(data["faddr001"], """{"city":"Oslo"}""");
        ShouldHold(data["fspeak01"], """{"fpname01":"Bo","fpfee001":"047874~"}""");
        data["fguest01"]![0]!["fpname01"]!.GetValue<string>().ShouldBe("Cy");
        data["fguest01"]![0]!["fpfee001"]!.GetValue<decimal>().ShouldBe(12.5m);
        data["fparts01"]![0]!.AsObject().Select(pair => pair.Key).ShouldBe(["type", "id", "fqtext01", "fqsrc001"], ignoreOrder: true);
        data["fparts01"]![1]!["label"]!.GetValue<string>().ShouldBe("Hi");
        ShouldHold(data["fbody001"]!["content"]![0]!["content"]![0]!["attrs"]!["data"], """{"fqtext01":"In","fqsrc001":"Line"}""");
        data.ContainsKey("fplace01").ShouldBeFalse();
        data.ContainsKey("fhost001").ShouldBeFalse();
        ShouldHold(Data(id, locale: "en"), """{"ftitle01":"Launch"}""");
        _database.Read(context => context.References.AsNoTracking().Where(reference => reference.SourceDocumentId == id).Select(reference => reference.Field).ToList())
            .ShouldBe(["fhost001", "fposter1", "faddr001.photo", "fspeak01.fpagent1"], ignoreOrder: true);

        var read = (await _database.GetAsync(Editor, id, type: "event"))!;
        read["price"].ShouldBe(12.5m);
        read["day"].ShouldBe(new DateOnly(2027, 3, 4));
        ((DateTimeOffset)read["starts"]!).ShouldBe(new DateTimeOffset(2027, 3, 4, 5, 30, 15, TimeSpan.Zero).AddTicks(1234560));
        var speaker = JsonNode.Parse(EntryJson.Text(EntryJson.ToNode(read["speaker"])!))!;
        speaker["fee"]!.GetValue<decimal>().ShouldBe(-12.5m);
        speaker["agent"]!.ToString().ShouldContain(author.ToString());
    }

    [Theory]
    [InlineData(0.0001)]
    [InlineData(1234.5678)]
    [InlineData(-9999999.125)]
    public async Task ADecimalHasNoColumnThatLimitsItOnAnyProvider(double price)
    {
        var id = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "T", ["price"] = (decimal)price }, "event"));

        (await _database.GetAsync(Editor, id, type: "event"))!["price"].ShouldBe((decimal)price);
    }

    [Fact]
    public async Task AWriteAndAPublishKeepTheValuesOfARetiredField()
    {
        var id = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "T", ["place"] = "Oslo", ["seats"] = 1 }, "event"));

        await PatchWithoutAsync("fplace01", id, new() { ["seats"] = 2 }, 1);
        (await _database.GetAsync(Editor, id, type: "event"))!["place"].ShouldBe("Oslo");

        await _database.PublishAsync(Editor, id, type: "event");
        var published = Data(id, ContentState.Published);
        (published["fplace01"]!.GetValue<string>(), published["fseats01"]!.GetValue<long>()).ShouldBe(("Oslo", 2L));
    }

    [Fact]
    public async Task AWriteKeepsTheReferencesOfARetiredRelation()
    {
        var author = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Ann" }, "author"));
        var id = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "T", ["host"] = author }, "event"));

        await PatchWithoutAsync("fhost001", id, new() { ["seats"] = 2 }, 1);

        _database.References(id).ShouldHaveSingleItem().TargetId.ShouldBe(author);
    }

    // The lists and components themselves are written, so what is kept in them is matched to what was sent.
    [Fact]
    public async Task AWriteKeepsTheValuesOfARetiredFieldOfAComponentAndABlock()
    {
        var id = IdOf(await _database.CreateAsync(Editor, new()
        {
            ["title"] = "T",
            ["speaker"] = new JsonObject { ["name"] = "Bo", ["nick"] = "B" },
            ["guests"] = new JsonArray(new JsonObject { ["name"] = "Cy", ["nick"] = "C" }, new JsonObject { ["name"] = "Di", ["nick"] = "D" }),
            ["parts"] = new JsonArray(Quote("p1", "One", "First"), Quote("p2", "Two", "Second")),
        }, "event"));

        await PatchWithoutAsync("fpnick01", id, new()
        {
            ["speaker"] = new JsonObject { ["name"] = "Bob" },
            ["guests"] = new JsonArray(new JsonObject { ["name"] = "Di" }, new JsonObject { ["name"] = "Cy" }),
        }, 1);
        await PatchWithoutAsync("fqsrc001", id, new()
        {
            ["parts"] = new JsonArray(Quote("p2", "Two changed", ""), Quote("p3", "Three", "")).DropSource(),
        }, 2);

        var data = Data(id);
        ShouldHold(data["fspeak01"], """{"fpname01":"Bob","fpnick01":"B"}""");
        data["fguest01"]!.AsArray().Select(item => $"{item!["fpname01"]}:{item["fpnick01"]}").ShouldBe(["Di:D", "Cy:C"]);
        data["fparts01"]!.AsArray().Select(item => $"{item!["id"]}:{item["fqtext01"]}:{item["fqsrc001"]}").ShouldBe(["p2:Two changed:Second", "p3:Three:"]);
    }

    [Fact]
    public async Task ASingletonIsHeldToOneEntryPerSiteUntilItIsPurged()
    {
        var id = IdOf(await _database.CreateAsync(Editor, new() { ["text"] = "One" }, "notice"));

        var held = _database.Read(context => context.Set<EntryUniqueRow>().AsNoTracking().ToList()).ShouldHaveSingleItem();
        (held.DocumentId, held.Type, held.SiteId, held.Field, held.Locale, held.Value).ShouldBe((id, "notice", SiteA.Value, "", "", ""));
        Should.Throw<DbUpdateException>(() => _database.Read(context =>
        {
            context.Set<EntryUniqueRow>().Add(new EntryUniqueRow { DocumentId = Guid.CreateVersion7(), Type = "notice", SiteId = SiteA.Value });
            return context.SaveChanges();
        }));
        (await Should.ThrowAsync<ValidationException>(() => _database.CreateAsync(Editor, new() { ["text"] = "Two" }, "notice")))
            .Errors.ShouldHaveSingleItem().Code.ShouldBe(ContentErrorCodes.SingletonExists);
        await _database.CreateAsync(Editor, new() { ["text"] = "Other site" }, "notice", site: SiteB);

        await _database.PatchAsync(Editor, id, new() { ["text"] = "Changed" }, 1, "notice");
        await _database.DeleteAsync(Editor, id, "notice");
        await _database.PurgeAsync(WithRole(Purger()), id, "notice");
        _database.Read(context => context.Set<EntryUniqueRow>().Count(row => row.SiteId == SiteA.Value)).ShouldBe(0);
        await _database.CreateAsync(Editor, new() { ["text"] = "Again" }, "notice");
    }

    [Fact]
    public async Task SingletonCreatesThatRaceKeepOneEntry()
    {
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(index => Task.Run(async () =>
        {
            try
            {
                await _database.CreateAsync(Editor, new() { ["text"] = $"Notice {index}" }, "notice");
                return "created";
            }
            catch (ValidationException refused)
            {
                return refused.Errors[0].Code;
            }
        })));

        outcomes.Order(StringComparer.Ordinal).ShouldBe([.. Enumerable.Repeat(ContentErrorCodes.SingletonExists, 3), "created"]);
        _database.Read(context => context.Rows(StorageNames.Entry).Count()).ShouldBe(1);
    }

    [Fact]
    public async Task TypesInOneTableAreListedApartAndEachSiteAlone()
    {
        var first = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "First" }, "event"));
        var second = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "Second" }, "event"));
        await _database.CreateAsync(Editor, new() { ["title"] = "Elsewhere" }, "event", site: SiteB);
        var venue = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Hall", ["events"] = new[] { first } }, "venue"));

        (await _database.QueryAsync(Editor, type: "event")).Items.Select(IdOf).ShouldBe([first, second], ignoreOrder: true);
        (await _database.QueryAsync(Editor, type: "venue")).Items.Select(IdOf).ShouldBe([venue]);
        (await _database.GetAsync(Editor, venue, type: "event")).ShouldBeNull();
    }

    [Fact]
    public async Task ARelationToADocumentTypeIsPopulatedAndFiltered()
    {
        var launch = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "Launch" }, "event"));
        var venue = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Hall", ["events"] = new[] { launch } }, "venue"));
        await _database.CreateAsync(Editor, new() { ["name"] = "Empty" }, "venue");

        var page = await _database.QueryAsync(Editor, new ContentQuery
        {
            Status = QueryStatus.Draft,
            Filter = new FieldFilter("events", FilterOperator.Equal, launch),
            Populate = ["events"],
        }, "venue");

        var found = page.Items.ShouldHaveSingleItem();
        IdOf(found).ShouldBe(venue);
        EntryJson.Text(EntryJson.ToNode(found["events"])!).ShouldContain("\"Launch\"");
    }

    [Fact]
    public async Task AFilterOrASortOnAFieldIsRefusedAsAnErrorOfTheQuery()
    {
        await _database.CreateAsync(Editor, new() { ["title"] = "T", ["seats"] = 1 }, "event");

        var filter = await Should.ThrowAsync<ValidationException>(() => _database.QueryAsync(Editor, new ContentQuery { Status = QueryStatus.Draft, Filter = new FieldFilter("seats", FilterOperator.Equal, 1) }, "event"));
        var sort = await Should.ThrowAsync<ValidationException>(() => _database.QueryAsync(Editor, new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField("seats")] }, "event"));

        filter.Errors.ShouldHaveSingleItem().Path.ShouldBe("seats");
        sort.Errors.ShouldHaveSingleItem().Path.ShouldBe("sort");
    }

    [Fact]
    public async Task ATypeWithTablesNeverReachesTheSharedTables()
    {
        var purger = WithRole(Purger());

        await _trips.CountAsync(async () =>
        {
            var id = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Ann" }, "author"));
            await _database.PatchAsync(Editor, id, new() { ["name"] = "Bea" }, 1, "author");
            await _database.PublishAsync(Editor, id, type: "author");
            await _database.QueryAsync(Editor, type: "author");
            await _database.UnpublishAsync(Editor, id, type: "author");
            await _database.DeleteAsync(Editor, id, "author");
            await _database.TrashAsync(Editor, type: "author");
            await _database.PurgeAsync(purger, id, "author");
            return true;
        });

        _trips.Sent.ShouldNotBeEmpty();
        _trips.Sent.ShouldAllBe(sent => !sent.Contains("cms__entry", StringComparison.Ordinal));
    }
}

file static class Parts
{
    // The blocks as a caller sends them that no longer knows the field.
    public static JsonArray DropSource(this JsonArray blocks)
    {
        foreach (var block in blocks)
        {
            block!.AsObject().Remove("source");
        }

        return blocks;
    }
}
