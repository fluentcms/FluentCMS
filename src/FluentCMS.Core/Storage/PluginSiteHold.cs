using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Sites;
using FluentCMS.Plugins;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Storage;

// PluginDbContext<T>.HoldSiteAsync: the shared lock of the site's row that a content write adding an entry takes, on the
// plugin's own connection in its own transaction, which the deletion of the site waits for or is waited for by (#3586).
// The wait gives up after the lock timeout of a content write with FCMS2411, as that write's own does.
internal sealed class PluginSiteHold(IDataProvider provider, TimeSpan lockTimeout) : IPluginSiteHold
{
    public async Task HoldAsync(DbContext context, Guid site, CancellationToken cancellationToken)
    {
        bool held;
        try
        {
            held = await provider.HoldSiteAsync(context, site, lockTimeout, cancellationToken);
        }
        catch (Exception exception) when (provider.IsLockTimeout(exception))
        {
            throw new EntryBusyException(lockTimeout, exception);
        }

        if (!held)
        {
            throw new ValidationException([new ValidationError("site", SiteErrorCodes.SiteNotFound, $"There is no site {site}.")]);
        }
    }
}
