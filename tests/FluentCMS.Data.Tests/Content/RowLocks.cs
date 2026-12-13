using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Globalization;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Shouldly;

namespace FluentCMS.Data.Tests.Content;

// What the tests of the lock order (#3524) hold a transaction with and look at. Every wait is bounded, so that a deadlock
// or a hang fails its test rather than the run.
internal static class RowLocks
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    // Whether a command has a parameter of that id, which SQLite sends as text.
    public static bool Names(DbCommand command, Guid id) =>
        command.Parameters.Cast<DbParameter>().Any(parameter => parameter.Value is Guid value ? value == id : parameter.Value is string text && Guid.TryParse(text, out var parsed) && parsed == id);

    public static bool Names(DbCommand command, string value) =>
        command.Parameters.Cast<DbParameter>().Any(parameter => parameter.Value is string text && text == value);

    // Another request, started beside one held in its transaction, and returned once the server shows a session waiting for
    // a lock or the request has ended. SQLite shows nothing of a writer that waits in its BEGIN for the one write lock, so
    // there it is returned at once and waits for the held transaction's commit.
    public static async Task<Task> BesideAsync(string connectionString, Func<Task> request, CancellationToken cancellationToken)
    {
        var running = Task.Run(request, cancellationToken);
        if (TestProvider.IsSqlite)
        {
            return running;
        }

        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(Limit);
        await using var connection = TestProvider.IsPostgreSql
            ? (DbConnection)new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ToString())
            : new SqlConnection(new SqlConnectionStringBuilder(connectionString) { Pooling = false }.ToString());
        await connection.OpenAsync(bound.Token);
        await using var command = connection.CreateCommand();
        command.CommandText = TestProvider.IsPostgreSql
            ? "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'"
            : "SELECT count(*) FROM sys.dm_tran_locks WHERE resource_database_id = DB_ID() AND request_status <> 'GRANT'";
        try
        {
            while (!running.IsCompleted && Convert.ToInt64(await command.ExecuteScalarAsync(bound.Token), CultureInfo.InvariantCulture) == 0)
            {
                await Task.Delay(Poll, bound.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Waited {Limit.TotalSeconds:0} seconds for the other request to wait for a lock or end.");
        }

        return running;
    }

    // Another request that commits while held is in its transaction, as a database that does not serialise writers lets it
    // while held has written nothing. SQLite has one writer, which held took at its BEGIN, so there held lets it go, having
    // written nothing, and takes it again.
    public static async Task CommittedMeanwhileAsync(DbContext held, Func<Task> request)
    {
        if (!TestProvider.IsSqlite)
        {
            await request();
            return;
        }

        var transaction = held.Database.CurrentTransaction!.GetDbTransaction();
        await using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "COMMIT";
        await command.ExecuteNonQueryAsync(ServiceDatabase.Token);
        await request();
        command.CommandText = "BEGIN IMMEDIATE";
        await command.ExecuteNonQueryAsync(ServiceDatabase.Token);
    }

    // What SQLite counts as written on the connection of held since it was opened, which a transaction that has written
    // nothing leaves as it was. Zero on a server, which these tests ask only of SQLite.
    public static async Task<long> ChangesAsync(DbContext held)
    {
        if (!TestProvider.IsSqlite)
        {
            return 0;
        }

        if (held.Database.GetDbConnection().State != ConnectionState.Open)
        {
            await held.Database.OpenConnectionAsync(ServiceDatabase.Token);
        }

        await using var command = held.Database.GetDbConnection().CreateCommand();
        command.Transaction = held.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = "SELECT total_changes()";
        return Convert.ToInt64(await command.ExecuteScalarAsync(ServiceDatabase.Token), CultureInfo.InvariantCulture);
    }

    // Another request while held is in its transaction: at once while held has written nothing, as above, and beside it once it
    // has, to wait for what it holds. baseline is ChangesAsync of held before its transaction began.
    public static async Task<Task> WhileHeldAsync(DbContext held, long baseline, string connectionString, Func<Task> request, CancellationToken cancellationToken)
    {
        if (TestProvider.IsSqlite && await ChangesAsync(held) == baseline)
        {
            await CommittedMeanwhileAsync(held, request);
            return Task.CompletedTask;
        }

        return await BesideAsync(connectionString, request, cancellationToken);
    }
}

