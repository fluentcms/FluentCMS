using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using FluentCMS.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Plugins.Webhooks.Tests;

// What held or waited on the database of one host, for a test that times out on a stall it cannot reproduce at will (#4038):
// the write transactions open now and those that were long, the commands running now and those that were long, and the thread
// pool every second. A sample late by seconds means its timer waited for a pool thread, which tells a starved pool from a
// writer that waits on something else. Stacks are captured unformatted and formatted only for the report, and command text carries placeholders,
// never the values of parameters.
internal sealed class DatabaseTrace : IDbCommandInterceptor, IDbTransactionInterceptor, IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(2);
    private const int Kept = 40;

    private readonly ConcurrentDictionary<DbTransaction, Transaction> _transactions = new();
    private readonly ConcurrentDictionary<Guid, Pending> _beginning = new();
    private readonly ConcurrentDictionary<DbCommand, Pending> _commands = new();
    private readonly ConcurrentQueue<string> _long = new();
    private readonly ConcurrentQueue<string> _pool = new();
    private readonly Timer _sampler;
    private long _sampled = Stopwatch.GetTimestamp();

    public DatabaseTrace() => _sampler = new Timer(_ => Sample(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));

    public void AddTo(IServiceCollection services)
    {
        services.ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(this));
        services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(this));
        services.ConfigureDbContext<PluginDbContext<WebhooksPlugin>>(options => options.AddInterceptors(this));
    }

    public void Dispose() => _sampler.Dispose();

    public string Report()
    {
        var report = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"Database trace at {Now}, thread pool now: {PoolCounts()}, the last sample {Seconds(Interlocked.Read(ref _sampled))} ago")
            .AppendLine("Write transactions open now:");
        foreach (var (_, open) in _transactions.OrderBy(pair => pair.Value.Started))
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"  open {Seconds(open.Started)}, {open.Commands} commands, the last {(open.Commands == 0 ? "none" : $"{Seconds(open.LastCommand)} ago: {open.LastText}")}{Committing(open)}")
                .AppendLine(Indent(open.Stack));
        }

        report.AppendLine("Transactions waiting to begin:");
        foreach (var (_, waiting) in _beginning)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"  waiting {Seconds(waiting.Started)}").AppendLine(Indent(waiting.Stack));
        }

        report.AppendLine("Commands running now:");
        foreach (var (_, running) in _commands.OrderBy(pair => pair.Value.Started))
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"  running {Seconds(running.Started)}{Where(running)}: {running.Text}")
                .AppendLine(Indent(running.Stack));
        }

        report.AppendLine(CultureInfo.InvariantCulture, $"Transactions and commands longer than {Long.TotalSeconds:F0} s, the last {Kept}:");
        foreach (var item in _long)
        {
            report.AppendLine(item);
        }

        report.AppendLine("Thread pool, every second:");
        foreach (var sample in _pool)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"  {sample}");
        }

        return report.ToString();
    }

    public InterceptionResult<DbTransaction> TransactionStarting(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
    {
        Beginning(eventData.TransactionId);
        return result;
    }

    public ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        Beginning(eventData.TransactionId);
        return ValueTask.FromResult(result);
    }

    public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        Started(eventData.TransactionId, result);
        return result;
    }

    public ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        Started(eventData.TransactionId, result);
        return ValueTask.FromResult(result);
    }

    public InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        Committing(transaction);
        return result;
    }

    public ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Committing(transaction);
        return ValueTask.FromResult(result);
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Ended(transaction, "committed");

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Ended(transaction, "committed");
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => Ended(transaction, "rolled back");

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Ended(transaction, "rolled back");
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => Failed(transaction, eventData);

    public Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Failed(transaction, eventData);
        return Task.CompletedTask;
    }

    // At creation, before any interceptor executes it: a write that EF sends outside a transaction gets one of its own from
    // the provider's interceptor as it executes, and the wait for the write lock at its BEGIN then falls inside the command's
    // time.
    public DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
    {
        Transaction? open = null;
        var inTransaction = result.Transaction is { } transaction && _transactions.TryGetValue(transaction, out open);
        open?.Touch(TextOf(result));
        _commands[result] = new Pending(Stopwatch.GetTimestamp(), new StackTrace(1, false), TextOf(result), inTransaction);
        return result;
    }

    public DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Executed(command, "ran");
        return result;
    }

    public ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Executed(command, "ran");
        return ValueTask.FromResult(result);
    }

    public int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Executed(command, "ran");
        return result;
    }

    public ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Executed(command, "ran");
        return ValueTask.FromResult(result);
    }

    public object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Executed(command, "ran");
        return result;
    }

    public ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Executed(command, "ran");
        return ValueTask.FromResult(result);
    }

    public void CommandFailed(DbCommand command, CommandErrorEventData eventData) => Executed(command, $"failed ({eventData.Exception.Message})");

    public Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Executed(command, $"failed ({eventData.Exception.Message})");
        return Task.CompletedTask;
    }

    public void CommandCanceled(DbCommand command, CommandEndEventData eventData) => Executed(command, "canceled");

    public Task CommandCanceledAsync(DbCommand command, CommandEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Executed(command, "canceled");
        return Task.CompletedTask;
    }

    private static string Now => DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private static string Seconds(long started) => $"{Stopwatch.GetElapsedTime(started).TotalSeconds:F1} s";

    private static string PoolCounts()
    {
        ThreadPool.GetAvailableThreads(out var workers, out var ports);
        ThreadPool.GetMinThreads(out var minWorkers, out _);
        return $"{ThreadPool.ThreadCount} threads, {ThreadPool.PendingWorkItemCount} work items waiting, {workers} workers and {ports} completion ports available, {minWorkers} workers before throttling";
    }

    // The frames of FluentCMS, or the top of the stack if it has none, such as in the continuation of an await.
    private static string Format(StackTrace stack)
    {
        var frames = stack.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.Contains(nameof(DatabaseTrace), StringComparison.Ordinal))
            .ToList();
        var ours = frames.Where(line => line.Contains("FluentCMS", StringComparison.Ordinal)).Take(25).ToList();
        return string.Join('\n', ours.Count > 0 ? ours : frames.Take(15));
    }

    private static string Indent(StackTrace stack) => string.Join('\n', Format(stack).Split('\n').Select(line => $"      {line}"));

    private static string TextOf(DbCommand command)
    {
        var text = command.CommandText.ReplaceLineEndings(" ");
        return text.Length > 300 ? text[..300] + "..." : text;
    }

    private static void Keep(ConcurrentQueue<string> queue, string item)
    {
        queue.Enqueue(item);
        while (queue.Count > Kept && queue.TryDequeue(out _))
        {
        }
    }

    private static string Where(Pending command) =>
        command.InTransaction ? " in a transaction" : IsWrite(command.Text) ? " as a write in a transaction of its own" : "";

    private static bool IsWrite(string text) =>
        text.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase);

    private static string Committing(Transaction open) => open.Committing is { } committing ? $", its commit asked {Seconds(committing)} ago" : "";

    private void Sample()
    {
        var late = Stopwatch.GetElapsedTime(Interlocked.Exchange(ref _sampled, Stopwatch.GetTimestamp())) - TimeSpan.FromSeconds(1);
        Keep(_pool, $"{Now} {PoolCounts()}{(late > TimeSpan.FromSeconds(1) ? $", {late.TotalSeconds:F1} s late" : "")}");
    }

    private void Committing(DbTransaction transaction)
    {
        if (_transactions.TryGetValue(transaction, out var open))
        {
            open.Commit();
        }
    }

    private void Beginning(Guid id) => _beginning[id] = new Pending(Stopwatch.GetTimestamp(), new StackTrace(1, false), "", false);

    private void Started(Guid id, DbTransaction transaction)
    {
        var stack = _beginning.TryRemove(id, out var waiting) ? waiting.Stack : new StackTrace(1, false);
        _transactions[transaction] = new Transaction(Stopwatch.GetTimestamp(), stack);
    }

    // A transaction that could not begin has no DbTransaction.
    private void Failed(DbTransaction? transaction, TransactionErrorEventData eventData)
    {
        if (_beginning.TryRemove(eventData.TransactionId, out var waiting))
        {
            Keep(_long, $"  [{Now}] a transaction failed to begin after {Seconds(waiting.Started)} ({eventData.Exception.Message}); pool: {PoolCounts()}\n{Indent(waiting.Stack)}");
        }

        if (transaction is not null)
        {
            Ended(transaction, $"failed in {eventData.Action} ({eventData.Exception.Message})");
        }
    }

    private void Ended(DbTransaction transaction, string outcome)
    {
        if (_transactions.TryRemove(transaction, out var open) && Stopwatch.GetElapsedTime(open.Started) > Long)
        {
            Keep(_long, $"  [{Now}] a transaction {outcome} after {Seconds(open.Started)}, {open.Commands} commands, its last {Seconds(open.LastCommand)} before the end: {open.LastText}{(open.Committing is { } committing ? $"; the commit took {Seconds(committing)}" : "")}; pool: {PoolCounts()}\n{Indent(open.Stack)}");
        }
    }

    private void Executed(DbCommand command, string outcome)
    {
        if (_commands.TryRemove(command, out var running) && Stopwatch.GetElapsedTime(running.Started) > Long)
        {
            Keep(_long, $"  [{Now}] a command {outcome} after {Seconds(running.Started)}{Where(running)}: {running.Text}; pool: {PoolCounts()}\n{Indent(running.Stack)}");
        }
    }

    private sealed record Pending(long Started, StackTrace Stack, string Text, bool InTransaction);

    private sealed class Transaction(long started, StackTrace stack)
    {
        public long Started { get; } = started;

        public StackTrace Stack { get; } = stack;

        public int Commands { get; private set; }

        public long LastCommand { get; private set; } = started;

        public string LastText { get; private set; } = "";

        public long? Committing { get; private set; }

        public void Commit() => Committing = Stopwatch.GetTimestamp();

        public void Touch(string text)
        {
            Commands++;
            LastCommand = Stopwatch.GetTimestamp();
            LastText = text;
        }
    }
}
