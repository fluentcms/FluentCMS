using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Authorization;

// Names, at each start, the roles that hold a locale limit on a grant outside content (#3997); nothing is changed.
internal sealed class LocaleLimitStartupCheck(IServiceScopeFactory scopes, ILogger<LocaleLimitStartupCheck> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var roles = await scope.ServiceProvider.GetRequiredService<RoleService>().LocaleLimitsOutsideContentAsync(cancellationToken);
        if (roles.Count > 0)
        {
            AuthorizationLog.LocaleLimitsOutsideContent(logger, string.Join(", ", roles));
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
