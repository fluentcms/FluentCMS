using System.Linq.Expressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Identity;

// A place in the lockout's count of failures, taken before a password is checked. LockedUntil is the end of the lockout
// this place set, when it was the last one and the user's lockout is on.
internal sealed record FailurePlace(DateTimeOffset? LockedUntil)
{
    // PostgreSQL keeps microseconds of what it stores, so the end read back is this place's own within one of them.
    public static readonly TimeSpan Precision = TimeSpan.FromMicroseconds(1);

    public bool Locked(DateTimeOffset? lockoutEnd) =>
        LockedUntil is { } locked && lockoutEnd is { } end && (end - locked).Duration() < Precision;
}

// What a take gives: a place, or none, either because the user is locked out or because the row kept changing under every
// try of the take, though the user is not locked out; then the password is refused unchecked, and not as a lockout.
internal readonly record struct FailurePlaceTake(FailurePlace? Place, bool LockedOut)
{
    public static readonly FailurePlaceTake Locked = new(null, LockedOut: true);

    public static readonly FailurePlaceTake NotTaken = new(null, LockedOut: false);

    public static FailurePlaceTake Taken(DateTimeOffset? lockedUntil) => new(new FailurePlace(lockedUntil), LockedOut: false);
}

// Taken and given back by the managers of both pools (decision record 0012).
internal interface IFailurePlaces<TUser>
    where TUser : class
{
    Task<FailurePlaceTake> TakeFailurePlaceAsync(TUser user);

    Task GiveBackFailurePlaceAsync(TUser user, FailurePlace place, bool reset);
}

// The count of failures in conditional updates of the user's row, so that requests sent at once each take a place, and none
// once the place that reached the limit has locked the user out: a burst of wrong passwords checks no more than the limit.
// Each update gives the row a new concurrency stamp, as a save of the count does, and the caller's user is read again.
internal static class FailurePlaces
{
    // How often a take is tried again when the row changed between its two updates, as when a right password started the
    // count again meanwhile.
    private const int Attempts = 3;

    private static readonly long TicksPerMicrosecond = FailurePlace.Precision.Ticks;

