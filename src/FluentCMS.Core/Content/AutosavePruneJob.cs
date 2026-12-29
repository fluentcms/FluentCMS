using FluentCMS.Core.Jobs;
using FluentCMS.Jobs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Content;

internal sealed record AutosavePrunePayload;

// Removes the autosaves not written for FluentCms:Content:AutosaveRetention, also while autosave is off.
internal sealed class AutosavePruneJob(AutosaveStore autosaves, ContentWriteOptions options, TimeProvider time) : IJob<AutosavePrunePayload>, IResumableJob
{
    public const string Type = "content.autosave.prune";

    public const string RecurringName = "content.autosave.prune";

    public const string Cron = "47 3 * * *";

    // Stops a large prune from holding a worker for good; what is left waits for the next run.
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromMinutes(10);

    public async Task ExecuteAsync(AutosavePrunePayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        await autosaves.PruneAsync(time.GetUtcNow() - options.AutosaveRetention, context.CancellationToken);
    }
}

// Stores the schedule while the host starts and keeps trying in the background while the database cannot be reached.
internal sealed class AutosavePruneScheduleService(IJobScheduler scheduler, TimeProvider time, ILogger<AutosavePruneScheduleService> logger) : BackgroundService
{
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(30);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!await TryScheduleAsync(cancellationToken))
        {
            await base.StartAsync(cancellationToken);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Retry, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (await TryScheduleAsync(stoppingToken))
            {
                return;
            }
        }
    }

    private async Task<bool> TryScheduleAsync(CancellationToken cancellationToken)
    {
        try
        {
            await scheduler.AddRecurringAsync<AutosavePruneJob, AutosavePrunePayload>(AutosavePruneJob.RecurringName, AutosavePruneJob.Cron, new AutosavePrunePayload(), queue: null, cancellationToken: cancellationToken);
            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            AutosaveLog.ScheduleFailed(logger, exception);
            return false;
        }
    }
}

internal static partial class AutosaveLog
{
    [LoggerMessage(EventId = 9426, Level = LogLevel.Error, Message = "Could not register the recurring prune of autosaves; unsaved changes that were kept stay until it is.")]
    public static partial void ScheduleFailed(ILogger logger, Exception exception);
}
