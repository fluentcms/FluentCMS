using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Schema;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// #4356: PostgreSQL holds no U+0000 in a text or in jsonb, so a save with one is a validation error on every provider. The
// reads are in BadInputTests for a type with tables, and here for one defined at run time.
public sealed class NulTextTests : IDisposable
{
    private readonly ServiceDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData("title", "\"a\\u0000b\"", "title")]
    [InlineData("code", "\"\\u0000\"", "code")]
    [InlineData("seo", """{ "metaTitle": "a\u0000b" }""", "seo.metaTitle")]
    [InlineData("faq", """[{ "metaTitle": "a" }, { "metaTitle": "a\u0000b" }]""", "faq[1].metaTitle")]
    [InlineData("sections", """[{ "type": "quote", "text": "a" }, { "type": "quote", "text": "a\u0000b" }]""", "sections[1].text")]
    [InlineData("sections", """[{ "type": "hero", "details": { "metaTitle": "a\u0000b" } }]""", "sections[0].details.metaTitle")]
    [InlineData("body", """{ "type": "doc", "content": [{ "type": "paragraph", "content": [{ "type": "text", "text": "a\u0000b" }] }] }""", "body")]
    [InlineData("metadata", """{ "audience": ["a", "a\u0000b"] }""", "metadata")]
    [InlineData("metadata", """{ "a\u0000b": 1 }""", "metadata")]
    [InlineData("metadata", "\"a\\u0000b\"", "metadata")]
    public async Task ATextWithTheCharacterIsRefusedWhereverItIsInAnEntry(string field, string json, string path)
    {
        var stored = await _database.CreateAsync(Editor, new() { ["title"] = "Hello", ["slug"] = "hello" });

        var refused = await Should.ThrowAsync<ValidationException>(() =>
            _database.PatchAsync(Editor, IdOf(stored), new() { [field] = JsonNode.Parse(json) }, VersionOf(stored)));

        var error = refused.Errors.ShouldHaveSingleItem();
        (error.Path, error.Code).ShouldBe((path, ValidationErrorCodes.InvalidValue));
        error.Message.ShouldContain("U+0000");
        VersionOf((await _database.GetAsync(Editor, IdOf(stored)))!).ShouldBe(VersionOf(stored));
    }

    [Fact]
    public async Task TheEscapeWrittenAsTextIsStored()
    {
        const string Escape = @"a\u0000b";
        var stored = await _database.CreateAsync(Editor, new()
        {
            ["title"] = Escape,
            ["slug"] = "escape",
            ["metadata"] = new JsonObject { ["audience"] = Escape },
            ["body"] = JsonNode.Parse("""{ "type": "doc", "content": [{ "type": "paragraph", "content": [{ "type": "text", "text": "a\\u0000b" }] }] }"""),
        });

        var read = (await _database.GetAsync(Editor, IdOf(stored)))!;
        read["title"].ShouldBe(Escape);
        EntryJson.ToNode(read["metadata"])!["audience"]!.GetValue<string>().ShouldBe(Escape);
        EntryJson.ToNode(read["body"])!["content"]![0]!["content"]![0]!["text"]!.GetValue<string>().ShouldBe(Escape);
    }

    // The rules leave out a field that its condition hides, but a save stores it.
    [Fact]
    public async Task AHiddenFieldIsRefusedToo()
    {
        using var database = new ServiceDatabase(schema: ConditionalSchema);

        var refused = await Should.ThrowAsync<ValidationException>(() => database.CreateAsync(Editor, new() { ["kind"] = "text", ["url"] = "a\0b" }, "clip"));

        var error = refused.Errors.ShouldHaveSingleItem();
        (error.Path, error.Code).ShouldBe(("url", ValidationErrorCodes.InvalidValue));
    }

    private static SchemaModel ConditionalSchema { get; } = Core.Tests.Schema.SampleSchema.NewBuilder()
        .AddCollection("clip", type => type
            .Field("kind", "text")
            .Field("url", "text", field => field.VisibleWhen(Condition.Field("kind").Equals("video"))))
        .Build();

    [Theory]
    [InlineData("""{ "title": "a\u0000b" }""", "title")]
    [InlineData("""{ "code": "a\u0000b" }""", "code")]
    [InlineData("""{ "extra": { "label": "a\u0000b" } }""", "extra.label")]
    [InlineData("""{ "sections": [{ "type": "card", "heading": "a\u0000b" }] }""", "sections[0].heading")]
    public async Task ATextOfATypeDefinedAtRunTimeIsRefused(string json, string path)
    {
        using var database = await RunTimeAsync();

        var refused = await Should.ThrowAsync<ValidationException>(() => database.CreateAsync("page", json));

        var error = refused.Errors.ShouldHaveSingleItem();
        (error.Path, error.Code).ShouldBe((path, ValidationErrorCodes.InvalidValue));
    }

    [Theory]
    [InlineData("title", FilterOperator.Equal)]
    [InlineData("title", FilterOperator.NotEqual)]
    [InlineData("title", FilterOperator.Contains)]
    [InlineData("title", FilterOperator.StartsWith)]
    [InlineData("title", FilterOperator.In)]
    [InlineData("extra.label", FilterOperator.Equal)]
    [InlineData("author.name", FilterOperator.Equal)]
    public async Task AFilterOnATypeDefinedAtRunTimeIsRefused(string path, FilterOperator filterOperator)
    {
        using var database = await RunTimeAsync();
        object value = filterOperator == FilterOperator.In ? new List<string> { "a", "a\0b" } : "a\0b";

        var refused = await Should.ThrowAsync<ValidationException>(() => database.ContentAsync(content =>
            content.QueryAsync("page", new ContentQuery { Status = QueryStatus.Draft, Filter = new FieldFilter(path, filterOperator, value) }, Token)));

        var error = refused.Errors.ShouldHaveSingleItem();
        (error.Path, error.Code).ShouldBe((path, QueryErrorCodes.InvalidValue));
    }

    // Only PostgreSQL would fail on it. Elsewhere it is the cursor of an entry stored before #4356, whose tests are in
    // StoredNulTextTests (#4362).
    [Fact]
    public async Task ACursorOfATypeDefinedAtRunTimeIsRefusedWhereNoTextCanHoldTheCharacter()
    {
        using var database = await RunTimeAsync();
        await database.CreateAsync("page", """{ "title": "a" }""");
        await database.CreateAsync("page", """{ "title": "b" }""");
        var query = new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField("title")], Page = new PageRequest { Size = 1 } };
        var cursor = (await database.ContentAsync(content => content.QueryAsync("page", query, Token))).NextCursor.ShouldNotBeNull();
        var json = System.Text.Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(cursor));
        json.ShouldContain("\"a\"");
        var changed = System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(json.Replace("\"a\"", "\"aa\\u0000\"", StringComparison.Ordinal)));

        var page = database.ContentAsync(content => content.QueryAsync("page", query with { Cursor = changed }, Token));
        if (!TestProvider.IsPostgreSql)
        {
            (await page).Items.ShouldHaveSingleItem()["title"].ShouldBe("b");
            return;
        }

        var refused = await Should.ThrowAsync<ValidationException>(() => page);
        refused.Errors.ShouldHaveSingleItem().Code.ShouldBe(QueryErrorCodes.InvalidCursor);
    }

    private static async Task<RuntimeSchemaDatabase> RunTimeAsync()
    {
        var database = new RuntimeSchemaDatabase();
        try
        {
            await database.ApplyAsync(RuntimeSchemaDatabase.Page);
            return database;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }
}
