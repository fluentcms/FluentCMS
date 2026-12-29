using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SQLitePCL;

namespace FluentCMS.Data.Sqlite;

// A transaction that EF begins asynchronously waits for the one write lock without its thread. Microsoft.Data.Sqlite and
// SQLite's busy timeout both block it, and with enough waiting writers no pool thread is left for the writer that holds the
// lock, whose hooks run on the pool, so all of them wait for each other until they time out (#4260). So BEGIN IMMEDIATE is
// tried once at a time, with the pauses of SQLite's own busy handler between the tries, which queue no worse than it does.
internal sealed class SqliteWriterWait : DbTransactionInterceptor
{
    private static readonly int[] PausesInMilliseconds = [1, 2, 5, 10, 15, 20, 25, 25, 25, 50, 50, 100];

    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default) =>
        result.HasResult
            ? result
            : InterceptionResult<DbTransaction>.SuppressWithResult(await BeginAsync((SqliteConnection)connection, eventData.IsolationLevel, cancellationToken));

    // Gives up with the driver's error after the connection's default timeout, as the driver does (0 waits without end).
    public static async Task<SqliteTransaction> BeginAsync(SqliteConnection connection, IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        var bound = connection.DefaultTimeout;
        var busyTimeout = BusyTimeout(connection);
        var waited = Stopwatch.StartNew();
        for (var tries = 0; ; tries++)
        {
            try
            {
                return TryBegin(connection, isolationLevel, bound, busyTimeout);
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode is raw.SQLITE_BUSY or raw.SQLITE_LOCKED
                && (bound == 0 || waited.Elapsed.TotalSeconds < bound))
            {
            }

            await Task.Delay(PausesInMilliseconds[Math.Min(tries, PausesInMilliseconds.Length - 1)], cancellationToken);
        }
    }

    // The driver looks at the time after a try, so a negative timeout is one try.
    private static SqliteTransaction TryBegin(SqliteConnection connection, IsolationLevel isolationLevel, int bound, int busyTimeout)
    {
        connection.DefaultTimeout = -1;
        _ = raw.sqlite3_busy_timeout(connection.Handle, 0);
        try
        {
            return connection.BeginTransaction(isolationLevel);
        }
        finally
        {
            _ = raw.sqlite3_busy_timeout(connection.Handle, busyTimeout);
            connection.DefaultTimeout = bound;
        }
    }

    private static int BusyTimeout(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
