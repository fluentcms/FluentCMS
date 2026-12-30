using System.Collections.Concurrent;
using System.Data.Common;
using FluentCMS.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Events;
using FluentCMS.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Jobs;

public sealed record ProbePayload(string Key = "", string? Secret = null, JobActor? Actor = null) : IJobActorPayload;

internal sealed record JobRun(ProbePayload Payload, JobContext Context, OperationContext? Ambient);

// What the probe job did, shared by every instance of a test, and what it should do next.
internal sealed class JobProbe
{
    public ConcurrentQueue<JobRun> Runs { get; } = new();

    public Func<ProbePayload, JobContext, Task> Behavior { get; set; } = (_, _) => Task.CompletedTask;

    public int RunsOf(string key) => Runs.Count(run => run.Payload.Key == key);
}

internal sealed class ProbeJob(JobProbe probe, IOperationContextAccessor operation) : IJob<ProbePayload>
{
    public Task ExecuteAsync(ProbePayload payload, JobContext context)
    {
        probe.Runs.Enqueue(new JobRun(payload, context, operation.Current));
        return probe.Behavior(payload, context);
    }
}

internal sealed class RecordingJobEvents : IJobEventSink
{
    public ConcurrentQueue<JobFailedEvent> Failed { get; } = new();

    public ConcurrentQueue<JobDeadLetteredEvent> DeadLettered { get; } = new();

    public bool Throws { get; set; }

    public Task PublishAsync(JobFailedEvent failed)
    {
        Failed.Enqueue(failed);
        return Throws ? throw new InvalidOperationException("The sink is down.") : Task.CompletedTask;
    }

    public Task PublishAsync(JobDeadLetteredEvent deadLettered)
    {
        DeadLettered.Enqueue(deadLettered);
        return Throws ? throw new InvalidOperationException("The sink is down.") : Task.CompletedTask;
    }
}

// Fails the commands of one instance, as if that instance could not reach the database while others can.
internal sealed class JobFaults : DbCommandInterceptor
{
    private volatile Func<DbCommand, bool>? _fails;

    public void Fail(Func<DbCommand, bool> when) => _fails = when;

    public void FailEverything() => _fails = _ => true;

    public void Recover() => _fails = null;

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    private void Check(DbCommand command)
    {
        if (_fails?.Invoke(command) == true)
        {
            throw new InvalidOperationException("The database cannot be reached.");
        }
    }
}

internal sealed class RecordingLogs : ILoggerProvider
{
    private readonly ConcurrentDictionary<string, int> _events = new(StringComparer.Ordinal);

    public int Count(string eventName) => _events.GetValueOrDefault(eventName);

    public ILogger CreateLogger(string categoryName) => new Logger(_events);

    public void Dispose()
    {
    }

    private sealed class Logger(ConcurrentDictionary<string, int> events) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Name is { } name)
            {
                events.AddOrUpdate(name, 1, (_, count) => count + 1);
            }
        }
    }
}

// A migrated file database, with any number of instances on it. Each instance is its own container, as a second
// process would be, and shares only the database, the clock and the probe.
internal sealed class JobFixture : IDisposable
{
    public const string ProbeType = "probe";

    public static readonly DateTimeOffset Start = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    private readonly List<ServiceProvider> _instances = [];

    public JobFixture()
    {
        try
        {
            Services = NewInstance();
            using var scope = Services.CreateScope();
            scope.ServiceProvider.GetRequiredService<SystemDbContext>().Database.Migrate();
        }
        catch
        {
            // xunit disposes no test class whose constructor throws, and the database would outlive the test.
            Dispose();
            throw;
        }
    }

    public TestDatabase Database { get; } = TestDatabase.Create(forSystemTables: true);

    public ManualTimeProvider Clock { get; } = new(Start);

    public JobProbe Probe { get; } = new();

    public RecordingJobEvents Events { get; } = new();

    // The first instance, for tests with only one.
    public ServiceProvider Services { get; }

    public IJobScheduler Scheduler => Services.GetRequiredService<IJobScheduler>();

    public JobExecutor Executor => Services.GetRequiredService<JobExecutor>();

    public JobStore Store => Services.GetRequiredService<JobStore>();

    public RecordingLogs Logs { get; } = new();

