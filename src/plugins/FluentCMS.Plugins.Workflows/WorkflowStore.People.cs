using FluentCMS.Content;
using FluentCMS.Events;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Plugins.Workflows;

// A notification to write with a move or an assignment, in its transaction.
internal sealed record WorkflowNotice(Guid Id, Guid UserId, NotificationKind Kind)
{
    public WorkflowNotice(Guid userId, NotificationKind kind)
        : this(Guid.CreateVersion7(), userId, kind)
    {
    }
}

// Assigns the entry, at the stage it is at and the version of its draft, to exactly these users.
internal sealed record WorkflowAssignmentWrite(WorkflowSubject Subject, int Version, Workflow Workflow, IReadOnlyList<Guid> Assignees, OperationContext Operation, IReadOnlyList<WorkflowNotice> Notices)
{
    public Principal By => Operation.AuditPrincipal;
}

// The rows about people: assignees, notifications and preferences.
internal sealed partial class WorkflowStore
{
    public const int PruneBatch = 500;

    public Task<List<WorkflowAssignment>> AssigneesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        database.Set<WorkflowAssignment>().AsNoTracking().Where(row => ids.Contains(row.DocumentId)).OrderBy(row => row.AssignedAt).ThenBy(row => row.UserId).ToListAsync(cancellationToken);

    // False when the state changed since it was read, or verify no longer holds, and then nothing is written. The write goes
    // against the revision of the state, as a move does, so an entry is never assigned at a stage it has just left. An entry
    // that never moved gets a state of version 0, by which the queue finds it.
    public async Task<bool> TryAssignAsync(WorkflowState? read, WorkflowAssignmentWrite assign, Func<CancellationToken, Task<bool>> verify, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        database.ChangeTracker.Clear();
        try
        {
            await using var transaction = await database.BeginWriteAsync(cancellationToken);
            if (assign.Subject.Site is { } site)
            {
                await database.HoldSiteAsync(site, cancellationToken);
            }

            if (!await verify(cancellationToken))
            {
                return false;
            }

            var first = assign.Workflow.First;
            if (read is null || read.Workflow != assign.Workflow.Name || (read.Version == WorkflowState.NeverMoved && !first.IsNamed(read.Stage)))
            {
                WriteState(read, assign.Subject, assign.Workflow, first, WorkflowState.NeverMoved, assign.By, now);
            }
            else
            {
                database.Attach(read).Entity.Revision++;
            }

            await database.SaveChangesAsync(cancellationToken);

            var (id, locale) = (assign.Subject.Id, assign.Subject.Locale);
            var kept = assign.Assignees;
            await database.Set<WorkflowAssignment>().Where(row => row.DocumentId == id && row.Locale == locale && !kept.Contains(row.UserId)).ExecuteDeleteAsync(cancellationToken);
            var there = await database.Set<WorkflowAssignment>().Where(row => row.DocumentId == id && row.Locale == locale).Select(row => row.UserId).ToListAsync(cancellationToken);
            AddAssignees(assign.Subject, assign.Assignees.Except(there), assign.By.Id, now);
            AddNotices(assign.Subject, assign.Notices, transition: null, now);
            await database.SaveChangesAsync(cancellationToken);
            var source = EventSource.From(assign.Operation);
            await StageAssignedAsync(assign.Subject, assign.Version, assign.Workflow, assign.Assignees, source, cancellationToken);
            await StageMailAsync(assign.Notices, source, cancellationToken);
            await transaction.CommitAsync(CancellationToken.None);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        catch (DbUpdateException)
        {
            database.ChangeTracker.Clear();
            if (read is null && await FindAsync(assign.Subject.Id, assign.Subject.Locale, cancellationToken) is not null)
            {
                return false;
            }

            throw;
        }
        finally
        {
            database.ChangeTracker.Clear();
        }
    }

    // What a user has not had removed, the newest first, from before a row of an earlier page.
    public Task<List<WorkflowNotification>> NotificationsAsync(Guid user, Guid site, (DateTimeOffset At, Guid Id)? before, int limit, CancellationToken cancellationToken)
    {
        var rows = database.Set<WorkflowNotification>().AsNoTracking().Where(row => row.UserId == user && (row.SiteId == site || row.SiteId == null));
        if (before is var (at, id))
        {
            rows = rows.Where(row => row.CreatedAt < at || (row.CreatedAt == at && row.Id.CompareTo(id) < 0));
        }

        return rows.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(limit).ToListAsync(cancellationToken);
    }

    public Task<List<WorkflowMove>> MovesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        database.Set<WorkflowMove>().AsNoTracking().Where(move => ids.Contains(move.Id)).ToListAsync(cancellationToken);

    // Null for all of them in the site. An id of another user's notification marks nothing.
    public Task<int> MarkReadAsync(Guid user, Guid site, IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var rows = database.Set<WorkflowNotification>().Where(row => row.UserId == user && row.ReadAt == null);
        rows = ids is null ? rows.Where(row => row.SiteId == site || row.SiteId == null) : rows.Where(row => ids.Contains(row.Id));
        return rows.ExecuteUpdateAsync(row => row.SetProperty(item => item.ReadAt, now), cancellationToken);
    }

    public Task<WorkflowNotification?> NotificationAsync(Guid id, CancellationToken cancellationToken) =>
        database.Set<WorkflowNotification>().AsNoTracking().FirstOrDefaultAsync(row => row.Id == id, cancellationToken);

    // True for the one run that may send the email.
    public async Task<bool> ClaimEmailAsync(Guid id, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        return await database.Set<WorkflowNotification>().Where(row => row.Id == id && row.EmailedAt == null).ExecuteUpdateAsync(row => row.SetProperty(item => item.EmailedAt, now), cancellationToken) == 1;
    }

    public Task<int> ReleaseEmailAsync(Guid id) =>
        database.Set<WorkflowNotification>().Where(row => row.Id == id).ExecuteUpdateAsync(row => row.SetProperty(item => item.EmailedAt, (DateTimeOffset?)null), CancellationToken.None);

    public async Task<bool> WantsEmailAsync(Guid user, CancellationToken cancellationToken) =>
        await database.Set<WorkflowPreference>().AsNoTracking().Where(row => row.UserId == user).Select(row => (bool?)row.Email).FirstOrDefaultAsync(cancellationToken) ?? true;

    public async Task SetWantsEmailAsync(Guid user, bool email, CancellationToken cancellationToken)
    {
        if (await UpdateAsync() > 0)
        {
            return;
        }

        database.ChangeTracker.Clear();
        database.Add(new WorkflowPreference { UserId = user, Email = email });
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another request of the user added the row in between.
            if (await UpdateAsync() == 0)
            {
                throw;
            }
        }
        finally
        {
            database.ChangeTracker.Clear();
        }

        Task<int> UpdateAsync() => database.Set<WorkflowPreference>().Where(row => row.UserId == user).ExecuteUpdateAsync(row => row.SetProperty(item => item.Email, email), cancellationToken);
    }