// Runs what a test gives it at the first command of one context that matches, before the command is sent or once it has
// run, and lets the command go on when that is done.
internal sealed class CommandGate(Func<DbCommand, bool> matches, bool after = true) : DbCommandInterceptor
{
    private int _passed;

    public DbContext? Context { get; set; }

    public Func<Task>? At { get; set; }

    public bool Passed => Volatile.Read(ref _passed) == 1;

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (!after)
        {
            await PassAsync(command, eventData.Context);
        }

        return result;
    }

    public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (after)
        {
            await PassAsync(command, eventData.Context);
        }

        return result;
    }

    // A save sends its batch as a query on some providers. Once it has run its reader is open, so it is held only before.
    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (!after)
        {
            await PassAsync(command, eventData.Context);
        }

        return result;
    }

    // A reader can be open before the server has locked a row, which a locking read does as it sends the row, so a read is held
    // once its first row has been read, or once it is known to have none.
    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(after && command.CommandText.StartsWith("SELECT ", StringComparison.Ordinal) && Take(command, eventData.Context) is { } at
            ? new FirstRowGate(result, at)
            : result);

    private async Task PassAsync(DbCommand command, DbContext? context)
    {
        if (Take(command, context) is { } at)
        {
            await at().WaitAsync(RowLocks.Limit, ServiceDatabase.Token);
        }
    }

    private Func<Task>? Take(DbCommand command, DbContext? context) =>
        context is not null && ReferenceEquals(context, Context) && At is { } at && matches(command) && Interlocked.Exchange(ref _passed, 1) == 0 ? at : null;

    private sealed class FirstRowGate(DbDataReader inner, Func<Task> at) : DbDataReader
    {
        private Func<Task>? _pending = at;
        private int _disposed;

        public override int Depth => inner.Depth;

        public override int FieldCount => inner.FieldCount;

        public override bool HasRows => inner.HasRows;

        public override bool IsClosed => inner.IsClosed;

        public override int RecordsAffected => inner.RecordsAffected;

        public override int VisibleFieldCount => inner.VisibleFieldCount;

        public override object this[int ordinal] => inner[ordinal];

        public override object this[string name] => inner[name];

        public override bool Read()
        {
            var read = inner.Read();
            Interlocked.Exchange(ref _pending, null)?.Invoke().WaitAsync(RowLocks.Limit, ServiceDatabase.Token).GetAwaiter().GetResult();
            return read;
        }

        public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            var read = await inner.ReadAsync(cancellationToken);
            if (Interlocked.Exchange(ref _pending, null) is { } pending)
            {
                await pending().WaitAsync(RowLocks.Limit, ServiceDatabase.Token);
            }

            return read;
        }

        public override bool NextResult() => inner.NextResult();

        public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => inner.NextResultAsync(cancellationToken);

        public override bool GetBoolean(int ordinal) => inner.GetBoolean(ordinal);

        public override byte GetByte(int ordinal) => inner.GetByte(ordinal);

        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);

        public override char GetChar(int ordinal) => inner.GetChar(ordinal);

        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);

        public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);

        public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);

        public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);

        public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);

        public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);

        public override T GetFieldValue<T>(int ordinal) => inner.GetFieldValue<T>(ordinal);

        public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken) => inner.GetFieldValueAsync<T>(ordinal, cancellationToken);

        public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);

        public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);

        public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);

        public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);

        public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);

        public override string GetName(int ordinal) => inner.GetName(ordinal);

        public override int GetOrdinal(string name) => inner.GetOrdinal(name);

        public override string GetString(int ordinal) => inner.GetString(ordinal);

        public override Stream GetStream(int ordinal) => inner.GetStream(ordinal);

        public override TextReader GetTextReader(int ordinal) => inner.GetTextReader(ordinal);

        public override object GetValue(int ordinal) => inner.GetValue(ordinal);

        public override int GetValues(object[] values) => inner.GetValues(values);

        public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);

        public override Task<bool> IsDBNullAsync(int ordinal, CancellationToken cancellationToken) => inner.IsDBNullAsync(ordinal, cancellationToken);

        public override DataTable? GetSchemaTable() => inner.GetSchemaTable();

        public override System.Collections.IEnumerator GetEnumerator() => ((System.Collections.IEnumerable)inner).GetEnumerator();

        public override void Close()
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                inner.Close();
            }
        }

        public override Task CloseAsync() => Volatile.Read(ref _disposed) == 0 ? inner.CloseAsync() : Task.CompletedTask;

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                await inner.DisposeAsync();
            }

            await base.DisposeAsync();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

