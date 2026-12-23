using FluentCMS.Jobs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.Workflows;

internal sealed record WorkflowRetentionPayload;

// Removes the notifications older than WorkflowsOptions.NotificationRetention, in batches.
internal sealed class WorkflowRetentionJob(WorkflowStore store, IOptions<WorkflowsOptions> options, TimeProvider time, ILogger<WorkflowRetentionJob> logger)
    : IJob<WorkflowRetentionPayload>
{
    public const string Type = "workflows.retention";
    public const string Schedule = "45 4 * * *";

    // Registered resumable: the batches before the timeout are committed, and the next run goes on.
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromMinutes(10);

    public async Task ExecuteAsync(WorkflowRetentionPayload payload, JobContext context)
    {
        var cutoff = time.GetUtcNow() - options.Value.NotificationRetention;
        var removed = 0;
        while (await store.PruneNotificationsAsync(cutoff, context.CancellationToken) is > 0 and var batch)
        {
            removed += batch;
        }

        WorkflowLog.Pruned(logger, removed);
    }
}

// Stores the daily schedule of the retention once the host has started, which is after the migrations, and keeps trying
// while the database is out of reach.
internal sealed class WorkflowRetentionSchedule(IJobScheduler scheduler, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<WorkflowRetentionSchedule> logger) : BackgroundService
{
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        try
        {
            await started.Task;
            while (true)
            {
                try
                {
                    await scheduler.AddRecurringAsync<WorkflowRetentionJob, WorkflowRetentionPayload>(WorkflowRetentionJob.Type, WorkflowRetentionJob.Schedule, new WorkflowRetentionPayload(), queue: null, cancellationToken: stoppingToken);
                    return;
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    WorkflowLog.RetentionNotScheduled(logger, exception);
                }

                await Task.Delay(Retry, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
