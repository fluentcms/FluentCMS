using System.Data.Common;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Events;
using FluentCMS.Core.Health;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Sqlite;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Jobs;

// The real loops on real threads. Tests that race use the system clock with short polls and check only what must hold
// however the threads fall; tests about time use the manual clock.
public sealed class JobRunnerTests : IDisposable
{
    private static readonly TimeSpan QuickPoll = TimeSpan.FromMilliseconds(5);

    private readonly JobFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    private ServiceProvider QuickInstance(int workers = 4) =>
        _fixture.NewInstance(TimeProvider.System, options =>
        {
            options.Queues[JobRunnerOptions.DefaultQueue] = workers;
            options.PollInterval = QuickPoll;
            options.MaintenanceInterval = QuickPoll;
        });

    private ServiceProvider ManualInstance() =>
        _fixture.NewInstance(configure: options => options.Queues[JobRunnerOptions.DefaultQueue] = 1);

    private void WakeTheLoops() => _fixture.Clock.Advance(new JobRunnerOptions().PollInterval);

    [Fact]
    public async Task AHostStartsTheRunnerAfterMigratingAndStopsIt()
    {
        var ran = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var database = TestDatabase.Create();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Configuration["FluentCms:Security:AllowGeneratedSigningKey"] = "true";
        builder.Configuration["FluentCms:Security:AllowRequestOrigin"] = "true";
        builder.Configuration["FluentCms:Security:AllowUnencryptedKeyRing"] = "true";
        builder.Configuration.AddInMemoryCollection(database.HostSettings);
        var probe = new JobProbe { Behavior = (_, _) => { ran.SetResult(); return Task.CompletedTask; } };
        builder.Services.AddSingleton(probe);
        builder.Services.AddSingleton(new SchemaBuilder().Build());
        builder.Services.AddFluentCms(cms =>
        {
            database.UseProvider(cms);
            cms.UseContentMigrations(typeof(CmsDbContext).Assembly);
            cms.Jobs.AddJob<ProbeJob, ProbePayload>(JobFixture.ProbeType);
            cms.Jobs.Options.PollInterval = QuickPoll;
        });

        using var host = builder.Build();
        await host.StartAsync(Token);

        await host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync<ProbeJob, ProbePayload>(new ProbePayload("a"), cancellationToken: Token);
        await ran.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);

