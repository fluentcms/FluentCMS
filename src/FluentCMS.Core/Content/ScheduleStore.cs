using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Content;

// The rows of cms_schedule and their jobs. It knows nothing of permissions: ContentService decides, and calls this inside
// its transaction, so a schedule and the job that runs it are written, moved and removed together. FailAsync, which runs
// after a job's transaction or outside one, begins its own.
internal sealed class ScheduleStore(CmsDbContext context, IDataProvider provider, ContentWriteOptions writeOptions)
{
    public Task<ScheduleRow?> PendingAsync(Guid documentId, string locale, string action, CancellationToken cancellationToken) =>
        context.Set<ScheduleRow>().AsNoTracking()
            .FirstOrDefaultAsync(row => row.DocumentId == documentId && row.Locale == locale && row.Action == action && row.Status == ScheduleRow.Pending, cancellationToken);

    // A locale's draft moved with the shared row, so its version did: a pending publish takes the new one, since the draft it
    // scheduled is the same but for the shared fields, which the write then compares by their hash.
    public Task MovePendingPublishAsync(Guid documentId, string locale, int from, int to, CancellationToken cancellationToken) =>
        context.Set<ScheduleRow>()
            .Where(row => row.DocumentId == documentId && row.Locale == locale && row.Action == ScheduleRow.Publish && row.Status == ScheduleRow.Pending && row.Version == from)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Version, to), cancellationToken);

    // For a job that has been dead-lettered: its schedule will never run, so it is closed rather than left pending. Once it
    // is found, the close does not take the caller's token, since nothing would clear the mirror of a schedule already closed.
    public async Task<bool> FailByJobAsync(Guid jobId, DateTimeOffset at, string error, CancellationToken cancellationToken) =>
        await context.Set<ScheduleRow>().AsNoTracking().FirstOrDefaultAsync(row => row.JobId == jobId && row.Status == ScheduleRow.Pending, cancellationToken) is { } pending
            && await FailAsync(pending, jobId, at, error);

    // Closes a schedule its job failed, and clears the mirror only when the close closed it, in one transaction that holds the
    // entry's row first, in the lock order: a reschedule that lands between the two would otherwise lose its time (#3996).
    // False when the schedule is no longer pending or no longer the job's. staged is what the caller writes in that transaction
    // for a schedule it closed.
    public async Task<bool> FailAsync(ScheduleRow row, Guid jobId, DateTimeOffset at, string error, Func<CmsDbContext, Task>? staged = null)
    {
        for (var deadlocks = 0; ; )
        {
            try
            {
                await using var transaction = await provider.BeginWriteAsync(context, writeOptions.LockTimeout, CancellationToken.None);
                var key = await DocumentKeyAsync(row.DocumentId, row.Locale, CancellationToken.None);
                if (key is { } held)
                {
                    await provider.HoldDocumentAsync(context, held, null, CancellationToken.None);
                }

                var closed = await CloseAsync(row.Id, jobId, ScheduleRow.Failed, at, error, CancellationToken.None);
                if (closed && key is not null)
                {
                    await SetMirrorAsync(key.Value, row.Action, null, CancellationToken.None);
                }

                if (closed && staged is not null)
                {
                    await staged(context);
                }

                await transaction.CommitAsync(CancellationToken.None);
                return closed;
            }
            catch (Exception exception) when (deadlocks < ContentService.DeadlockReruns && provider.IsDeadlock(exception))
            {
                await ContentService.PauseAfterDeadlockAsync(++deadlocks, CancellationToken.None);
            }
        }
    }

    // The refusal of the last schedule of a locale, with its codes. Null when none was refused, and once another schedule was
    // made or ran after it.
    public async Task<(ScheduleRow Row, IReadOnlyList<string> Codes)?> LastRefusedAsync(Guid documentId, string locale, CancellationToken cancellationToken)
    {
        var rows = context.Set<ScheduleRow>().AsNoTracking().Where(row => row.DocumentId == documentId && row.Locale == locale);
        var failed = await rows
            .Where(row => row.Status == ScheduleRow.Failed)
            .OrderByDescending(row => row.CompletedAt)
            .ThenByDescending(row => row.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (failed is not { CompletedAt: { } at } || RefusedSchedule.CodesOf(failed) is not { } codes)
        {
            return null;
        }

        // Of one action only one is pending, so another that is, or that ended after the refusal, was made after it, also when its
        // request began before.
        var action = failed.Action;
        return await rows.AnyAsync(
            row => row.Id != failed.Id
                && (row.CreatedAt >= at
                    || (row.CompletedAt >= at && (row.Status == ScheduleRow.Executed || row.Action == action))
                    || (row.Status == ScheduleRow.Pending && row.Action == action)),
            cancellationToken)
            ? null
            : (failed, codes);
    }

    public Task<ScheduleRow?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        context.Set<ScheduleRow>().AsNoTracking().FirstOrDefaultAsync(row => row.Id == id, cancellationToken);

    // A new schedule is added with its job. A pending one is moved: its job is removed if it has not started, and the new one
    // takes its place, so the row names the one job that may run it.
    public async Task SaveAsync(ScheduleRow? pending, ScheduleRow row, Job job, CancellationToken cancellationToken)
    {
        job.Id = Guid.CreateVersion7();
        row.JobId = job.Id;
        if (pending is not null)
        {
            await RemoveJobAsync(pending.JobId, cancellationToken);
        }

        var held = HeldChanges.Take(context);
        try
        {
            context.Add(job);
            if (pending is null)
            {
                context.Add(row);
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            held.Release();
        }

        if (pending is not null)
        {
            await context.Set<ScheduleRow>()
                .Where(item => item.Id == pending.Id && item.Status == ScheduleRow.Pending)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(item => item.RunAtUtc, row.RunAtUtc)
                        .SetProperty(item => item.TimeZone, row.TimeZone)
                        .SetProperty(item => item.JobId, row.JobId)
                        .SetProperty(item => item.Version, row.Version)
                        .SetProperty(item => item.SharedHash, row.SharedHash)
                        .SetProperty(item => item.CreatedBy, row.CreatedBy)
                        .SetProperty(item => item.CreatedAt, row.CreatedAt)
                        .SetProperty(item => item.Claims, row.Claims),
                    cancellationToken);
        }
    }

    // Null when nothing was pending, or another writer cancelled or ran it first.
    public async Task<ScheduleRow?> CancelAsync(Guid documentId, string locale, string action, DateTimeOffset at, CancellationToken cancellationToken) =>
        await PendingAsync(documentId, locale, action, cancellationToken) is { } pending
            && await EndPendingAsync(pending, ScheduleRow.Cancelled, at, null, cancellationToken)
                ? pending
                : null;

    // Ends a pending schedule before it runs, with its job and its mirror. False when another writer ended or ran it first.
    public async Task<bool> EndPendingAsync(ScheduleRow pending, string status, DateTimeOffset at, string? error, CancellationToken cancellationToken)
    {
        if (!await CloseAsync(pending.Id, null, status, at, error, cancellationToken))
        {
            return false;
        }

        await RemoveJobAsync(pending.JobId, cancellationToken);
        await SetMirrorAsync(pending.DocumentId, pending.Locale, pending.Action, null, cancellationToken);
        return true;
    }

    // Ends a pending schedule, and only that one: false when it is not pending any more or, given a job, is no longer its
    // job's. This is what lets one of two racing jobs run, and lets nothing run a cancelled schedule.
    public async Task<bool> CloseAsync(Guid id, Guid? jobId, string status, DateTimeOffset at, string? error, CancellationToken cancellationToken)
    {
        var text = error is { Length: > ScheduleRow.ErrorMaxLength } ? error[..ScheduleRow.ErrorMaxLength] : error;
        var closed = await context.Set<ScheduleRow>()
            .Where(row => row.Id == id && row.Status == ScheduleRow.Pending && (jobId == null || row.JobId == jobId))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.Status, status)
                    .SetProperty(row => row.CompletedAt, at)
                    .SetProperty(row => row.Error, text),
                cancellationToken);

        return closed == 1;
    }

    // The row is found first and written by its primary key, as every statement that locks one row of cms_document is
    // (EntryStore, #3524), so one that waits for the row holds nothing of it.
    public async Task SetMirrorAsync(Guid documentId, string locale, string action, DateTimeOffset? at, CancellationToken cancellationToken)
    {
        if (await DocumentKeyAsync(documentId, locale, cancellationToken) is { } key)
        {
            await SetMirrorAsync(key, action, at, cancellationToken);
        }
    }

    private Task<Guid?> DocumentKeyAsync(Guid documentId, string locale, CancellationToken cancellationToken) =>
        context.Documents.IgnoreQueryFilters().AsNoTracking()
            .Where(document => document.DocumentId == documentId && document.Locale == locale)
            .Select(document => (Guid?)document.Id)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<int> SetMirrorAsync(Guid key, string action, DateTimeOffset? at, CancellationToken cancellationToken)
    {
        var documents = context.Documents.IgnoreQueryFilters().Where(document => document.Id == key);
        return action == ScheduleRow.Publish
            ? documents.ExecuteUpdateAsync(set => set.SetProperty(document => document.SchedulePublishAt, at), cancellationToken)
            : documents.ExecuteUpdateAsync(set => set.SetProperty(document => document.ScheduleUnpublishAt, at), cancellationToken);
    }

    // Only a job that has not been claimed is removed. One that has will find its schedule closed and do nothing.
    private Task RemoveJobAsync(Guid? jobId, CancellationToken cancellationToken) =>
        jobId is { } id
            ? context.Set<Job>().Where(job => job.Id == id && job.Status == JobClaimStatus.Pending).ExecuteDeleteAsync(cancellationToken)
            : Task.CompletedTask;
}
