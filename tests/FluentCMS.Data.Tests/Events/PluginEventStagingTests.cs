using FluentCMS.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Events;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Data.Tests.Jobs;
using FluentCMS.Data.Tests.Migrations;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Events;
using FluentCMS.Plugins;
using FluentCMS.Plugins.Webhooks;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Events;

// ADR 0018: PluginDbContext<T>.StageEventAsync records an event in the plugin's own transaction. The rows of the plugin are
// the preferences of the workflows plugin, which are a user id and a flag.
public sealed class PluginEventStagingTests : IAsyncLifetime
{
    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly Seen _seen = new();
    private readonly JobFaults _faults = new();
    private readonly StopAtCommit _stop;
    private readonly IHost _host;

    public PluginEventStagingTests()
    {
        _stop = new StopAtCommit(_faults);
        _host = NewHost();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);

    public ValueTask DisposeAsync()
    {
        _host.Dispose();
        _database.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AnEventStagedWithAWriteIsDeliveredOnceTheTransactionCommits()
    {
        await WriteAsync(async database =>
        {
            await using var transaction = await database.BeginWriteAsync(Token);
            database.Add(Row());
            await database.StageEventAsync(new Ping("staged"), Token);
            await database.SaveChangesAsync(Token);

            _seen.Calls.ShouldBeEmpty();
            (await DrainAsync(_host)).ShouldBe(0);
            await transaction.CommitAsync(Token);
        });

        _seen.Calls.ShouldBe(["ping"]);
        (await DrainAsync(_host)).ShouldBe(1);

        _seen.Calls.ShouldBe(["ping", "ping-outbox"]);
        _seen.Of<Ping>().ShouldAllBe(ping => ping.Note == "staged" && ping.Source.SiteId == DefaultSite.Id && ping.Source.Origin == Origin.Job);
        _seen.Of<Ping>().Select(ping => ping.EventId).Distinct().Count().ShouldBe(1);
        (await RowsAsync()).ShouldBe(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEventOfATransactionThatRollsBackIsNeverDelivered(bool told)
    {
        await WriteAsync(async database =>
        {
            await using (var transaction = await database.BeginWriteAsync(Token))
            {
                database.Add(Row());
                await database.SaveChangesAsync(Token);
                await database.StageEventAsync(new Ping("rolled back"), Token);
                if (told)
                {
                    await transaction.RollbackAsync(Token);
                }
            }

            // The next transaction of the same context, on the same connection of the pool, tells of its own event alone.
            database.ChangeTracker.Clear();
            await using var next = await database.BeginWriteAsync(Token);
            await database.StageEventAsync(new Ping2("committed"), Token);
            await next.CommitAsync(Token);
        });

        await DrainAsync(_host);
        _seen.Calls.ShouldBe(["ping2", "ping2-outbox"]);
        (await OutboxAsync()).ShouldHaveSingleItem().Handler.ShouldBe("ping2");
        (await RowsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task AStopBetweenTheCommitAndTheDeliveryLeavesTheEventForTheNextStart()
    {
        _stop.Armed = true;
        await StageAsync(new Ping("before the stop"));
        _stop.Armed = false;
        _faults.Recover();
        (await OutboxAsync()).ShouldHaveSingleItem().Status.ShouldBe(OutboxStatus.Pending);
        _seen.Calls.ShouldNotContain("ping-outbox");

        using var restarted = NewHost();
        (await restarted.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token)).ShouldBeTrue();
        (await DrainAsync(restarted)).ShouldBe(1);

        _seen.Calls.Count(call => call == "ping-outbox").ShouldBe(1);
        (await OutboxAsync()).ShouldHaveSingleItem().Status.ShouldBe(OutboxStatus.Delivered);
        (await RowsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task StagedEventsAreDeliveredInTheOrderOfTheCommitsAmongThoseOfCore()
    {
        var first = await CreateAsync("One");
        await StageAsync(new Ping("a"), new Ping2("b"), new Ping("c"));
        var second = await CreateAsync("Two");
        _seen.Calls.Clear();
        _seen.Events.Clear();

        await DrainAsync(_host);

        _seen.Events.Select(heard => heard switch
        {
            EntryDraftSavedEvent saved => saved.EntryId.ToString(),
            Ping ping => ping.Note,
            Ping2 ping => ping.Note,
            _ => "?",
        }).ShouldBe([first.ToString(), "a", "b", "c", second.ToString()]);
    }

    [Fact]
    public async Task AHandlerThatFailsGetsTheStagedEventAgainUnderTheSameKey()
    {
        _seen.Behavior = (_, delivery) => delivery?.Attempt == 1 ? throw new InvalidOperationException("not yet") : Task.CompletedTask;
        await StageAsync(new Ping("again"));

        await DrainAsync(_host);

        _seen.Deliveries.Select(delivery => delivery.Attempt).ShouldBe([1, 2]);
        _seen.Deliveries.Select(delivery => delivery.Key).Distinct().Count().ShouldBe(1);
        (await OutboxAsync()).ShouldHaveSingleItem().Status.ShouldBe(OutboxStatus.Delivered);
    }

    // On SQLite each write holds the one write lock while it stages, so a second connection would wait for its own caller.
    [Fact]
    public async Task WritesThatStageAtOnceEachCommitAndDeliverTheirEvent()
    {
        var notes = Enumerable.Range(0, 8).Select(at => $"note-{at}").ToList();
        await Task.WhenAll(notes.Select(note => Task.Run(() => StageAsync(new Ping(note)), Token)));

        await DrainAsync(_host);

        _seen.Events.OfType<Ping>().Where(ping => ping.Note.StartsWith("note-", StringComparison.Ordinal)).GroupBy(ping => ping.Note).Select(group => (group.Key, group.Count()))
            .ShouldBe(notes.Select(note => (note, 2)), ignoreOrder: true);
        (await RowsAsync()).ShouldBe(8);
    }

    // The commit has let the write lock go by the time the handlers run.
    [Fact]
    public async Task AnInProcessHandlerMayWriteWhileItIsToldOfAStagedEvent()
    {
        var created = Guid.Empty;
        _seen.Behavior = async (message, delivery) =>
        {
            if (message is Ping && delivery is null)
            {
                created = await CreateAsync("From a handler");
            }
        };

        await StageAsync(new Ping("write"));

        created.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task ASavepointThatIsRolledBackTakesTheEventsStagedSinceWithIt()
    {
        await WriteAsync(async database =>
        {
            await using var transaction = await database.BeginWriteAsync(Token);
            var (kept, undone) = (new Ping("kept"), new Ping("undone"));
            await database.StageEventAsync(kept, Token);
            await transaction.CreateSavepointAsync("before", Token);
            await database.StageEventAsync(undone, Token);
            await transaction.RollbackToSavepointAsync("before", Token);
            await database.StageEventAsync(kept, Token);
            await database.StageEventAsync(new Ping("after"), Token);
            await transaction.CommitAsync(Token);
        });

        _seen.Of<Ping>().Select(ping => ping.Note).ShouldBe(["kept", "after"]);
        (await DrainAsync(_host)).ShouldBe(2);
        _seen.Of<Ping>().Select(ping => ping.Note).ShouldBe(["kept", "after", "kept", "after"]);
    }

    // The rollback to a savepoint reads nothing, so a database that does not answer then loses no event of the commit.
    [Fact]
    public async Task AnEventStagedBeforeASavepointIsToldOfThoughNothingCouldBeReadAsItRolledBack()
    {
        await WriteAsync(async database =>
        {
            await using var transaction = await database.BeginWriteAsync(Token);
            await database.StageEventAsync(new Ping("kept"), Token);
            await transaction.CreateSavepointAsync("before", Token);
            await database.StageEventAsync(new Ping("undone"), Token);
            _faults.FailEverything();
            _ = await Record.ExceptionAsync(() => transaction.RollbackToSavepointAsync("before", Token));
            _faults.Recover();
            await transaction.CommitAsync(Token);
        });

        _seen.Of<Ping>().Select(ping => ping.Note).ShouldBe(["kept"]);
        (await DrainAsync(_host)).ShouldBe(1);
        _seen.Of<Ping>().Select(ping => ping.Note).ShouldBe(["kept", "kept"]);
    }

    // EF puts a savepoint before each save in a transaction and goes back to it when the save fails.
    [Fact]
    public async Task ASaveThatFailsAfterAnEventWasStagedLeavesTheEventToTheTransaction()
    {
        var row = Row();
        await WriteAsync(async database =>
        {
            await using var transaction = await database.BeginWriteAsync(Token);
            database.Add(row);
            await database.SaveChangesAsync(Token);
            await database.StageEventAsync(new Ping("staged"), Token);
            await database.StageEventAsync(new Aside("nobody knows whether it was undone"), Token);
            database.ChangeTracker.Clear();
            database.Add(new WorkflowPreference { UserId = row.UserId });
            await Should.ThrowAsync<DbUpdateException>(() => database.SaveChangesAsync(Token));
            await transaction.CommitAsync(Token);
        });

        (await DrainAsync(_host)).ShouldBe(1);
        _seen.Calls.ShouldBe(["ping", "ping-outbox"]);
        (await RowsAsync()).ShouldBe(1);
    }

    // EF sets no savepoint for raw SQL. PostgreSQL gives the transaction up when such a statement fails and answers a commit
    // with a rollback and no error, and the other databases go on.
    [Fact]
    public async Task AStatementThatFailedLeavesNoEventToldOfThatTheCommitDoesNotKeep()
    {
        var row = Row();
        Exception? refused = null;
        await WriteAsync(async database =>
        {
            await using var transaction = await database.BeginWriteAsync(Token);
            database.Add(row);
            await database.SaveChangesAsync(Token);
            await database.StageEventAsync(new Ping("staged"), Token);
            await database.StageEventAsync(new Aside("staged"), Token);
            (await Record.ExceptionAsync(() => database.Database.ExecuteSqlRawAsync("INSERT INTO cms_workflows_preference (user_id) SELECT user_id FROM cms_workflows_preference", Token))).ShouldNotBeNull();
            refused = await Record.ExceptionAsync(() => transaction.CommitAsync(Token));
        });

        var kept = await RowsAsync() == 1;
        kept.ShouldBe(!TestProvider.IsPostgreSql);
        (await OutboxAsync()).Count.ShouldBe(kept ? 1 : 0);
        _seen.Calls.ShouldBe(kept ? ["ping", "aside"] : []);
        if (kept)
        {
            refused.ShouldBeNull();
        }
        else
        {
            // The read before the commit, in the transaction that the failed statement aborted.
            refused.ShouldBeOfType<PostgresException>().SqlState.ShouldBe(PostgresErrorCodes.InFailedSqlTransaction);
        }
    }

    [Fact]
    public async Task AnEventUndoneBySavepointsPastTheContextIsNotToldOf()
    {
        await WriteAsync(async database =>
        {
            await using var transaction = await database.BeginWriteAsync(Token);
            await database.StageEventAsync(new Ping("kept"), Token);
            var inner = database.Database.CurrentTransaction!.GetDbTransaction();
            await inner.SaveAsync("past", Token);
            var again = new Ping("staged again");
            await database.StageEventAsync(new Ping("undone"), Token);
            await database.StageEventAsync(again, Token);
            await inner.RollbackAsync("past", Token);
            await database.StageEventAsync(again, Token);
            await transaction.CommitAsync(Token);
        });

        (await DrainAsync(_host)).ShouldBe(2);
        _seen.Of<Ping>().Select(ping => ping.Note).ShouldBe(["kept", "staged again", "kept", "staged again"]);
    }

    // The event of the slower transaction was staged first, so its row comes before one that is delivered already.
    [Fact]
    public async Task AnEventThatCommitsAfterALaterOneWasDeliveredIsDeliveredToo()
    {
        Assert.SkipWhen(TestProvider.IsSqlite, TestProvider.ServerOnlyReason("two writes at once"));

        await WriteAsync(async database =>
        {
            await using var transaction = await database.BeginWriteAsync(Token);
            await database.StageEventAsync(new Ping("slow"), Token);
            await StageAsync(new Ping("quick"));
            (await DrainAsync(_host)).ShouldBe(1);
            _seen.Of<Ping>().ShouldAllBe(ping => ping.Note == "quick");
            await transaction.CommitAsync(Token);
        });

        (await DrainAsync(_host)).ShouldBe(1);
        (await OutboxAsync()).Select(row => row.Payload.Contains("slow", StringComparison.Ordinal)).ShouldBe([true, false]);
        _seen.Of<Ping>().Count(ping => ping.Note == "slow").ShouldBe(2);
    }

    [Fact]
    public async Task AnEventStagedTwiceIsOneEventAndSavesNothingTheContextTracks()
    {
        await WriteAsync(async database =>
        {
            var message = new Ping("one");
            await using var transaction = await database.BeginWriteAsync(Token);
            database.Add(Row());
            await database.StageEventAsync(message, Token);
            await database.StageEventAsync(message, Token);
            await transaction.CommitAsync(Token);
        });

        (await DrainAsync(_host)).ShouldBe(1);
        _seen.Calls.ShouldBe(["ping", "ping-outbox"]);
        (await RowsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ASynchronousCommitTellsTheHandlersToo()
    {
        await WriteAsync(async database =>
        {
            await using var transaction = await database.BeginWriteAsync(Token);
            await database.StageEventAsync(new Ping("kept"), Token);
#pragma warning disable CA1849 // What is tested.
            transaction.CreateSavepoint("before");
            await database.StageEventAsync(new Ping("undone"), Token);
            transaction.RollbackToSavepoint("before");
            transaction.Commit();
#pragma warning restore CA1849
        });

        _seen.Calls.ShouldBe(["ping"]);
        (await DrainAsync(_host)).ShouldBe(1);
        _seen.Of<Ping>().ShouldAllBe(ping => ping.Note == "kept");
    }

    // Core does not see that commit, so only the rows tell of it.
    [Fact]
    public async Task ATransactionCommittedOutsideTheContextLeavesTheEventToTheOutbox()
    {
        await WriteAsync(async database =>
        {
            await database.Database.OpenConnectionAsync(Token);
            await using var transaction = await database.Database.GetDbConnection().BeginTransactionAsync(Token);
            await database.Database.UseTransactionAsync(transaction, Token);
            await database.StageEventAsync(new Ping("elsewhere"), Token);
            await transaction.CommitAsync(Token);
        });

        _seen.Calls.ShouldBeEmpty();
        (await _host.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token)).ShouldBeTrue();
        (await DrainAsync(_host)).ShouldBe(1);
        _seen.Calls.ShouldBe(["ping-outbox"]);
    }

    // The workers of the queue of the webhooks plugin are read from the configuration, which this provider does not have, so
    // it can ask nobody to drain the outbox. What commits is told here and delivered by the next sweep of a host.
    [Fact]
    public async Task AnEventIsStagedWhereTheServicesOfAHostAreMissing()
    {
        await using (var services = _database.CreateServices(ArticleSchemas.Titled, Configure(cms => cms.AddPlugin<WebhooksPlugin>())))
        {
            services.GetService<IConfiguration>().ShouldBeNull();
            await using var scope = services.CreateAsyncScope();
            using var system = Begin(scope.ServiceProvider);
            var database = scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>();
            await using var transaction = await database.BeginWriteAsync(Token);
            await database.StageEventAsync(new Ping("no host"), Token);
            await transaction.CommitAsync(Token);
        }

        _seen.Calls.ShouldBe(["ping"]);
        (await _host.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token)).ShouldBeTrue();
        (await DrainAsync(_host)).ShouldBe(1);
        _seen.Calls.ShouldBe(["ping", "ping-outbox"]);
    }

    [Fact]
    public async Task AnEventIsStagedInATransactionAloneAndPublishedOutsideOneAlone()
    {
        await WriteAsync(async database => (await Should.ThrowAsync<InvalidOperationException>(() => database.StageEventAsync(new Ping("no"), Token))).Message.ShouldContain("BeginWriteAsync"));

        await using var scope = _host.Services.CreateAsyncScope();
        using var system = Begin(scope.ServiceProvider);
        var context = scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>();
        var events = scope.ServiceProvider.GetRequiredService<IEventBus>();
        await using (await context.BeginWriteAsync(Token))
        {
            (await Should.ThrowAsync<InvalidOperationException>(async () => await events.PublishAsync(new Ping("no"), Token))).Message.ShouldStartWith("FCMS2602");
        }

        await events.PublishAsync(new Ping("published"), Token);
        _seen.Of<Ping>().ShouldHaveSingleItem().Note.ShouldBe("published");
        (await DrainAsync(_host)).ShouldBe(1);
    }

    private static WorkflowPreference Row() => new() { UserId = Guid.CreateVersion7(), Email = true };

    private static async Task<int> DrainAsync(IHost host)
    {
        var delivered = 0;
        while (await host.Services.GetRequiredService<OutboxDrainer>().DrainAsync(Token) is > 0 and var count)
        {
            delivered += count;
        }

        return delivered;
    }

    private static IDisposable Begin(IServiceProvider services) =>
        SystemOperation.Begin(services.GetRequiredService<IOperationContextAccessor>(), services.GetRequiredService<TimeProvider>(), Origin.Job, new SiteId(DefaultSite.Id));

    private IHost NewHost() => _database.CreateHost(
        ArticleSchemas.Titled,
        "Production",
        GeneratedMigrations.CompileFirst(ArticleSchemas.Titled),
        configure: Configure());

    private Action<FluentCmsBuilder> Configure(Action<FluentCmsBuilder>? more = null) => EventRegistrations.Outbox(_seen, cms =>
    {
        cms.AddPlugin<WorkflowsPlugin>();
        cms.Events.Handlers.Timeout = TimeSpan.FromMinutes(1);
        cms.Events.AddHandler<Ping, PingHandler>();
        cms.Events.AddHandler<Ping2, Ping2Handler>();
        cms.Events.AddHandler<Aside, AsideHandler>();
        cms.Events.AddOutboxHandler<Ping, PingOutbox>("ping");
        cms.Events.AddOutboxHandler<Ping2, Ping2Outbox>("ping2");
        cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(_faults));
        cms.Services.ConfigureDbContext<PluginDbContext<WorkflowsPlugin>>(options => options.AddInterceptors(_stop));
        more?.Invoke(cms);
    });

    // A row of the plugin and the events, in one transaction.
    private Task StageAsync(params CmsEvent[] events) => WriteAsync(async database =>
    {
        await using var transaction = await database.BeginWriteAsync(Token);
        database.Add(Row());
        await database.SaveChangesAsync(Token);
        foreach (var message in events)
        {
            await database.StageEventAsync(message, Token);
        }

        await transaction.CommitAsync(Token);
    });

    private async Task WriteAsync(Func<PluginDbContext<WorkflowsPlugin>, Task> write)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        using var system = Begin(scope.ServiceProvider);
        await write(scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>());
    }

    private async Task<Guid> CreateAsync(string title)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        using var system = Begin(scope.ServiceProvider);
        return (Guid)(await scope.ServiceProvider.GetRequiredService<IContentService>().CreateAsync("article", new ContentDocument { ["title"] = title }, Token))["id"]!;
    }

    private async Task<int> RowsAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>().Set<WorkflowPreference>().CountAsync(Token);
    }

    private async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<OutboxMessage>().AsNoTracking().OrderBy(row => row.Sequence).ToListAsync(Token);
    }
}
