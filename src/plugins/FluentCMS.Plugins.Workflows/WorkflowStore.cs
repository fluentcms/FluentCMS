using FluentCMS.Content;
using FluentCMS.Events;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Plugins.Workflows;

// A document in a locale, which is what has a stage. Site is null for a global type.
internal sealed record WorkflowSubject(string Type, Guid Id, string Locale, SiteId? Site);

// A move of a subject to a stage at a version of its draft. By is null where the plugin moves it as nobody.
internal sealed record WorkflowMoveRequest(WorkflowSubject Subject, Workflow Workflow, Stage From, Stage To, int Version, Transition? Transition, OperationContext Operation, Principal By, string? Comment)
{
    // Who the entry is assigned to at its new stage.
    public IReadOnlyList<Guid> Assignees { get; init; } = [];

    // The entry goes back to the stage it was at, and stays with whoever it is assigned to there.
    public bool KeepsAssignees { get; init; }

    public IReadOnlyList<WorkflowNotice> Notices { get; init; } = [];
}

// The rows of the plugin. A move writes the state against the revision that was read, so of two at once one alone is written,
// on every provider: the other finds the row changed, or for the first move of an entry the key taken.
internal sealed partial class WorkflowStore(PluginDbContext<WorkflowsPlugin> database, TimeProvider time)
{
    public Task<WorkflowState?> FindAsync(Guid id, string locale, CancellationToken cancellationToken) =>
        database.Set<WorkflowState>().AsNoTracking().FirstOrDefaultAsync(state => state.DocumentId == id && state.Locale == locale, cancellationToken);

    public Task<List<WorkflowTask>> TasksAsync(Guid id, string locale, CancellationToken cancellationToken) =>
        database.Set<WorkflowTask>().AsNoTracking().Where(task => task.DocumentId == id && task.Locale == locale).OrderBy(task => task.Task).ToListAsync(cancellationToken);

