using FluentCMS.Content;

namespace FluentCMS.Plugins.Workflows;

// The workflows of the site of the current operation, for the caller of that operation. The endpoints and the host's own code
// use the same checks. A locale that is left out is the one of the operation.
public interface IWorkflowService
{
    // The workflows that a type the caller may read, in whichever locale of the site, uses, each with those types.
    Task<IReadOnlyList<WorkflowInfo>> ListAsync(CancellationToken cancellationToken = default);

    // Every workflow the host defines, also one that no type uses, for whoever says which type uses which: the caller needs the
    // permission of the settings area in the site.
    Task<IReadOnlyList<WorkflowDefinitionInfo>> DefinitionsAsync(CancellationToken cancellationToken = default);

    // Where an entry is in its workflow. The caller needs to read its draft in the locale.
    Task<EntryWorkflow> GetAsync(string type, Guid id, string? locale = null, CancellationToken cancellationToken = default);

    // Takes a transition for the version of the draft the caller acted on. The caller needs the permission of the transition
    // in the site, and the entry through the content service: its update to leave the first stage, else its read.
    // Assignees given with it are who the entry is assigned to at the stage it enters.
    Task<EntryWorkflow> TransitionAsync(string type, Guid id, string transition, WorkflowTransitionRequest request, string? locale = null, CancellationToken cancellationToken = default);

    // Assigns an entry to exactly these admin users while it is at its stage, each of whom may take a transition out of it. The
    // caller needs the assign permission of the workflow in the site, and to read the entry.
    Task<EntryWorkflow> AssignAsync(string type, Guid id, WorkflowAssignRequest request, string? locale = null, CancellationToken cancellationToken = default);

    // Who may be assigned the entry at its stage, or at the one a transition leads to, by the rules an assignment is checked
    // with. The caller needs to read the entry, and the assign permission or, for a transition, to be able to take it now.
    Task<WorkflowAssignable> AssignableAsync(string type, Guid id, WorkflowAssignableQuery query, string? locale = null, CancellationToken cancellationToken = default);

    // The entries that wait for a transition the caller may take, the longest waiting first.
    Task<WorkflowQueuePage> QueueAsync(WorkflowQueueQuery query, CancellationToken cancellationToken = default);
}

public sealed record WorkflowTransitionRequest(int? ExpectedVersion, string? Comment = null, IReadOnlyList<Guid>? Assignees = null);

public sealed record WorkflowAssignRequest(IReadOnlyList<Guid>? Assignees);

// Search is a part of the name of a user, in any case.
public sealed record WorkflowAssignableQuery
{
    public string? Transition { get; init; }

    public string? Search { get; init; }
}

// By name. HasMore says that there may be others, which a search finds.
public sealed record WorkflowAssignable(IReadOnlyList<WorkflowUser> Items, bool HasMore);

public sealed record WorkflowUser(Guid Id, string Name);

// Assignee is me, none or the id of a user. What is left out does not narrow the queue.
public sealed record WorkflowQueueQuery
{
    public string? Stage { get; init; }

    public string? Type { get; init; }

    public string? Assignee { get; init; }

    public string? Locale { get; init; }

    public int? PageSize { get; init; }

    public string? Cursor { get; init; }
}

// A page may hold fewer entries than asked for, or none, and still have a next one.
public sealed record WorkflowQueuePage(IReadOnlyList<WorkflowQueueItem> Items, string? NextCursor);

// ReadLocale is the locale to open the entry with, one in which the caller may take it further. It is Locale but for a type
// that is not localized, whose entries have none. EnteredBy is null for an entry that never moved, and for one whose draft
// changed since.
public sealed record WorkflowQueueItem(
    string Type,
    Guid EntryId,
    string Locale,
    string ReadLocale,
    int Version,
    string Label,
    string Workflow,
    WorkflowStageInfo Stage,
    DateTimeOffset EnteredAt,
    WorkflowActor? EnteredBy,
    IReadOnlyList<WorkflowAssignee> Assignees);

public sealed record WorkflowAssignee(Guid Id, string Name, DateTimeOffset AssignedAt);

public sealed record WorkflowInfo(string Name, string DisplayName, IReadOnlyList<WorkflowStageInfo> Stages, IReadOnlyList<WorkflowTransitionInfo> Transitions, string OnEdit, IReadOnlyList<string> Types);

// Types are those the code gives the workflow in every site, whatever the settings say. AgentDraftStage is null where the
// draft of an agent is treated as anybody's.
public sealed record WorkflowDefinitionInfo(
    string Name,
    string DisplayName,
    IReadOnlyList<WorkflowStageInfo> Stages,
    IReadOnlyList<WorkflowTransitionInfo> Transitions,
    string OnEdit,
    string? AgentDraftStage,
    IReadOnlyList<string> Types);

public sealed record WorkflowStageInfo(string Name, string DisplayName, bool RequiredForPublish);

public sealed record WorkflowTransitionInfo(string Name, string From, string To, bool CommentRequired, bool FourEyes, bool AllowAgents);

// Version is the version of the draft, which a transition names. EnteredVersion is the one the entry entered its stage with,
// and Stale says that they differ, so that the entry is at the stage of an edit. An entry that never moved has none.
// Transitions holds those the caller may take now, NeedsSecondPerson the names of those that only the four-eyes rule keeps
// from the caller, and History the newest moves first. MayAssign is whether the caller may assign the entry.
public sealed record EntryWorkflow(
    string Type,
    Guid EntryId,
    string Locale,
    int Version,
    string Workflow,
    WorkflowStageInfo Stage,
    int? EnteredVersion,
    bool Stale,
    DateTimeOffset? EnteredAt,
    WorkflowActor? EnteredBy,
    IReadOnlyList<WorkflowTransitionInfo> Transitions,
    IReadOnlyList<string> NeedsSecondPerson,
    bool MayAssign,
    IReadOnlyList<WorkflowTaskInfo> Tasks,
    IReadOnlyList<WorkflowAssignee> Assignees,
    IReadOnlyList<WorkflowHistoryItem> History,
    WorkflowGateInfo Gate);

public sealed record WorkflowActor(PrincipalKind Kind, Guid Id, string Name);

public sealed record WorkflowTaskInfo(string Name, string Type, string Status);

// Transition is null where the plugin moved the entry itself: the draft changed, or its stage is no longer in the workflow.
public sealed record WorkflowHistoryItem(
    Guid Id,
    string? Transition,
    string From,
    string To,
    int Version,
    WorkflowActor Actor,
    Origin Origin,
    string? ClientId,
    string? Comment,
    DateTimeOffset OccurredAt)
{
    // The workflow the move was made in, by name. The type may have had another one then, whose stages From and To are.
    public string Workflow { get; init; } = "";
}

// Whether the caller may publish past a closed gate is core's to say, with publishGate of the entry's own read: it takes the
// permission to publish the entry too.
public sealed record WorkflowGateInfo(bool Open, string? Code, string? Message);
