using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Sites;
using FluentCMS.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FluentCMS.Core.Storage;

// PluginDbContext<T>.HoldSiteAsync: the shared lock of the site's row that a content write adding an entry takes, on the
// plugin's own connection in its own transaction, which the deletion of the site waits for or is waited for by (#3586).
// The wait gives up after the lock timeout of a content write with FCMS2411, as that write's own does.
// PluginDbContext<T>.BeginWriteAsync: where the database has one writer, the transaction waits for it at its beginning, so
// that wait is bounded as a content write's (#4018). Elsewhere the hold bounds its own wait, and the plugin's other waits
// keep the command timeout they had.
internal sealed class PluginSiteHold(IDataProvider provider, TimeSpan lockTimeout) : IPluginSiteHold
{
    public async Task<IDbContextTransaction> BeginAsync(DbContext context, CancellationToken cancellationToken)
    {
        if (!provider.HasOneWriter)
        {
            return await context.Database.BeginTransactionAsync(cancellationToken);
        }

        try
        {
            return await provider.BeginWriteAsync(context, lockTimeout, cancellationToken);
        }
        catch (Exception exception) when (provider.IsLockTimeout(exception))
        {
            throw new EntryBusyException(lockTimeout, exception);
        }
    }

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