    // The newest first.
    public Task<List<WorkflowMove>> HistoryAsync(Guid id, string locale, int limit, CancellationToken cancellationToken) =>
        database.Set<WorkflowMove>().AsNoTracking()
            .Where(move => move.DocumentId == id && move.Locale == locale)
            .OrderByDescending(move => move.OccurredAt).ThenByDescending(move => move.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public Task<List<WorkflowMove>> MovesAtAsync(Guid id, string locale, string workflow, int version, CancellationToken cancellationToken) =>
        database.Set<WorkflowMove>().AsNoTracking()
            .Where(move => move.DocumentId == id && move.Locale == locale && move.Workflow == workflow && move.Version == version)
            .ToListAsync(cancellationToken);

    // Whether a version of the draft, or a later one, has been to the stage or taken a transition. The rewrite of an edit is
    // neither: an assignment, or the event of another locale, may write that before the event of the save arrives.
    public Task<bool> HasBeenMovedAsync(WorkflowState state, Stage stage, int version, CancellationToken cancellationToken)
    {
        var names = NamesOf(stage);
        return database.Set<WorkflowMove>().AnyAsync(
            move => move.DocumentId == state.DocumentId && move.Locale == state.Locale && move.Workflow == state.Workflow && move.Version >= version
                && (move.Transition != null || names.Contains(move.ToStage)),
            cancellationToken);
    }

    // The newest transition that somebody took out of the stage.
    public Task<WorkflowMove?> LastOutOfAsync(WorkflowSubject subject, Workflow workflow, Stage stage, CancellationToken cancellationToken)
    {
        var names = NamesOf(stage);
        return database.Set<WorkflowMove>().AsNoTracking()
            .Where(move => move.DocumentId == subject.Id && move.Locale == subject.Locale && move.Workflow == workflow.Name && move.Transition != null && names.Contains(move.FromStage))
            .OrderByDescending(move => move.OccurredAt).ThenByDescending(move => move.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    // False when another write of the state came first, and then nothing is written. verify runs inside the transaction and
    // before its first row, and throws to call the move off: the entry may have been saved, or purged with its rows, since it
    // was read. The site is held to the commit, so that its deletion waits and takes these rows along.
    public async Task<bool> TryMoveAsync(WorkflowState? read, WorkflowMoveRequest move, Func<CancellationToken, Task>? verify, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        database.ChangeTracker.Clear();
        try
        {
            await using var transaction = await database.BeginWriteAsync(cancellationToken);
            if (move.Subject.Site is { } site)
            {
                await database.HoldSiteAsync(site, cancellationToken);
            }

            if (verify is not null)
            {
                await verify(cancellationToken);
            }

            WriteState(read, move.Subject, move.Workflow, move.To, move.Version, move.By, now);
            await database.SaveChangesAsync(cancellationToken);

            var (id, locale) = (move.Subject.Id, move.Subject.Locale);
            await database.Set<WorkflowTask>().Where(task => task.DocumentId == id && task.Locale == locale).ExecuteDeleteAsync(cancellationToken);
            if (move.Workflow.HasWayOut(move.To))
            {
                database.Add(new WorkflowTask { DocumentId = id, Locale = locale, Task = WorkflowTasks.Approval, Type = WorkflowTasks.Approval, Status = WorkflowTasks.Open, UpdatedAt = now });
            }

            IReadOnlyList<WorkflowNotice> notices = [];
            if (move.From != move.To)
            {
                var history = History(move, now);
                database.Add(history);
                if (!move.KeepsAssignees)
                {
                    await database.Set<WorkflowAssignment>().Where(assignee => assignee.DocumentId == id && assignee.Locale == locale).ExecuteDeleteAsync(cancellationToken);
                }

                AddAssignees(move.Subject, move.Assignees, move.By.Id, now);
                notices = await UntoldAsync(move, cancellationToken);
                AddNotices(move.Subject, notices, history.Id, now);
            }

            await database.SaveChangesAsync(cancellationToken);
            if (move.From != move.To)
            {
                await StageMoveAsync(move, notices, cancellationToken);
            }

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
            if (read is null && await FindAsync(move.Subject.Id, move.Subject.Locale, cancellationToken) is not null)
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

    // In the transaction of the move, so that no stop of the host loses them once it is committed.
    private async Task StageMoveAsync(WorkflowMoveRequest move, IReadOnlyList<WorkflowNotice> notices, CancellationToken cancellationToken)
    {
        var source = EventSource.From(move.Operation);
        await database.StageEventAsync(
            new EntryStageChangedEvent(move.Subject.Type, move.Subject.Id, move.Subject.Locale, move.Version, move.Workflow.Name, move.Transition?.Name, move.From.Name, move.To.Name)
            {
                Source = source with { ActorId = move.By.Id, ActorName = move.By.Name, ActorKind = move.By.Kind },
            },
            cancellationToken);
        if (move.Assignees.Count > 0)
        {
            await StageAssignedAsync(move.Subject, move.Version, move.Workflow, move.Assignees, source, cancellationToken);
        }

        await StageMailAsync(notices, source, cancellationToken);
    }

    private Task StageAssignedAsync(WorkflowSubject subject, int version, Workflow workflow, IReadOnlyList<Guid> assignees, EventSource source, CancellationToken cancellationToken) =>
        database.StageEventAsync(new EntryAssignedEvent(subject.Type, subject.Id, subject.Locale, version, workflow.Name, assignees) { Source = source }, cancellationToken);

    private async Task StageMailAsync(IReadOnlyList<WorkflowNotice> notices, EventSource source, CancellationToken cancellationToken)
    {
        List<Guid> mailed = [.. notices.Where(notice => notice.Kind != NotificationKind.Waiting).Select(notice => notice.Id)];
        if (mailed.Count > 0)
        {
            await database.StageEventAsync(new WorkflowMailDue(mailed) { Source = source }, cancellationToken);
        }
    }

    // A purge deletes the entry in every locale.
    public Task RemoveEntryAsync(Guid id, CancellationToken cancellationToken) => InWriteAsync(
        async () =>
        {
            await database.Set<WorkflowState>().Where(state => state.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
            await database.Set<WorkflowTask>().Where(task => task.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
            await database.Set<WorkflowMove>().Where(move => move.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
            await database.Set<WorkflowAssignment>().Where(assignee => assignee.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
            await database.Set<WorkflowNotification>().Where(notification => notification.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
            return true;
        },
        cancellationToken);

    public Task<int> RemoveSiteAsync(Guid site, CancellationToken cancellationToken) => InWriteAsync(
        async () =>
        {
            var removed = await RemoveStatesAsync(database.Set<WorkflowState>().Where(state => state.SiteId == site), cancellationToken);
            removed += await database.Set<WorkflowNotification>().Where(notification => notification.SiteId == site).ExecuteDeleteAsync(cancellationToken);
            return removed + await database.Set<WorkflowMove>().Where(move => move.SiteId == site).ExecuteDeleteAsync(cancellationToken);
        },
        cancellationToken);

    // Which workflow the states of each type name in each site.
    public async Task<List<(Guid? Site, string Type, string Workflow)>> AttachedAsync(CancellationToken cancellationToken)
    {
        var rows = await database.Set<WorkflowState>().AsNoTracking()
            .Select(state => new { state.SiteId, state.Type, state.Workflow })
            .Distinct()
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => (row.SiteId, row.Type, row.Workflow))];
    }

    // The states that entries of the type entered before a moment. The history of the entries stays.
    public Task<int> RemoveAttachedAsync(Guid? site, string type, string workflow, DateTimeOffset before, CancellationToken cancellationToken) => InWriteAsync(
        () => RemoveStatesAsync(
            database.Set<WorkflowState>().Where(state => state.SiteId == site && state.Type == type && state.Workflow == workflow && state.EnteredAt < before),
            cancellationToken),
        cancellationToken);

    private async Task<int> RemoveStatesAsync(IQueryable<WorkflowState> states, CancellationToken cancellationToken)
    {
        await database.Set<WorkflowTask>()
            .Where(task => states.Any(state => state.DocumentId == task.DocumentId && state.Locale == task.Locale))
            .ExecuteDeleteAsync(cancellationToken);
        await database.Set<WorkflowAssignment>()
            .Where(assignee => states.Any(state => state.DocumentId == assignee.DocumentId && state.Locale == assignee.Locale))
            .ExecuteDeleteAsync(cancellationToken);
        return await states.ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<T> InWriteAsync<T>(Func<Task<T>> write, CancellationToken cancellationToken)
    {
        await using var transaction = await database.BeginWriteAsync(cancellationToken);
        var result = await write();
        await transaction.CommitAsync(CancellationToken.None);
        return result;
    }

    private void WriteState(WorkflowState? read, WorkflowSubject subject, Workflow workflow, Stage stage, int version, Principal by, DateTimeOffset now)
    {
        var state = new WorkflowState { DocumentId = subject.Id, Locale = subject.Locale, Revision = read?.Revision ?? 0 };
        if (read is null)
        {
            database.Add(state);
        }
        else
        {
            database.Attach(state);
            database.Entry(state).State = EntityState.Modified;
        }

        state.SiteId = subject.Site?.Value;
        state.Type = subject.Type;
        state.Workflow = workflow.Name;
        state.Stage = stage.Name;
        state.Version = version;
        state.EnteredAt = now;
        state.EnteredByKind = by.Kind;
        state.EnteredById = by.Id;
        state.EnteredByName = Cut(by.Name, WorkflowModel.ActorNameMaxLength)!;
        state.Revision++;
    }

    private static List<string> NamesOf(Stage stage) => [stage.Name, .. stage.FormerNames];

    private static WorkflowMove History(WorkflowMoveRequest move, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        DocumentId = move.Subject.Id,
        Locale = move.Subject.Locale,
        SiteId = move.Subject.Site?.Value,
        Workflow = move.Workflow.Name,
        Transition = move.Transition?.Name,
        FromStage = move.From.Name,
        ToStage = move.To.Name,
        Version = move.Version,
        ActorKind = move.By.Kind,
        ActorId = move.By.Id,
        ActorName = Cut(move.By.Name, WorkflowModel.ActorNameMaxLength)!,
        Origin = move.Operation.Origin,
        ClientId = Cut(move.Operation.ClientId, WorkflowModel.ClientIdMaxLength),
        Comment = move.Comment,
        OccurredAt = now,
    };

    // Never between the two halves of a character, which PostgreSQL would refuse.
    private static string? Cut(string? text, int length) => text is null || text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
}
