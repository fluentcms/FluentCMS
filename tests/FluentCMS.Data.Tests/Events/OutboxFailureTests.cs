using System.Collections.Concurrent;
using System.Data.Common;
using FluentCMS.Content;
using FluentCMS.Core.Events;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Data.Tests.Jobs;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Events;
using FluentCMS.Hooks;
using FluentCMS.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Events;

// Failures injected at the stage of the outbox row, at the commit, at the settle of a delivery, in the lease of a worker
// that is still running, and in the process that delivers.
public sealed class OutboxFailureTests
{
    private static ContentDocument Titled(string title) => new() { ["title"] = title };

    private static Task<int> DrainAsync(IServiceProvider instance) =>
        instance.GetRequiredService<OutboxDrainer>().DrainAsync(Token);

    private static Action<FluentCMS.Core.DependencyInjection.FluentCmsBuilder> Fast(Action<FluentCMS.Core.DependencyInjection.FluentCmsBuilder>? more = null) => cms =>
    {
        cms.Events.AddOutboxHandler<EntryDraftSavedEvent, SavedOutbox>("saved-outbox");
        cms.Events.Outbox.RetryBaseDelay = TimeSpan.Zero;
        cms.Events.Outbox.RetryMaxDelay = TimeSpan.Zero;
        cms.Events.Outbox.RetryJitter = 0;
        more?.Invoke(cms);
    };

    private sealed class CommitFault : DbTransactionInterceptor
    {
        public volatile bool Armed;

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            Armed ? throw new InvalidOperationException("The database went away at the commit.") : ValueTask.FromResult(result);
    }

    // Holds its delivery past the cut-off, then uses the scope it was built in and records what that did.
    private sealed class ScopeProbe
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<Exception?> _used = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Exception?> Used => _used.Task;

        public ScopeMarker? Marker { get; set; }

        public void Release() => _gate.SetResult();

