using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Sites;

internal sealed class SiteDirectory(SystemDbContext context) : ISiteDirectory
{
    public async Task<IReadOnlyList<SiteId>> ListAsync(CancellationToken cancellationToken = default)
    {
        var ids = await context.Set<Site>().OrderByDescending(site => site.IsDefault).ThenBy(site => site.Slug).Select(site => site.Id).ToListAsync(cancellationToken);
        return [.. ids.Select(id => new SiteId(id))];
    }
}