    // The preference stays, so that a user who turned email off and is reactivated still gets none.
    public Task<int> RemoveUserAsync(Guid user, CancellationToken cancellationToken) => InWriteAsync(
        async () => await database.Set<WorkflowAssignment>().Where(row => row.UserId == user).ExecuteDeleteAsync(cancellationToken)
            + await database.Set<WorkflowNotification>().Where(row => row.UserId == user).ExecuteDeleteAsync(cancellationToken),
        cancellationToken);

    // One batch of the notifications made before a moment, and how many it removed.
    public async Task<int> PruneNotificationsAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        var ids = await database.Set<WorkflowNotification>().Where(row => row.CreatedAt < before).OrderBy(row => row.CreatedAt).Select(row => row.Id).Take(PruneBatch).ToListAsync(cancellationToken);
        return ids.Count == 0 ? 0 : await database.Set<WorkflowNotification>().Where(row => ids.Contains(row.Id)).ExecuteDeleteAsync(cancellationToken);
    }

    public Task<List<string>> OtherLocalesAsync(Guid id, string locale, CancellationToken cancellationToken) =>
        database.Set<WorkflowState>().AsNoTracking().Where(state => state.DocumentId == id && state.Locale != locale).Select(state => state.Locale).ToListAsync(cancellationToken);

    // Less those that tell a user again that an entry waits at the stage, while the newest the user has not read says so.
    private async Task<IReadOnlyList<WorkflowNotice>> UntoldAsync(WorkflowMoveRequest move, CancellationToken cancellationToken)
    {
        var notices = move.Notices;
        List<Guid> waiting = [.. notices.Where(notice => notice.Kind == NotificationKind.Waiting).Select(notice => notice.UserId)];
        if (waiting.Count == 0)
        {
            return notices;
        }

        var (id, locale) = (move.Subject.Id, move.Subject.Locale);
        var unread = await database.Set<WorkflowNotification>()
            .Where(row => row.DocumentId == id && row.Locale == locale && row.Kind == NotificationKind.Waiting && row.ReadAt == null && waiting.Contains(row.UserId))
            .Join(database.Set<WorkflowMove>(), row => row.TransitionId, known => (Guid?)known.Id, (row, known) => new { row.Id, row.UserId, row.CreatedAt, known.Workflow, known.ToStage })
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .ToListAsync(cancellationToken);
        HashSet<Guid> told = [.. unread.DistinctBy(row => row.UserId).Where(row => row.Workflow == move.Workflow.Name && move.To.IsNamed(row.ToStage)).Select(row => row.UserId)];
        return [.. notices.Where(notice => notice.Kind != NotificationKind.Waiting || !told.Contains(notice.UserId))];
    }

    private void AddAssignees(WorkflowSubject subject, IEnumerable<Guid> users, Guid by, DateTimeOffset now) =>
        database.AddRange(users.Select(user => new WorkflowAssignment { DocumentId = subject.Id, Locale = subject.Locale, UserId = user, AssignedAt = now, AssignedById = by }));

    private void AddNotices(WorkflowSubject subject, IEnumerable<WorkflowNotice> notices, Guid? transition, DateTimeOffset now) =>
        database.AddRange(notices.Select(notice => new WorkflowNotification
        {
            Id = notice.Id,
            UserId = notice.UserId,
            SiteId = subject.Site?.Value,
            Kind = notice.Kind,
            Type = subject.Type,
            DocumentId = subject.Id,
            Locale = subject.Locale,
            TransitionId = transition,
            CreatedAt = now,
        }));
}
