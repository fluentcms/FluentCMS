using FluentCMS.Authorization;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Storage;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Authorization;

// Which roles hold a permission is the evaluator's answer; this only finds the users with one of them.
internal sealed class UserDirectory(SystemDbContext context, IAuthorizationEvaluator evaluator) : IUserDirectory
{
    public async ValueTask<IReadOnlyList<DirectoryUser>> FindAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);

        List<Guid> asked = [.. ids.Distinct()];
        return asked.Count == 0 ? [] : await Listed(Active().Where(user => asked.Contains(user.Id))).ToListAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<DirectoryUser>> HoldersAsync(string permission, SiteId? site, string? locale, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(permission);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        List<Guid> roles = [.. await evaluator.RolesHoldingAsync(permission, new AccessTarget(site, locale), cancellationToken)];
        if (roles.Count == 0)
        {
            return [];
        }

        var holders = Active().Where(user => context.Set<CmsUserRole>().Any(membership => membership.UserId == user.Id && roles.Contains(membership.RoleId)));
        return await Listed(holders).Take(limit).ToListAsync(cancellationToken);
    }

    private IQueryable<CmsUser> Active() => context.Set<CmsUser>().AsNoTracking().Where(user => user.DeactivatedAt == null);

    private static IQueryable<DirectoryUser> Listed(IQueryable<CmsUser> users) => users
        .OrderBy(user => user.CreatedAt).ThenBy(user => user.Id)
        .Select(user => new DirectoryUser { Id = user.Id, DisplayName = user.UserName ?? "", Email = user.Email });
}
