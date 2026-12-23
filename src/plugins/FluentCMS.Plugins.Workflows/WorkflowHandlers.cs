using FluentCMS.Authorization;
using FluentCMS.Events;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Plugins.Workflows;

// A save, a discard and a restore of a version each move the draft on.
internal sealed class EditedEntryWorkflow<TEvent>(WorkflowService workflows) : IOutboxEventHandler<TEvent>
    where TEvent : EntryEvent
{
    public async ValueTask HandleAsync(TEvent message, EventDelivery delivery, CancellationToken cancellationToken) =>
        await workflows.RewriteStaleAsync(message, cancellationToken);
}

// The user is no admin user any more. One reactivated before this ran keeps the rows, and the choice of email stays in any
// case, for whoever is reactivated later.
internal sealed class DeactivatedUserWorkflows(WorkflowStore store, IUserDirectory users) : IOutboxEventHandler<UserDeactivatedEvent>
{
    public async ValueTask HandleAsync(UserDeactivatedEvent message, EventDelivery delivery, CancellationToken cancellationToken)
    {
        if ((await users.FindAsync([message.UserId], cancellationToken)).Count == 0)
        {
            await store.RemoveUserAsync(message.UserId, cancellationToken);
        }
    }
}

internal sealed class PurgedEntryWorkflow(WorkflowStore store) : IOutboxEventHandler<EntryPurgedEvent>
{
    public async ValueTask HandleAsync(EntryPurgedEvent message, EventDelivery delivery, CancellationToken cancellationToken) =>
        await store.RemoveEntryAsync(message.EntryId, cancellationToken);
}

internal sealed class DeletedSiteWorkflows(WorkflowStore store, ILogger<DeletedSiteWorkflows> logger) : IOutboxEventHandler<SiteDeletedEvent>
{
    public async ValueTask HandleAsync(SiteDeletedEvent message, EventDelivery delivery, CancellationToken cancellationToken)
    {
        var removed = await store.RemoveSiteAsync(message.SiteId, cancellationToken);
        if (removed > 0)
        {
            WorkflowLog.SiteRemoved(logger, removed, message.SiteId);
        }
    }
}

internal sealed class ChangedWorkflowSettings(DetachedWorkflows detached) : IOutboxEventHandler<SettingsChangedEvent>
{
    public async ValueTask HandleAsync(SettingsChangedEvent message, EventDelivery delivery, CancellationToken cancellationToken)
    {
        if (message.Area == WorkflowsPlugin.Name)
        {
            await detached.RemoveAsync(message.Source.OccurredAt, cancellationToken);
        }
    }
}
