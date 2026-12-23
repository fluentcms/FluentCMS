using FluentCMS.Core.Plugins;
using FluentCMS.Publishing;

namespace FluentCMS.Core.Content.Hooks;

// Asks the publish gates of the host and its plugins. They are resolved when first asked and not with the content service,
// since a gate may take the content service itself. A gate of a plugin disabled in the site is not asked, and one asked runs
// under the time limit of a hook, since it too holds the transaction of the write.
internal sealed class PublishGates(IServiceProvider services, HookPipeline hooks)
{
    private List<IPublishGate>? _gates;

    // The answers of the closed gates, in the order of registration.
    public async ValueTask<List<PublishGateResult>> ClosedAsync(PublishGateContext context, CancellationToken cancellationToken)
    {
        var gates = _gates ??= [.. services.GetService(typeof(IEnumerable<IPublishGate>)) as IEnumerable<IPublishGate> ?? []];
        if (gates.Count > 0 && services.GetService(typeof(PluginState)) is PluginState plugins)
        {
            gates = await plugins.EnabledAsync(gates, gate => gate.GetType(), context.Site.Value, cancellationToken);
        }

        List<PublishGateResult> closed = [];
        foreach (var gate in gates)
        {
            var result = await hooks.AskAsync(gate, context, cancellationToken);
            if (!result.IsOpen)
            {
                closed.Add(result);
            }
        }

        return closed;
    }
}
