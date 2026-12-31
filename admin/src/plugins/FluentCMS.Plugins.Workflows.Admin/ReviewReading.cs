using FluentCMS.Plugins.Workflows.Admin.Api;

namespace FluentCMS.Plugins.Workflows.Admin;

// What the first line of the review panel says (W29).
internal enum ReviewLine
{
    NotSent,
    StartsAgain,
    SentBack,
    Approved,
    AgentDraft,
    Yours,
    Anyones,
    Others,
    SecondPerson,
}

// What the panel derives from the read of an entry, its workflow and the caller, since no read says it directly
// (admin/design/README.md, "Rules of the panel for the build").
internal sealed class ReviewReading
{
    // As many moves as the read holds at most.
    public const int HistoryLimit = 100;

    public ReviewReading(EntryWorkflow entry, WorkflowInfo workflow, Guid? me)
    {
        (Entry, Workflow) = (entry, workflow);
        Newest = entry.History.Count > 0 ? entry.History[0] : null;
        Others = [.. entry.Assignees.Where(user => user.Id != me)];
        IsMine = Others.Count < entry.Assignees.Count;
        IsAgentDraft = Newest is { Transition: null, IsOfAgent: true } && Newest.To != workflow.OnEdit;
        SecondPersonStep = workflow.Transitions.FirstOrDefault(step => entry.NeedsSecondPerson.Contains(step.Name));
        HasExit = workflow.Transitions.Any(step => step.From == entry.Stage.Name);
        IsAtStart = entry.Stage.Name == workflow.OnEdit || (workflow.Stages.Count > 0 && workflow.Stages[0].Name == entry.Stage.Name);
        MayAssign = HasExit && entry.MayAssign;
        Line = LineOf();
    }

    public EntryWorkflow Entry { get; }

    public WorkflowInfo Workflow { get; }

    public WorkflowHistoryItem? Newest { get; }

    public IReadOnlyList<WorkflowAssignee> Others { get; }

    public bool IsMine { get; }

    public bool IsAgentDraft { get; }

    public WorkflowTransitionInfo? SecondPersonStep { get; }

    public bool HasExit { get; }

    public bool IsAtStart { get; }

    public bool MayAssign { get; }

    public ReviewLine Line { get; }

    // Nobody is assigned at a stage somebody has to take the entry out of.
    public bool IsOpen => Entry.Assignees.Count == 0 && (Line is ReviewLine.AgentDraft or ReviewLine.Anyones or ReviewLine.SecondPerson);

    public bool MayDecide => Entry.Transitions.Count > 0 && SecondPersonStep is null;

    public bool ShowsAssignees => Entry.Assignees.Count > 0 || MayAssign || (HasExit && !IsAtStart);

    // The first step on is the main one; a step back alone is not.
    public WorkflowTransitionInfo? MainStep => Entry.Transitions.FirstOrDefault(step => WorkflowTexts.IsForward(Workflow.Stages, step.From, step.To));

    // The version that was at a stage a publish needs before the save that started the review again.
    public int? ApprovedBefore => Line == ReviewLine.StartsAgain && Newest is { Transition: null } saved
        && Workflow.Stages.Any(stage => stage.Name == saved.From && stage.RequiredForPublish) && Entry.History.Count > 1 ? Entry.History[1].Version : null;

    // The draft was saved and no move tells of it yet.
    public bool IsSavedSince => Line == ReviewLine.StartsAgain && Newest is not { Transition: null };

    // The stage the entry was at is no longer in the workflow, so the system moved it and nobody saved it.
    public static bool IsStageGone(WorkflowHistoryItem move, WorkflowInfo workflow) =>
        IsBySystem(move) && !IsFormer(move, workflow) && workflow.Stages.All(stage => stage.Name != move.From);

    // Made while the type used another workflow, whose stages are known by their names in the code alone.
    public static bool IsFormer(WorkflowHistoryItem move, WorkflowInfo workflow) => move.Workflow is { } made && made != workflow.Name;

    public static bool IsBySystem(WorkflowHistoryItem move) => move is { Transition: null, Actor.IsSystem: true };

    private bool IsSentBack => Newest is { Transition: not null } move && !WorkflowTexts.IsForward(Workflow.Stages, move.From, move.To)
        && move.From != move.To && move.To == Entry.Stage.Name && IsAtStart;

    private ReviewLine LineOf()
    {
        // What the history holds is then of a workflow the type had before.
        if (Entry.EnteredVersion is null)
        {
            return ReviewLine.NotSent;
        }

        if (Entry.Stale || (Newest is { Transition: null } && !IsAgentDraft))
        {
            return ReviewLine.StartsAgain;
        }

        if (IsSentBack)
        {
            return ReviewLine.SentBack;
        }

        if (Entry.Stage.RequiredForPublish)
        {
            return ReviewLine.Approved;
        }

        if (IsAgentDraft && Entry.Assignees.Count == 0)
        {
            return ReviewLine.AgentDraft;
        }

        return IsMine && MayDecide ? ReviewLine.Yours
            : Others.Count > 0 ? ReviewLine.Others
            : SecondPersonStep is not null ? ReviewLine.SecondPerson
            : ReviewLine.Anyones;
    }
}
