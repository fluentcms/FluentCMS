using FluentCMS.Content;

namespace FluentCMS.Plugins.Workflows;

// The workflows of the site of the current operation, for the caller of that operation. The endpoints and the host's own code
// use the same checks. A locale that is left out is the one of the operation.
public interface IWorkflowService
{
    // The workflows that a type the caller may read uses, each with those types.
    Task<IReadOnlyList<WorkflowInfo>> ListAsync(CancellationToken cancellationToken = default);

    // Where an entry is in its workflow. The caller needs to read its draft in the locale.
    Task<EntryWorkflow> GetAsync(string type, Guid id, string? locale = null, CancellationToken cancellationToken = default);

    // Takes a transition for the version of the draft the caller acted on. The caller needs the permission of the transition
    // in the site, and the entry through the content service: its update to leave the first stage, else its read.
    Task<EntryWorkflow> TransitionAsync(string type, Guid id, string transition, WorkflowTransitionRequest request, string? locale = null, CancellationToken cancellationToken = default);
}

public sealed record WorkflowTransitionRequest(int? ExpectedVersion, string? Comment = null);

public sealed record WorkflowInfo(string Name, string DisplayName, IReadOnlyList<WorkflowStageInfo> Stages, IReadOnlyList<WorkflowTransitionInfo> Transitions, string OnEdit, IReadOnlyList<string> Types);

public sealed record WorkflowStageInfo(string Name, string DisplayName, bool RequiredForPublish);

public sealed record WorkflowTransitionInfo(string Name, string From, string To, bool CommentRequired, bool FourEyes, bool AllowAgents);

// Version is the version of the draft, which a transition names. EnteredVersion is the one the entry entered its stage with,
// and Stale says that they differ, so that the entry is at the stage of an edit. An entry that never moved has none.
// Transitions holds those the caller may take now, and History the newest moves first.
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
    IReadOnlyList<WorkflowTaskInfo> Tasks,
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
    DateTimeOffset OccurredAt);

public sealed record WorkflowGateInfo(bool Open, string? Code, string? Message, bool CanBypass);