    public ServiceProvider NewInstance(TimeProvider? time = null, Action<JobRunnerOptions>? configure = null, JobFaults? faults = null, Action<FluentCmsBuilder>? cms = null)
    {
        var instance = Database.CreateServices(configure: builder =>
        {
            builder.Services.AddSingleton(time ?? Clock);
            builder.Services.AddSingleton(Probe);
            builder.Services.AddSingleton<IJobEventSink>(Events);
            builder.Services.AddSingleton<ILoggerProvider>(Logs);
            builder.Jobs.AddJob<ProbeJob, ProbePayload>(ProbeType);
            configure?.Invoke(builder.Jobs.Options);
            cms?.Invoke(builder);

            if (faults is not null)
            {
                builder.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(faults));
            }
        });

        _instances.Add(instance);
        return instance;
    }

    public Task<Guid> EnqueueAsync(string key = "a", JobOptions? options = null, string? secret = null, JobActor? actor = null) =>
        Scheduler.EnqueueAsync<ProbeJob, ProbePayload>(new ProbePayload(key, secret, actor), options, TestContext.Current.CancellationToken);

    public Job Job(Guid id)
    {
        using var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().AsNoTracking().Single(job => job.Id == id);
    }

    public List<JobAttempt> Attempts(Guid id)
    {
        using var scope = Services.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<JobAttempt>().AsNoTracking().Where(attempt => attempt.JobId == id).OrderBy(attempt => attempt.Attempt)];
    }

    public List<Job> Jobs()
    {
        using var scope = Services.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().AsNoTracking()];
    }

    public RecurringJob Recurring(string name)
    {
        using var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<RecurringJob>().AsNoTracking().Single(job => job.Name == name);
    }

    // Waits for the probe's first run once a runner of the instance has started. The manual clock stands still, so a first
    // pass of the worker that missed the job, such as a claim chosen as a deadlock victim on SQL Server, would wait for a
    // poll that never comes; a wake of the instance sends the worker back without moving the clock.
    public Task FirstRunAsync(IServiceProvider instance) =>
        Eventually.HoldsAsync(() => !Probe.Runs.IsEmpty, () => instance.GetRequiredService<JobWake>().Signal(JobRunnerOptions.DefaultQueue));

    // Another worker holds the job from now on, so its next heartbeat finds the lease lost.
    public void TakeOver(Guid id, string owner)
    {
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().Where(job => job.Id == id)
            .ExecuteUpdate(row => row.SetProperty(job => job.LeaseOwner, owner)).ShouldBe(1);
    }

    // A row that no scheduler would write, through EF as cms_job needs.
    public Guid AddRow(string type, string payload, int maxAttempts = 3)
    {
        using var scope = Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var job = new Job { Type = type, Payload = payload, Queue = JobRunnerOptions.DefaultQueue, RunAt = Start, MaxAttempts = maxAttempts, CreatedAt = Start, Origin = Origin.Job };
        context.Add(job);
        context.SaveChanges();

        return job.Id;
    }

    // A row of a built-in type whose payload cannot be read, which fails on any instance. A row of an unknown type would be
    // put back for an instance that knows it.
    public Guid AddFailingRow(int maxAttempts = 1) => AddRow(JobRetentionJob.Type, "[]", maxAttempts);

    public void Dispose()
    {
        foreach (var instance in _instances)
        {
            instance.Dispose();
        }

        Database.Dispose();
    }
}

internal static class Eventually
{
    // Waits for work on other threads. The bound is only there so that a hang fails the test: nothing here depends on
    // how long the work takes.
    public static async Task HoldsAsync(Func<bool> condition, Action? nudge = null)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        bound.CancelAfter(TimeSpan.FromSeconds(60));

        while (!condition())
        {
            nudge?.Invoke();
            await Task.Delay(5, bound.Token);
        }
    }

    public static async Task CompletesAsync(Task task, Action? nudge = null)
    {
        await HoldsAsync(() => task.IsCompleted, nudge);
        await task;
    }
}

internal static class JobAssertions
{
    public static void ShouldHaveRecorded(this JobFixture fixture, Guid job, params (int Attempt, string? Outcome)[] attempts) =>
        fixture.Attempts(job).Select(attempt => (attempt.Attempt, attempt.Outcome)).ShouldBe(attempts);
}
