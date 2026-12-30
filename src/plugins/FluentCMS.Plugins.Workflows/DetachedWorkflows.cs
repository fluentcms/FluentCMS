using FluentCMS.Content;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Plugins.Workflows;

// A type that no longer uses a workflow in a site loses the states of its entries there and keeps their history, so that
// with the workflow put back every entry starts at the first stage. It runs when the settings change, and as the host starts,
// since what a type uses may be in the code. Nothing depends on it: a state is of one version of a draft, whatever it says.
// A type that is not in the model keeps its states: it is retired and may be restored, or this instance has not heard of it
// yet. Rows of a type that is gone from the code stay for the same reason.
internal sealed class DetachedWorkflows(WorkflowStore store, WorkflowAttachments attachments, SchemaModel schema, ILogger<DetachedWorkflows> logger)
{
    // A state entered since the change was made is of the workflow the type uses now.
    public async Task RemoveAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        foreach (var (site, type, workflow) in await store.AttachedAsync(cancellationToken))
        {
            if (schema.FindContentType(type) is null)
            {
                continue;
            }

            string? current;
            try
            {
                current = (await attachments.FindAsync(type, new SiteId(site ?? Guid.Empty), cancellationToken)).Name;
            }
            catch (ValidationException)
            {
                // The site is gone, and the handler of its deletion removes its rows.
                continue;
            }

            if (current == workflow)
            {
                continue;
            }

            var removed = await store.RemoveAttachedAsync(site, type, workflow, before, cancellationToken);
            if (removed > 0)
            {
                WorkflowLog.Detached(logger, removed, type, workflow, site);
            }
        }
    }
}
