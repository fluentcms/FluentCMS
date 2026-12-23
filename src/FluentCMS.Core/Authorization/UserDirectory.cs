using FluentCMS.Authorization;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.ApiKeys;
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

    public async ValueTask<IReadOnlyList<DirectoryUser>> HoldersAsync(string permission, SiteId? site, string? locale, int limit, IEnumerable<Guid>? among = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(permission);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        List<Guid>? asked = among is null ? null : [.. among.Distinct()];
        if (asked is { Count: 0 })
        {
            return [];
        }

        List<Guid> roles = [.. await evaluator.RolesHoldingAsync(permission, new AccessTarget(site, locale), cancellationToken)];
        if (roles.Count == 0)
        {
            return [];
        }

        var holders = Active().Where(user => context.Set<CmsUserRole>().Any(membership => membership.UserId == user.Id && roles.Contains(membership.RoleId)));
        if (asked is not null)
        {
            holders = holders.Where(user => asked.Contains(user.Id));
        }

        return await Listed(holders).Take(limit).ToListAsync(cancellationToken);
    }

    // One read per step of a chain of keys that made keys, which is as long as people made it.
    public async ValueTask<IReadOnlyDictionary<Guid, Guid>> KeyMakersAsync(IEnumerable<Guid> keyIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keyIds);

        List<Guid> asked = [.. keyIds.Distinct()];
        Dictionary<Guid, Guid> makers = [];
        for (var next = asked; next.Count > 0;)
        {
            var found = await context.Set<ApiKey>().AsNoTracking()
                .Where(key => next.Contains(key.Id))
                .Select(key => new { key.Id, key.CreatedBy })
                .ToListAsync(cancellationToken);
            found.ForEach(key => makers[key.Id] = key.CreatedBy);
            next = [.. found.Select(key => key.CreatedBy).Where(id => id != Guid.Empty && !makers.ContainsKey(id)).Distinct()];
        }

        return asked.Where(makers.ContainsKey).ToDictionary(id => id, First);

        Guid First(Guid id)
        {
            HashSet<Guid> seen = [id];
            for (var maker = makers[id]; ; maker = makers[maker])
            {
                if (!makers.ContainsKey(maker) || !seen.Add(maker))
                {
                    return maker;
                }
            }
        }
    }

    private IQueryable<CmsUser> Active() => context.Set<CmsUser>().AsNoTracking().Where(user => user.DeactivatedAt == null);

    private static IQueryable<DirectoryUser> Listed(IQueryable<CmsUser> users) => users
        .OrderBy(user => user.CreatedAt).ThenBy(user => user.Id)
        .Select(user => new DirectoryUser { Id = user.Id, DisplayName = user.UserName ?? "", Email = user.Email });
}