// Runs what a test gives it before the first transaction of one context begins.
internal sealed class TransactionGate : DbTransactionInterceptor
{
    private int _passed;

    public DbContext? Context { get; set; }

    public Func<Task>? At { get; set; }

    public bool Passed => Volatile.Read(ref _passed) == 1;

    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context && ReferenceEquals(context, Context) && At is { } at && Interlocked.Exchange(ref _passed, 1) == 0)
        {
            await at().WaitAsync(RowLocks.Limit, ServiceDatabase.Token);
        }

        return result;
    }
}

// Counts the commands that the database ended as a deadlock's victim, which the content service would run again, and says
// what each was, so that a failure names its cycle: the statement the victim ran, the server's message and detail, and on
// SQL Server the graphs of the last deadlocks it kept, which name both sessions' statements and the locks they waited for.
internal sealed class Deadlocks : DbCommandInterceptor
{
    private const string Graphs = """
        SELECT TOP (3) CAST(event.query('.') AS nvarchar(max))
        FROM (
            SELECT CAST(target.target_data AS xml) AS data
            FROM sys.dm_xe_session_targets AS target
            JOIN sys.dm_xe_sessions AS session ON session.address = target.event_session_address
            WHERE session.name = 'system_health' AND target.target_name = 'ring_buffer') AS ring
        CROSS APPLY ring.data.nodes('RingBufferTarget/event[@name="xml_deadlock_report"]') AS events(event)
        ORDER BY event.value('(@timestamp)[1]', 'datetime2') DESC
        """;

    private static readonly IDataProvider Provider = TestProvider.Offline();

    private readonly ConcurrentQueue<string> _seen = new();

    public int Count => _seen.Count;

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        if (Provider.IsDeadlock(eventData.Exception))
        {
            var detail = eventData.Exception is PostgresException postgres ? $"{postgres.MessageText} {postgres.Detail}" : eventData.Exception.Message;
            _seen.Enqueue($"{detail}{Environment.NewLine}{command.CommandText}");
        }

        return Task.CompletedTask;
    }

    public async Task ShouldBeNoneAsync(string connectionString)
    {
        if (_seen.IsEmpty)
        {
            return;
        }

        List<string> told = [$"{Count} deadlock(s):", .. _seen];
        if (TestProvider.IsSqlServer)
        {
            try
            {
                await using var connection = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { Pooling = false }.ToString());
                await connection.OpenAsync(ServiceDatabase.Token);
                await using var command = connection.CreateCommand();
                command.CommandText = Graphs;
                await using var reader = await command.ExecuteReaderAsync(ServiceDatabase.Token);
                while (await reader.ReadAsync(ServiceDatabase.Token))
                {
                    told.Add(reader.GetString(0));
                }
            }
#pragma warning disable CA1031 // The graphs only add to a failure that is reported anyway.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                told.Add($"The deadlock graphs could not be read: {exception.Message}");
            }
        }

        throw new ShouldAssertException(string.Join(Environment.NewLine + Environment.NewLine, told));
    }
}
