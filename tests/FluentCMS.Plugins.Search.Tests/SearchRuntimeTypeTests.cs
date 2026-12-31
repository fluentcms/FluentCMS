using System.Net;
using FluentCMS.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Search.Tests.SearchTesting;

namespace FluentCMS.Plugins.Search.Tests;

// The index of a type defined at run time, whose entries are documents in the shared tables.
public sealed class SearchRuntimeTypeTests
{
    private const string Event = """
        { "collections": [{ "name": "event", "id": "tevent01", "localized": true, "fields": [
          { "name": "title", "type": "text", "id": "ftitle01", "localizable": true, "searchable": true },
          { "name": "place", "type": "text", "id": "fplace01", "searchable": true }] }] }
        """;

    [Fact]
    public async Task ARebuildIndexesTheEntriesOfARuntimeTypeBesideTheOthers()
    {
        await using var search = new SearchHost();
        var editor = await search.EditorAsync();
        var schema = search.Services.GetRequiredService<SchemaAccessor>();
        schema.Swap(SchemaComposition.Compose(schema.Current, Event));
        var article = await editor.Content<Article>().CreateAsync(new Article { Title = "Launch notes" }, Token);
        var entry = (Guid)(await editor.Content().CreateAsync("event", new ContentDocument { ["title"] = "Launch party", ["place"] = "Harbour" }, Token))["id"]!;
        await editor.Content().PublishAsync("event", entry, null, Token);
        await search.PumpAsync();
        (await FindAsync(editor, "event", "harbour")).ShouldBe([entry]);

        await search.ClearIndexAsync();
        (await FindAsync(editor, "event", "launch")).ShouldBeEmpty();
        using var client = await search.ClientAsync(ApiKeyClass.Management);
        (await PostAsync(client, Rebuild)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await search.PumpAsync();

        (await FindAsync(editor, "event", "launch")).ShouldBe([entry]);
        (await FindAsync(editor, "event", "harbour", status: QueryStatus.Draft)).ShouldBe([entry]);
        (await FindAsync(editor, "article", "launch", status: QueryStatus.Draft)).ShouldBe([article.Id]);
    }

    // Entries of a runtime type with one value go the way of the sort, by id (decision record 0017), and so does the cursor.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HitsWithOneValueGoTheWayOfTheSort(bool descending)
    {
        await using var search = new SearchHost();
        var editor = await search.EditorAsync();
        var schema = search.Services.GetRequiredService<SchemaAccessor>();
        schema.Swap(SchemaComposition.Compose(schema.Current, Event));
        List<Guid> ids = [];
        for (var i = 0; i < 5; i++)
        {
            ids.Add((Guid)(await editor.Content().CreateAsync("event", new ContentDocument { ["title"] = "Launch party", ["place"] = $"Harbour {i}" }, Token))["id"]!);
        }

        await search.PumpAsync();

        List<Guid> found = [];
        string? cursor = null;
        do
        {
            var query = new ContentQuery { Search = "launch", Locale = "en", Status = QueryStatus.Draft, Sort = [new SortField("title", descending)], Page = new PageRequest { Size = 2 }, Cursor = cursor };
            var page = await editor.Content().QueryAsync("event", query, Token);
            found.AddRange(page.Items.Select(item => (Guid)item["id"]!));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        found.ShouldBe(descending ? ids.OrderDescending() : ids.Order());
    }
}
