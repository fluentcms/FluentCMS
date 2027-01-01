using FluentCMS.Core.Plugins;
using FluentCMS.Publishing;
using FluentCMS.Sites;

namespace FluentCMS.Core.Content.Hooks;

internal sealed record ClosedGate(Type Gate, PublishGateResult Result);

// Asks the publish gates of the host and its plugins. They are resolved when first asked and not with the content service,
// since a gate may take the content service itself. A gate of a plugin disabled in the site is not asked, and one asked runs
// under the time limit of a hook, since it too holds the transaction of the write.
internal sealed class PublishGates(IServiceProvider services, HookPipeline hooks)
{
    private List<IPublishGate>? _gates;

    public async ValueTask<bool> AnyAsync(SiteId site, CancellationToken cancellationToken) =>
        (await EnabledAsync(site, cancellationToken)).Count > 0;

    // The answers of the closed gates, in the order of registration.
    public async ValueTask<List<ClosedGate>> ClosedAsync(PublishGateContext context, CancellationToken cancellationToken)
    {
        List<ClosedGate> closed = [];
        foreach (var gate in await EnabledAsync(context.Site, cancellationToken))
        {
            var result = await hooks.AskAsync(gate, context, cancellationToken);
            if (!result.IsOpen)
            {
                closed.Add(new ClosedGate(gate.GetType(), result));
            }
        }

        return closed;
    }

    private async ValueTask<List<IPublishGate>> EnabledAsync(SiteId site, CancellationToken cancellationToken)
    {
        var gates = _gates ??= [.. services.GetService(typeof(IEnumerable<IPublishGate>)) as IEnumerable<IPublishGate> ?? []];
        return gates.Count > 0 && services.GetService(typeof(PluginState)) is PluginState plugins
            ? await plugins.EnabledAsync(gates, gate => gate.GetType(), site.Value, cancellationToken)
            : gates;
    }
}
