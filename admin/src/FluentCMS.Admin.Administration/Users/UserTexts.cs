namespace FluentCMS.Admin.Administration.Users;

// How the list and the detail name a user's state.
internal static class UserTexts
{
    // A lockout in the past has ended, and the server keeps its time.
    public static DateTimeOffset? LockedOut(UserRecord user, DateTimeOffset now) => user.LockoutEnd is { } end && end > now ? end : null;
}
