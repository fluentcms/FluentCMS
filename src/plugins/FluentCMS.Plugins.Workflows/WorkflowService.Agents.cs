using FluentCMS.Content;
using FluentCMS.Publishing;

namespace FluentCMS.Plugins.Workflows;

// Row 9.19: the draft of an agent waits in the stage the workflow names for it.
internal sealed partial class WorkflowService
{
    // Moves the draft into the AgentDraftStage when it is an agent's, in the name of whoever its newest version was saved for
    // and with the origin and the client of that version, since the operation of a handler has neither. saved says that an
    // agent saved the version itself; else it is the draft of a locale that a save of another one moved on. False leaves the
    // state to the rewrite of any edit: the workflow names no stage, the draft is not an agent's or is gone, or it is at the
    // stage already.
    private async Task<bool> EnterAgentStageAsync(WorkflowSubject subject, int version, bool saved, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            var operation = Current();
            if ((await attachments.FindAsync(subject.Type, operation.Site, cancellationToken)).Workflow is not { AgentDraftStage: { } stage } workflow)
            {
                return false;
            }

            var stored = await store.FindAsync(subject.Id, subject.Locale, cancellationToken);
            var state = stored?.Workflow == workflow.Name ? stored : null;
            if (state?.Version >= version && (!saved || await store.HasBeenMovedAsync(state, stage, version, cancellationToken)))
            {
                return true;
            }

            var asked = subject.Locale.Length == 0 ? null : subject.Locale;
            var from = state is null ? workflow.First : workflow.PositionOf(state, state.Version) is { Lost: false } was ? was.Stage : LostStage(state);
            try
            {
                var versions = await content.GetVersionsAsync(subject.Type, subject.Id, new LocaleOptions { Locale = asked }, cancellationToken: cancellationToken);
                if (!IsOfAgents(versions, saved ? version : null, from == stage ? state?.Version : null)
                    || (!saved && from != stage && await IsGivenAsync(operation, subject, workflow, stage, state, cancellationToken)))
                {
                    return false;
                }

                // A save ends the review the entry was in, so one that was at the stage already is sent there again. A save of
                // another locale leaves it with its assignees, who are told nothing new.
                var draft = versions[0];
                var keeps = !saved && from == stage && (await people.AssigneesAsync(new StagedEntry(subject, workflow, stage), operation.Site, cancellationToken)).Count > 0;
                from = from == stage ? workflow.PositionOf(state, draft.Number).Stage : from;
                if (from == stage)
                {
                    return false;
                }

                var (save, by) = SaveOf(operation, draft);
                var move = new WorkflowMoveRequest(subject, workflow, from, stage, draft.Number, Transition: null, save, by, Comment: null)
                {
                    KeepsAssignees = keeps,
                    Notices = keeps ? [] : await people.OfAgentDraftAsync(by, new StagedEntry(subject, workflow, stage), operation.Site, cancellationToken),
                };
                if (await store.TryMoveAsync(stored, move, async token => RequireVersion(await ReadAsync(operation, subject.Type, subject.Id, asked, token), draft.Number), cancellationToken))
                {
                    await RaiseAsync(move);
                    return true;
                }
            }
            catch (Exception exception) when (exception is EntryNotFoundException or ValidationException)
            {
                return false;
            }
            catch (PluginException exception) when (exception.Code == WorkflowErrorCodes.DraftMoved)
            {
                // Its versions tell again whose draft it is now.
            }
        }

        throw new PluginException(WorkflowErrorCodes.StateBusy, $"The state of {subject.Type} {subject.Id} kept changing while the draft of an agent was moved.");
    }

    // Whether the version is at the stage of agents, and nobody has taken a transition since the plugin moved it there.
    private async Task<bool> WasSentToAgentStageAsync(Workflow workflow, WorkflowState state, int version, CancellationToken cancellationToken) =>
        state.Version == version && workflow.AgentDraftStage is { } stage && stage != workflow.OnEdit && stage.IsNamed(state.Stage)
        && await store.MovesAtAsync(state.DocumentId, state.Locale, workflow.Name, version, cancellationToken) is { Count: > 0 } moves
        && moves.TrueForAll(move => move.Transition is null);

    // Whether a person has the draft of an agent now, though every version of it is the agent's: it was taken out of the stage
    // of agents, or is assigned to somebody.
    private async Task<bool> IsGivenAsync(OperationContext operation, WorkflowSubject subject, Workflow workflow, Stage stage, WorkflowState? state, CancellationToken cancellationToken)
    {
        if (await store.LastOutOfAsync(subject, workflow, stage, cancellationToken) is { } taken && taken.Origin != Origin.Mcp)
        {
            return true;
        }

        return state is not null && workflow.PositionOf(state, state.Version) is var at && workflow.IsAt(state, at)
            && (await people.AssigneesAsync(new StagedEntry(subject, workflow, at.Stage), operation.Site, cancellationToken)).Count > 0;
    }

    // Whether agents alone made every version since one that was theirs: the one an agent is known to have saved, one that was
    // at the stage of agents, or the first of the locale. An agent's save of a shared field gives every other locale a version
    // of the agent's too, over the draft of a person as well, so the origin of the newest versions alone does not tell.
    private static bool IsOfAgents(IReadOnlyList<VersionInfo> versions, int? saved, int? atStage)
    {
        for (var at = 0; at < versions.Count; at++)
        {
            var (number, origin) = (versions[at].Number, versions[at].Origin);
            if (origin != Origin.Mcp || number != versions[0].Number - at)
            {
                return false;
            }

            if (number == 1 || number == saved || number - 1 == atStage)
            {
                return true;
            }
        }

        return false;
    }
}
