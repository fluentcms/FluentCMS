using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Events;
using FluentCMS.Localization;
using FluentCMS.Sites;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Plugins.Workflows;

// An entry as the caller read it: the version of its draft, and the locale as the caller asked for it.
internal sealed record WorkflowEntry(WorkflowSubject Subject, int Version, string? Asked);

internal sealed partial class WorkflowService(
    WorkflowDefinitions definitions,
    WorkflowAttachments attachments,
    WorkflowStore store,
    FourEyesRule fourEyes,
    IContentService content,
    IPermissionChecker permissions,
    IEffectiveAccess access,
    IOperationContextAccessor operations,
    IEventBus events,
    ILogger<WorkflowService> logger) : IWorkflowService
{
    public const int HistoryLimit = 100;

    private const int Attempts = 3;

    public async Task<IReadOnlyList<WorkflowInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        var operation = Current();
        if (definitions.Workflows.Count == 0 || !await permissions.CanManageAsync(cancellationToken))
        {
            return [];
        }

        Dictionary<string, List<string>> types = new(StringComparer.Ordinal);
        foreach (var type in (await access.ContentAsync(cancellationToken)).Types.Keys.Order(StringComparer.Ordinal))
        {
            if ((await attachments.FindAsync(type, operation.Site, cancellationToken)).Workflow is { } workflow)
            {
                types.TryAdd(workflow.Name, []);
                types[workflow.Name].Add(type);
            }
        }

        return [.. definitions.Workflows.Where(workflow => types.ContainsKey(workflow.Name)).Select(workflow => new WorkflowInfo(
            workflow.Name,
            workflow.DisplayName,
            [.. workflow.Stages.Select(Info)],
            [.. workflow.Transitions.Select(Info)],
            workflow.OnEdit.Name,
            types[workflow.Name]))];
    }

    public async Task<EntryWorkflow> GetAsync(string type, Guid id, string? locale = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);

        var operation = Current();
        var entry = await ReadAsync(operation, type, id, locale, cancellationToken);
        var workflow = await attachments.RequireAsync(type, operation.Site, cancellationToken);
        var (state, position) = await PositionAsync(operation, entry, workflow, cancellationToken);
        return await DescribeAsync(operation, entry, workflow, state, position, cancellationToken);
    }

    public async Task<EntryWorkflow> TransitionAsync(string type, Guid id, string transition, WorkflowTransitionRequest request, string? locale = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(transition);
        ArgumentNullException.ThrowIfNull(request);

        var operation = Current();
        var entry = await ReadAsync(operation, type, id, locale, cancellationToken);
        var workflow = await attachments.RequireAsync(type, operation.Site, cancellationToken);
        var taken = workflow.FindTransition(transition)
            ?? throw new PluginException(WorkflowErrorCodes.TransitionNotFound, $"The workflow '{workflow.Name}' has no transition '{transition}'.");
        // No site for a global type: a grant limited to one does not move what every site shares.
        await permissions.RequireAsync(workflow.PermissionOf(taken), entry.Subject.Site, cancellationToken);
        if (!taken.AllowAgents && operation.Origin == Origin.Mcp)
        {
            throw new PluginException(WorkflowErrorCodes.NotForAgents, $"The transition '{taken.Name}' is not for an agent to take.");
        }

        var comment = CommentOf(request.Comment, taken);
        var expected = request.ExpectedVersion
            ?? throw Invalid("expectedVersion", WorkflowErrorCodes.InvalidRequest, "A transition names the version of the draft it is for.");

        var mayUpdate = false;
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            RequireVersion(entry, expected);
            var (state, position) = await PositionAsync(operation, entry, workflow, cancellationToken);
            RequireFrom(taken, position.Stage);
            if (taken.From == workflow.First && !mayUpdate)
            {
                await RequireUpdateAsync(entry, cancellationToken);
                mayUpdate = true;
            }

            if (taken.FourEyes && await fourEyes.RefusesAsync(operation.AuditPrincipal, entry, workflow, position.Stage, cancellationToken))
            {
                throw new PluginException(WorkflowErrorCodes.FourEyes, $"Somebody else has to take the transition '{taken.Name}': you wrote this draft, or moved it into its stage.");
            }

            var move = new WorkflowMoveRequest(entry.Subject, workflow, position.Stage, taken.To, entry.Version, taken, operation, operation.AuditPrincipal, comment);
            if (await store.TryMoveAsync(state, move, async token => RequireVersion(await ReadAsync(operation, type, id, locale, token), expected), cancellationToken))
            {
                await RaiseAsync(move);
                return await GetAsync(type, id, locale, CancellationToken.None);
            }

            // Somebody moved it first, or the handler of a save rewrote its state. What it is now decides again.
            entry = await ReadAsync(operation, type, id, locale, cancellationToken);
        }

        throw new PluginException(WorkflowErrorCodes.StateBusy, "The entry is being moved by others at the same time, so this move was not made; read it again and retry.");
    }

    // An edit moved the draft on. The gate and a read do not wait for this: it keeps the stored stage, by which the
    // entries of a stage are found, the one that a read says.
    public async Task RewriteStaleAsync(EntryEvent message, CancellationToken cancellationToken)
    {
        if (message is EntryDraftSavedEvent { Source.Origin: Origin.Mcp } saved && await EnterAgentStageAsync(saved, cancellationToken))
        {
            return;
        }

        var operation = Current();
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            if ((await attachments.FindAsync(message.Type, operation.Site, cancellationToken)).Workflow is not { } workflow
                || await store.FindAsync(message.EntryId, message.Locale, cancellationToken) is not { } state
                || state.Workflow != workflow.Name
                || state.Version >= message.Version)
            {
                return;
            }

            var from = workflow.PositionOf(state, state.Version) is { Lost: false } was ? was.Stage : LostStage(state);
            var to = workflow.PositionOf(state, message.Version).Stage;
            var subject = new WorkflowSubject(message.Type, message.EntryId, message.Locale, attachments.SiteOf(message.Type, operation.Site));
            var move = new WorkflowMoveRequest(subject, workflow, from, to, message.Version, Transition: null, operation, operation.AuditPrincipal, Comment: null);
            if (await store.TryMoveAsync(state, move, verify: null, cancellationToken))
            {
                await RaiseAsync(move);
                return;
            }
        }

        throw new PluginException(WorkflowErrorCodes.StateBusy, $"The state of {message.Type} {message.EntryId} kept changing while it was rewritten.");
    }

    // The draft of the entry as the caller may read it, in one locale and never in one it falls back to.
    private async Task<WorkflowEntry> ReadAsync(OperationContext operation, string type, Guid id, string? locale, CancellationToken cancellationToken)
    {
        if (string.Equals(locale ?? operation.Locale, ILocaleResolver.All, StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid("locale", WorkflowErrorCodes.InvalidRequest, "An entry has a stage in each locale; name one.");
        }

        if (!await permissions.CanManageAsync(cancellationToken))
        {
            throw new ContentAccessDeniedException(type, "read");
        }

        var draft = await content.GetAsync(type, id, new GetOptions { Status = QueryStatus.Draft, Locale = locale, Fallback = LocaleFallback.None, Select = ["version"] }, cancellationToken)
            ?? throw new EntryNotFoundException(type, id);
        return new WorkflowEntry(new WorkflowSubject(type, id, attachments.LocaleOf(type, draft.Get<string>("locale")), attachments.SiteOf(type, operation.Site)), draft.Get<int>("version"), locale);
    }

    // A state at a stage the workflow no longer has is moved to the first stage by the first read that finds it.
    private async Task<(WorkflowState? State, Position Position)> PositionAsync(OperationContext operation, WorkflowEntry entry, Workflow workflow, CancellationToken cancellationToken)
    {
        var state = await store.FindAsync(entry.Subject.Id, entry.Subject.Locale, cancellationToken);
        var position = workflow.PositionOf(state, entry.Version);
        if (!position.Lost)
        {
            return (state, position);
        }

        var lost = LostStage(state!);
        var move = new WorkflowMoveRequest(entry.Subject, workflow, lost, position.Stage, entry.Version, Transition: null, operation, Principal.System, Comment: null);
        if (await store.TryMoveAsync(state, move, verify: null, cancellationToken))
        {
            WorkflowLog.StageLost(logger, entry.Subject.Type, entry.Subject.Id, entry.Subject.Locale, lost.Name, workflow.Name);
            await RaiseAsync(move);
        }

        state = await store.FindAsync(entry.Subject.Id, entry.Subject.Locale, cancellationToken);
        return (state, workflow.PositionOf(state, entry.Version));
    }

    private async Task<EntryWorkflow> DescribeAsync(OperationContext operation, WorkflowEntry entry, Workflow workflow, WorkflowState? state, Position position, CancellationToken cancellationToken)
    {
        var (id, locale) = (entry.Subject.Id, entry.Subject.Locale);
        var entered = state?.Workflow == workflow.Name ? state : null;
        var gate = WorkflowGate.Of(workflow, position);
        var history = await store.HistoryAsync(id, locale, HistoryLimit, cancellationToken);
        return new EntryWorkflow(
            entry.Subject.Type,
            id,
            locale,
            entry.Version,
            workflow.Name,
            Info(position.Stage),
            entered?.Version,
            position.Stale,
            entered?.EnteredAt,
            entered is null ? null : new WorkflowActor(entered.EnteredByKind, entered.EnteredById, entered.EnteredByName),
            [.. (await AvailableAsync(operation, entry, workflow, position.Stage, cancellationToken)).Select(Info)],
            entered is null || position.Stale ? TasksOf(workflow, position.Stage) : [.. (await store.TasksAsync(id, locale, cancellationToken)).Select(task => new WorkflowTaskInfo(task.Task, task.Type, task.Status))],
            [.. history.Select(move => new WorkflowHistoryItem(move.Id, move.Transition, move.FromStage, move.ToStage, move.Version, new WorkflowActor(move.ActorKind, move.ActorId, move.ActorName), move.Origin, move.ClientId, move.Comment, move.OccurredAt))],
            new WorkflowGateInfo(gate.IsOpen, gate.Code, gate.Message, !gate.IsOpen && await permissions.AllowsAsync(workflow.BypassPermission, entry.Subject.Site, cancellationToken)));
    }

    // What TransitionAsync would let the caller take now.
    private async Task<List<Transition>> AvailableAsync(OperationContext operation, WorkflowEntry entry, Workflow workflow, Stage stage, CancellationToken cancellationToken)
    {
        List<Transition> available = [];
        foreach (var transition in workflow.Transitions.Where(transition => transition.From == stage && (transition.AllowAgents || operation.Origin != Origin.Mcp)))
        {
            if (await permissions.AllowsAsync(workflow.PermissionOf(transition), entry.Subject.Site, cancellationToken))
            {
                available.Add(transition);
            }
        }

        if (available.Count > 0 && stage == workflow.First && !await MayUpdateAsync(entry, cancellationToken))
        {
            return [];
        }

        if (available.Exists(transition => transition.FourEyes) && await fourEyes.RefusesAsync(operation.AuditPrincipal, entry, workflow, stage, cancellationToken))
        {
            available.RemoveAll(transition => transition.FourEyes);
        }

        return available;
    }

    private async Task<bool> MayUpdateAsync(WorkflowEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            await RequireUpdateAsync(entry, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is ContentAccessDeniedException or EntryNotFoundException)
        {
            return false;
        }
    }

    // Asks the content service whether the caller may update the entry, with its row rule and its locales, by a write based on
    // a version that no entry has: the service answers the conflict only once it would have let the caller write.
    private async Task RequireUpdateAsync(WorkflowEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            await content.RestoreVersionAsync(entry.Subject.Type, entry.Subject.Id, entry.Version, new LocaleWriteOptions { Locale = entry.Asked, ExpectedVersion = 0 }, cancellationToken);
        }
        catch (VersionConflictException)
        {
            return;
        }

        throw new InvalidOperationException("The content service wrote an entry for a version it does not have.");
    }

    // Raised once the move is committed, and whatever became of the request by then.
    private async Task RaiseAsync(WorkflowMoveRequest move)
    {
        if (move.From == move.To)
        {
            return;
        }

        var actor = move.By;
        await events.PublishAsync(
            new EntryStageChangedEvent(move.Subject.Type, move.Subject.Id, move.Subject.Locale, move.Version, move.Workflow.Name, move.Transition?.Name, move.From.Name, move.To.Name)
            {
                Source = EventSource.From(move.Operation) with { ActorId = actor.Id, ActorName = actor.Name, ActorKind = actor.Kind },
            },
            CancellationToken.None);
    }

    private static Stage LostStage(WorkflowState state) => new(state.Stage, state.Stage, RequiredForPublish: false, []);

    private static void RequireVersion(WorkflowEntry entry, int expected)
    {
        if (entry.Version != expected)
        {
            throw new PluginException(WorkflowErrorCodes.DraftMoved, $"The transition is for version {expected} of the draft, which is at version {entry.Version}; read it again and retry.");
        }
    }

    private static void RequireFrom(Transition transition, Stage stage)
    {
        if (transition.From != stage)
        {
            throw new PluginException(
                WorkflowErrorCodes.TransitionNotFromStage,
                transition.To == stage
                    ? $"The entry is at the stage '{stage.Name}' already."
                    : $"The transition '{transition.Name}' leaves the stage '{transition.From.Name}', and the entry is at '{stage.Name}'.");
        }
    }

    private static string? CommentOf(string? given, Transition transition)
    {
        var comment = given?.Trim();
        if (string.IsNullOrEmpty(comment))
        {
            return transition.CommentRequired
                ? throw Invalid("comment", WorkflowErrorCodes.CommentRequired, $"The transition '{transition.Name}' needs a comment.")
                : null;
        }

        // PostgreSQL stores no NUL in a text.
        return comment.Length > WorkflowModel.CommentMaxLength || comment.Contains('\0', StringComparison.Ordinal)
            ? throw Invalid("comment", WorkflowErrorCodes.InvalidComment, $"A comment is plain text of at most {WorkflowModel.CommentMaxLength} characters.")
            : comment;
    }

    private static List<WorkflowTaskInfo> TasksOf(Workflow workflow, Stage stage) =>
        workflow.HasWayOut(stage) ? [new WorkflowTaskInfo(WorkflowTasks.Approval, WorkflowTasks.Approval, WorkflowTasks.Open)] : [];

    private static WorkflowStageInfo Info(Stage stage) => new(stage.Name, stage.DisplayName, stage.RequiredForPublish);

    private static WorkflowTransitionInfo Info(Transition transition) =>
        new(transition.Name, transition.From.Name, transition.To.Name, transition.CommentRequired, transition.FourEyes, transition.AllowAgents);

    private static ValidationException Invalid(string path, string code, string message) => new([new ValidationError(path, code, message)]);

    private OperationContext Current() => operations.Current
        ?? throw new InvalidOperationException("Workflows are read and moved inside an operation; code that acts as the system runs inside SystemOperation.Begin.");
}
