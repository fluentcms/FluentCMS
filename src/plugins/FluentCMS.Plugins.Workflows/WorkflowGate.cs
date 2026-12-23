using FluentCMS.Publishing;

namespace FluentCMS.Plugins.Workflows;

// Lets a draft be published from the required stage of its workflow alone. It reads the state against the version core asks
// about, so a state that no handler has rewritten since a save is closed too.
internal sealed class WorkflowGate(WorkflowAttachments attachments, WorkflowStore store) : IPublishGate
{
    public async ValueTask<PublishGateResult> CheckAsync(PublishGateContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var attachment = await attachments.FindAsync(context.Type, context.Site, cancellationToken);
        if (attachment.IsBroken)
        {
            return PublishGateResult.Closed(WorkflowErrorCodes.UnknownWorkflow, WorkflowAttachments.BrokenMessage(context.Type, attachment.Name!));
        }

        return attachment.Workflow is { Required: not null } workflow
            ? Of(workflow, workflow.PositionOf(await store.FindAsync(context.EntryId, context.Locale, cancellationToken), context.Version))
            : PublishGateResult.Open;
    }

    public static PublishGateResult Of(Workflow workflow, Position position) => workflow.Allows(position)
        ? PublishGateResult.Open
        : PublishGateResult.Closed(
            WorkflowErrorCodes.ReviewNeeded,
            $"The draft is at the stage '{position.Stage.DisplayName}' of the workflow '{workflow.DisplayName}', and is published from '{workflow.Required!.DisplayName}'.",
            workflow.BypassPermission);
}
