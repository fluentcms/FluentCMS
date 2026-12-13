using System.Data.Common;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Sites;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Search.Tests.SearchTesting;

namespace FluentCMS.Plugins.Search.Tests;

// A rebuild that runs beside the events of an entry writes the index at the version it read, so a change indexed between
// its read and its write is not overwritten with the older text, and a removal is not undone (#4055). The rebuild is held
// inside its own command or transaction while the test changes the entry and delivers the events, then goes on.
public sealed class SearchRevisionTests
{
    public static TheoryData<string> Holds => ["read", "insert", "update"];

    [Theory]
    [MemberData(nameof(Holds))]
    public async Task AnEditIndexedWhileARebuildRunsIsNotOverwrittenWithTheOlderText(string hold)
    {
        var at = new RebuildHold(hold == "read" ? RebuildHold.Point.Read : RebuildHold.Point.Save);
        await using var search = new SearchHost(at.Register);
        var editor = await search.EditorAsync();
        var articles = editor.Content<Article>();
        var article = await articles.CreateAsync(new Article { Title = "Original words" }, Token);
        await search.PumpAsync();

        // What the rebuild then inserts, or the older rows it then changes.
        if (hold == "insert")
        {
            await search.ClearIndexAsync();
        }
        else if (hold == "update")
        {
            await ChangeRowsAsync(search, article.Id, rows => rows.SetProperty(entry => entry.Version, 0).SetProperty(entry => entry.Text, entry => entry.Field == SearchModel.HeadField ? "" : "stale"));
        }

        await RebuildAsync(search, at, async () =>
        {
            await articles.UpdateAsync(article.Id, new Article { Title = "Fresh words" }, article.Version, Token);
            await search.PumpAsync();
        });

        at.Passed.ShouldBeTrue();
        (await FindAsync(editor, "article", "fresh", status: QueryStatus.Draft)).ShouldBe([article.Id]);
        (await FindAsync(editor, "article", "original", status: QueryStatus.Draft)).ShouldBeEmpty();
        (await FindAsync(editor, "article", "stale", status: QueryStatus.Draft)).ShouldBeEmpty();
        (await search.EveryRowAsync()).Where(entry => entry.State == SearchStates.Draft).ShouldAllBe(entry => entry.Version == article.Version + 1);
    }

    // The rebuild reads the published version, and the entry is trashed or unpublished before it writes it.
    [Theory]
    [InlineData("trash")]
    [InlineData("unpublish")]
    public async Task ARemovalIndexedWhileARebuildRunsIsNotUndoneByTheOlderText(string removal)
    {
        var at = new RebuildHold(RebuildHold.Point.Read, occurrence: 2);
        await using var search = new SearchHost(at.Register);
        var editor = await search.EditorAsync();
        var articles = editor.Content<Article>();
        var article = await articles.CreateAsync(new Article { Title = "Doomed words" }, Token);
        await articles.PublishAsync(article.Id, cancellationToken: Token);
        await search.PumpAsync();
        (await FindAsync(editor, "article", "doomed")).ShouldBe([article.Id]);

        await RebuildAsync(search, at, async () =>
        {
            if (removal == "trash")
            {
                await articles.DeleteAsync(article.Id, Token);
            }
            else
            {
                await articles.UnpublishAsync(article.Id, cancellationToken: Token);
            }

            await search.PumpAsync();
        });

        at.Passed.ShouldBeTrue();
        (await FindAsync(editor, "article", "doomed")).ShouldBeEmpty();
        (await search.RowsAsync()).Where(entry => entry.State == SearchStates.Published).ShouldBeEmpty();
        if (removal == "trash")
        {
            (await search.RowsAsync()).ShouldBeEmpty();

            // A restore leaves the versions as they were, and is indexed again at them.
            await articles.RestoreAsync(article.Id, Token);
            await search.PumpAsync();
            (await FindAsync(editor, "article", "doomed")).ShouldBe([article.Id]);
        }
        else
        {
            (await FindAsync(editor, "article", "doomed", status: QueryStatus.Draft)).ShouldBe([article.Id]);
        }
    }

