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
internal sealed class PluginEventStaging(
    IServiceScopeFactory scopes,
    OutboxRows rows,
    OutboxKick kick,
    EventDispatcher dispatcher,
    IOperationContextAccessor operation,
    TimeProvider time,
    ILogger<PluginEventStaging> logger) : DbTransactionInterceptor, IPluginEventStaging
{
    // By EF's id of the transaction, since Npgsql uses one DbTransaction object for several. What a transaction that never
    // committed left is replaced by the next one of its context.
    private readonly ConcurrentDictionary<DbContext, Staged> _staged = new();

    public async Task StageAsync(DbContext context, CmsEvent message, CancellationToken cancellationToken)
    {
        var id = context.Database.CurrentTransaction!.TransactionId;
        if (!_staged.TryGetValue(context, out var staged) || staged.Transaction != id)
        {
            _staged[context] = staged = new Staged(id);
        }

        if (staged.Events.Exists(held => held.EventId == message.EventId))
        {
            return;
        }

        message.AttributeTo(operation, time);
        var built = await rows.BuildAsync([message], cancellationToken);
        if (built.Count > 0)
        {
            await using var scope = scopes.CreateAsyncScope();
            var system = await JoinAsync(scope, context, cancellationToken);
            system.AddRange(built);
            await system.SaveChangesAsync(cancellationToken);
            staged.HasRows = true;
        }

        staged.Events.Add(message);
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

    // EF does not say which savepoint it was, so the outbox says which events are left. Emptied first, so that a read that
    // fails leaves none to tell that may be gone.
    private async Task KeepRecordedAsync(DbContext context, Staged staged, CancellationToken cancellationToken)
    {
        List<CmsEvent> events = [.. staged.Events];
        staged.Events.Clear();
        var ids = events.ConvertAll(held => held.EventId);

        await using var scope = scopes.CreateAsyncScope();
        var system = await JoinAsync(scope, context, cancellationToken);
        var recorded = await system.Set<OutboxMessage>().Where(row => ids.Contains(row.EventId)).Select(row => row.EventId).Distinct().ToListAsync(cancellationToken);
        staged.Events.AddRange(events.Where(held => recorded.Contains(held.EventId)));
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
        foreach (var message in staged.Events)
        {
            try
            {
                await dispatcher.DispatchAsync(message);
            }
            catch (Exception exception)
            {
                EventLog.HandlersUnavailable(logger, exception, message.GetType().Name, message.EventId);
            }
        }

        if (staged.HasRows)
        {
            await kick.KickAsync();
        }
    }

    private sealed class Staged(Guid transaction)
    {
        public Guid Transaction { get; } = transaction;

        public List<CmsEvent> Events { get; } = [];

        public bool HasRows { get; set; }
    }
}
