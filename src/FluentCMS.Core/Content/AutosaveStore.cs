using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Content;

// Whose autosave it is, and of what: the unique key of cms_autosave.
internal sealed record AutosaveKey(Guid UserId, Guid SiteId, string Type, Guid EntryId, string Locale);

// The rows of cms_autosave. It knows nothing of permissions: ContentService decides. A write or a removal holds only while
// the row still has the stamp it was read with.
internal sealed class AutosaveStore(CmsDbContext context)
{
    public const int PruneBatchSize = 500;

    private DbSet<AutosaveRow> Rows => context.Set<AutosaveRow>();

    public Task<AutosaveRow?> FindAsync(AutosaveKey key, CancellationToken cancellationToken) =>
        Rows.AsNoTracking().FirstOrDefaultAsync(
            row => row.UserId == key.UserId && row.SiteId == key.SiteId && row.Type == key.Type && row.EntryId == key.EntryId && row.Locale == key.Locale,
            cancellationToken);

    public async Task AddAsync(AutosaveRow row, CancellationToken cancellationToken)
    {
        var held = HeldChanges.Take(context);
        try
        {
            context.Add(row);
            await context.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            held.Release();
        }
    }

    public async Task<bool> ReplaceAsync(AutosaveRow stored, AutosaveRow next, CancellationToken cancellationToken) =>
        await Rows.Where(row => row.Id == stored.Id && row.Stamp == stored.Stamp).ExecuteUpdateAsync(
            set => set
                .SetProperty(row => row.BaseVersion, next.BaseVersion)
                .SetProperty(row => row.Stamp, next.Stamp)
                .SetProperty(row => row.Fields, next.Fields)
                .SetProperty(row => row.UpdatedAt, next.UpdatedAt),
            cancellationToken) > 0;

    public async Task<bool> RemoveAsync(AutosaveRow stored, CancellationToken cancellationToken) =>
        await Rows.Where(row => row.Id == stored.Id && row.Stamp == stored.Stamp).ExecuteDeleteAsync(cancellationToken) > 0;

    // Those not written since the cutoff, whoever's they are, in batches. The cutoff is asked again in the delete, so that
    // one written since the batch was read stays.
    public async Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        var removed = 0;
        while (true)
        {
            var ids = await Rows.AsNoTracking().Where(row => row.UpdatedAt < before).OrderBy(row => row.UpdatedAt).Select(row => row.Id).Take(PruneBatchSize).ToListAsync(cancellationToken);
            if (ids.Count > 0)
            {
                removed += await Rows.Where(row => ids.Contains(row.Id) && row.UpdatedAt < before).ExecuteDeleteAsync(cancellationToken);
            }

            if (ids.Count < PruneBatchSize)
            {
                return removed;
            }
        }
    }
}
