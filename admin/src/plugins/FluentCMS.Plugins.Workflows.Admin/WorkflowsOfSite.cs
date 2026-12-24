using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Plugins.Workflows.Admin.Api;

namespace FluentCMS.Plugins.Workflows.Admin;

// The workflows a type of the site uses, read once per site and user: the panel, the queue, the notifications and the widget
// name stages and steps from them.
internal sealed class WorkflowsOfSite(IManagementApi api, IAdminContext context)
{
    private ((Guid? Site, Guid? User) Of, Task<WorkflowList> Read)? held;

    public async Task<IReadOnlyList<WorkflowInfo>> GetAsync(CancellationToken cancellationToken) => (await ReadAsync(cancellationToken)).Items;

    // One read for all who ask at once, so it is not the caller's to cancel. A read that failed is not kept.
    public Task<WorkflowList> ReadAsync(CancellationToken cancellationToken)
    {
        var of = (context.Site?.Id, context.User?.Id);
        if (held is not { } kept || kept.Of != of || kept.Read.IsFaulted || kept.Read.IsCanceled)
        {
            held = kept = (of, api.GetWorkflowsAsync(CancellationToken.None));
        }

        return kept.Read.WaitAsync(cancellationToken);
    }

    // After a change of the settings, when an entry names a workflow the read does not have, and before a screen that opens
    // seldom shows them, since somebody else may have changed the settings.
    public void Forget() => held = null;

    // Whether a role of the caller holds a step of any of them, without which the queue is always empty.
    public bool HasStep(IReadOnlyList<WorkflowInfo> workflows) =>
        workflows.Any(workflow => workflow.Transitions.Any(step => context.Access.Allows(WorkflowTexts.Permission(workflow.Name, step.Name))));
}
