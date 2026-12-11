using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using FluentCMS.Core.Caching;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Storage;
using FluentCMS.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FluentCMS.Data.Tests.Migrations;

// Work on the content tables that keeps SQLite's write transaction for longer than the lease of the lock it holds: the
// first command that adds a column waits, inside the transaction, until a renewal of the lock gave up waiting for it and
// read the row, and the commands after it run as they would. The lock has a lease of 300 milliseconds on the real clock,
// and its writes give up after the first busy timeout, about 5 seconds, where a host's wait about 35.
internal sealed class LongTransaction : DbCommandInterceptor
{
    // A renewal gives up within seconds. The wait is far longer because a Windows runner once stalled this for 30 seconds
    // (#3967), and a wait that still runs out says what the lock's context did meanwhile.
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    private readonly TaskCompletionSource _renewalGaveUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<string> _seen = new();
    private long _heldAt;
    private int _held;

    // Registered before AddFluentCms, so that core's default lock gives way to it.
    public static void Lock(IServiceCollection services) =>
        services.AddSingleton<IDistributedLock>(provider => new DatabaseDistributedLock(
            provider.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            provider.GetRequiredService<ILogger<DatabaseDistributedLock>>(),
            provider.GetRequiredService<LeaseRenewalInterceptor>())
        {
            Lease = TimeSpan.FromMilliseconds(300),
        });

    public void Configure(FluentCmsBuilder cms)
    {
        cms.Services.ConfigureDbContext<SystemDbContext>(options => options
            .UseSqlite(sqlite => sqlite.CommandTimeout(1))
            .AddInterceptors(new Renewals(this)));
        cms.Services.ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(this));
    }

    public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.StartsWith("ALTER TABLE", StringComparison.OrdinalIgnoreCase) && Interlocked.Exchange(ref _held, 1) == 0)
        {
            _heldAt = Stopwatch.GetTimestamp();
            try
            {
                await _renewalGaveUp.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException($"No renewal gave up and read the row within {Limit.TotalMinutes:0} minutes; the lock's context saw: {string.Join("; ", _seen.DefaultIfEmpty("nothing"))}");
            }
        }

        return result;
    }

    // A renewal that gave up reads the row; nothing else reads it while the command waits.
    private void See(string what)
    {
        if (Volatile.Read(ref _held) == 1 && _seen.Count < 40)
        {
            _seen.Enqueue($"{what} at {Stopwatch.GetElapsedTime(_heldAt).TotalSeconds:0.0} s");
        }
    }

    private sealed class Renewals(LongTransaction work) : DbCommandInterceptor, IDbConnectionInterceptor, IDbTransactionInterceptor
    {
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            work.See("a read");
            if (Volatile.Read(ref work._held) == 1 && command.CommandText.Contains("\"cms_lock\"", StringComparison.Ordinal))
            {
                work._renewalGaveUp.TrySetResult();
            }

            return ValueTask.FromResult(result);
        }

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            work.See($"a command that failed ({eventData.Exception.Message})");
            return Task.CompletedTask;
        }

        public ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            work.See("a connection opening");
            return ValueTask.FromResult(result);
        }

        public ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            work.See("a transaction beginning");
            return ValueTask.FromResult(result);
        }

        public ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            work.See("a transaction begun");
            return ValueTask.FromResult(result);
        }
    }
}
