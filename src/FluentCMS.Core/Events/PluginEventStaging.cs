using System.Collections.Concurrent;
using System.Data.Common;
using FluentCMS.Content;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Events;
using FluentCMS.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Events;

// PluginDbContext<T>.StageEventAsync: the rows of cms_outbox are written on the plugin's own connection in its own
// transaction, by a SystemDbContext that joins both, so that they commit or roll back with the plugin's rows on every
// provider, and on SQLite without a second writer (ADR 0018). As an interceptor of the plugin contexts of a scope it sees the
// commit, and then runs the in-process handlers and asks for a drain. A commit it does not see, or one that is reported as
// failed though it landed, leaves the rows to the sweep.
// Every plugin context is built with it, also where nothing is staged and the services of a running host are missing, so it
// asks for nothing before it is used: the drainer behind the kick has the options of every job queue built, some of which
// read the configuration.
internal sealed class PluginEventStaging(IServiceProvider services) : DbTransactionInterceptor, IPluginEventStaging
{
    private readonly IServiceScopeFactory _scopes = services.GetRequiredService<IServiceScopeFactory>();

    // By EF's id of the transaction, since Npgsql uses one DbTransaction object for several. What a transaction that never
    // committed left is replaced by the next one of its context.
    private readonly ConcurrentDictionary<DbContext, Staged> _staged = new();

    public async Task StageAsync(DbContext context, CmsEvent message, CancellationToken cancellationToken)
    {
        var id = context.Database.CurrentTransaction!.TransactionId;
        if (!_staged.TryGetValue(context, out var staged) || staged.Transaction != id)
        {
            _staged[context] = staged = new Staged(id, services.GetRequiredService<EventDispatcher>(), services.GetRequiredService<ILogger<PluginEventStaging>>());
        }

        // One whose rows a savepoint took past EF is staged again.
        var before = staged.Events.FindAll(held => held.Message.EventId == message.EventId);
        if (before.Count > 0)
        {
            if (!before[0].Recorded || (await RecordedAsync(context, before, cancellationToken)).Count > 0)
            {
                return;
            }

            staged.Events.Remove(before[0]);
        }

        message.AttributeTo(services.GetRequiredService<IOperationContextAccessor>(), services.GetRequiredService<TimeProvider>());
        var built = await services.GetRequiredService<OutboxRows>().BuildAsync([message], cancellationToken);
        if (built.Count > 0)
        {
            await using var scope = _scopes.CreateAsyncScope();
            var system = await JoinAsync(scope, context, cancellationToken);
            system.AddRange(built);
            await system.SaveChangesAsync(cancellationToken);
        }

        staged.Events.Add((message, built.Count > 0));
    }

    public override InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        if (Find(eventData) is { Events.Count: > 0 } staged)
        {
            Task.Run(() => CheckAsync(eventData.Context!, staged, CancellationToken.None)).GetAwaiter().GetResult();
        }

        return result;
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (Find(eventData) is { Events.Count: > 0 } staged)
        {
            await CheckAsync(eventData.Context!, staged, cancellationToken);
        }

        return result;
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (Take(eventData) is { } staged)
        {
            Task.Run(() => TellAsync(staged)).GetAwaiter().GetResult();
        }
    }

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
        Take(eventData) is { } staged ? TellAsync(staged) : Task.CompletedTask;

    public override void RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData)
    {
        if (Find(eventData) is { Events.Count: > 0 } staged)
        {
            Task.Run(() => KeepRecordedAsync(eventData.Context!, staged, CancellationToken.None)).GetAwaiter().GetResult();
        }
    }

    public override Task RolledBackToSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default) =>
        Find(eventData) is { Events.Count: > 0 } staged ? KeepRecordedAsync(eventData.Context!, staged, cancellationToken) : Task.CompletedTask;

    private Staged? Find(TransactionEventData eventData) =>
        eventData.Context is { } context && _staged.TryGetValue(context, out var staged) && staged.Transaction == eventData.TransactionId ? staged : null;

    private Staged? Take(TransactionEventData eventData)
    {
        var staged = Find(eventData);
        if (staged is not null)
        {
            _staged.TryRemove(eventData.Context!, out _);
        }

        return staged;
    }

    // PostgreSQL answers the commit of a transaction that a failed statement has aborted with a rollback and no error, and EF
    // tells of a commit. This read fails in such a transaction, and so does the commit then. It also finds the events that a
    // savepoint took which was rolled back past EF.
    private async Task CheckAsync(DbContext context, Staged staged, CancellationToken cancellationToken)
    {
        var recorded = await RecordedAsync(context, staged.Events, cancellationToken);
        staged.Events.RemoveAll(held => held.Recorded && !recorded.Contains(held.Message.EventId));
    }

    // EF does not say which savepoint it was, so the outbox says which events are left, and of one without a row nobody
    // knows. Emptied first, so that a read that fails leaves none to tell that may be gone.
    private async Task KeepRecordedAsync(DbContext context, Staged staged, CancellationToken cancellationToken)
    {
        List<(CmsEvent Message, bool Recorded)> events = [.. staged.Events];
        staged.Events.Clear();
        var left = await RecordedAsync(context, events, cancellationToken);
        staged.Events.AddRange(events.Where(held => left.Contains(held.Message.EventId)));
        if (staged.Events.Count < events.Count)
        {
            EventLog.StagedEventsDropped(staged.Logger, events.Count - staged.Events.Count);
        }
    }

    private async Task<HashSet<Guid>> RecordedAsync(DbContext context, List<(CmsEvent Message, bool Recorded)> events, CancellationToken cancellationToken)
    {
        var ids = events.ConvertAll(held => held.Message.EventId);
        await using var scope = _scopes.CreateAsyncScope();
        var system = await JoinAsync(scope, context, cancellationToken);
        return [.. await system.Set<OutboxMessage>().Where(row => ids.Contains(row.EventId)).Select(row => row.EventId).Distinct().ToListAsync(cancellationToken)];
    }

    // The connection and the transaction stay the plugin's: the scope that is disposed ends neither.
    private static async Task<SystemDbContext> JoinAsync(AsyncServiceScope scope, DbContext context, CancellationToken cancellationToken)
    {
        var system = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        system.Database.SetDbConnection(context.Database.GetDbConnection());
        await system.Database.UseTransactionAsync(context.Database.CurrentTransaction!.GetDbTransaction(), cancellationToken);
        return system;
    }

    // The transaction has committed, so nothing that goes wrong here may reach the plugin as a commit that failed.
    private async Task TellAsync(Staged staged)
    {
        foreach (var (message, _) in staged.Events)
        {
            try
            {
                await staged.Dispatcher.DispatchAsync(message);
            }
            catch (Exception exception)
            {
                EventLog.HandlersUnavailable(staged.Logger, exception, message.GetType().Name, message.EventId);
            }
        }

        if (staged.Events.Exists(held => held.Recorded))
        {
            try
            {
                await services.GetRequiredService<OutboxKick>().KickAsync();
            }
            catch (Exception exception)
            {
                EventLog.KickFailed(staged.Logger, exception);
            }
        }
    }

    private sealed class Staged(Guid transaction, EventDispatcher dispatcher, ILogger logger)
    {
        public Guid Transaction { get; } = transaction;

        public EventDispatcher Dispatcher { get; } = dispatcher;

        public ILogger Logger { get; } = logger;

        // Each with whether it has rows in the outbox: it has none where no outbox handler is registered for it.
        public List<(CmsEvent Message, bool Recorded)> Events { get; } = [];
    }
}
