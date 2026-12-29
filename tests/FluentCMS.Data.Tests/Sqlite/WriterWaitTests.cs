using System.Diagnostics;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Sqlite;
using FluentCMS.Data.Tests.Providers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Sqlite;

public sealed class WalWriterWaitTests() : WriterWaitTests(new SqliteFileDatabase());

public sealed class RollbackJournalWriterWaitTests() : WriterWaitTests(new SqliteFileDatabase(writeAheadLog: false));

public sealed class InMemoryWriterWaitTests() : WriterWaitTests(null);

// #4260: a write that waits for the write lock of another connection gives its thread back, so each call below returns its
// task while the lock is held; one that blocks its thread returns only once it gave up.
public abstract class WriterWaitTests : IDisposable
{
    private readonly SqliteFileDatabase? _file;
    private readonly ServiceProvider _services;
    private readonly SqliteConnection _other;

    private protected WriterWaitTests(SqliteFileDatabase? file)
    {
        _file = file;
        var connectionString = file?.ConnectionString ?? $"Data Source=writer-wait-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _other = new SqliteConnection(connectionString);
        _other.Open();
        _services = new ServiceCollection()
            .AddFluentCms(cms =>
            {
                if (file is null)
                {
                    cms.UseDataProvider(new SqliteDataProvider(connectionString));
                }
                else
                {
                    file.UseProvider(cms);
                }
            })
            .BuildServiceProvider();
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<SystemDbContext>().Database.Migrate();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _services.Dispose();
        _other.Dispose();
        _file?.Dispose();
        GC.SuppressFinalize(this);
    }

    [SqliteTheory("the wait for SQLite's write lock")]
    [InlineData("BeginTransaction")]
    [InlineData("BeginWrite")]
    [InlineData("SaveChanges")]
    [InlineData("ExecuteUpdate")]
    public async Task AWriteThatWaitsForTheLockHoldsNoThread(string write)
    {
        using var scope = _services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var provider = scope.ServiceProvider.GetRequiredService<IDataProvider>();
        await context.Database.OpenConnectionAsync(Token);
        var before = Timeouts(context);
        var held = _other.BeginTransaction();

        var writing = write switch
        {
            "BeginTransaction" => CommitAsync(context.Database.BeginTransactionAsync(Token)),
            "BeginWrite" => CommitAsync(provider.BeginWriteAsync(context, TimeSpan.FromMinutes(1), Token)),
            "SaveChanges" => SaveAsync(context),
            _ => context.Set<Site>().Where(site => site.IsDefault).ExecuteUpdateAsync(set => set.SetProperty(site => site.Name, "Renamed"), Token),
        };

        writing.IsCompleted.ShouldBeFalse();
        await held.DisposeAsync();
        await writing;
        Timeouts(context).ShouldBe(before);

        // Nothing of the write is left holding the lock.
        await _other.BeginTransaction().DisposeAsync();
    }

    [SqliteFact("the wait for SQLite's write lock")]
    public async Task AWaitEndsAtItsBoundWithTheDriversError()
    {
        using var scope = _services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var provider = scope.ServiceProvider.GetRequiredService<IDataProvider>();
        await context.Database.OpenConnectionAsync(Token);
        var before = Timeouts(context);
        await using var held = _other.BeginTransaction();

        var waited = Stopwatch.StartNew();
        var busy = await Should.ThrowAsync<SqliteException>(() => provider.BeginWriteAsync(context, TimeSpan.FromSeconds(1), Token));

        waited.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));
        provider.IsLockTimeout(busy).ShouldBeTrue(busy.ToString());
        Timeouts(context).ShouldBe(before);
        context.Database.CurrentTransaction.ShouldBeNull();
    }

    [SqliteFact("the wait for SQLite's write lock")]
    public async Task ACancelledWaitEndsAndLeavesTheConnectionAsItWas()
    {
        using var scope = _services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        await context.Database.OpenConnectionAsync(Token);
        var before = Timeouts(context);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await using (_other.BeginTransaction())
        {
            var writing = context.Database.BeginTransactionAsync(cancelled.Token);
            writing.IsCompleted.ShouldBeFalse();
            await cancelled.CancelAsync();
            await Should.ThrowAsync<OperationCanceledException>(() => writing);
        }

        Timeouts(context).ShouldBe(before);
        await using var transaction = await context.Database.BeginTransactionAsync(Token);
    }

    private static async Task CommitAsync(Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> beginning)
    {
        await using var transaction = await beginning;
        await transaction.CommitAsync(Token);
    }

    private static async Task SaveAsync(SystemDbContext context)
    {
        context.Add(new Site { Id = Guid.CreateVersion7(), Name = "Second", Slug = "second", DefaultLocale = "en", CreatedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync(Token);
    }

    private static (int Default, object? Busy) Timeouts(SystemDbContext context)
    {
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout";
        return (connection.DefaultTimeout, command.ExecuteScalar());
    }
}