        await host.StopAsync(Token);
        probe.Runs.Count.ShouldBe(1);
    }

    [Theory]
    [MemberData(nameof(TestProvider.JournalModes), MemberType = typeof(TestProvider))]
    public async Task TwoRunnersOnOneDatabaseNeverRunAJobTwice(string journalMode)
    {
        _fixture.Database.UseJournalMode(journalMode);

        const int Jobs = 60;
        var ids = new List<Guid>();
        for (var job = 0; job < Jobs / 2; job++)
        {
            ids.Add(await _fixture.EnqueueAsync($"before-{job}"));
        }

        var runners = new[] { QuickInstance(), QuickInstance() }.Select(instance => instance.GetRequiredService<IJobRunner>()).ToList();
        await Task.WhenAll(runners.Select(runner => runner.StartAsync(Token)));

        // Half arrive while the runners are claiming.
        for (var job = 0; job < Jobs / 2; job++)
        {
            ids.Add(await _fixture.EnqueueAsync($"during-{job}"));
        }

        await Eventually.HoldsAsync(() => _fixture.Jobs().Count(job => job.Status == JobStatus.Succeeded) == Jobs);
        await Task.WhenAll(runners.Select(runner => runner.StopAsync(Token)));

        _fixture.Probe.Runs.Count.ShouldBe(Jobs);
        _fixture.Probe.Runs.Select(run => run.Payload.Key).ShouldBeUnique();
        foreach (var id in ids)
        {
            _fixture.Job(id).Attempts.ShouldBe(1);
            _fixture.ShouldHaveRecorded(id, (1, JobAttemptOutcome.Succeeded));
        }
    }

    [Fact]
    public async Task AFailingJobDoesNotTakeAWorkerDown()
    {
        _fixture.Probe.Behavior = (payload, _) => payload.Key == "bad" ? throw new InvalidOperationException("It broke.") : Task.CompletedTask;
        var bad = await _fixture.EnqueueAsync("bad", new JobOptions { MaxAttempts = 1, Priority = 1 });
        var unknown = _fixture.AddRow("unknown", "{}", maxAttempts: 1);
        var unreadable = _fixture.AddRow(JobFixture.ProbeType, """{"key":5}""", maxAttempts: 1);

        // Due after the others, so that the claim (priority, run_at, id) takes it last. At the same run_at the ids would
        // decide, and two ids made in the same millisecond are in random order.
        _fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var good = await _fixture.EnqueueAsync("good");

        var runner = QuickInstance(workers: 1).GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        await Eventually.HoldsAsync(() => _fixture.Job(good).Status == JobStatus.Succeeded);
        await runner.StopAsync(Token);

        _fixture.Job(bad).Status.ShouldBe(JobStatus.DeadLettered);
        _fixture.Job(unknown).Status.ShouldBe(JobStatus.Pending, "it waits for an instance that knows its type");
        _fixture.Job(unreadable).Status.ShouldBe(JobStatus.DeadLettered);
    }

    [Fact]
    public async Task EachQueueHasItsOwnWorkersUpToItsLimit()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = 0;
        var most = 0;
        _fixture.Probe.Behavior = async (_, _) =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            await gate.Task;
            Interlocked.Decrement(ref running);
        };

        for (var job = 0; job < 6; job++)
        {
            await _fixture.EnqueueAsync($"limited-{job}");
        }

        var runner = QuickInstance(workers: 2).GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        await Eventually.HoldsAsync(() => Volatile.Read(ref running) == 2);

        _fixture.Probe.Runs.Count.ShouldBe(2);

        gate.SetResult();
        await Eventually.HoldsAsync(() => _fixture.Jobs().All(job => job.Status == JobStatus.Succeeded));
        await runner.StopAsync(Token);

        most.ShouldBe(2);
    }

    // The manual clock does not move, so no poll comes and only the wake can start the second job.
    [Fact]
    public async Task AJobEnqueuedOnThisInstanceWakesAnIdleWorkerBeforeItsPoll()
    {
        var instance = ManualInstance();
        var scheduler = instance.GetRequiredService<IJobScheduler>();
        var runner = instance.GetRequiredService<IJobRunner>();
        var first = await scheduler.EnqueueAsync<ProbeJob, ProbePayload>(new ProbePayload("first"), cancellationToken: Token);
        await runner.StartAsync(Token);
        await Eventually.HoldsAsync(() => _fixture.Job(first).Status == JobStatus.Succeeded);

        var second = await scheduler.EnqueueAsync<ProbeJob, ProbePayload>(new ProbePayload("second"), cancellationToken: Token);
        await Eventually.HoldsAsync(() => _fixture.Job(second).Status == JobStatus.Succeeded);

        await StopAsync(runner);
    }

    // A wake already signalled is taken at once, and the manual clock never ends the wait otherwise.
    [Fact]
    public async Task AJobScheduledForLaterOrOnAQueueWithoutWorkersHereWakesNoWorker()
    {
        var instance = ManualInstance();
        var wake = instance.GetRequiredService<JobWake>();
        var scheduler = instance.GetRequiredService<IJobScheduler>();

        await scheduler.ScheduleAsync<ProbeJob, ProbePayload>(new ProbePayload("later"), JobFixture.Start + TimeSpan.FromMinutes(1), cancellationToken: Token);
        await scheduler.EnqueueAsync<ProbeJob, ProbePayload>(new ProbePayload("elsewhere"), new JobOptions { Queue = "no-workers" }, Token);
        var waiting = wake.WaitAsync(JobRunnerOptions.DefaultQueue, TimeSpan.FromHours(1), _fixture.Clock, Token);

        waiting.IsCompleted.ShouldBeFalse();
        await scheduler.EnqueueAsync<ProbeJob, ProbePayload>(new ProbePayload("now"), cancellationToken: Token);
        (await waiting.WaitAsync(TimeSpan.FromSeconds(60), Token)).ShouldBeTrue();
    }

    [Fact]
    public async Task AHeartbeatKeepsALongJobsLease()
    {
        var options = new JobRunnerOptions();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Probe.Behavior = (_, _) => gate.Task;
        var id = await _fixture.EnqueueAsync();

        var instance = ManualInstance();
        var runner = instance.GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        await _fixture.FirstRunAsync(instance);

        // The job outlives its first lease several times over.
        var beats = (int)(options.LeaseDuration / options.HeartbeatInterval) * 3;
        for (var beat = 1; beat <= beats; beat++)
        {
            _fixture.Clock.Advance(options.HeartbeatInterval);

            var expected = _fixture.Clock.GetUtcNow() + options.LeaseDuration;
            await Eventually.HoldsAsync(() => _fixture.Job(id).LeaseUntil == expected);

            (await _fixture.Store.ClaimAsync(JobRunnerOptions.DefaultQueue, "thief", TestContext.Current.CancellationToken)).ShouldBeNull();
            (await _fixture.Store.SweepAsync()).ShouldBe(0);
        }

        gate.SetResult();
        await Eventually.HoldsAsync(() => _fixture.Job(id).Status == JobStatus.Succeeded);
        await StopAsync(runner);

        _fixture.Probe.Runs.Count.ShouldBe(1);
        _fixture.Job(id).Attempts.ShouldBe(1);
    }

    [Fact]
    public async Task AJobWithoutAHeartbeatLosesItsLease()
    {
        var options = new JobRunnerOptions();
        var id = await _fixture.EnqueueAsync();

        await _fixture.Store.ClaimAsync(JobRunnerOptions.DefaultQueue, "silent", TestContext.Current.CancellationToken);
        _fixture.Clock.Advance(options.LeaseDuration + TimeSpan.FromTicks(1));

        (await _fixture.Store.ClaimAsync(JobRunnerOptions.DefaultQueue, "next", TestContext.Current.CancellationToken)).ShouldNotBeNull().Id.ShouldBe(id);
    }

    [Fact]
    public async Task ShutdownLetsARunningJobFinishAndTakesNoMore()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Probe.Behavior = (_, _) => gate.Task;
        var running = await _fixture.EnqueueAsync("running");

        var instance = ManualInstance();
        var runner = instance.GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        await _fixture.FirstRunAsync(instance);

        var waiting = await _fixture.EnqueueAsync("waiting");
        var stopping = runner.StopAsync(Token);

        stopping.IsCompleted.ShouldBeFalse();

        gate.SetResult();
        await Eventually.CompletesAsync(stopping);

        _fixture.Job(running).Status.ShouldBe(JobStatus.Succeeded);
        _fixture.Job(waiting).Status.ShouldBe(JobStatus.Pending);
        _fixture.Probe.RunsOf("waiting").ShouldBe(0);
    }

    [Fact]
    public async Task AJobThatOutlastsTheGracePeriodIsReleasedAndRunsAgainWithoutLosingAnAttempt()
    {
        _fixture.Probe.Behavior = (_, context) => Task.Delay(Timeout.Infinite, context.CancellationToken);
        var id = await _fixture.EnqueueAsync(options: new JobOptions { MaxAttempts = 1 });

        // The clock moves on while the release is written, however long that takes, so the runner must not give up on it.
        var instance = _fixture.NewInstance(configure: options =>
        {
            options.Queues[JobRunnerOptions.DefaultQueue] = 1;
            options.ReleaseTimeout = TimeSpan.FromDays(30);
        });
        var runner = instance.GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        await _fixture.FirstRunAsync(instance);

        await Eventually.CompletesAsync(runner.StopAsync(Token), WakeTheLoops);

        var released = _fixture.Job(id);
        released.Status.ShouldBe(JobStatus.Pending);
        released.Attempts.ShouldBe(1);
        released.MaxAttempts.ShouldBe(2);
        released.LeaseOwner.ShouldBeNull();
        released.LeaseUntil.ShouldBeNull();
        released.LastError.ShouldBeNull();
        _fixture.ShouldHaveRecorded(id, (1, JobAttemptOutcome.Released));
        _fixture.Events.Failed.ShouldBeEmpty();

        _fixture.Probe.Behavior = (_, _) => Task.CompletedTask;
        (await _fixture.Executor.RunNextAsync(JobRunnerOptions.DefaultQueue, "after-restart", Token)).ShouldBeTrue();

        _fixture.Job(id).Status.ShouldBe(JobStatus.Succeeded);
        _fixture.ShouldHaveRecorded(id, (1, JobAttemptOutcome.Released), (2, JobAttemptOutcome.Succeeded));
    }

    [Fact]
    public async Task AHostOutOfPatienceCutsTheGracePeriodShort()
    {
        _fixture.Probe.Behavior = (_, context) => Task.Delay(Timeout.Infinite, context.CancellationToken);
        var id = await _fixture.EnqueueAsync();

        var instance = ManualInstance();
        var runner = instance.GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        await _fixture.FirstRunAsync(instance);

        await Eventually.CompletesAsync(runner.StopAsync(new CancellationToken(canceled: true)));

        _fixture.Job(id).Status.ShouldBe(JobStatus.Pending);
    }

    [Fact]
    public async Task AJobThatIgnoresCancellationDoesNotHoldUpTheStop()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Probe.Behavior = (_, _) => gate.Task;
        var id = await _fixture.EnqueueAsync();

        var instance = ManualInstance();
        var runner = instance.GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        await _fixture.FirstRunAsync(instance);

        await Eventually.CompletesAsync(runner.StopAsync(Token), WakeTheLoops);

        // Its heartbeat has stopped, so another instance can take the job once the lease has run out. A live heartbeat
        // would renew the lease as the clock moves, and this would never get the job. A last renewal can still be on
        // its way, which is why the clock moves more than once.
        ClaimedJob? taken = null;
        for (var tries = 0; taken is null && tries < 20; tries++)
        {
            _fixture.Clock.Advance(new JobRunnerOptions().LeaseDuration + TimeSpan.FromTicks(1));
            taken = await _fixture.Store.ClaimAsync(JobRunnerOptions.DefaultQueue, "next", TestContext.Current.CancellationToken);
        }

        taken.ShouldNotBeNull().Id.ShouldBe(id);

        gate.SetResult();
    }

    // The job's await ends inside the cancellation, as with many a provider's, so its release is written there, and on SQLite
    // that holds the thread for as long as the command waits for the lock. The stop neither waits for the cancellation nor
    // starts the release's time after it (#3538). With no grace, the clock moves by the release's time alone.
    [Fact]
    public async Task AStopReturnsWithinTheReleaseTimeoutThoughAReleaseIsHeldAndItsJobIsTakenOverWhenTheLeaseEnds()
    {
        var options = new JobRunnerOptions();
        using var held = new HeldRelease();
        _fixture.Probe.Behavior = (_, context) => CancelledInline(context.CancellationToken);
        var id = await _fixture.EnqueueAsync("running");
        var instance = StopInstance(workers: 1, held);
        var runner = instance.GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        await _fixture.FirstRunAsync(instance);
        var waiting = await _fixture.EnqueueAsync("waiting");

        held.Arm();
        try
        {
            var stopping = runner.StopAsync(Token);
            await Eventually.CompletesAsync(held.Holding.Task);
            stopping.IsCompleted.ShouldBeFalse("the release has its time");

            _fixture.Clock.Advance(options.ReleaseTimeout);
            await Eventually.CompletesAsync(stopping);
        }
        finally
        {
            held.Gate.Set();
        }

        _fixture.Logs.Count(nameof(JobLog.StoppedWithRunningJobs)).ShouldBe(1);
        await Eventually.HoldsAsync(() => _fixture.Logs.Count(nameof(JobLog.SettleFailed)) == 1);

        var kept = _fixture.Job(id);
        kept.Status.ShouldBe(JobStatus.Running);
        kept.LeaseOwner.ShouldNotBeNull();
        _fixture.ShouldHaveRecorded(id, (1, null));

        _fixture.Clock.Advance(options.LeaseDuration + TimeSpan.FromTicks(1));
        (await _fixture.Store.ClaimAsync(JobRunnerOptions.DefaultQueue, "next", Token)).ShouldNotBeNull().Id.ShouldBe(id);

        _fixture.Job(waiting).Status.ShouldBe(JobStatus.Pending);
        _fixture.Probe.RunsOf("waiting").ShouldBe(0);
        _fixture.Probe.RunsOf("running").ShouldBe(1);
    }

    // Each worker's job is told of the stop on a thread of its own, so a cancellation that blocks, as a provider's callback
    // can, does not keep the job of another worker, such as the outbox drain, from being told and writing its release. The
    // blocking job starts last, so that one source for all would run its callback first.
    [Fact]
    public async Task ACancellationThatBlocksInOneWorkerDoesNotKeepTheJobOfAnotherFromItsRelease()
    {
        var options = new JobRunnerOptions();
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim();
        _fixture.Probe.Behavior = (payload, context) =>
        {
            if (payload.Key == "blocking")
            {
                context.CancellationToken.Register(() =>
                {
                    holding.TrySetResult();
                    gate.Wait(Token);
                });
            }

            return CancelledInline(context.CancellationToken);
        };

        var told = await _fixture.EnqueueAsync("told");
        var instance = StopInstance(workers: 2);
        var runner = instance.GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);
        await _fixture.FirstRunAsync(instance);
        var blocking = await _fixture.EnqueueAsync("blocking");
        await Eventually.HoldsAsync(() => _fixture.Probe.RunsOf("blocking") == 1, () => instance.GetRequiredService<JobWake>().Signal(JobRunnerOptions.DefaultQueue));

        try
        {
            var stopping = runner.StopAsync(Token);
            await Eventually.CompletesAsync(holding.Task);
            await Eventually.HoldsAsync(() => _fixture.Job(told).Status == JobStatus.Pending);
            _fixture.ShouldHaveRecorded(told, (1, JobAttemptOutcome.Released));

            _fixture.Clock.Advance(options.ReleaseTimeout);
            await Eventually.CompletesAsync(stopping);
        }
        finally
        {
            gate.Set();
        }

        await Eventually.HoldsAsync(() => _fixture.Job(blocking).Status == JobStatus.Pending);
    }

    // The job ends off the thread of its callback, which still blocks, so whatever waited for the callback would show here.
    // In a stop that has given up on the job, such a wait could hold the stop itself.
    [Fact]
    public async Task AJobThatHasEndedIsReleasedWhileItsCancellationStillBlocks()
    {
        using var gate = new ManualResetEventSlim();
        using var shutdown = new CancellationTokenSource();
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Probe.Behavior = (_, context) =>
        {
            context.CancellationToken.Register(() => gate.Wait(Token));
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            context.CancellationToken.Register(() => cancelled.TrySetCanceled(context.CancellationToken));
            registered.TrySetResult();
            return cancelled.Task;
        };

        var job = await _fixture.EnqueueAsync();
        var running = _fixture.Executor.RunNextAsync(JobRunnerOptions.DefaultQueue, "A", Token, shutdown.Token, Token);
        await Eventually.CompletesAsync(registered.Task);
        var cancelling = shutdown.CancelAsync();
        try
        {
            await Eventually.CompletesAsync(running);
            _fixture.ShouldHaveRecorded(job, (1, JobAttemptOutcome.Released));
            cancelling.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            gate.Set();
        }

        await cancelling;
    }

    [Fact]
    public async Task StoppingWithoutStartingDoesNothing() =>
        await ManualInstance().GetRequiredService<IJobRunner>().StopAsync(Token);

    [Fact]
    public void BadOptionsAreRefusedBeforeTheRunnerStarts()
    {
        var services = _fixture.NewInstance(configure: options => options.HeartbeatInterval = options.LeaseDuration);

        Should.Throw<FluentCmsConfigurationException>(() => services.GetRequiredService<IJobRunner>()).Code.ShouldBe("FCMS2506");
    }

    [Fact]
    public async Task ARunnerSweepsAndFiresOnItsOwn()
    {
        await _fixture.Scheduler.AddRecurringAsync<ProbeJob, ProbePayload>("r", "* * * * *", new ProbePayload("recurring"), queue: null, cancellationToken: Token);
        var stuck = await _fixture.EnqueueAsync("stuck", new JobOptions { MaxAttempts = 1, Queue = "no-workers" });
        await _fixture.Store.ClaimAsync("no-workers", "dead", TestContext.Current.CancellationToken);

        var options = new JobRunnerOptions();
        var runner = ManualInstance().GetRequiredService<IJobRunner>();
        await runner.StartAsync(Token);

        await Eventually.HoldsAsync(
            () => _fixture.Probe.RunsOf("recurring") >= 1 && _fixture.Job(stuck).Status == JobStatus.DeadLettered,
            () => _fixture.Clock.Advance(options.MaintenanceInterval));

        await Eventually.CompletesAsync(runner.StopAsync(Token), WakeTheLoops);
    }

    [Fact]
    public async Task AMaintenanceTurnMeasuresTheOldestPendingJobOfEveryQueue()
    {
        await _fixture.EnqueueAsync("stuck", new JobOptions { Queue = "no-workers" });
        await _fixture.Scheduler.ScheduleAsync<ProbeJob, ProbePayload>(new ProbePayload("later"), JobFixture.Start + TimeSpan.FromHours(1), new JobOptions { Queue = "later" }, Token);
        _fixture.Clock.Advance(TimeSpan.FromMinutes(20));
        var instance = ManualInstance();
        var pulse = instance.GetRequiredService<JobRunnerPulse>();
        var runner = instance.GetRequiredService<IJobRunner>();

        await runner.StartAsync(Token);
        await Eventually.HoldsAsync(() => pulse.OldestPending.ContainsKey("no-workers"));
        await StopAsync(runner);

        pulse.OldestPending.ShouldBe(new Dictionary<string, TimeSpan>
        {
            [JobRunnerOptions.DefaultQueue] = TimeSpan.Zero,
            [OutboxDrainJob.Queue] = TimeSpan.Zero,
            [AccountMail.Queue] = TimeSpan.Zero,
            ["no-workers"] = TimeSpan.FromMinutes(20),
        }, ignoreOrder: true);
    }

    [Fact]
    public async Task AReplacementRunnerIsWhatTheHostStarts()
    {
        using var database = TestDatabase.Create();
        var replacement = new ReplacementRunner();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Configuration["FluentCms:Security:AllowGeneratedSigningKey"] = "true";
        builder.Configuration["FluentCms:Security:AllowRequestOrigin"] = "true";
        builder.Configuration["FluentCms:Security:AllowUnencryptedKeyRing"] = "true";
        builder.Configuration.AddInMemoryCollection(database.HostSettings);
        builder.Services.AddSingleton<IJobRunner>(replacement);
        builder.Services.AddSingleton(new SchemaBuilder().Build());
        builder.Services.AddFluentCms(cms =>
        {
            database.UseProvider(cms);
            cms.UseContentMigrations(typeof(CmsDbContext).Assembly);
        });

        using var host = builder.Build();
        await host.StartAsync(Token);
        await host.StopAsync(Token);

        replacement.Started.ShouldBeTrue();
        replacement.Stopped.ShouldBeTrue();
    }

    private async Task StopAsync(IJobRunner runner) => await Eventually.CompletesAsync(runner.StopAsync(Token), WakeTheLoops);

    private ServiceProvider StopInstance(int workers, HeldRelease? held = null) =>
        _fixture.NewInstance(
            configure: options =>
            {
                options.Queues[JobRunnerOptions.DefaultQueue] = workers;
                options.ShutdownGracePeriod = TimeSpan.Zero;
            },
            cms: cms =>
            {
                if (held is not null)
                {
                    cms.Services.ConfigureDbContext<SystemDbContext>(context => context.AddInterceptors(held));
                }
            });

    // Ends inside the cancellation of the token, with what awaits it, as the await of many a provider's command does.
    private static Task CancelledInline(CancellationToken token)
    {
        var cancelled = new TaskCompletionSource();
        token.Register(() => cancelled.TrySetCanceled(token));
        return cancelled.Task;
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    // Holds the first release once armed, blocking its thread as SQLite does while a command waits for a lock, and fails it
    // when the gate opens, as a database out of reach would. Later releases go through.
    private sealed class HeldRelease : DbCommandInterceptor, IDisposable
    {
        private int _armed;
        private int _held;

        public ManualResetEventSlim Gate { get; } = new();

        public TaskCompletionSource Holding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm() => Volatile.Write(ref _armed, 1);

        public void Dispose() => Gate.Dispose();

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Hold(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Hold(command);
            return ValueTask.FromResult(result);
        }

        // A release gives the attempt back by raising max_attempts, which no other write of the runner does.
        private void Hold(DbCommand command)
        {
            var text = command.CommandText.Replace("\"", "", StringComparison.Ordinal).Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
            if (Volatile.Read(ref _armed) == 0 || !text.Contains("max_attempts + 1", StringComparison.OrdinalIgnoreCase) || Interlocked.Exchange(ref _held, 1) == 1)
            {
                return;
            }

            Holding.TrySetResult();
            Gate.Wait(TestContext.Current.CancellationToken);
            throw new InvalidOperationException("The database cannot be reached.");
        }
    }

    private sealed class ReplacementRunner : IJobRunner
    {
        public bool Started { get; private set; }

        public bool Stopped { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            Stopped = true;
            return Task.CompletedTask;
        }
    }
}
