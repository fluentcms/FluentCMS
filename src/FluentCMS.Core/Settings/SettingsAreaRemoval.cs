using System.Linq.Expressions;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace FluentCMS.Core.Settings;

// Removes the stored rows of a settings area that no class of the host registers (#3587), such as one a removed plugin left,
// so that settings reprotect can end without them. Rows are matched by their exact key, never by the collation's equality,
// and an area a class registers is refused even when it differs from the name by case or surrounding white space.
internal sealed class SettingsAreaRemoval(SystemDbContext context, SettingsRegistry registry, IDataProvider provider)
{
    // The registered area the name collides with, if any; stricter than the equality of any collation.
    public string? Registered(string area) =>
        registry.Descriptors.FirstOrDefault(descriptor => string.Equals(descriptor.Area.Trim(), area.Trim(), StringComparison.OrdinalIgnoreCase))?.Area;

    // The scope of each stored row of the area: a site, or null for the instance defaults.
    public async Task<IReadOnlyList<Guid?>> ListAsync(string area, CancellationToken cancellationToken)
    {
        Guard(area);
        return await context.Set<SettingRow>().AsNoTracking()
            .Where(Exactly(area))
            .Select(row => row.SiteId)
            .ToListAsync(cancellationToken);
    }

    // Removes the rows in one statement and keeps the removal only when it removed as many as were listed; otherwise it rolls
    // back, since a row arrived or went in between. Answers the number of rows the statement matched.
    public async Task<int> RemoveAsync(string area, int listed, CancellationToken cancellationToken)
    {
        Guard(area);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var removed = await context.Set<SettingRow>().Where(Exactly(area)).ExecuteDeleteAsync(cancellationToken);
        if (removed != listed)
        {
            await transaction.RollbackAsync(cancellationToken);
            return removed;
        }

        await transaction.CommitAsync(cancellationToken);
        return removed;
    }

    private void Guard(string area)
    {
        if (!SettingsRegistry.IsArea(area) || Registered(area) is not null)
        {
            throw new InvalidOperationException($"'{area}' is not a settings area that can be removed.");
        }
    }

    private Expression<Func<SettingRow, bool>> Exactly(string area)
    {
        Expression<Func<string, bool>> condition = provider is IExactTextEquality exact ? exact.EqualsExactly(area) : text => text == area;
        var row = Expression.Parameter(typeof(SettingRow), "row");
        var body = ReplacingExpressionVisitor.Replace(condition.Parameters[0], Expression.Property(row, nameof(SettingRow.Key)), condition.Body);
        return Expression.Lambda<Func<SettingRow, bool>>(body, row);
    }
}