    [Fact]
    public async Task AnOlderWriteIsSkippedAndAWriteWithoutAVersionKeepsTheStoredOne()
    {
        await using var search = new SearchHost();
        var document = Guid.CreateVersion7();
        await using var scope = search.Services.CreateAsyncScope();
        var store = new SearchStore(scope.ServiceProvider.GetRequiredService<PluginDbContext<SearchPlugin>>(), search.Host.Time);
        SearchRow Row(string? text, int? version) =>
            new(document, "en", SearchStates.Draft, "article", DefaultSite.Id, text is null ? null : new Dictionary<string, string> { ["title"] = text }, version);

        (await store.WriteAsync([Row("newer", 3)], Token)).ShouldBe(1);
        (await store.WriteAsync([Row("older", 2)], rebuild: true, Token)).ShouldBe(0);
        (await store.WriteAsync([Row("older", 2)], Token)).ShouldBe(0);
        (await store.WriteAsync([Row("same", null)], Token)).ShouldBe(1);
        (await search.RowsAsync()).ShouldHaveSingleItem().ShouldSatisfyAllConditions(entry => entry.Text.ShouldBe("same"), entry => entry.Version.ShouldBe(3));

        // A removal keeps its version in the head, which a rebuild's write at that version does not undo and an event's does.
        (await store.RemoveDocumentAsync(document, "en", 3, Token)).ShouldBe(1);
        (await store.WriteAsync([Row("again", 3)], rebuild: true, Token)).ShouldBe(0);
        (await search.RowsAsync()).ShouldBeEmpty();
        (await search.EveryRowAsync()).ShouldHaveSingleItem().ShouldSatisfyAllConditions(entry => entry.Field.ShouldBe(SearchModel.HeadField), entry => entry.Version.ShouldBe(3));
        (await store.WriteAsync([Row("restored", 3)], Token)).ShouldBe(1);
        (await search.RowsAsync()).ShouldHaveSingleItem().Text.ShouldBe("restored");
    }

    // The rebuild of the default site, with the hold on its own context only, so that the events the test delivers while it
    // is held write as usual.
    private static async Task RebuildAsync(SearchHost search, RebuildHold at, Func<Task> meanwhile)
    {
        await using var scope = search.Services.CreateAsyncScope();
        at.Context = scope.ServiceProvider.GetRequiredService<PluginDbContext<SearchPlugin>>();
        at.At = meanwhile;
        using var system = SystemOperation.Begin(scope.ServiceProvider.GetRequiredService<IOperationContextAccessor>(), scope.ServiceProvider.GetRequiredService<TimeProvider>(), Origin.Job, new SiteId(DefaultSite.Id));
        await scope.ServiceProvider.GetRequiredService<SearchIndexer>().RebuildAsync("article", new SiteId(DefaultSite.Id), Token);
    }

    private static async Task ChangeRowsAsync(SearchHost search, Guid document, Action<UpdateSettersBuilder<SearchEntry>> change)
    {
        await using var scope = search.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PluginDbContext<SearchPlugin>>().Set<SearchEntry>().Where(entry => entry.DocumentId == document).ExecuteUpdateAsync(change, Token);
    }
}

// Runs At once, on the context given: at the read of the rows a write of the store starts with, which a rebuild does after
// it read the entries, or as the transaction of the store's save starts, after the store decided what to write.
internal sealed class RebuildHold(RebuildHold.Point point, int occurrence = 1) : IDbCommandInterceptor, IDbTransactionInterceptor
{
    private int _seen;

    public enum Point
    {
        Read,
        Save,
    }

    public DbContext? Context { get; set; }

    public Func<Task>? At { get; set; }

    public bool Passed { get; private set; }

    public void Register(Testing.FluentCmsTestHost host) =>
        host.Configure(cms => cms.Services.ConfigureDbContext<PluginDbContext<SearchPlugin>>(options => options.AddInterceptors(this)));

    public async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (point == Point.Read && command.CommandText.StartsWith("SELECT", StringComparison.Ordinal) && command.CommandText.Contains("\"text\"", StringComparison.Ordinal))
        {
            await PassAsync(eventData.Context);
        }

        return result;
    }

    public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        if (point == Point.Save)
        {
            await PassAsync(eventData.Context);
        }

        return result;
    }

    private async Task PassAsync(DbContext? context)
    {
        if (At is { } at && context is not null && context == Context && ++_seen == occurrence)
        {
            At = null;
            await at();
            Passed = true;
        }
    }
}
