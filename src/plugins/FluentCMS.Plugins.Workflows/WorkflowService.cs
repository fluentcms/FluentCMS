using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Events;
using FluentCMS.Localization;
using FluentCMS.Publishing;
using FluentCMS.Schema;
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
    EntryUpdateRule updates,
    WorkflowPeople people,
    WorkflowQueue queue,
    WorkflowMailer mailer,
    IContentService content,
    IPermissionChecker permissions,
    EntryLocales locales,
    SchemaModel schema,
    IOperationContextAccessor operations,
    IEventBus events,
    ILogger<WorkflowService> logger) : IWorkflowService
{
    public const int HistoryLimit = 100;

    private const int Attempts = 3;

    public async Task<IReadOnlyList<WorkflowInfo>> ListAsync(CancellationToken cancellationToken = default) =>
        (await OfSiteAsync(cancellationToken)).Items;

    public async Task<WorkflowList> OfSiteAsync(CancellationToken cancellationToken)
    {
        var operation = Current();
        if (!await permissions.CanManageAsync(cancellationToken))
        {
            return new WorkflowList([], []);
        }

        Dictionary<string, string> attached = new(StringComparer.Ordinal);
        foreach (var type in schema.ContentTypes)
        {
            if ((await attachments.FindAsync(type.Name, operation.Site, cancellationToken)).Name is { } workflow)
            {
                attached[type.Name] = workflow;
            }
        }

        var types = (await locales.ReadByCallerAsync(attached.Keys, cancellationToken))
            .GroupBy(type => attached[type], StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        return new WorkflowList(
            [.. definitions.Workflows.Where(workflow => types.ContainsKey(workflow.Name)).Select(workflow => new WorkflowInfo(
                workflow.Name,
                workflow.DisplayName,
                [.. workflow.Stages.Select(Info)],
                [.. workflow.Transitions.Select(Info)],
                workflow.OnEdit.Name,
                types[workflow.Name]))],
            [.. types.Where(used => definitions.Find(used.Key) is null)
                .SelectMany(used => used.Value.Select(type => new UnknownWorkflow(type, used.Key)))
                .OrderBy(unknown => unknown.Type, StringComparer.Ordinal)]);
    }

    public async Task<IReadOnlyList<WorkflowDefinitionInfo>> DefinitionsAsync(CancellationToken cancellationToken = default)
    {
        await permissions.RequireAsync(WorkflowPermissions.ManageSettings, Current().Site, cancellationToken);
        return [.. definitions.Workflows.Select(workflow => new WorkflowDefinitionInfo(
            workflow.Name,
            workflow.DisplayName,
            [.. workflow.Stages.Select(Info)],
            [.. workflow.Transitions.Select(Info)],
            workflow.OnEdit.Name,
            workflow.AgentDraftStage?.Name,
            workflow.Types))];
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
        var taken = RequireTransition(workflow, transition);
        // No site for a global type: a grant limited to one does not move what every site shares.
        await permissions.RequireAsync(workflow.PermissionOf(taken), entry.Subject.Site, cancellationToken);
        RequireForOrigin(operation, taken);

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
                await updates.RequireAsync(entry, cancellationToken);
                mayUpdate = true;
            }

            await RequireAnotherAsync(operation, entry, workflow, taken, position.Stage, cancellationToken);
            var assignees = await people.RequireAssignableAsync(request.Assignees, new StagedEntry(entry.Subject, workflow, taken.To), operation.Site, cancellationToken);
            var move = new WorkflowMoveRequest(entry.Subject, workflow, position.Stage, taken.To, entry.Version, taken, operation, operation.AuditPrincipal, comment)
            {
                Assignees = assignees,
                Notices = await people.OfMoveAsync(operation, entry.Subject, workflow, position.Stage, workflow.IsAt(state, position), taken, assignees, cancellationToken),
            };
            if (await store.TryMoveAsync(state, move, async token => RequireVersion(await ReadAsync(operation, type, id, locale, token), expected), cancellationToken))
            {
                await RaiseAsync(move);
                if (assignees.Count > 0)
                {
                    await RaiseAssignedAsync(operation, entry.Subject, entry.Version, workflow, assignees);
                }

                await mailer.EnqueueAsync(move.Notices, operation.Site);
                return await GetAsync(type, id, locale, CancellationToken.None);
            }

            // Somebody moved it first, or the handler of a save rewrote its state. What it is now decides again.
            entry = await ReadAsync(operation, type, id, locale, cancellationToken);
        }

        throw new PluginException(WorkflowErrorCodes.StateBusy, "The entry is being moved by others at the same time, so this move was not made; read it again and retry.");
    }

    public async Task<EntryWorkflow> AssignAsync(string type, Guid id, WorkflowAssignRequest request, string? locale = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(request);

        var operation = Current();
        var entry = await ReadAsync(operation, type, id, locale, cancellationToken);
        var workflow = await attachments.RequireAsync(type, operation.Site, cancellationToken);
        // No site for a global type, as for a transition.
        await permissions.RequireAsync(workflow.AssignPermission, entry.Subject.Site, cancellationToken);
        var asked = request.Assignees
            ?? throw Invalid("assignees", WorkflowErrorCodes.InvalidRequest, "Name the users the entry is assigned to, or none with an empty list.");

        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            var (state, position) = await PositionAsync(operation, entry, workflow, cancellationToken);
            if (position.Stale)
            {
                // The handler of the save has not run yet, and would take the assignees away with the stage.
                var versions = await content.GetVersionsAsync(type, id, new LocaleOptions { Locale = locale }, cancellationToken: cancellationToken);
                var (save, by) = versions.FirstOrDefault(version => version.Number == entry.Version) is { } saved ? SaveOf(operation, saved) : (operation, Principal.System);
                await RewriteAsync(save, entry.Subject, entry.Version, by, takenBack: false, cancellationToken);
                (state, position) = await PositionAsync(operation, entry, workflow, cancellationToken);
            }

            var assignees = await people.RequireAssignableAsync(asked, new StagedEntry(entry.Subject, workflow, position.Stage), operation.Site, cancellationToken);
            HashSet<Guid> assigned = workflow.IsAt(state, position)
                ? [.. (await store.AssigneesAsync([id], cancellationToken)).Where(row => row.Locale == entry.Subject.Locale).Select(row => row.UserId)]
                : [];
            if (assigned.SetEquals(assignees))
            {
                return await DescribeAsync(operation, entry, workflow, state, position, cancellationToken);
            }

            var notices = await people.OfAssignmentAsync(operation.AuditPrincipal, assignees.Except(assigned), cancellationToken);
            var write = new WorkflowAssignmentWrite(entry.Subject, workflow, assignees, operation.AuditPrincipal, notices);
            var read = entry;
            if (!position.Stale && await store.TryAssignAsync(state, write, async token => (await ReadAsync(operation, type, id, locale, token)).Version == read.Version, cancellationToken))
            {
                await RaiseAssignedAsync(operation, entry.Subject, entry.Version, workflow, assignees);
                await mailer.EnqueueAsync(notices, operation.Site);
                return await GetAsync(type, id, locale, CancellationToken.None);
            }

            entry = await ReadAsync(operation, type, id, locale, cancellationToken);
        }

        throw new PluginException(WorkflowErrorCodes.StateBusy, "The entry is being changed by others at the same time, so it was not assigned; read it again and retry.");
    }

    // Names admin users, so it is for whoever has use for them: to assign the entry now, or as the transition is taken now.
    public async Task<WorkflowAssignable> AssignableAsync(string type, Guid id, WorkflowAssignableQuery query, string? locale = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(query);

        var operation = Current();
        var entry = await ReadAsync(operation, type, id, locale, cancellationToken);
        var workflow = await attachments.RequireAsync(type, operation.Site, cancellationToken);
        var site = entry.Subject.Site;
        if (string.IsNullOrEmpty(query.Transition))
        {
            await permissions.RequireAsync(workflow.AssignPermission, site, cancellationToken);
            var (_, at) = await PositionAsync(operation, entry, workflow, cancellationToken);
            return await people.AssignableAsync(new StagedEntry(entry.Subject, workflow, at.Stage), operation.Site, query.Search, cancellationToken);
        }

        var taken = RequireTransition(workflow, query.Transition);
        var mayAssign = await permissions.AllowsAsync(workflow.AssignPermission, site, cancellationToken);
        if (!mayAssign)
        {
            await permissions.RequireAsync(workflow.PermissionOf(taken), site, cancellationToken);
        }

        RequireForOrigin(operation, taken);
        var (_, position) = await PositionAsync(operation, entry, workflow, cancellationToken);
        RequireFrom(taken, position.Stage);
        if (!mayAssign)
        {
            if (taken.From == workflow.First)
            {
                await updates.RequireAsync(entry, cancellationToken);
            }

            await RequireAnotherAsync(operation, entry, workflow, taken, position.Stage, cancellationToken);
        }

        return await people.AssignableAsync(new StagedEntry(entry.Subject, workflow, taken.To), operation.Site, query.Search, cancellationToken);
    }

    public Task<WorkflowQueuePage> QueueAsync(WorkflowQueueQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        return queue.ReadAsync(Current(), query, cancellationToken);
    }

    // An edit moved the draft on. The gate and a read do not wait for this: it keeps the stored stage, by which the
    // entries of a stage are found, the one that a read says.
    public async Task RewriteStaleAsync(EntryEvent message, CancellationToken cancellationToken)
    {
        var operation = Current();
        var subject = new WorkflowSubject(message.Type, message.EntryId, message.Locale, attachments.SiteOf(message.Type, operation.Site));
        if (message is not EntryDraftSavedEvent { Source.Origin: Origin.Mcp } || !await EnterAgentStageAsync(subject, message.Version, saved: true, cancellationToken))
        {
            await RewriteAsync(operation, subject, message.Version, operation.AuditPrincipal, takenBack: message is not EntryDraftSavedEvent, cancellationToken);
        }

        // A shared field, or a locale that is added, moves the drafts of the other locales on, and raises no event for them.
        foreach (var locale in await store.OtherLocalesAsync(message.EntryId, message.Locale, cancellationToken))
        {
            ContentDocument? draft;
            try
            {
                draft = await content.GetAsync(message.Type, message.EntryId, new GetOptions { Status = QueryStatus.Draft, Locale = locale, Fallback = LocaleFallback.None, Select = ["version"] }, cancellationToken);
            }
            catch (ValidationException)
            {
                // The site no longer has the locale.
                continue;
            }

            var other = subject with { Locale = locale };
            if (draft?.Get<int>("version") is { } version && !await EnterAgentStageAsync(other, version, saved: false, cancellationToken))
            {
                await RewriteAsync(operation, other, version, operation.AuditPrincipal, takenBack: false, cancellationToken);
            }
        }
    }

    // takenBack says that the version is of a discard or a restore, which goes to the stage of an edit even when the event of an
    // agent's save before it sent that version to the stage of agents.
    private async Task RewriteAsync(OperationContext operation, WorkflowSubject subject, int version, Principal by, bool takenBack, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            if ((await attachments.FindAsync(subject.Type, operation.Site, cancellationToken)).Workflow is not { } workflow
                || await store.FindAsync(subject.Id, subject.Locale, cancellationToken) is not { } state
                || state.Workflow != workflow.Name
                || state.Version == WorkflowState.NeverMoved
                || (state.Version >= version && !(takenBack && await WasSentToAgentStageAsync(workflow, state, version, cancellationToken))))
            {
                return;
            }

            var from = workflow.PositionOf(state, state.Version) is { Lost: false } was ? was.Stage : LostStage(state);
            var to = state.Version < version ? workflow.PositionOf(state, version).Stage : workflow.OnEdit;
            var move = new WorkflowMoveRequest(subject, workflow, from, to, version, Transition: null, operation, by, Comment: null);
            if (await store.TryMoveAsync(state, move, verify: null, cancellationToken))
            {
                await RaiseAsync(move);
                return;
            }
        }

        throw new PluginException(WorkflowErrorCodes.StateBusy, $"The state of {subject.Type} {subject.Id} kept changing while it was rewritten.");
    }

    // The operation and the principal of a save, for a move that is written in its name by another operation.
    private static (OperationContext Operation, Principal By) SaveOf(OperationContext operation, VersionInfo version) => (
        operation with { Origin = version.Origin, ClientId = version.ClientId },
        version.AuthorKind is PrincipalKind.System or PrincipalKind.Anonymous ? Principal.System : new Principal(version.AuthorKind, version.AuthorId, version.AuthorName));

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
        var entered = state?.Workflow == workflow.Name && state.Version != WorkflowState.NeverMoved ? state : null;
        var gate = WorkflowGate.Of(workflow, position);
        var history = await store.HistoryAsync(id, locale, HistoryLimit, cancellationToken);
        var (available, withheld) = await AvailableAsync(operation, entry, workflow, position.Stage, cancellationToken);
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
            [.. available.Select(Info)],
            [.. withheld.Select(transition => transition.Name)],
            await permissions.AllowsAsync(workflow.AssignPermission, entry.Subject.Site, cancellationToken),
            entered is null || position.Stale ? TasksOf(workflow, position.Stage) : [.. (await store.TasksAsync(id, locale, cancellationToken)).Select(task => new WorkflowTaskInfo(task.Task, task.Type, task.Status))],
            workflow.IsAt(state, position) ? await people.AssigneesAsync(new StagedEntry(entry.Subject, workflow, position.Stage), operation.Site, cancellationToken) : [],
            [.. history.Select(move => new WorkflowHistoryItem(move.Id, move.Transition, move.FromStage, move.ToStage, move.Version, new WorkflowActor(move.ActorKind, move.ActorId, move.ActorName), move.Origin, move.ClientId, move.Comment, move.OccurredAt) { Workflow = move.Workflow })],
            new WorkflowGateInfo(gate.IsOpen, gate.Code, gate.Message));
    }

    // What TransitionAsync would let the caller take now, and what the four-eyes rule alone keeps from them.
    private async Task<(List<Transition> Available, List<Transition> Withheld)> AvailableAsync(OperationContext operation, WorkflowEntry entry, Workflow workflow, Stage stage, CancellationToken cancellationToken)
    {
        List<Transition> available = [];
        foreach (var transition in workflow.Transitions.Where(transition => transition.From == stage && (transition.AllowAgents || operation.Origin != Origin.Mcp)))
        {
            if (await permissions.AllowsAsync(workflow.PermissionOf(transition), entry.Subject.Site, cancellationToken))
            {
                available.Add(transition);
            }
        }

        if (available.Count > 0 && stage == workflow.First && !await updates.AllowsAsync(entry, cancellationToken))
        {
            return ([], []);
        }

        var withheld = available.FindAll(transition => transition.FourEyes);
        if (withheld.Count == 0 || !await fourEyes.RefusesAsync(operation.AuditPrincipal, entry, workflow, stage, cancellationToken))
        {
            return (available, []);
        }

        return (available.FindAll(transition => !transition.FourEyes), withheld);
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

    private async Task RaiseAssignedAsync(OperationContext operation, WorkflowSubject subject, int version, Workflow workflow, IReadOnlyList<Guid> assignees) =>
        await events.PublishAsync(
            new EntryAssignedEvent(subject.Type, subject.Id, subject.Locale, version, workflow.Name, assignees) { Source = EventSource.From(operation) },
            CancellationToken.None);

    private async Task RequireAnotherAsync(OperationContext operation, WorkflowEntry entry, Workflow workflow, Transition taken, Stage stage, CancellationToken cancellationToken)
    {
        if (taken.FourEyes && await fourEyes.RefusesAsync(operation.AuditPrincipal, entry, workflow, stage, cancellationToken))
        {
            throw new PluginException(WorkflowErrorCodes.FourEyes, $"Somebody else has to take the transition '{taken.Name}': you wrote this draft, or moved it into its stage.");
        }
    }

    private static Transition RequireTransition(Workflow workflow, string name) => workflow.FindTransition(name)
        ?? throw new PluginException(WorkflowErrorCodes.TransitionNotFound, $"The workflow '{workflow.Name}' has no transition '{name}'.");

    private static void RequireForOrigin(OperationContext operation, Transition taken)
    {
        if (!taken.AllowAgents && operation.Origin == Origin.Mcp)
        {
            throw new PluginException(WorkflowErrorCodes.NotForAgents, $"The transition '{taken.Name}' is not for an agent to take.");
        }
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
