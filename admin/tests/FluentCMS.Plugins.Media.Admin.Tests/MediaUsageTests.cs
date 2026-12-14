using FluentCMS.Admin.Api;
using FluentCMS.Plugins.Media.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

public sealed class MediaUsageTests
{
    // The server counts each id of an in filter against its limit of filter nodes, so a file used by more entries than one
    // filter names is labelled from several lists (#4054).
    [Fact]
    public async Task AFileUsedByMoreEntriesThanOneFilterNamesIsLabelledFromListsOfAtMostThatMany()
    {
        var library = new FakeMediaLibrary();
        var asset = library.AddAsset("hero.png");
        var entries = Enumerable.Range(0, 150).Select(_ => Guid.NewGuid()).ToList();
        foreach (var (entry, index) in entries.Select((entry, index) => (entry, index)))
        {
            library.AddUsage(asset, "article", entry, $"Entry {index}");
        }

        var usage = entries.Select(entry => new MediaUsageInfo { Type = "article", EntryId = entry, Status = "draft", Locale = "en", Field = "image" }).ToList();

        var rows = await MediaUsage.RowsAsync(new MediaApi(library), usage, "en", Xunit.TestContext.Current.CancellationToken);

        rows.Select(row => row.Label).ShouldBe(entries.Select((_, index) => $"Entry {index}"));
        var reads = library.Requests.Where(request => request.Path.StartsWith("content/article?", StringComparison.Ordinal)).Select(IdsOf).ToList();
        reads.Count.ShouldBe(2);
        reads.ShouldAllBe(read => read.Count <= ContentPage.MaxFilterIds);
        reads.SelectMany(read => read).ShouldBe(entries, ignoreOrder: true);
    }

    private static List<Guid> IdsOf(ApiRequest request)
    {
        var filter = request.Path.Split('?', 2)[1].Split('&').Single(part => part.StartsWith("filter[id][in]=", StringComparison.Ordinal));
        return [.. filter["filter[id][in]=".Length..].Split(',').Select(Guid.Parse)];
    }
}
