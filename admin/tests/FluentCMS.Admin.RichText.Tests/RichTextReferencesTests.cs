using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using FluentCMS.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.RichText.Tests;

public sealed class RichTextReferencesTests
{
    // The server counts each id of an in filter against its limit of filter nodes, so the titles of more entries than one
    // filter names are read in several lists (#4054).
    [Fact]
    public async Task TheTitlesOfMoreEntriesThanOneFilterNamesAreReadInListsOfAtMostThatMany()
    {
        var api = new EntriesApi();
        var ids = Enumerable.Range(0, 150).Select(_ => Guid.NewGuid()).ToList();
        foreach (var (id, index) in ids.Select((id, index) => (id, index)))
        {
            api.Titles[id] = $"Entry {index}";
        }

        var article = new SchemaTypeDescription
        {
            Name = "article",
            Kind = "collection",
            TitleField = "title",
            Fields = [new SchemaFieldDescription { Name = "title", Type = "text", Validation = new FieldValidationDescription() }],
        };

        var titles = await new RichTextReferences(api, null).ReadTitlesAsync(article, ids, "en", TestContext.Current.CancellationToken);

        titles.Count.ShouldBe(150);
        ids.ShouldAllBe(id => titles[id] == api.Titles[id]);
        api.Reads.Count.ShouldBe(2);
        api.Reads.ShouldAllBe(read => read.Count <= ContentPage.MaxFilterIds);
        api.Reads.SelectMany(read => read).ShouldBe(ids, ignoreOrder: true);
    }

    private sealed class EntriesApi : IManagementApi
    {
        public Dictionary<Guid, string> Titles { get; } = [];

        // The ids of each list read.
        public List<List<Guid>> Reads { get; } = [];

        public Task<ApiResponse<T>> SendAsync<T>(ApiRequest request, JsonTypeInfo<T> answer, CancellationToken cancellationToken)
        {
            var filter = request.Path.Split('?', 2)[1].Split('&').Single(part => part.StartsWith("filter[id][in]=", StringComparison.Ordinal));
            var ids = filter["filter[id][in]=".Length..].Split(',').Select(Guid.Parse).ToList();
            Reads.Add(ids);
            var items = new JsonArray([.. ids.Where(Titles.ContainsKey).Select(id => (JsonNode)new JsonObject { ["id"] = id.ToString("D"), ["title"] = Titles[id] })]);
            var page = new JsonObject { ["items"] = items };
            return Task.FromResult(new ApiResponse<T>(HttpStatusCode.OK, null, page.Deserialize(answer)!));
        }

        public Task<ApiResponse> SendAsync(ApiRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
