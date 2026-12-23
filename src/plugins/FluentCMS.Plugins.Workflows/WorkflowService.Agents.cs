using FluentCMS.Content;
using FluentCMS.Events;

namespace FluentCMS.Plugins.Workflows;

// Row 9.19: the draft of an agent waits in the stage the workflow names for it.
internal sealed partial class WorkflowService
{
    // Moves the version an agent saved into the AgentDraftStage, as the agent's user and with the origin and the client of the
    // save, since the operation of a handler has neither. True once the state is of that version or a later one, which is also
    // what a second delivery finds, so a stage that somebody has moved it to since stays. False where the workflow names no
    // stage, and where the draft is another one by now or gone, which leaves the state to the handler of any edit.
    private async Task<bool> EnterAgentStageAsync(EntryDraftSavedEvent saved, CancellationToken cancellationToken)
    {
        var operation = Current() with { Origin = saved.Source.Origin, ClientId = saved.Source.ClientId };
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            if ((await attachments.FindAsync(saved.Type, operation.Site, cancellationToken)).Workflow is not { AgentDraftStage: { } stage } workflow)
            {
                return false;
            }

            var stored = await store.FindAsync(saved.EntryId, saved.Locale, cancellationToken);
            var state = stored?.Workflow == workflow.Name ? stored : null;
            if (state?.Version >= saved.Version)
            {
                return true;
            }

            // A save ends the review the entry was in, so one that was at the stage already is sent there again.
            var from = state is null ? workflow.First : workflow.PositionOf(state, state.Version) is { Lost: false } was ? was.Stage : LostStage(state);
            if (from == stage)
            {
                from = workflow.PositionOf(state, saved.Version).Stage;
            }

            if (from == stage)
            {
                return false;
            }

            var subject = new WorkflowSubject(saved.Type, saved.EntryId, saved.Locale, attachments.SiteOf(saved.Type, operation.Site));
            var move = new WorkflowMoveRequest(subject, workflow, from, stage, saved.Version, Transition: null, operation, operation.AuditPrincipal, Comment: null);
            try
            {
                if (await store.TryMoveAsync(stored, move, async token => RequireVersion(await ReadAsync(operation, saved.Type, saved.EntryId, saved.Locale.Length == 0 ? null : saved.Locale, token), saved.Version), cancellationToken))
                {
                    await RaiseAsync(move);
                    return true;
                }
            }
            catch (Exception exception) when (exception is EntryNotFoundException or ValidationException or PluginException { Code: WorkflowErrorCodes.DraftMoved })
            {
                return false;
            }
        }

        throw new PluginException(WorkflowErrorCodes.StateBusy, $"The state of {saved.Type} {saved.EntryId} kept changing while the draft of an agent was moved.");
    }
}