    // Locked when the user is locked out, by another request or by a lockout that is still running, or no longer exists.
    public static async Task<FailurePlaceTake> TakeAsync<TUser>(DbContext context, TUser user, LockoutOptions lockout, TimeProvider time, ILogger logger, CancellationToken cancellationToken)
        where TUser : IdentityUser<Guid>
    {
        var limit = lockout.MaxFailedAccessAttempts;

        // A member's lockout is always on, so its row has no column for it.
        var alwaysOn = context.Model.FindEntityType(typeof(TUser))?.FindProperty(nameof(IdentityUser<Guid>.LockoutEnabled)) is null;

        // The last place of a user whose lockout is off starts the count again and sets no end, as Identity locks no such user.
        DateTimeOffset? end = null;
        Expression<Func<TUser, DateTimeOffset?>> lockoutEnd = alwaysOn
            ? row => end
            : row => row.LockoutEnabled ? end : row.LockoutEnd;
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var now = UpToWholeMicroseconds(time.GetUtcNow());
            var row = context.Set<TUser>().Where(row => row.Id == user.Id);
            var free = alwaysOn
                ? row.Where(row => row.LockoutEnd == null || row.LockoutEnd < now)
                : row.Where(row => !row.LockoutEnabled || row.LockoutEnd == null || row.LockoutEnd < now);

            if (await free.Where(row => row.AccessFailedCount < limit - 1).ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(row => row.AccessFailedCount, row => row.AccessFailedCount + 1)
                        .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString()),
                    cancellationToken) == 1)
            {
                await RefreshAsync(context, user, logger, cancellationToken);
                return FailurePlaceTake.Taken(null);
            }

            end = time.GetUtcNow() + lockout.DefaultLockoutTimeSpan;
            if (await free.Where(row => row.AccessFailedCount >= limit - 1).ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(row => row.AccessFailedCount, 0)
                        .SetProperty(row => row.LockoutEnd, lockoutEnd)
                        .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString()),
                    cancellationToken) == 1)
            {
                await RefreshAsync(context, user, logger, cancellationToken);
                return FailurePlaceTake.Taken(alwaysOn || user.LockoutEnabled ? end : null);
            }

            if (!await RefreshAsync(context, user, logger, cancellationToken) || (user.LockoutEnabled && user.LockoutEnd >= time.GetUtcNow()))
            {
                return FailurePlaceTake.Locked;
            }
        }

        return FailurePlaceTake.NotTaken;
    }

    // A right password gives its place back. With reset, as at a sign-in that needs no second factor, the count starts
    // again; without, only the place is undone. A lockout this place set is lifted, one another request set stays.
    public static async Task GiveBackAsync<TUser>(DbContext context, TUser user, FailurePlace place, bool reset, LockoutOptions lockout, ILogger logger, CancellationToken cancellationToken)
        where TUser : IdentityUser<Guid>
    {
        var row = context.Set<TUser>().Where(row => row.Id == user.Id);
        if (place.LockedUntil is { } locked)
        {
            DateTimeOffset? after = locked - FailurePlace.Precision;
            DateTimeOffset? before = locked + FailurePlace.Precision;
            var count = reset ? 0 : lockout.MaxFailedAccessAttempts - 1;
            if (await row.Where(row => row.LockoutEnd > after && row.LockoutEnd < before).ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(row => row.LockoutEnd, (DateTimeOffset?)null)
                        .SetProperty(row => row.AccessFailedCount, count)
                        .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString()),
                    cancellationToken) == 0 && reset)
            {
                await row.ExecuteUpdateAsync(StartAgain, cancellationToken);
            }
        }
        else if (reset)
        {
            await row.ExecuteUpdateAsync(StartAgain, cancellationToken);
        }
        else
        {
            await row.Where(row => row.AccessFailedCount > 0).ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(row => row.AccessFailedCount, row => row.AccessFailedCount - 1)
                    .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString()),
                cancellationToken);
        }

        await RefreshAsync(context, user, logger, cancellationToken);

        static void StartAgain(UpdateSettersBuilder<TUser> setters) => setters
            .SetProperty(row => row.AccessFailedCount, 0)
            .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString());
    }

    // PostgreSQL keeps microseconds, of the end it stores as of the time it is given. Rounded up, the time is after an end it
    // holds exactly when the time unrounded is, so the row is free when ClockedLockout finds the user free on what is read
    // back.
    private static DateTimeOffset UpToWholeMicroseconds(DateTimeOffset value) =>
        new(value.UtcTicks + ((TicksPerMicrosecond - (value.UtcTicks % TicksPerMicrosecond)) % TicksPerMicrosecond), TimeSpan.Zero);

    // The caller's user with what is stored, tracked again if a failed save left it detached; false when it is gone. Another
    // instance of the user that the context tracks then is detached, with any change of it unsaved, so that the caller's
    // own can be saved later; a change dropped that way is logged (event 9027).
    internal static async Task<bool> RefreshAsync<TUser>(DbContext context, TUser user, ILogger logger, CancellationToken cancellationToken)
        where TUser : IdentityUser<Guid>
    {
        var entry = context.Entry(user);
        if (entry.State == EntityState.Detached)
        {
            if (context.ChangeTracker.Entries<TUser>().FirstOrDefault(tracked => tracked.Entity.Id == user.Id) is { } tracked)
            {
                if (tracked.State != EntityState.Unchanged)
                {
                    AccountLog.UnsavedCopyDropped(logger, user.Id, tracked.State.ToString());
                }

                tracked.State = EntityState.Detached;
            }

            entry = context.Attach(user);
        }

        await entry.ReloadAsync(cancellationToken);
        return entry.State != EntityState.Detached;
    }
}

// The password check of a sign-in in both pools, in place of Identity's, which checks first and counts after: a place is
// taken, then the password is checked, and a right one gives its place back. A user locked out by then is refused with the
// password unchecked, though hashed, so that the answer takes as long as for a wrong one.
internal static class CountedPasswordCheck
{
    public static async Task<SignInResult> CheckAsync<TUser>(UserManager<TUser> users, TUser user, string password, Func<Task<bool>> resetsCount)
        where TUser : class
    {
        var places = (IFailurePlaces<TUser>)users;
        var take = await places.TakeFailurePlaceAsync(user);
        if (take.Place is not { } place)
        {
            _ = users.PasswordHasher.HashPassword(user, password);
            return take.LockedOut ? SignInResult.LockedOut : SignInResult.Failed;
        }

        if (!await users.CheckPasswordAsync(user, password))
        {
            return await users.IsLockedOutAsync(user) ? SignInResult.LockedOut : SignInResult.Failed;
        }

        await places.GiveBackFailurePlaceAsync(user, place, await resetsCount());
        return SignInResult.Success;
    }
}