        public async ValueTask HoldThenUseAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            await _gate.Task;
            try
            {
                cancellationToken.IsCancellationRequested.ShouldBeTrue();
                await services.GetRequiredService<SystemDbContext>().Set<OutboxMessage>().CountAsync(CancellationToken.None);
                _used.SetResult(null);
            }
            catch (Exception exception)
            {
                _used.SetResult(exception);
            }
        }
    }

    private sealed class ScopeMarker : IAsyncDisposable
    {
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Disposed => _disposed.Task;

        public ValueTask DisposeAsync()
        {
            _disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ProbingOutbox(ScopeProbe probe, ScopeMarker marker, IServiceProvider services) : IOutboxEventHandler<EntryDraftSavedEvent>
    {
        public ValueTask HandleAsync(EntryDraftSavedEvent message, EventDelivery delivery, CancellationToken cancellationToken)
        {
            probe.Marker = marker;
            return probe.HoldThenUseAsync(services, cancellationToken);
        }
    }

    private sealed class PoisoningHandler(CmsDbContext context) : IEventHandler<EntryDraftSavedEvent>
    {
        public ValueTask HandleAsync(EntryDraftSavedEvent message, CancellationToken cancellationToken)
        {
            context.Add(new Site { Name = "Duplicate", Slug = "a", DefaultLocale = "en", CreatedAt = DateTimeOffset.UtcNow });
            throw new InvalidOperationException("The handler left a mess in the context.");
        }
    }

    // Each attempt the drain starts is the update that adds one to the attempts of the row.
    private sealed class AttemptStarts : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (result == 1 && command.CommandText.Contains("cms_outbox", StringComparison.Ordinal) && command.CommandText.Contains($"{TestProvider.Quote("attempts")} + 1", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
            }

            return ValueTask.FromResult(result);
        }
    }

    // The cut-off of a delivery is armed before the thread pool runs the handler, so on a busy machine it can come before the
    // handler starts, which puts the delivery back. This holds each cut-off until the handler of every attempt started has
    // been called, so that every cut-off is of a handler that ran too long.
    private sealed class CutOffAfterTheCall(TimeSpan cutOff, Func<bool> called) : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != cutOff)
            {
                return base.CreateTimer(callback, state, dueTime, period);
            }

            ITimer? timer = null;
            timer = base.CreateTimer(_ =>
            {
                if (called())
                {
                    callback(state);
                    return;
                }

                try
                {
                    timer!.Change(TimeSpan.FromMilliseconds(5), Timeout.InfiniteTimeSpan);
                }
                catch (ObjectDisposedException)
                {
                }
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            timer.Change(dueTime, period);
            return timer;
        }
    }

    // Never fires the timer of a CancellationTokenSource, whose state is the source itself, as a busy timer queue can leave the
    // timer of a handler's own limit behind its cut-off.
    private sealed class LateLimits(TimeProvider clock) : TimeProvider
    {
        private int _held;

        // So that the test fails, rather than passes for nothing, once no limit timer is held back.
        public int Held => Volatile.Read(ref _held);

        public override long TimestampFrequency => clock.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();

        public override long GetTimestamp() => clock.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (state is not CancellationTokenSource)
            {
                return clock.CreateTimer(callback, state, dueTime, period);
            }

            Interlocked.Increment(ref _held);
            return clock.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    // Whether the handler's token was cancelled when the drain wrote the failure of its delivery.
    private sealed class ToldAtSettle(Seen seen) : DbCommandInterceptor
    {
        public bool? Told { get; private set; }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (result == 1 && !seen.Tokens.IsEmpty && command.CommandText.Contains("cms_outbox", StringComparison.Ordinal) && command.CommandText.Contains(TestProvider.Quote("last_error"), StringComparison.Ordinal))
            {
                Told = seen.Tokens.Single().IsCancellationRequested;
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class OpenConnections : DbConnectionInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Interlocked.Increment(ref _count);

        public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return Task.CompletedTask;
        }

        public override void ConnectionClosed(DbConnection connection, ConnectionEndEventData eventData) => Interlocked.Decrement(ref _count);

        public override Task ConnectionClosedAsync(DbConnection connection, ConnectionEndEventData eventData)
        {
            Interlocked.Decrement(ref _count);
            return Task.CompletedTask;
        }
    }

    private sealed class SecondOwner
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Told { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class SecondOwnerOutbox(SecondOwner second) : IOutboxEventHandler<EntryDraftSavedEvent>
    {
        public async ValueTask HandleAsync(EntryDraftSavedEvent message, EventDelivery delivery, CancellationToken cancellationToken)
        {
            await using var told = cancellationToken.Register(() => second.Told.TrySetResult());
            second.Entered.TrySetResult();
            await second.Told.Task;
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    // The writes that end a delivery and the reads of the drain, by kind, with what a test does before each runs.
    private sealed class EndingWrites : DbCommandInterceptor
    {
        public const string Settle = "settle";
        public const string Release = "release";
        public const string Failure = "failure";
        public const string Read = "read";

        public ConcurrentQueue<string> Written { get; } = new();

        // So that a write nothing waits for has left the database before the test deletes it.
        public OpenConnections Connections { get; } = new();

        public Func<string, CancellationToken, Task>? Writing { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("cms_outbox", StringComparison.Ordinal) && Writing is { } writing)
            {
                await writing(Read, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }

            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (KindOf(command) is { } kind && Writing is { } writing)
            {
                await writing(kind, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }

            return result;
        }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (KindOf(command) is { } kind)
            {
                Written.Enqueue(kind);
            }

            return ValueTask.FromResult(result);
        }

        private static string? KindOf(DbCommand command)
        {
            var text = command.CommandText;
            if (!text.StartsWith("UPDATE", StringComparison.Ordinal) || !text.Contains("cms_outbox", StringComparison.Ordinal))
            {
                return null;
            }

            return text.Contains(TestProvider.Quote("delivered_at"), StringComparison.Ordinal) ? Settle
                : text.Contains(TestProvider.Quote("last_error"), StringComparison.Ordinal) ? Failure
                : text.Contains($"{TestProvider.Quote("attempts")} - 1", StringComparison.Ordinal) ? Release
                : null;
        }
    }

    // The time of day moved on by hand, with the timers of the system.
    private sealed class ShiftedClock : TimeProvider
    {
        private long _ticks;

        public void Shift(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _ticks));
    }

    // Holds back every work item the drain hands off, as a starved thread pool would, until the test lets them all run late.
    private sealed class HeldHandOffs
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _handed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<Task> _late = new();

        public int Count => _late.Count;

        public Task Handed => _handed.Task;

        public Task HandOff(Func<Task> work)
        {
            var late = RunAsync(work);
            _late.Enqueue(late);
            _handed.TrySetResult();
            return late;
        }

        // Fails with what any work item threw, which no one would otherwise observe.
        public Task RunLateAsync()
        {
            _gate.SetResult();
            return Task.WhenAll(_late);
        }

        private async Task RunAsync(Func<Task> work)
        {
            await _gate.Task;
            await work();
        }
    }

    // Once armed, stops the host as soon as a claim's update has landed, so that the read of what it won is cancelled.
    private sealed class StopAfterTheClaim : DbCommandInterceptor
    {
        private CancellationTokenSource? _stopping;
        private int _claimed;

        public bool Claimed => Volatile.Read(ref _claimed) == 1;

        public void Arm(CancellationTokenSource stopping) => Volatile.Write(ref _stopping, stopping);

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (result > 0 && command.CommandText.Contains($"{TestProvider.Quote("attempts")} + 1", StringComparison.Ordinal) && Interlocked.Exchange(ref _stopping, null) is { } stopping)
            {
                await stopping.CancelAsync();
                Volatile.Write(ref _claimed, 1);
            }

            return result;
        }

        // As every provider does with a token that is cancelled before the command starts.
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Claimed)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            return ValueTask.FromResult(result);
        }
    }

    // Once armed, holds the read of a site's default locale or the disposal of a delivery's scope, and stops the host as it
    // starts. The hold ignores the stop's token, as the shared read of the locale and a scope's disposal do.
    private sealed class SlowEnd : DbCommandInterceptor
    {
        public const string Locale = "locale";
        public const string Disposal = "disposal";

        private CancellationTokenSource? _stopping;

        public string? Slow { get; init; }

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public OpenConnections Connections { get; } = new();

        public void Arm(CancellationTokenSource stopping) => Volatile.Write(ref _stopping, stopping);

        public async Task HoldAsync(string kind)
        {
            if (kind == Slow && Interlocked.Exchange(ref _stopping, null) is { } stopping)
            {
                await stopping.CancelAsync();
                await Gate.Task;
            }
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(TestProvider.Quote("default_locale"), StringComparison.Ordinal))
            {
                await HoldAsync(Locale);
            }

            return result;
        }
    }

    private sealed class SlowDisposal(SlowEnd end) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await end.HoldAsync(SlowEnd.Disposal);
    }

    // Built with a disposal of the scope of its delivery, which the scope disposes after it.
    private sealed class ScopedOutbox(Seen seen, SlowDisposal disposal) : IOutboxEventHandler<EntryDraftSavedEvent>
    {
        public ValueTask HandleAsync(EntryDraftSavedEvent message, EventDelivery delivery, CancellationToken cancellationToken)
        {
            GC.KeepAlive(disposal);
            return seen.HeardAsync("scoped", message, delivery, cancellationToken);
        }
    }

    // Stops the host when the first delivery of a handler this instance does not have is put back to wait.
    private sealed class StopAtTheFirstWait(CancellationTokenSource stopping) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(stopping);

        public void Dispose()
        {
        }

        private sealed class Logger(CancellationTokenSource stopping) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (eventId.Name == "HandlerMissing" && !stopping.IsCancellationRequested)
                {
                    stopping.Cancel();
                }
            }
        }
    }

    // Holds the first release, past its token as SQLite does while it waits for the write lock, and then writes it.
    private sealed class LateRelease : DbCommandInterceptor
    {
        private int _held;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Landed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains($"{TestProvider.Quote("attempts")} - 1", StringComparison.Ordinal) || Interlocked.Exchange(ref _held, 1) != 0)
            {
                return result;
            }

            Entered.TrySetResult();
            await Gate.Task;
            var written = await command.ExecuteNonQueryAsync(CancellationToken.None);
            Landed.TrySetResult();
            return InterceptionResult<int>.SuppressWithResult(written);
        }
    }

    // Tells when a timer whose due time matches has been set, so that a test moves the clock only once the drain waits on it.
    // A timer longer than the cut-off of a delivery is only ever the wait of a lane for a lease.
    private sealed class WatchedTimers(ManualTimeProvider clock) : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<TimeSpan> _set = [];
        private readonly List<(Func<TimeSpan, bool> Matches, TaskCompletionSource Set)> _waiting = [];

        public override long TimestampFrequency => clock.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();

        public override long GetTimestamp() => clock.GetTimestamp();

        public Task WhenSetAsync(Func<TimeSpan, bool> matches)
        {
            lock (_lock)
            {
                if (_set.Any(matches))
                {
                    return Task.CompletedTask;
                }

                var set = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiting.Add((matches, set));
                return set.Task;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = clock.CreateTimer(callback, state, dueTime, period);
            lock (_lock)
            {
                _set.Add(dueTime);
                foreach (var waiting in _waiting.Where(waiting => waiting.Matches(dueTime)).ToList())
                {
                    _waiting.Remove(waiting);
                    waiting.Set.TrySetResult();
                }
            }

            return timer;
        }
    }

    // Once armed, runs the next claim's update itself, outside EF and any transaction, so that it commits, and then fails it,
    // as a connection lost before its answer does: the claim knows nothing of what it won.
    private sealed class LostClaim : DbCommandInterceptor
    {
        private int _armed;
        private int _landed;

        public int Landed => Volatile.Read(ref _landed);

        public void Arm() => Volatile.Write(ref _armed, 1);

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.Transaction is null && command.CommandText.Contains($"{TestProvider.Quote("attempts")} + 1", StringComparison.Ordinal) && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Volatile.Write(ref _landed, await command.ExecuteNonQueryAsync(cancellationToken));
                throw new InvalidOperationException("The connection was lost.");
            }

            return result;
        }
    }

    // Once armed, fails the read-back of the next claim whose update landed as a busy database does, and the release that gives
    // back what that claim took.
    private sealed class BusyReadBack : DbCommandInterceptor
    {
        private int _armed;
        private int _readBack;
        private int _release;

        public void Arm() => Volatile.Write(ref _armed, 1);

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (result > 0 && command.CommandText.Contains($"{TestProvider.Quote("attempts")} + 1", StringComparison.Ordinal) && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Volatile.Write(ref _readBack, 1);
                Volatile.Write(ref _release, 1);
            }

            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            command.CommandText.Contains("cms_outbox", StringComparison.Ordinal) && Interlocked.Exchange(ref _readBack, 0) == 1
                ? throw new Busy()
                : ValueTask.FromResult(result);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            command.CommandText.Contains($"{TestProvider.Quote("attempts")} - 1", StringComparison.Ordinal) && Interlocked.Exchange(ref _release, 0) == 1
                ? throw new InvalidOperationException("The database cannot be reached.")
                : ValueTask.FromResult(result);

        private sealed class Busy() : DbException("The database is locked.")
        {
            public override bool IsTransient => true;
        }
    }

    // Once armed, fails the next renewal of a lease that changed rows, as a connection lost before the answer comes back does. It
    // fails as its connection closes, once the update has committed on every provider: SQLite runs it in a transaction of its
    // own that a failure of the command would roll back.
    private sealed class RenewalLandsThenFails : IDbCommandInterceptor, IDbConnectionInterceptor
    {
        private int _armed;
        private int _landed;
        private DbConnection? _failing;

        public bool Landed => Volatile.Read(ref _landed) == 1;

        public void Arm() => Volatile.Write(ref _armed, 1);

        public ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (result > 0
                && command.CommandText.StartsWith("UPDATE", StringComparison.Ordinal)
                && command.CommandText.Contains(TestProvider.Quote("lease_until"), StringComparison.Ordinal)
                && !command.CommandText.Contains(TestProvider.Quote("attempts"), StringComparison.Ordinal)
                && !command.CommandText.Contains(TestProvider.Quote("delivered_at"), StringComparison.Ordinal)
                && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Volatile.Write(ref _failing, command.Connection);
            }

            return ValueTask.FromResult(result);
        }

        public Task ConnectionClosedAsync(DbConnection connection, ConnectionEndEventData eventData)
        {
            if (Volatile.Read(ref _failing) is { } failing && ReferenceEquals(failing, connection) && Interlocked.CompareExchange(ref _failing, null, failing) == failing)
            {
                Volatile.Write(ref _landed, 1);
                throw new InvalidOperationException("The connection was lost after the statement ran.");
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AWriteThatFailsToRecordItsRowLeavesNothingForTheNextWriteOfTheScopeToCommit()
    {
        var seen = new Seen();
        var faults = new JobFaults();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms => cms.Services.ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(faults)))));

        var second = await database.AsAsync(Editor, async services =>
        {
            var content = services.GetRequiredService<IContentService>();
            faults.Fail(command => command.CommandText.Contains("cms_outbox", StringComparison.Ordinal));
            await Should.ThrowAsync<Exception>(() => content.CreateAsync("article", Titled("First"), Token));
            faults.Recover();
            return IdOf(await content.CreateAsync("article", Titled("Second"), Token));
        });

        database.Rows().ShouldHaveSingleItem().Payload.ShouldContain(second.ToString());
        database.Footprint().ShouldStartWith("1,");
        database.Versions(second).Count.ShouldBe(1);
    }

    [Fact]
    public async Task AWriteWhoseCommitFailsIsNeverDeliveredNorRecorded()
    {
        var seen = new Seen();
        var fault = new CommitFault();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Events.AddHandler<EntryDraftSavedEvent, SavedHandler>();
            cms.Services.ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(fault));
        })));

        fault.Armed = true;
        await Should.ThrowAsync<InvalidOperationException>(() => database.CreateAsync(Editor, Titled("T")));
        fault.Armed = false;

        seen.Events.ShouldBeEmpty();
        database.Rows().ShouldBeEmpty();
        database.Footprint().ShouldBe("0,0,0,0,0");
        (await DrainAsync(database.Database.Services)).ShouldBe(0);
    }

    [Fact]
    public async Task AWriteDoesNotSaveWhatTheCallerTrackedAndNeverSaved()
    {
        var seen = new Seen();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast()));

        var (state, kept) = await database.AsAsync(Editor, async services =>
        {
            var context = services.GetRequiredService<CmsDbContext>();
            var site = new Site { Name = "Pending", Slug = "pending", DefaultLocale = "en", CreatedAt = DateTimeOffset.UtcNow };
            context.Add(site);

            await services.GetRequiredService<IContentService>().CreateAsync("article", Titled("T"), Token);

            return (context.Entry(site).State, site.Slug);
        });

        state.ShouldBe(EntityState.Added);
        kept.ShouldBe("pending");
        database.Read(context => context.Set<Site>().AsNoTracking().Count(site => site.Slug == "pending")).ShouldBe(0);
        database.Rows().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AnInProcessHandlerThatLeavesAMessInTheContextDoesNotSpoilTheNextWrite()
    {
        var seen = new Seen();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms => cms.Events.AddHandler<EntryDraftSavedEvent, PoisoningHandler>())));

        await database.AsAsync(Editor, async services =>
        {
            var content = services.GetRequiredService<IContentService>();
            await content.CreateAsync("article", Titled("First"), Token);
            await content.CreateAsync("article", Titled("Second"), Token);
            return true;
        });

        database.Footprint().ShouldStartWith("2,");
        database.Rows().Count.ShouldBe(2);
    }

    [Fact]
    public async Task AnInProcessHandlerMayWriteContentWhileItIsBeingTold()
    {
        var seen = new Seen();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Events.AddHandler<EntryDraftSavedEvent, WritingHandler>();
            cms.Events.AddHandler<EntryDraftSavedEvent, SavedHandler>();
        })));

        await database.CreateAsync(Editor, Titled("Outer"));

        database.Footprint().ShouldStartWith("2,");
        seen.Calls.Count(call => call == "saved").ShouldBe(2);
        database.Rows().Count.ShouldBe(2);
    }

    [Fact]
    public async Task ADeliveryWhoseSettleFailsIsDeliveredAgainWithTheSameKeyWhenItsLeaseEnds()
    {
        var seen = new Seen();
        var faults = new JobFaults();
        var logs = new RecordingLogs();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Services.AddSingleton<ILoggerProvider>(logs);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(faults));
        })));
        await database.CreateAsync(Editor, Titled("T"));

        faults.Fail(command => command.CommandText.StartsWith("UPDATE", StringComparison.Ordinal) && command.CommandText.Contains("delivered_at", StringComparison.Ordinal));
        (await DrainAsync(database.Database.Services)).ShouldBe(1);
        faults.Recover();

        logs.Count("SettleFailed").ShouldBe(1);
        var held = database.Rows().Single();
        held.Status.ShouldBe(OutboxStatus.Pending);
        held.LeaseOwner.ShouldNotBeNull();

        (await DrainAsync(database.Database.Services)).ShouldBe(0);
        ExpireLeases(database);
        (await DrainAsync(database.Database.Services)).ShouldBe(1);

        seen.Deliveries.Select(delivery => delivery.Key).Distinct().ShouldHaveSingleItem();
        seen.Deliveries.Select(delivery => delivery.Attempt).ShouldBe([1, 2]);
        database.Rows().Single().Status.ShouldBe(OutboxStatus.Delivered);
    }

    [Fact]
    public async Task AWorkerWhoseLeaseWasTakenOverMidBatchDeliversNothingMoreAndLeavesTheNewOwnersResultAlone()
    {
        var seen = new Seen();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heard = 0;
        seen.Behavior = async (_, _) =>
        {
            if (Interlocked.Increment(ref heard) != 1)
            {
                return;
            }

            // The first worker is in its first delivery when its lease on the whole batch runs out.
            entered.SetResult();
            await gate.Task;
            throw new InvalidOperationException("The slow worker fails when it finally ends.");
        };

        // The wall clock moves past the lease while the timers of the cut-offs keep real time.
        var clock = new ShiftedClock();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms => cms.Services.AddSingleton<TimeProvider>(clock))));
        for (var index = 0; index < 3; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        using var other = database.Database.NewInstance(EventRegistrations.With(seen, Fast(cms => cms.Services.AddSingleton<TimeProvider>(clock))));
        var slow = Task.Run(() => DrainAsync(database.Database.Services), Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

        clock.Shift(new OutboxOptions().LeaseDuration + TimeSpan.FromSeconds(1));
        (await DrainAsync(other)).ShouldBe(3);

        gate.SetResult();
        (await slow).ShouldBe(0);

        var perEvent = seen.Of<EntryDraftSavedEvent>().GroupBy(heard => heard.EventId).Select(group => group.Count()).Order().ToList();
        perEvent.ShouldBe([1, 1, 2]);
        var rows = database.Rows();
        rows.ShouldAllBe(row => row.Status == OutboxStatus.Delivered);
        rows.ShouldAllBe(row => row.LastError == null);
    }

    [Fact]
    public async Task ADeliveryThatKillsItsProcessEveryTimeIsLeftAsFailedAtTheLimitAndNeverDeliveredAgain()
    {
        var seen = new Seen();
        var logs = new RecordingLogs();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Events.Outbox.MaxAttempts = 3;
            cms.Services.AddSingleton<ILoggerProvider>(logs);
        })));
        await database.CreateAsync(Editor, Titled("T"));

        // Three workers claimed the row and died before settling it.
        database.Read(context => context.Set<OutboxMessage>().ExecuteUpdate(row => row
            .SetProperty(column => column.LeaseOwner, "dead/worker")
            .SetProperty(column => column.LeaseUntil, DateTimeOffset.UtcNow.AddMinutes(-1))
            .SetProperty(column => column.Attempts, 3)));

        (await DrainAsync(database.Database.Services)).ShouldBe(0);
        (await database.Database.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token)).ShouldBeFalse();

        seen.Events.ShouldBeEmpty();
        var row = database.Rows().Single();
        row.Status.ShouldBe(OutboxStatus.Failed);
        row.Attempts.ShouldBe(3);
        row.LastError.ShouldNotBeNull();
        logs.Count("Exhausted").ShouldBe(1);
    }

    [Fact]
    public async Task AHandlerThatNeverReturnsIsCutOffAndCountedAsFailed()
    {
        var seen = new Seen();
        seen.Behavior = (_, _) => new TaskCompletionSource().Task;
        var starts = new AttemptStarts();
        var logs = new RecordingLogs();
        var cutOff = TimeSpan.FromMilliseconds(150);
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Events.Outbox.DeliveryTimeout = cutOff;
            cms.Events.Outbox.LeaseDuration = TimeSpan.FromSeconds(30);
            cms.Events.Outbox.MaxAttempts = 2;
            cms.Services.AddSingleton<TimeProvider>(new CutOffAfterTheCall(cutOff, () => seen.Deliveries.Count >= starts.Count));
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(starts));
            cms.Services.AddSingleton<ILoggerProvider>(logs);
        })));
        await database.CreateAsync(Editor, Titled("T"));

        // The bound fails the test, instead of hanging it, if the handler is never called.
        (await DrainAsync(database.Database.Services).WaitAsync(TimeSpan.FromSeconds(30), Token)).ShouldBe(0);

        starts.Count.ShouldBe(2);
        seen.Deliveries.Select(delivery => delivery.Attempt).ShouldBe([1, 2]);
        var row = database.Rows().Single();
        row.Status.ShouldBe(OutboxStatus.Failed);
        row.Attempts.ShouldBe(2);
        row.LastError!.ShouldContain("did not finish");
        logs.Count("DeliveryAbandoned").ShouldBe(2);
        logs.Count("HandOffAbandoned").ShouldBe(0);
    }

    // The delivery is settled as failed at the cut-off, while the handler goes on; its scope and token go only once it ends.
    [Fact]
    public async Task AHandlerCutOffMidwayKeepsItsScopeUntilItEnds()
    {
        var probe = new ScopeProbe();
        var logs = new RecordingLogs();
        using var database = new ServiceDatabase(EventRegistrations.With(new Seen(), cms =>
        {
            cms.Events.AddOutboxHandler<EntryDraftSavedEvent, ProbingOutbox>("probe");
            cms.Events.Outbox.DeliveryTimeout = TimeSpan.FromMilliseconds(100);
            cms.Events.Outbox.MaxAttempts = 1;
            cms.Services.AddSingleton(probe);
            cms.Services.AddScoped<ScopeMarker>();
            cms.Services.AddSingleton<ILoggerProvider>(logs);
        }));
        await database.CreateAsync(Editor, Titled("T"));
        var drainer = database.Database.Services.GetRequiredService<OutboxDrainer>();

        // Inline, so that the handler starts before its cut-off is armed.
        drainer.HandOff = work => work();
        (await drainer.DrainAsync(Token)).ShouldBe(0);

        logs.Count("DeliveryAbandoned").ShouldBe(1);
        database.Rows().Single().Status.ShouldBe(OutboxStatus.Failed);
        probe.Marker.ShouldNotBeNull().Disposed.IsCompleted.ShouldBeFalse();

        probe.Release();
        (await probe.Used.WaitAsync(TimeSpan.FromSeconds(30), Token)).ShouldBeNull();
        await probe.Marker.Disposed.WaitAsync(TimeSpan.FromSeconds(30), Token);
    }

    [Fact]
    public async Task AHandlerCutOffIsToldBeforeItsDeliveryIsSettledThoughTheTimerOfItsOwnLimitIsLate()
    {
        var seen = new Seen();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var timeout = TimeSpan.FromSeconds(30);
        var limits = new LateLimits(clock);
        var settles = new ToldAtSettle(seen);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        seen.Behavior = (_, _) =>
        {
            entered.TrySetResult();
            return gate.Task;
        };
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Services.AddSingleton<TimeProvider>(limits);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(settles));
            cms.Events.Outbox.DeliveryTimeout = timeout;
            cms.Events.Outbox.MaxAttempts = 1;
        })));
        await database.CreateAsync(Editor, Titled("T"));

        try
        {
            var drain = DrainAsync(database.Database.Services);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
            await Eventually.CompletesAsync(drain, () => clock.Advance(timeout));

            limits.Held.ShouldBeGreaterThan(0);
            database.Rows().Single().Status.ShouldBe(OutboxStatus.Failed);
            settles.Told.ShouldBe(true);
        }
        finally
        {
            gate.TrySetResult();
        }
    }

    [Fact]
    public async Task AHandlerTheCutOffComesBeforeUsesNoAttemptAndIsDeliveredOnTheNextDrain()
    {
        var seen = new Seen();
        var logs = new RecordingLogs();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Events.Outbox.DeliveryTimeout = TimeSpan.FromMilliseconds(50);
            cms.Services.AddSingleton<ILoggerProvider>(logs);
        })));
        await database.CreateAsync(Editor, Titled("T"));
        var drainer = database.Database.Services.GetRequiredService<OutboxDrainer>();
        var held = new HeldHandOffs();
        drainer.HandOff = held.HandOff;

        (await drainer.DrainAsync(Token)).ShouldBe(0);

        held.Count.ShouldBe(1);
        logs.Count("HandOffAbandoned").ShouldBe(1);
        logs.Count("DeliveryAbandoned").ShouldBe(0);
        logs.Count("DeliveryFailed").ShouldBe(0);
        var row = database.Rows().Single();
        row.Status.ShouldBe(OutboxStatus.Pending);
        row.Attempts.ShouldBe(0);
        row.LeaseOwner.ShouldBeNull();
        row.LastError.ShouldBeNull();

        // The work item that starts late finds its hand-off abandoned and returns, without calling the handler.
        await held.RunLateAsync();
        seen.Deliveries.ShouldBeEmpty();

        // Inline, so that the handler starts before its cut-off is armed.
        drainer.HandOff = work => work();
        (await drainer.DrainAsync(Token)).ShouldBe(1);

        seen.Deliveries.ShouldHaveSingleItem().Attempt.ShouldBe(1);
        database.Rows().Single().Status.ShouldBe(OutboxStatus.Delivered);
    }

    [Fact]
    public async Task HandOffsThatNeverStartNeverUseUpTheAttempts()
    {
        var seen = new Seen();
        var logs = new RecordingLogs();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Events.Outbox.DeliveryTimeout = TimeSpan.FromMilliseconds(50);
            cms.Events.Outbox.MaxAttempts = 1;
            cms.Services.AddSingleton<ILoggerProvider>(logs);
        })));
        await database.CreateAsync(Editor, Titled("T"));
        var drainer = database.Database.Services.GetRequiredService<OutboxDrainer>();
        var held = new HeldHandOffs();
        drainer.HandOff = held.HandOff;

        for (var drain = 0; drain < 3; drain++)
        {
            (await drainer.DrainAsync(Token)).ShouldBe(0);
        }

        held.Count.ShouldBe(3);
        logs.Count("HandOffAbandoned").ShouldBe(3);
        logs.Count("DeliveryGaveUp").ShouldBe(0);
        logs.Count("Exhausted").ShouldBe(0);
        var row = database.Rows().Single();
        row.Status.ShouldBe(OutboxStatus.Pending);
        row.Attempts.ShouldBe(0);
        row.LastError.ShouldBeNull();

        await held.RunLateAsync();
        seen.Deliveries.ShouldBeEmpty();

        drainer.HandOff = work => work();
        (await drainer.DrainAsync(Token)).ShouldBe(1);
        seen.Deliveries.ShouldHaveSingleItem().Attempt.ShouldBe(1);
    }

    // Every hand-off of a batch that never starts is deferred, and the batch goes back with one write; a later drain delivers
    // its rows in the order of their events.
    [Fact]
    public async Task ABatchWhoseHandOffsNeverStartIsGivenBackWithOneWriteAndDeliveredInOrderLater()
    {
        var seen = new Seen();
        var claims = new OutboxTests.ClaimCounter();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Events.Outbox.DeliveryTimeout = TimeSpan.FromMilliseconds(50);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(claims));
        })));
        for (var index = 0; index < 3; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        var drainer = database.Database.Services.GetRequiredService<OutboxDrainer>();
        var held = new HeldHandOffs();
        drainer.HandOff = held.HandOff;

        (await drainer.DrainAsync(Token)).ShouldBe(0);

        held.Count.ShouldBe(3);
        claims.Claims.ShouldBe(1);
        claims.Writes.ShouldBe(2);
        database.Rows().ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 0 && row.LeaseOwner == null);

        await held.RunLateAsync();
        drainer.HandOff = work => work();
        (await drainer.DrainAsync(Token)).ShouldBe(3);

        seen.Deliveries.Select(delivery => delivery.Key).ShouldBe(database.Rows().Select(row => row.Id));
        seen.Deliveries.ShouldAllBe(delivery => delivery.Attempt == 1);
    }

    [Fact]
    public async Task AHandOffTheHostStopsBeforeItStartsNeverCallsTheHandlerLate()
    {
        var seen = new Seen();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast()));
        await database.CreateAsync(Editor, Titled("T"));
        var drainer = database.Database.Services.GetRequiredService<OutboxDrainer>();
        var held = new HeldHandOffs();
        drainer.HandOff = held.HandOff;
        using var stopping = new CancellationTokenSource();

        var drain = DrainWithAsync(database.Database.Services, stopping.Token);
        await held.Handed.WaitAsync(TimeSpan.FromSeconds(30), Token);
        await stopping.CancelAsync();
        (await drain).ShouldBe(0);

        await held.RunLateAsync();
        seen.Deliveries.ShouldBeEmpty();
        var row = database.Rows().Single();
        row.Status.ShouldBe(OutboxStatus.Pending);
        row.Attempts.ShouldBe(0);
        row.LeaseOwner.ShouldBeNull();
    }

    [Fact]
    public async Task ADrainTheHostIsStoppingDoesNotCallTheRestOfItsBatchAndGivesTheAttemptBack()
    {
        var seen = new Seen();
        using var stopping = new CancellationTokenSource();
        seen.Behavior = (_, _) =>
        {
            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        };
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast()));
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        await DrainWithAsync(database.Database.Services, stopping.Token);

        seen.Calls.Count.ShouldBe(1);
        var rows = database.Rows();
        rows.ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 0 && row.LeaseOwner == null && row.LastError == null);
    }

    // The rows of a batch that a stopping host gives back go with one write, and the next drain delivers each of them, the one
    // the host stopped included, in the order of their events.
    [Fact]
    public async Task ABatchTheHostStopsIsGivenBackWithOneWriteAndDeliveredInOrderByTheNextDrain()
    {
        var seen = new Seen();
        var claims = new OutboxTests.ClaimCounter();
        using var stopping = new CancellationTokenSource();
        seen.Behavior = (_, _) =>
        {
            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        };
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(claims)))));
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        await DrainWithAsync(database.Database.Services, stopping.Token);

        claims.Claims.ShouldBe(1);
        claims.Writes.ShouldBe(2);
        database.Rows().ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 0 && row.LeaseOwner == null);

        seen.Behavior = (_, _) => Task.CompletedTask;
        (await DrainAsync(database.Database.Services)).ShouldBe(4);

        var rows = database.Rows();
        seen.Deliveries.Skip(1).Select(delivery => delivery.Key).ShouldBe(rows.Select(row => row.Id));
        seen.Deliveries.Skip(1).ShouldAllBe(delivery => delivery.Attempt == 1);
        rows.ShouldAllBe(row => row.Status == OutboxStatus.Delivered);
    }

    // A release that fails leaves the batch leased by a claim of this instance, which is still running, so no delivery of it
    // killed a process: once the lease ends, the batch is claimed again in one write and delivered in order.
    [Fact]
    public async Task ABatchWhoseReleaseFailedIsClaimedAgainByItsInstanceWithOneWrite()
    {
        var seen = new Seen();
        var claims = new OutboxTests.ClaimCounter();
        var faults = new JobFaults();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        using var stopping = new CancellationTokenSource();
        seen.Behavior = (_, _) =>
        {
            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        };
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Services.AddSingleton<TimeProvider>(clock);
            cms.Services.AddSingleton<ILoggerProvider>(logs);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(claims, faults));
        })));
        for (var index = 0; index < 3; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        faults.Fail(command => command.CommandText.StartsWith("UPDATE", StringComparison.Ordinal)
            && command.CommandText.Contains($"{TestProvider.Quote("attempts")} - 1", StringComparison.Ordinal));
        await DrainWithAsync(database.Database.Services, stopping.Token);
        faults.Recover();

        logs.Count("SettleFailed").ShouldBe(3);
        database.Rows().ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 1 && row.LeaseOwner != null);

        // The clock moves to the end of the lease, which the lane waits for as well as the claim.
        seen.Behavior = (_, _) => Task.CompletedTask;
        clock.Advance(new OutboxOptions().LeaseDuration);
        var before = claims.Claims;
        (await DrainAsync(database.Database.Services)).ShouldBe(3);

        (claims.Claims - before).ShouldBe(1);
        var rows = database.Rows();
        seen.Deliveries.Skip(1).Select(delivery => delivery.Key).ShouldBe(rows.Select(row => row.Id));
        rows.ShouldAllBe(row => row.Status == OutboxStatus.Delivered && row.Attempts == 2);
    }

    // The settle takes one of the drain's three seconds of the stop, so the release has the two that are left.
    [Fact]
    public async Task TheWritesOfAStopShareTheReleaseTimeoutWithTheDeliveredRowsSettledFirst()
    {
        var seen = new Seen();
        var writes = new EndingWrites();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var releasing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stopping = new CancellationTokenSource();
        StopAtTheSecondDelivery(seen, stopping);
        writes.Writing = async (kind, token) =>
        {
            if (kind == EndingWrites.Settle)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
            }
            else if (kind == EndingWrites.Release)
            {
                releasing.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        };
        using var database = StoppingDatabase(seen, clock, logs, writes);
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        var drain = DrainWithAsync(database.Database.Services, stopping.Token);
        await Eventually.CompletesAsync(releasing.Task);
        clock.Advance(TimeSpan.FromSeconds(2));
        await Eventually.CompletesAsync(drain);
        await Eventually.HoldsAsync(() => logs.Count("SettleFailed") == 3);

        writes.Written.ShouldBe([EndingWrites.Settle]);
        var rows = database.Rows();
        rows[0].Status.ShouldBe(OutboxStatus.Delivered);
        rows.Skip(1).ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 1 && row.LeaseOwner != null);

        writes.Writing = null;
        seen.Behavior = (_, _) => Task.CompletedTask;
        clock.Advance(TimeSpan.FromMinutes(10));
        (await DrainAsync(database.Database.Services)).ShouldBe(3);
    }

    // The job runner stops the drain job with no grace, and the release of the row it gives back is held until the drain's
    // three seconds are up, so the drain uses its whole time. Its job's outcome is written in the three that are left, so the
    // stop returns with the clock short of the end of the runner's wait.
    [Fact]
    public async Task AStopWhoseDrainUsesItsWholeTimeStillWritesTheDrainJobsOutcomeBeforeItReturns()
    {
        var seen = new Seen();
        var writes = new EndingWrites();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var delivering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        seen.Behavior = (_, _) =>
        {
            delivering.TrySetResult();
            return handler.Task;
        };
        writes.Writing = async (kind, token) =>
        {
            if (kind == EndingWrites.Release)
            {
                releasing.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        };
        using var database = StoppingDatabase(seen, clock, logs, writes, cms => cms.Jobs.Options.ShutdownGracePeriod = TimeSpan.Zero);
        var runner = database.Database.Services.GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        try
        {
            await database.CreateAsync(Editor, Titled("T"));
            await Eventually.CompletesAsync(delivering.Task);

            var stopping = runner.StopAsync(Token);
            await Eventually.CompletesAsync(releasing.Task);
            stopping.IsCompleted.ShouldBeFalse("the drain has its time");

            clock.Advance(TimeSpan.FromSeconds(3));
            await Eventually.CompletesAsync(stopping);
        }
        finally
        {
            // So that a stop that does not return lets the held release go, and the test fails on it rather than on the file.
            clock.Advance(TimeSpan.FromSeconds(3));
            handler.TrySetResult();
        }

        logs.Count(nameof(JobLog.StoppedWithRunningJobs)).ShouldBe(0);
        database.Read(context => context.Set<Job>().AsNoTracking().Where(job => job.Type == OutboxDrainJob.Type).ToList())
            .ShouldHaveSingleItem().Status.ShouldBe(JobStatus.Succeeded);
        var row = database.Rows().ShouldHaveSingleItem();
        (row.Status, row.Attempts).ShouldBe((OutboxStatus.Pending, 1));
        row.LeaseOwner.ShouldNotBeNull();
        await Eventually.HoldsAsync(() => writes.Connections.Count == 0);
    }

    // The writes block their threads and ignore their tokens, as SQLite does while it waits for the write lock.
    [Fact]
    public async Task AStopIsNotHeldPastTheReleaseTimeoutByWritesThatIgnoreTheirTokensAndTheirRowsAreDeliveredAgain()
    {
        var seen = new Seen();
        var writes = new EndingWrites();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var settling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim();
        using var stopping = new CancellationTokenSource();
        seen.Behavior = (_, _) =>
        {
            if (seen.Calls.Count == 1)
            {
                return Task.CompletedTask;
            }

            delivering.TrySetResult();
            return handler.Task;
        };
        writes.Writing = (kind, _) =>
        {
            if (kind is EndingWrites.Settle or EndingWrites.Release)
            {
                settling.TrySetResult();
                gate.Wait(Token);
            }

            return Task.CompletedTask;
        };
        using var database = StoppingDatabase(seen, clock, logs, writes);
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        try
        {
            var drain = DrainWithAsync(database.Database.Services, stopping.Token);
            await Eventually.CompletesAsync(delivering.Task);
            var cancelled = stopping.CancelAsync();
            await Eventually.CompletesAsync(settling.Task);

            // The host's own cancellation is not held by the write either.
            await Eventually.CompletesAsync(cancelled);
            clock.Advance(TimeSpan.FromSeconds(3));
            await Eventually.CompletesAsync(drain);

            // Logged once the settle is given up, so once its token is cancelled.
            await Eventually.HoldsAsync(() => logs.Count("SettleFailed") > 0);
        }
        finally
        {
            gate.Set();
            handler.TrySetResult();
        }

        await Eventually.HoldsAsync(() => logs.Count("SettleFailed") == 4 && writes.Connections.Count == 0);
        writes.Written.ShouldBeEmpty();
        database.Rows().ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 1 && row.LeaseOwner != null);

        writes.Writing = null;
        seen.Behavior = (_, _) => Task.CompletedTask;
        clock.Advance(TimeSpan.FromMinutes(10));
        (await DrainAsync(database.Database.Services)).ShouldBe(4);
    }

    [Fact]
    public async Task AFailureBeingWrittenWhenTheHostStopsIsWrittenAfterTheDeliveredRowsAreSettled()
    {
        var seen = new Seen();
        var writes = new EndingWrites();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stopping = new CancellationTokenSource();
        seen.Behavior = (_, _) => seen.Calls.Count == 1 ? Task.CompletedTask : throw new InvalidOperationException("Down.");
        writes.Writing = async (kind, token) =>
        {
            if (kind == EndingWrites.Failure && !stopping.IsCancellationRequested)
            {
                await stopping.CancelAsync();
                await answer.Task.WaitAsync(token);
            }
        };
        using var database = StoppingDatabase(seen, new ManualTimeProvider(JobFixture.Start), new RecordingLogs(), writes);
        for (var index = 0; index < 3; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        var drain = DrainWithAsync(database.Database.Services, stopping.Token);
        try
        {
            await Eventually.CompletesAsync(drain);
        }
        finally
        {
            // So that a drain that never gives the write up fails the test rather than hangs it.
            answer.TrySetResult();
            await drain;
            await Eventually.HoldsAsync(() => writes.Connections.Count == 0);
        }

        writes.Written.ShouldBe([EndingWrites.Settle, EndingWrites.Failure, EndingWrites.Release]);
        var rows = database.Rows();
        rows[0].Status.ShouldBe(OutboxStatus.Delivered);
        (rows[1].Status, rows[1].Attempts, rows[1].LeaseOwner).ShouldBe((OutboxStatus.Pending, 1, null));
        rows[1].LastError!.ShouldContain("Down.");
        (rows[2].Status, rows[2].Attempts, rows[2].LeaseOwner).ShouldBe((OutboxStatus.Pending, 0, null));
    }

    // With one attempt a row, the sweep fails every row that keeps its lease, so each has to be given back.
    [Theory]
    [InlineData(EndingWrites.Settle, true)]
    [InlineData(EndingWrites.Settle, false)]
    [InlineData(EndingWrites.Failure, true)]
    public async Task ASlowWriteBeforeTheReleaseLeavesItItsTurnSoNoUntriedRowIsDeadLettered(string slow, bool cancellable)
    {
        var seen = new Seen();
        var writes = new EndingWrites();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim();
        using var stopping = new CancellationTokenSource();
        if (slow == EndingWrites.Settle)
        {
            StopAtTheSecondDelivery(seen, stopping);
        }
        else
        {
            seen.Behavior = (_, _) => throw new InvalidOperationException("Down.");
        }

        writes.Writing = async (kind, token) =>
        {
            if (kind != slow)
            {
                return;
            }

            await stopping.CancelAsync();
            writing.TrySetResult();
            if (cancellable)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            else
            {
                gate.Wait(Token);
            }
        };
        using var database = StoppingDatabase(seen, clock, logs, writes, cms => cms.Events.Outbox.MaxAttempts = 1);
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        try
        {
            var drain = DrainWithAsync(database.Database.Services, stopping.Token);
            await Eventually.CompletesAsync(writing.Task);
            clock.Advance(TimeSpan.FromSeconds(1.5));
            await Eventually.CompletesAsync(drain);
        }
        finally
        {
            gate.Set();
            clock.Advance(TimeSpan.FromSeconds(3));
            await Eventually.HoldsAsync(() => writes.Connections.Count == 0);
        }

        writes.Written.ShouldBe([EndingWrites.Release]);

        // The sweep writes a failure too.
        writes.Writing = null;
        clock.Advance(TimeSpan.FromMinutes(10));
        await database.Database.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token);

        var rows = database.Rows();
        rows[0].Status.ShouldBe(OutboxStatus.Failed);
        rows.Skip(1).ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 0 && row.LeaseOwner == null);

        seen.Behavior = (_, _) => Task.CompletedTask;
        (await DrainAsync(database.Database.Services)).ShouldBe(3);
    }

    // The first owner waits on its handler later than the second's is called, so a cancellation in turn would reach it first.
    // Its settle has a thread of its own; its release, when a failure left it nothing to settle, writes where it was told.
    [Theory]
    [InlineData(EndingWrites.Settle)]
    [InlineData(EndingWrites.Release)]
    public async Task AnOwnerWhoseWriteIsHeldDoesNotKeepTheStopFromTheHandlerOfAnother(string held)
    {
        var seen = new Seen();
        var second = new SecondOwner();
        var writes = new EndingWrites();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var delivering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim();
        using var stopping = new CancellationTokenSource();
        seen.Behavior = async (_, _) =>
        {
            if (seen.Calls.Count == 1)
            {
                await second.Entered.Task;
                if (held == EndingWrites.Release)
                {
                    throw new InvalidOperationException("Down.");
                }

                return;
            }

            delivering.TrySetResult();
            await handler.Task;
        };
        writes.Writing = (kind, _) =>
        {
            if (kind == held)
            {
                gate.Wait(Token);
            }

            return Task.CompletedTask;
        };
        using var database = StoppingDatabase(seen, clock, logs, writes, cms =>
        {
            cms.Services.AddSingleton(second);
            cms.Events.AddOutboxHandler<EntryDraftSavedEvent, SecondOwnerOutbox>("second-owner");
        });
        database.Database.Services.GetRequiredService<OutboxDrainer>().OwnerOf = name => name;
        for (var index = 0; index < 2; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        var drain = DrainWithAsync(database.Database.Services, stopping.Token);
        Task? cancelled = null;
        try
        {
            await Eventually.CompletesAsync(delivering.Task);
            cancelled = stopping.CancelAsync();
            await Eventually.CompletesAsync(second.Told.Task);
        }
        finally
        {
            gate.Set();
            handler.TrySetResult();
            second.Told.TrySetResult();
            if (cancelled is not null)
            {
                await cancelled;
            }

            await Eventually.CompletesAsync(drain, () => clock.Advance(TimeSpan.FromSeconds(1)));
            await Eventually.HoldsAsync(() => writes.Connections.Count == 0);
        }
    }

    // As Npgsql's does, which opens a socket to cancel, the provider's callback of the cancellation blocks.
    [Theory]
    [InlineData(EndingWrites.Read)]
    [InlineData(EndingWrites.Release)]
    public async Task TheDrainReturnsAtTheEndOfAStopThoughTheCallbackOfAProvidersCancellationBlocks(string held)
    {
        var seen = new Seen();
        var writes = new EndingWrites();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim();
        using var stopping = new CancellationTokenSource();
        StopAtTheSecondDelivery(seen, stopping);
        using var database = StoppingDatabase(seen, clock, logs, writes);
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        writes.Writing = async (kind, token) =>
        {
            if (kind == held)
            {
                await using var blocking = token.Register(() => gate.Wait(Token));
                holding.TrySetResult();
                await answer.Task;
            }
        };

        Task? cancelled = null;
        try
        {
            var drain = DrainWithAsync(database.Database.Services, stopping.Token);
            await Eventually.CompletesAsync(holding.Task);
            cancelled = stopping.CancelAsync();
            await Eventually.CompletesAsync(cancelled);

            // The clock's timers fire on the thread that moves it, which no callback may hold either.
            var moved = Task.Run(() => clock.Advance(TimeSpan.FromSeconds(3)), Token);
            await Eventually.CompletesAsync(moved);
            await Eventually.CompletesAsync(drain, () => clock.Advance(TimeSpan.FromSeconds(1)));
        }
        finally
        {
            gate.Set();
            answer.TrySetResult();
            if (cancelled is not null)
            {
                await cancelled;
            }

            await Eventually.HoldsAsync(() => writes.Connections.Count == 0);
        }
    }

    [Fact]
    public async Task AClaimTheHostStopsBeforeItsReadBackGivesItsRowsBackWithTheirAttempts()
    {
        var seen = new Seen();
        var interruption = new StopAfterTheClaim();
        using var stopping = new CancellationTokenSource();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(interruption)))));
        for (var index = 0; index < 3; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        interruption.Arm(stopping);
        (await DrainWithAsync(database.Database.Services, stopping.Token)).ShouldBe(0);

        interruption.Claimed.ShouldBeTrue();
        seen.Calls.ShouldBeEmpty();
        database.Rows().ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 0 && row.LeaseOwner == null);

        (await DrainAsync(database.Database.Services)).ShouldBe(3);
        seen.Deliveries.ShouldAllBe(delivery => delivery.Attempt == 1);
    }

    // The stop comes after the delivery last looked for one and before its work item runs, as one during a renewal does. Inline,
    // the work item runs before the delivery abandons the hand-off, which a work item on the thread pool can do too.
    [Fact]
    public async Task NoHandlerStartsOnceItsLaneIsToldOfTheStop()
    {
        var seen = new Seen();
        using var stopping = new CancellationTokenSource();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast()));
        for (var index = 0; index < 3; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        var drainer = database.Database.Services.GetRequiredService<OutboxDrainer>();
        drainer.HandOff = work =>
        {
            if (!seen.Calls.IsEmpty)
            {
                stopping.Cancel();
            }

            return work();
        };

        (await drainer.DrainAsync(stopping.Token)).ShouldBe(1);

        seen.Calls.Count.ShouldBe(1);
        var rows = database.Rows();
        rows[0].Status.ShouldBe(OutboxStatus.Delivered);
        rows.Skip(1).ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 0 && row.LeaseOwner == null);
    }

    // The clock never moves, so a drain that waited for the read or the disposal would not return.
    [Theory]
    [InlineData(SlowEnd.Locale)]
    [InlineData(SlowEnd.Disposal)]
    public async Task AStopDuringTheReadOfTheLocaleOrTheDisposalOfAScopeSettlesWhatWasDelivered(string slow)
    {
        var seen = new Seen();
        var end = new SlowEnd { Slow = slow };
        using var stopping = new CancellationTokenSource();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, cms =>
        {
            cms.Events.AddOutboxHandler<EntryDraftSavedEvent, ScopedOutbox>("scoped-outbox");
            cms.Jobs.Options.ReleaseTimeout = TimeSpan.FromSeconds(3);
            cms.Services.AddSingleton<TimeProvider>(new ManualTimeProvider(JobFixture.Start));
            cms.Services.AddSingleton(end);
            cms.Services.AddScoped<SlowDisposal>();
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(end, end.Connections));
        }));
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        if (slow == SlowEnd.Locale)
        {
            // The first delivery reads the locale into the cache, so the second reads it again only once the cache is emptied.
            var cache = database.Database.Services.GetRequiredService<SiteCache>();
            seen.Behavior = (_, _) =>
            {
                cache.Invalidate();
                end.Arm(stopping);
                return Task.CompletedTask;
            };
        }
        else
        {
            end.Arm(stopping);
        }

        try
        {
            await Eventually.CompletesAsync(DrainWithAsync(database.Database.Services, stopping.Token));

            var rows = database.Rows();
            rows[0].Status.ShouldBe(OutboxStatus.Delivered);
            rows.Skip(1).ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 0 && row.LeaseOwner == null);
        }
        finally
        {
            end.Gate.TrySetResult();
            await Eventually.HoldsAsync(() => end.Connections.Count == 0);
        }

        seen.Calls.Count.ShouldBe(1);
    }

    // The first row waits for its handler, which this instance does not have, and the host stops before the second. The write
    // that gives them back takes two of the drain's three seconds of the stop; with one attempt a row, the sweep would fail a
    // row it left leased, though no handler saw it.
    [Fact]
    public async Task TheRowsAStopGivesBackGoWithOneWriteSoASlowOneLeavesNoneOfThemLeased()
    {
        var writes = new EndingWrites();
        var clock = new ManualTimeProvider(JobFixture.Start);
        using var stopping = new CancellationTokenSource();
        writes.Writing = (kind, _) =>
        {
            if (kind == EndingWrites.Release)
            {
                clock.Advance(TimeSpan.FromSeconds(2));
            }

            return Task.CompletedTask;
        };
        using var database = StoppingDatabase(new Seen(), clock, new RecordingLogs(), writes, cms =>
        {
            cms.Events.Outbox.MaxAttempts = 1;
            cms.Services.AddSingleton<ILoggerProvider>(new StopAtTheFirstWait(stopping));
        });
        var now = clock.GetUtcNow();
        database.Read(context =>
        {
            for (var index = 0; index < 4; index++)
            {
                context.Add(new OutboxMessage
                {
                    EventId = Guid.CreateVersion7(),
                    EventType = "Acme.Thing",
                    Handler = "acme-plugin",
                    Payload = "{}",
                    OccurredAt = now,
                    Sequence = index + 1,
                    AvailableAt = now.AddMinutes(-1),
                });
            }

            return context.SaveChanges();
        });

        await DrainWithAsync(database.Database.Services, stopping.Token);

        writes.Written.ShouldBe([EndingWrites.Release]);
        var rows = database.Rows();
        rows.ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 0 && row.LeaseOwner == null);
        rows[0].AvailableAt.ShouldBe(now + new OutboxOptions().MissingHandlerDelay);
        rows.Skip(1).ShouldAllBe(row => row.AvailableAt == now.AddMinutes(-1));

        writes.Writing = null;
        clock.Advance(TimeSpan.FromMinutes(10));
        await database.Database.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token);
        database.Rows().ShouldAllBe(row => row.Status == OutboxStatus.Pending);
    }

    // Batches of two rows. The drain is cancelled without a stop of its host, as when its job lost its lease, and the release
    // of the second row of the first batch is held past the end of ReleaseTimeout, so the drain returns while it is in flight.
    [Fact]
    public async Task ADrainJobThatComesWhileTheReleaseOfACancelledDrainIsInFlightLeavesTheOwnersLaterRowsAlone()
    {
        var seen = new Seen();
        var late = new LateRelease();
        var writes = new EndingWrites();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        using var stopping = new CancellationTokenSource();
        StopAtTheSecondDelivery(seen, stopping);
        using var database = StoppingDatabase(seen, clock, logs, writes, cms =>
        {
            cms.Events.Outbox.BatchSize = 2;
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(late));
        });
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        var drainer = database.Database.Services.GetRequiredService<OutboxDrainer>();
        try
        {
            var cancelled = drainer.DrainOnceAsync(stopping.Token);
            await Eventually.CompletesAsync(late.Entered.Task);
            clock.Advance(TimeSpan.FromSeconds(3));
            await Eventually.CompletesAsync(cancelled);

            // The lane that delivered the first row had not ended.
            (await cancelled).ShouldBe(0);
            logs.Count("DrainLeftLanes").ShouldBe(1);

            seen.Behavior = (_, _) => Task.CompletedTask;
            (await drainer.DrainOnceAsync(Token)).ShouldBe(0);
            seen.Calls.Count.ShouldBe(2);
        }
        finally
        {
            late.Gate.TrySetResult();
            await Eventually.CompletesAsync(late.Landed.Task);
            await Eventually.HoldsAsync(() => writes.Connections.Count == 0);
        }

        // A drain job is turned away until the lanes of the cancelled drain have ended, and then delivers the rest in order.
        var drained = 0;
        var next = drainer.DrainOnceAsync(Token);
        await Eventually.HoldsAsync(() =>
        {
            if (!next.IsCompleted)
            {
                return false;
            }

            drained += next.Result;
            if (drained > 0)
            {
                return true;
            }

            next = drainer.DrainOnceAsync(Token);
            return false;
        });

        drained.ShouldBe(3);
        seen.Deliveries.Skip(2).Select(delivery => delivery.Key).ShouldBe(database.Rows().Skip(1).Select(row => row.Id));
        logs.Count("DrainLeftLanes").ShouldBe(1);
    }

    [Fact]
    public async Task ARowWhoseHandlerThisInstanceDoesNotHaveWaitsWithoutUsingAnAttempt()
    {
        var seen = new Seen();
        var logs = new RecordingLogs();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Events.Outbox.MaxAttempts = 2;
            cms.Services.AddSingleton<ILoggerProvider>(logs);
        })));
        database.Read(context =>
        {
            context.Add(new OutboxMessage
            {
                EventId = Guid.CreateVersion7(),
                EventType = "Acme.Thing",
                Handler = "acme-plugin",
                Payload = "{}",
                OccurredAt = DateTimeOffset.UtcNow,
                Sequence = 1,
                AvailableAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            });
            return context.SaveChanges();
        });

        for (var drain = 0; drain < 3; drain++)
        {
            await DrainAsync(database.Database.Services);
        }

        var row = database.Rows().Single();
        row.Status.ShouldBe(OutboxStatus.Pending);
        row.Attempts.ShouldBe(0);
        row.LeaseOwner.ShouldBeNull();
        row.AvailableAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow);
        logs.Count("HandlerMissing").ShouldBe(1);
    }

    // A row of a plugin that is gone is moved to the dead-letter list once it is old enough, and never deleted unseen.
    [Fact]
    public async Task ARowWhoseHandlerIsStillMissingAfterOrphanAfterIsLeftAsFailedNamingTheHandler()
    {
        var logs = new RecordingLogs();
        using var database = new ServiceDatabase(EventRegistrations.With(new Seen(), Fast(cms =>
        {
            cms.Events.Outbox.OrphanAfter = TimeSpan.FromDays(7);
            cms.Services.AddSingleton<ILoggerProvider>(logs);
        })));
        var now = DateTimeOffset.UtcNow;
        database.Read(context =>
        {
            context.AddRange(
                new OutboxMessage { EventId = Guid.CreateVersion7(), EventType = "Acme.Thing", Handler = "acme-old", Payload = "{}", OccurredAt = now.AddDays(-8), Sequence = 1, AvailableAt = now.AddMinutes(-1) },
                new OutboxMessage { EventId = Guid.CreateVersion7(), EventType = "Acme.Thing", Handler = "acme-new", Payload = "{}", OccurredAt = now.AddDays(-6), Sequence = 2, AvailableAt = now.AddMinutes(-1) });
            return context.SaveChanges();
        });

        await DrainAsync(database.Database.Services);

        var rows = database.Rows().ToDictionary(row => row.Handler);
        var old = rows["acme-old"];
        old.Status.ShouldBe(OutboxStatus.Failed);
        old.Attempts.ShouldBe(0);
        old.LeaseOwner.ShouldBeNull();
        old.LastError!.ShouldContain("'acme-old'");
        old.AvailableAt.ShouldBeGreaterThanOrEqualTo(now);
        rows["acme-new"].Status.ShouldBe(OutboxStatus.Pending);
        logs.Count("Orphaned").ShouldBe(1);

        var dead = await database.Database.Services.GetRequiredService<IEventDeadLetters>().ListAsync(0, 50, Token);
        dead.ShouldHaveSingleItem().Handler.ShouldBe("acme-old");
    }

    [Fact]
    public async Task AFailedDeliveryCanBeListedRetriedAndRemoved()
    {
        var seen = new Seen();
        var behave = 0;
        seen.Behavior = (_, _) => Volatile.Read(ref behave) == 0 ? throw new InvalidOperationException("Down.") : Task.CompletedTask;
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms => cms.Events.Outbox.MaxAttempts = 2)));
        await database.CreateAsync(Editor, Titled("First"));
        await database.CreateAsync(Editor, Titled("Second"));
        await DrainAsync(database.Database.Services);
        var dead = database.Database.Services.GetRequiredService<IEventDeadLetters>();

        var failed = await dead.ListAsync(0, 50, Token);

        failed.Count.ShouldBe(2);
        failed.ShouldAllBe(item => item.Handler == "saved-outbox" && item.Attempts == 2 && item.LastError != null);

        Volatile.Write(ref behave, 1);
        (await dead.RetryAsync(failed[0].Id, Token)).ShouldBeTrue();
        (await dead.RetryAsync(failed[0].Id, Token)).ShouldBeFalse();
        (await dead.RemoveAsync(failed[1].Id, Token)).ShouldBeTrue();
        (await dead.RemoveAsync(failed[1].Id, Token)).ShouldBeFalse();

        (await DrainAsync(database.Database.Services)).ShouldBe(1);
        (await dead.ListAsync(0, 50, Token)).ShouldBeEmpty();
        database.Rows().ShouldHaveSingleItem().Status.ShouldBe(OutboxStatus.Delivered);
    }

    [Fact]
    public async Task AFailureStoresTheTypeOfTheExceptionAndNoCredentialsOrQueryStrings()
    {
        var seen = new Seen();
        seen.Behavior = (_, _) => throw new HttpRequestException("POST https://user:pw@hooks.example/x?token=s3cr3t#frag failed with 500");
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms => cms.Events.Outbox.MaxAttempts = 1)));
        await database.CreateAsync(Editor, Titled("T"));

        await DrainAsync(database.Database.Services);

        var error = database.Rows().Single().LastError!;
        error.ShouldStartWith("System.Net.Http.HttpRequestException: ");
        error.ShouldContain("https://hooks.example failed with 500");
        error.ShouldNotContain("s3cr3t");
        error.ShouldNotContain("pw@");
        error.ShouldNotContain("frag");
    }

    [Fact]
    public void ErrorTextKeepsTheHostAndPathOfEveryUrlAndNothingElseOfIt()
    {
        var text = OutboxErrorText.Of(new InvalidOperationException("a http://h/p?q=1 and ftp://u:p@h2:21/f.txt?x=y then wss://h3/ws#z"), "{}");

        text.ShouldBe("System.InvalidOperationException: a http://h and ftp://h2:21 then wss://h3");
        OutboxErrorText.Of(new InvalidOperationException(new string('x', 5000)), "{}").Length.ShouldBe(Job.LastErrorMaxLength);
    }

    // Each delivery takes 20 seconds on the clock, so the lease of the batch is renewed before the second; that renewal fails.
    [Fact]
    public async Task ARenewalThatFailsEndsTheBatchAndGivesTheRowsNotTriedBackWithTheirAttempts()
    {
        var seen = new Seen();
        var faults = new JobFaults();
        var clock = new ManualTimeProvider(JobFixture.Start);
        seen.Behavior = (_, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(20));
            return Task.CompletedTask;
        };
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Services.AddSingleton<TimeProvider>(clock);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(faults));
            cms.Events.Outbox.LeaseDuration = TimeSpan.FromMinutes(1);
            cms.Events.Outbox.DeliveryTimeout = TimeSpan.FromSeconds(30);
        })));
        for (var index = 0; index < 3; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        faults.Fail(command => command.CommandText.StartsWith("UPDATE", StringComparison.Ordinal)
            && command.CommandText.Contains(TestProvider.Quote("lease_until"), StringComparison.Ordinal)
            && !command.CommandText.Contains(TestProvider.Quote("attempts"), StringComparison.Ordinal)
            && !command.CommandText.Contains(TestProvider.Quote("delivered_at"), StringComparison.Ordinal));
        (await DrainAsync(database.Database.Services)).ShouldBe(1);
        faults.Recover();

        seen.Deliveries.Count.ShouldBe(1);
        var rows = database.Rows();
        rows[0].Status.ShouldBe(OutboxStatus.Delivered);
        rows.Skip(1).ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 0 && row.LeaseOwner == null);
    }

    // Batches of three rows, and each delivery takes 20 seconds on the clock. The renewal before the second delivery fails, and
    // so does the release of the two rows not tried, which keep their lease and their attempt. The next drain claims nothing of
    // the owner, the fourth row included, until that lease has ended, and then delivers the three in the order of their events.
    [Fact]
    public async Task AnOwnersLaterRowsAreNotDeliveredBeforeTheRowsOfAReleaseThatFailed()
    {
        var seen = new Seen();
        var faults = new JobFaults();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var cutOff = TimeSpan.FromSeconds(30);
        var timers = new WatchedTimers(clock);
        seen.Behavior = (_, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(20));
            return Task.CompletedTask;
        };
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Services.AddSingleton<TimeProvider>(timers);
            cms.Services.AddSingleton<ILoggerProvider>(logs);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(faults));
            cms.Events.Outbox.BatchSize = 3;
            cms.Events.Outbox.LeaseDuration = TimeSpan.FromMinutes(1);
            cms.Events.Outbox.DeliveryTimeout = cutOff;
        })));
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        faults.Fail(command => command.CommandText.StartsWith("UPDATE", StringComparison.Ordinal)
            && (command.CommandText.Contains($"{TestProvider.Quote("attempts")} - 1", StringComparison.Ordinal)
                || (command.CommandText.Contains(TestProvider.Quote("lease_until"), StringComparison.Ordinal)
                    && !command.CommandText.Contains(TestProvider.Quote("attempts"), StringComparison.Ordinal)
                    && !command.CommandText.Contains(TestProvider.Quote("delivered_at"), StringComparison.Ordinal))));
        var drainer = database.Database.Services.GetRequiredService<OutboxDrainer>();
        (await drainer.DrainAsync(Token)).ShouldBe(1);
        faults.Recover();

        logs.Count("RenewFailed").ShouldBe(1);
        logs.Count("SettleFailed").ShouldBe(2);
        var rows = database.Rows();
        rows.Skip(1).Take(2).ShouldAllBe(row => row.Status == OutboxStatus.Pending && row.Attempts == 1 && row.LeaseOwner != null);
        (rows[3].Attempts, rows[3].LeaseOwner).ShouldBe((0, null));

        var waiting = timers.WhenSetAsync(due => due > cutOff);
        waiting.IsCompleted.ShouldBeFalse();
        seen.Behavior = (_, _) => Task.CompletedTask;
        var drain = drainer.DrainAsync(Token);
        await Task.WhenAny(waiting, drain).WaitAsync(TimeSpan.FromSeconds(30), Token);
        seen.Deliveries.Count.ShouldBe(1);
        drain.IsCompleted.ShouldBeFalse();

        clock.Advance(TimeSpan.FromMinutes(1));
        (await drain.WaitAsync(TimeSpan.FromSeconds(30), Token)).ShouldBe(3);

        seen.Deliveries.Select(delivery => delivery.Key).ShouldBe(rows.Select(row => row.Id));
        seen.Deliveries.Select(delivery => delivery.Attempt).ShouldBe([1, 2, 2, 1]);
        database.Rows().ShouldAllBe(row => row.Status == OutboxStatus.Delivered);
    }

    // As above, but the renewal lands, moving the lease of the two rows not tried to 80 seconds, before it fails (#3558). The
    // lane waits for that lease, not the one the claim took, so the fourth row is not claimed at 60 seconds while the two are
    // still held.
    [Fact]
    public async Task ARenewalThatLandsAndThenFailsHoldsBackTheOwnersLaterRowsUntilTheRenewedLeaseEnds()
    {
        var seen = new Seen();
        var faults = new JobFaults();
        var landing = new RenewalLandsThenFails();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var cutOff = TimeSpan.FromSeconds(30);
        var timers = new WatchedTimers(clock);
        seen.Behavior = (_, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(20));
            return Task.CompletedTask;
        };
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Services.AddSingleton<TimeProvider>(timers);
            cms.Services.AddSingleton<ILoggerProvider>(logs);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(faults, landing));
            cms.Events.Outbox.BatchSize = 3;
            cms.Events.Outbox.LeaseDuration = TimeSpan.FromMinutes(1);
            cms.Events.Outbox.DeliveryTimeout = cutOff;
        })));
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        landing.Arm();
        faults.Fail(command => command.CommandText.StartsWith("UPDATE", StringComparison.Ordinal)
            && command.CommandText.Contains($"{TestProvider.Quote("attempts")} - 1", StringComparison.Ordinal));
        var drainer = database.Database.Services.GetRequiredService<OutboxDrainer>();
        (await drainer.DrainAsync(Token)).ShouldBe(1);
        faults.Recover();

        landing.Landed.ShouldBeTrue();
        logs.Count("RenewFailed").ShouldBe(1);
        logs.Count("SettleFailed").ShouldBe(2);
        var rows = database.Rows();
        var renewed = (OutboxStatus.Pending, 1, (DateTimeOffset?)JobFixture.Start.AddSeconds(80));
        rows.Skip(1).Take(2).Select(row => (row.Status, row.Attempts, row.LeaseUntil)).ShouldBe([renewed, renewed]);
        (rows[3].Attempts, rows[3].LeaseOwner).ShouldBe((0, null));

        // The lane waits the 60 seconds the renewed lease has left, not the 40 of the claim's.
        var waiting = timers.WhenSetAsync(due => due == TimeSpan.FromMinutes(1));
        seen.Behavior = (_, _) => Task.CompletedTask;
        var drain = drainer.DrainAsync(Token);
        await Task.WhenAny(waiting, drain).WaitAsync(TimeSpan.FromSeconds(30), Token);
        waiting.IsCompleted.ShouldBeTrue();
        seen.Deliveries.Count.ShouldBe(1);
        drain.IsCompleted.ShouldBeFalse();

        clock.Advance(TimeSpan.FromMinutes(1));
        (await drain.WaitAsync(TimeSpan.FromSeconds(30), Token)).ShouldBe(3);

        seen.Deliveries.Select(delivery => delivery.Key).ShouldBe(rows.Select(row => row.Id));
        seen.Deliveries.Select(delivery => delivery.Attempt).ShouldBe([1, 2, 2, 1]);
        database.Rows().ShouldAllBe(row => row.Status == OutboxStatus.Delivered);
    }

    // Batches of two rows. The first claim's update lands and its read-back finds the database busy, and the release of what it
    // took fails, so the first two rows keep their lease. The retry of the claim waits for that lease too, rather than claim the
    // two rows after them, and then the four are delivered in the order of their events.
    [Fact]
    public async Task TheRetryOfAClaimWhoseReleaseFailedWaitsForItsLease()
    {
        var seen = new Seen();
        var busy = new BusyReadBack();
        var logs = new RecordingLogs();
        var clock = new ManualTimeProvider(JobFixture.Start);
        var timers = new WatchedTimers(clock);
        var outbox = new OutboxOptions();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Services.AddSingleton<TimeProvider>(timers);
            cms.Services.AddSingleton<ILoggerProvider>(logs);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(busy));
            cms.Events.Outbox.BatchSize = 2;
        })));
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        busy.Arm();
        var drain = DrainAsync(database.Database.Services);
        await timers.WhenSetAsync(due => due == TimeSpan.FromMilliseconds(50)).WaitAsync(TimeSpan.FromSeconds(30), Token);
        logs.Count("SettleFailed").ShouldBe(2);

        var waiting = timers.WhenSetAsync(due => due > outbox.DeliveryTimeout);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        await Task.WhenAny(waiting, drain).WaitAsync(TimeSpan.FromSeconds(30), Token);
        seen.Deliveries.ShouldBeEmpty();
        drain.IsCompleted.ShouldBeFalse();

        clock.Advance(outbox.LeaseDuration);
        (await drain.WaitAsync(TimeSpan.FromSeconds(30), Token)).ShouldBe(4);

        seen.Deliveries.Select(delivery => delivery.Key).ShouldBe(database.Rows().Select(row => row.Id));
        seen.Deliveries.Select(delivery => delivery.Attempt).ShouldBe([2, 2, 1, 1]);
    }

    // Batches of two rows. The first claim's update lands and then throws, with nothing of it read back (#4018). What it took
    // goes back with the attempt it counted, so the next claim takes those two rows first, rather than the two after them.
    [Fact]
    public async Task AClaimWhoseUpdateLandsAndThenThrowsGivesBackWhatItTook()
    {
        var seen = new Seen();
        var lost = new LostClaim();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(lost));
            cms.Events.Outbox.BatchSize = 2;
        })));
        for (var index = 0; index < 4; index++)
        {
            await database.CreateAsync(Editor, Titled($"T{index}"));
        }

        lost.Arm();
        await DrainAsync(database.Database.Services);
        await DrainAsync(database.Database.Services);

        lost.Landed.ShouldBe(2);
        seen.Deliveries.Select(delivery => delivery.Key).ShouldBe(database.Rows().Select(row => row.Id));
        seen.Deliveries.Select(delivery => delivery.Attempt).ShouldBe([1, 1, 1, 1]);
    }

    // The prune is a job of its own, run hourly, so that the table is not walked for old rows on every drain.
    [Fact]
    public async Task TheDrainLeavesOldDeliveredRowsToThePrune()
    {
        var seen = new Seen();
        var clock = new ManualTimeProvider(JobFixture.Start);
        using var database = new ServiceDatabase(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Services.AddSingleton<TimeProvider>(clock);
            cms.Events.Outbox.Retention = TimeSpan.Zero;
        })));
        await database.CreateAsync(Editor, Titled("T"));
        await DrainAsync(database.Database.Services);
        clock.Advance(TimeSpan.FromSeconds(1));

        await DrainAsync(database.Database.Services);

        database.Rows().ShouldHaveSingleItem().Status.ShouldBe(OutboxStatus.Delivered);
    }

    private static void StopAtTheSecondDelivery(Seen seen, CancellationTokenSource stopping) =>
        seen.Behavior = (_, _) =>
        {
            if (seen.Calls.Count == 1)
            {
                return Task.CompletedTask;
            }

            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        };

    // A host that gives a stop six seconds, three of them to the drain, on a clock that only the test moves.
    private static ServiceDatabase StoppingDatabase(Seen seen, ManualTimeProvider clock, RecordingLogs logs, EndingWrites writes, Action<FluentCMS.Core.DependencyInjection.FluentCmsBuilder>? more = null) =>
        new(EventRegistrations.With(seen, Fast(cms =>
        {
            cms.Jobs.Options.ReleaseTimeout = TimeSpan.FromSeconds(6);
            cms.Services.AddSingleton<TimeProvider>(clock);
            cms.Services.AddSingleton<ILoggerProvider>(logs);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(writes, writes.Connections));
            more?.Invoke(cms);
        })));

    private static Task<int> DrainWithAsync(IServiceProvider instance, CancellationToken token) =>
        instance.GetRequiredService<OutboxDrainer>().DrainAsync(token);

    // As if the workers that hold these rows had stopped renewing.
    private static void ExpireLeases(ServiceDatabase database) =>
        database.Read(context => context.Set<OutboxMessage>().Where(row => row.LeaseOwner != null).ExecuteUpdate(row => row.SetProperty(column => column.LeaseUntil, DateTimeOffset.UtcNow.AddMinutes(-1))));
}
