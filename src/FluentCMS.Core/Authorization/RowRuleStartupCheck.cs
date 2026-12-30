using FluentCMS.Core.Schema;
using Microsoft.Extensions.Hosting;

namespace FluentCMS.Core.Authorization;

// Reading the registry builds it, so that a rule that does not fit the schema stops the host, not the first request.
internal sealed class RowRuleStartupCheck : IHostedService
{
    public RowRuleStartupCheck(PerSchema<RowRuleRegistry> registries) => _ = registries.Current;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
