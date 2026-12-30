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
    // Retired are the ids that are marked retired, wherever they are.
    private static string Definitions(params string[] retired)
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
                    { "name": "parts", "type": "blocks", "id": "fparts01", "blocks": ["quote", "banner", "panel"] },
                    { "name": "stops", "type": "component", "id": "fstops01", "component": "address", "multiple": true },
                    { "name": "layout", "type": "component", "id": "flayout1", "component": "layout" },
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
                { "name": "agent", "type": "relation", "id": "fpagent1", "target": "author" } ] },
                { "name": "layout", "id": "tlayout1", "fields": [
                { "name": "left", "type": "blocks", "id": "flleft01", "blocks": ["quote"] },
                { "name": "right", "type": "blocks", "id": "flright1", "blocks": ["quote"] },
                { "name": "story", "type": "richText", "id": "flstory1", "blocks": ["quote"] } ] } ],
              "blocks": [ { "name": "quote", "id": "tquote01", "fields": [
                { "name": "text", "type": "text", "id": "fqtext01" },
                { "name": "source", "type": "text", "id": "fqsrc001" } ] },
                { "name": "panel", "id": "tpanel01", "fields": [
                { "name": "note", "type": "richText", "id": "fpnote01", "blocks": ["quote"] },
                { "name": "raw", "type": "json", "id": "fpraw001" } ] } ]
            }
            """;
        return retired.Aggregate(Json, (json, id) => json.Replace($"\"id\": \"{id}\"", $"\"id\": \"{id}\", \"retired\": true", StringComparison.Ordinal));
    }

    private static SchemaModel Host { get; } = HostWith("text");

    private static SchemaModel HostWith(string city) => SampleSchema.NewBuilder()
        .AddComponent("address", component => component.Field("city", city).Field("photo", "media"))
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

    // Rich text with one inline quote of these further attributes, such as its data.
    private static string Inline(string id, string attributes = "") =>
        $$$"""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"inlineBlock","attrs":{"blockType":"quote","id":"{{{id}}}"{{{attributes}}}}}]}]}""";

    private static JsonNode? AttributesOf(JsonNode? document) => document!["content"]![0]!["content"]![0]!["attrs"];

    private Guid Purger() => _database.Database.AddRoleForTest("Purger", ("content.*.read", null), ("content.*.purge", null));

    // The same database as an instance with these fields retired reads and writes it.
    private async Task WithoutAsync(string[] retired, Func<IContentService, Task> work)
    {
        using var instance = _database.Database.NewInstance(SchemaComposition.Compose(Host, Definitions(retired)));
        await AsAsync<object?>(instance, Editor, async services =>
        {
            await work(services.GetRequiredService<IContentService>());
            return null;
        });
    }

    private Task PatchWithoutAsync(string retired, Guid id, ContentDocument patch, int version) =>
        WithoutAsync([retired], content => content.PatchAsync("event", id, patch, version, Token));

    private static JsonArray Guests(params string[] guests) => new([.. guests.Select(JsonNode? (guest) =>
    {
        var parts = guest.Split(':');
        return new JsonObject { ["name"] = parts[0], ["nick"] = parts[1] };
    })]);

    private static string GuestsOf(JsonObject data) => string.Join(' ', data["fguest01"]!.AsArray().Select(item => $"{item!["fpname01"]}:{item["fpnick01"]}"));

    private static string PartsOf(JsonObject data) => string.Join(' ', data["fparts01"]!.AsArray().Select(item => $"{item!["id"]}:{item["fqsrc001"]}"));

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

        await WithoutAsync(["fhost001"], content => content.PublishAsync("event", id, cancellationToken: Token));
        _database.References(id, ContentState.Published).ShouldHaveSingleItem().TargetId.ShouldBe(author);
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

    // What brings an item back: a discard from the published row, a restore from a version of before the retirement, and a
    // restore from a later one, which has no value of the field, from the published row.
    [Theory]
    [InlineData("discard")]
    [InlineData("restore")]
    [InlineData("restore of an unpublished entry")]
    [InlineData("restore of a later version")]
    public async Task AnItemThatComesBackHasTheValuesOfItsRetiredFields(string way)
    {
        var id = IdOf(await _database.CreateAsync(Editor, new()
        {
            ["title"] = "T",
            ["guests"] = Guests("Cy:C", "Di:D"),
            ["parts"] = new JsonArray(Quote("p1", "One", "First"), Quote("p2", "Two", "Second")),
        }, "event"));
        if (way != "restore of an unpublished entry")
        {
            await _database.PublishAsync(Editor, id, type: "event");
        }

        await WithoutAsync(["fpnick01", "fqsrc001"], async content =>
        {
            await content.PatchAsync("event", id, new() { ["title"] = "Later" }, 1, Token);
            await content.PatchAsync("event", id, new()
            {
                ["guests"] = new JsonArray(new JsonObject { ["name"] = "Di" }),
                ["parts"] = new JsonArray(Quote("p1", "One", "")).DropSource(),
            }, 2, Token);
            (GuestsOf(Data(id)), PartsOf(Data(id))).ShouldBe(("Di:D", "p1:First"));

            await (way == "discard"
                ? content.DiscardDraftAsync("event", id, cancellationToken: Token)
                : content.RestoreVersionAsync("event", id, way == "restore of a later version" ? 2 : 1, cancellationToken: Token));
            (GuestsOf(Data(id)), PartsOf(Data(id))).ShouldBe(("Cy:C Di:D", "p1:First p2:Second"));

            await content.PublishAsync("event", id, cancellationToken: Token);
        });

        var published = Data(id, ContentState.Published);
        (GuestsOf(published), PartsOf(published)).ShouldBe(("Cy:C Di:D", "p1:First p2:Second"));
    }

    // A value on the wrong item is worse than one that is gone.
    [Theory]
    [InlineData("""[{"name":"Ann","nick":"A"},{"name":"Bob","nick":"B"}]""", """[{"name":"Ann"},{"name":"Carl"}]""", "Ann:A Carl:")]
    [InlineData("""[{"name":"Ann","nick":"A"},{"name":"Bob","nick":"B"}]""", """[{"name":"Bobby"},{"name":"Carl"}]""", "Bobby: Carl:")]
    [InlineData("""[{"name":"Ann","nick":"A"},{"name":"Bob","nick":"B"}]""", """[{"name":"Bob","fee":null},{"name":"Ann","fee":null}]""", "Bob:B Ann:A")]
    [InlineData("""[{"name":"Ann","nick":"A","fee":null},{"name":"Bob","nick":"B","fee":null}]""", """[{"name":"Bob"},{"name":"Ann"}]""", "Bob:B Ann:A")]
    [InlineData("""[{"name":"Ann","nick":"A","fee":1},{"name":"Bob","nick":"B","fee":2}]""", """[{"name":"Anne","fee":1},{"name":"Bob","fee":2}]""", "Anne: Bob:B")]
    [InlineData("""[{"name":"Ann","nick":"A","fee":1}]""", """[{"name":"Anne","fee":1},{"name":"Bob"}]""", "Anne: Bob:")]
    [InlineData("""[{"name":"Ann","nick":"A","fee":1},{"name":"Bob","nick":"B","fee":1}]""", """[{"name":"Ann","fee":1},{"name":"Carl","fee":1}]""", "Ann:A Carl:")]
    [InlineData("""[{"name":"Ann","nick":"A"},{"name":"Ann","nick":"B"},{"name":"Bob"}]""", """[{"name":"Ann"},{"name":"Bob"},{"name":"Dee"}]""", "Ann: Bob: Dee:")]
    [InlineData("""[{"name":"","nick":"A"},{"name":"Bob","nick":"B"}]""", """[{"name":"","fee":3},{"name":"Bob"}]""", ": Bob:B")]
    [InlineData("""[{"name":"Ann","nick":"A"},{"name":"Ann","nick":"B"}]""", """[{"name":"Ann"}]""", "Ann:")]
    public async Task AnItemOfARepeatedComponentTakesNoValueOfAnother(string stored, string sent, string expected)
    {
        var id = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "T", ["guests"] = JsonNode.Parse(stored) }, "event"));

        await PatchWithoutAsync("fpnick01", id, new() { ["guests"] = JsonNode.Parse(sent) }, 1);

        GuestsOf(Data(id)).ShouldBe(expected);
    }

    [Fact]
    public async Task ABlockThatMovesToAnotherListOfItsComponentKeepsTheValuesOfItsRetiredFields()
    {
        var id = IdOf(await _database.CreateAsync(Editor, new()
        {
            ["title"] = "T",
            ["layout"] = new JsonObject { ["left"] = new JsonArray(Quote("p1", "One", "First")), ["right"] = new JsonArray(Quote("p2", "Two", "Second")) },
        }, "event"));

        await PatchWithoutAsync("fqsrc001", id, new()
        {
            ["layout"] = new JsonObject { ["left"] = new JsonArray(Quote("p2", "Two", "")).DropSource(), ["right"] = new JsonArray(Quote("p1", "One", "")).DropSource() },
        }, 1);

        var layout = Data(id)["flayout1"]!;
        layout["flleft01"]![0]!["fqsrc001"]!.GetValue<string>().ShouldBe("Second");
        layout["flright1"]![0]!["fqsrc001"]!.GetValue<string>().ShouldBe("First");
    }

    [Fact]
    public async Task AnInlineBlockSentWithoutDataKeepsTheValuesOfItsRetiredFields()
    {
        static string Body(string data) => Inline("q1", data);
        var id = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "T", ["body"] = Body(""","data":{"text":"In","source":"Line"}""") }, "event"));

        await WithoutAsync(["fqsrc001"], async content =>
        {
            await content.PatchAsync("event", id, new() { ["body"] = Body("") }, 1, Token);
            var read = (await content.GetAsync("event", id, new GetOptions { Status = QueryStatus.Draft }, Token))!;
            JsonNode.DeepEquals(JsonNode.Parse(((RichText)read["body"]!).Json), JsonNode.Parse(Body(""))).ShouldBeTrue(((RichText)read["body"]!).Json);

            await content.PatchAsync("event", id, new() { ["body"] = Body(""","data":{"text":"Again"}""") }, 2, Token);
        });

        ShouldHold(AttributesOf(Data(id)["fbody001"]), """{"blockType":"quote","id":"q1","data":{"fqtext01":"Again","fqsrc001":"Line"}}""");
    }

    [Fact]
    public async Task AnInlineBlockWithoutDataShowsAFieldThatIsRestored()
    {
        const string Restored = ""","data":{"source":"Line"}""";
        var id = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "T", ["body"] = Inline("q1", ""","data":{"text":"In","source":"Line"}""") }, "event"));
        await PatchWithoutAsync("fqsrc001", id, new() { ["body"] = Inline("q1") }, 1);

        var read = ((RichText)(await _database.GetAsync(Editor, id, type: "event"))!["body"]!).Json;
        ShouldHold(JsonNode.Parse(read), Inline("q1", Restored));

        await _database.PatchAsync(Editor, id, new() { ["title"] = "Later" }, 2, "event");
        ShouldHold(JsonNode.Parse(((RichText)(await _database.GetAsync(Editor, id, type: "event"))!["body"]!).Json), Inline("q1", Restored));
        ShouldHold(AttributesOf(Data(id)["fbody001"]), """{"blockType":"quote","id":"q1","data":{"fqsrc001":"Line"}}""");
    }

    // What a client sends where the codec keeps the values of retired fields, or in the shape of a stored block, sets none.
    [Fact]
    public async Task AClientSetsNoValueOfARetiredField()
    {
        const string Planted = ""","$data":{"fqsrc001":"Planted"}""";
        await WithoutAsync(["fqsrc001"], async content =>
        {
            var created = await content.CreateAsync("event", new()
            {
                ["title"] = "T",
                ["body"] = Inline("q1", Planted),
                ["layout"] = new JsonObject { ["story"] = JsonNode.Parse(Inline("q2", Planted)) },
                ["parts"] = new JsonArray(new JsonObject { ["type"] = "panel", ["id"] = "p1", ["note"] = JsonNode.Parse(Inline("q3", Planted)) }),
            }, Token);
            var id = IdOf(created);

            var version = _database.Versions(id).ShouldHaveSingleItem().Snapshot;
            foreach (var text in new[] { EntryJson.Text(EntryJson.ToNode(created)!), version, Data(id).ToJsonString() })
            {
                text.ShouldContain("q3");
                text.ShouldNotContain("$data");
                text.ShouldNotContain("Planted");
            }

            await content.PatchAsync("event", id, new()
            {
                ["parts"] = new JsonArray(new JsonObject
                {
                    ["type"] = "panel",
                    ["id"] = "p1",
                    ["raw"] = new JsonObject { ["type"] = "quote", ["id"] = "p2", ["fqsrc001"] = "Planted" },
                }),
            }, 1, Token);
            await content.PatchAsync("event", id, new()
            {
                ["body"] = Inline("q1", ""","data":{"text":"In"}"""),
                ["parts"] = new JsonArray(new JsonObject { ["type"] = "quote", ["id"] = "p2", ["text"] = "Out" }),
            }, 2, Token);
            Data(id).ToJsonString().ShouldNotContain("Planted");
        });
    }

    [Theory]
    [InlineData("integer")]
    [InlineData("decimal")]
    [InlineData("boolean")]
    [InlineData("date")]
    [InlineData("dateTime")]
    [InlineData("richText")]
    public async Task AStoredValueOfAnotherKindReadsAsNoValue(string city)
    {
        var id = IdOf(await _database.CreateAsync(Editor, new()
        {
            ["title"] = "T",
            ["seats"] = 1,
            ["address"] = new JsonObject { ["city"] = "Oslo" },
            ["stops"] = new JsonArray(new JsonObject { ["city"] = "Bergen" }),
        }, "event"));
        using var instance = _database.Database.NewInstance(SchemaComposition.Compose(HostWith(city), Definitions()));

        var read = await AsAsync(instance, Editor, services => services.GetRequiredService<IContentService>().GetAsync("event", id, new GetOptions { Status = QueryStatus.Draft }, Token));
        var listed = await AsAsync(instance, Editor, services => services.GetRequiredService<IContentService>().QueryAsync("event", new ContentQuery { Status = QueryStatus.Draft }, Token));
        await AsAsync(instance, Editor, services => services.GetRequiredService<IContentService>().PatchAsync("event", id, new() { ["seats"] = 2 }, 1, Token));

        foreach (var entry in new[] { read!, listed.Items.ShouldHaveSingleItem() })
        {
            entry["seats"].ShouldBe(1L);
            EntryJson.Text(EntryJson.ToNode(entry["stops"])!).ShouldNotContain("Bergen");
            (EntryJson.ToNode(entry["address"])?.ToJsonString() ?? "").ShouldNotContain("Oslo");
        }

        Data(id)["fseats01"]!.GetValue<long>().ShouldBe(2);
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
