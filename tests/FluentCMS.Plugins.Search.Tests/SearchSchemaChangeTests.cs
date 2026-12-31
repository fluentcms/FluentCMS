using System.Net;
using FluentCMS.Content;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Search.Tests.SearchTesting;

namespace FluentCMS.Plugins.Search.Tests;

// The index of a host whose schema is replaced while it runs: a type whose searched fields change is rebuilt.
public sealed class SearchSchemaChangeTests
{
    private const string Plain = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }] }""";

    private const string Searched = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "searchable": true }] }] }""";

    private const string Retired = """{ "collections": [{ "name": "event", "id": "tevent01", "retired": true, "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";

    [Fact]
    public async Task ATypeThatBecomesSearchableIsFoundAndAnswersAsNoneOnceItIsNot()
    {
        await using var search = new SearchHost();
        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Plain), Token);
        var editor = await search.EditorAsync();
        var id = await PublishedAsync(editor, "Harbour");
        await search.PumpAsync();
        using var delivery = await search.ClientAsync(ApiKeyClass.Delivery);
        (await RefusedAsync(delivery)).ShouldBe(HttpStatusCode.BadRequest);

        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Searched), Token);
        await QueuedAsync(search, 1);
        await search.PumpAsync();

        (await FindAsync(editor, "event", "harbour")).ShouldBe([id]);
        var other = await PublishedAsync(editor, "Harbour walk");
        await search.PumpAsync();
        (await FindAsync(editor, "event", "harbour")).ShouldBe([id, other], ignoreOrder: true);

        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Plain), Token);
        await QueuedAsync(search, 2);
        await search.PumpAsync();

        (await search.EveryRowAsync()).ShouldNotContain(row => row.Type == "event");
        (await RefusedAsync(delivery)).ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ARetiredTypeKeepsItsRowsAndIsRebuiltWhenItIsRestored()
    {
        await using var search = new SearchHost();
        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Searched), Token);
        await QueuedAsync(search, 1);
        var editor = await search.EditorAsync();
        var id = await PublishedAsync(editor, "Harbour");
        await search.PumpAsync();
        var rows = (await search.EveryRowAsync()).Count(row => row.Type == "event");
        rows.ShouldBeGreaterThan(0);
        var version = (await editor.Content().GetAsync("event", id, new GetOptions { Status = QueryStatus.Draft }, Token))!.Get<int>("version");
        await editor.Content().PatchAsync("event", id, new ContentDocument { ["title"] = "Lighthouse" }, version, Token);

        // The event of the last edit is delivered while the type is away.
        await search.Host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(Retired), Token);
        await search.PumpAsync();
        (await search.EveryRowAsync()).Count(row => row.Type == "event").ShouldBe(rows);
        using var delivery = await search.ClientAsync(ApiKeyClass.Delivery);
        (await RefusedAsync(delivery)).ShouldBe(HttpStatusCode.NotFound);

        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Searched), Token);
        await QueuedAsync(search, 2);
        await search.PumpAsync();

        (await FindAsync(editor, "event", "lighthouse", status: QueryStatus.Draft)).ShouldBe([id]);
        (await FindAsync(editor, "event", "harbour")).ShouldBe([id]);
    }

    [Fact]
    public async Task ARetiredComponentOfTheSameNameLeavesTheTypeIndexed()
    {
        const string component = """{ "components": [{ "name": "event", "id": "tevent01", "retired": true, "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";
        await using var search = new SearchHost();
        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Searched).AddRuntimeDefinitions(component), Token);
        await QueuedAsync(search, 1);
        await search.PumpAsync();
        var editor = await search.EditorAsync();

        var id = await PublishedAsync(editor, "Harbour");
        await search.PumpAsync();

        (await FindAsync(editor, "event", "harbour")).ShouldBe([id]);
    }

    [Fact]
    public async Task ARebuildOfEveryTypeKeepsTheRowsOfARetiredTypeAndRowsWrittenSinceItBegan()
    {
        await using var search = new SearchHost();
        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Searched), Token);
        await QueuedAsync(search, 1);
        var editor = await search.EditorAsync();
        await PublishedAsync(editor, "Harbour");
        await search.PumpAsync();
        var rows = await RowsAsync();
        rows.ShouldBeGreaterThan(0);

        await search.Host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(Retired), Token);
        search.Host.Time.Advance(TimeSpan.FromMinutes(1));
        await RebuildAllAsync();
        (await RowsAsync()).ShouldBe(rows);

        // A run that began before the rows were written, on a model that did not have the type searched yet.
        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Plain), Token);
        search.Host.Time.Advance(TimeSpan.FromMinutes(-10));
        await RebuildAllAsync();
        (await RowsAsync()).ShouldBe(rows);

        search.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await RebuildAllAsync();
        (await RowsAsync()).ShouldBe(0);

        async Task<int> RowsAsync() => (await search.EveryRowAsync()).Count(row => row.Type == "event");

        async Task RebuildAllAsync()
        {
            await using var scope = search.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            using var system = SystemOperation.Begin(services.GetRequiredService<IOperationContextAccessor>(), services.GetRequiredService<TimeProvider>(), Origin.Job, new SiteId(DefaultSite.Id));
            await services.GetRequiredService<SearchIndexer>().RebuildAsync(null, new SiteId(DefaultSite.Id), Token);
        }
    }

    [Fact]
    public async Task ARebuildIsQueuedInEachSiteWhereThePluginIsOnAndForNoTypeThatStaysAsItWas()
    {
        await using var search = new SearchHost();
        var second = await search.SiteAsync();
        var off = await search.SiteAsync();
        await search.SetEnabledAsync(off, enabled: false);
        await search.PumpAsync();
        var before = (await RebuildsAsync(search)).Count;

        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Plain), Token);
        await search.Host.SwapSchemaAsync(schema => schema.AddSchemaJson(Searched), Token);
        await QueuedAsync(search, 2);

        var queued = await RebuildsAsync(search);
        queued.Count.ShouldBe(before + 2);
        var jobs = queued.Where(job => job.Payload.Contains("event", StringComparison.Ordinal)).ToList();
        jobs.Select(job => job.SiteId).ShouldBe([DefaultSite.Id, second], ignoreOrder: true);
    }

    private static async Task<Guid> PublishedAsync(TestActor editor, string title)
    {
        var id = (Guid)(await editor.Content().CreateAsync("event", new ContentDocument { ["title"] = title }, Token))["id"]!;
        await editor.Content().PublishAsync("event", id, cancellationToken: Token);
        return id;
    }

    private static async Task<HttpStatusCode> RefusedAsync(HttpClient delivery)
    {
        using var response = await delivery.GetAsync(new Uri("/api/delivery/v1/event?q=harbour", UriKind.Relative), Token);
        return response.StatusCode;
    }

    // The jobs are queued after the swap, in the background.
    private static async Task QueuedAsync(SearchHost search, int jobs)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        while (search.Logs.Of(9384).Count < jobs)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }
    }

    private static async Task<List<Job>> RebuildsAsync(SearchHost search)
    {
        await using var scope = search.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().AsNoTracking().Where(job => job.Type == SearchRebuildJob.Type).ToListAsync(Token);
    }
}
