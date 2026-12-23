using FluentCMS.Sites;

namespace FluentCMS.Authorization;

/// <summary>
/// Reads who the admin users are, for a plugin that addresses one, such as to check whom an entry may be assigned to or
/// whom a notification goes to. It answers for active admin users only: a deactivated user is left out, and so is every
/// member, API key and service account. For an API key it only says which principal made it. It changes nothing.
/// </summary>
/// <remarks>
/// It checks no permission of its own and needs no current operation, so a name and an email address are given to whoever
/// asks. Code that shows a user to its caller, such as a plugin's endpoint, decides first that the caller may see one.
/// </remarks>
public interface IUserDirectory
{
    /// <summary>Finds the active admin users with the ids given.</summary>
    /// <param name="ids">The ids of the users. One that is repeated counts once.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>
    /// The users found, the oldest first. An id of no active admin user, such as one of a deactivated user, a member or an
    /// API key, has no user here.
    /// </returns>
    ValueTask<IReadOnlyList<DirectoryUser>> FindAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists active admin users whose roles hold a permission in a site and locale, as every check of core reads the roles:
    /// a wildcard counts, such as the <c>*</c> of Super Admin, and a role of another site does not. A holder may still be
    /// refused for one entry: a grant with a row rule counts here, whatever the entries its rule lets through. A grant
    /// limited to resources, such as media folders, does not count.
    /// </summary>
    /// <param name="permission">The name of the permission, such as <c>content.article.publish</c>.</param>
    /// <param name="site">The site, or <see langword="null"/> for the instance as a whole, which only a grant with no site limit reaches.</param>
    /// <param name="locale">The locale, or <see langword="null"/> or an empty text for none, which only a grant with no locale limit reaches.</param>
    /// <param name="limit">The most users to return, at least 1. To learn whether there are more, ask for one more than needed.</param>
    /// <param name="among">
    /// The ids of the users to ask about, so that checking a few does not list every holder, or <see langword="null"/> for
    /// every user. With no id in it nobody is found.
    /// </param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The users, the oldest first.</returns>
    ValueTask<IReadOnlyList<DirectoryUser>> HoldersAsync(string permission, SiteId? site, string? locale, int limit, IEnumerable<Guid>? among = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds which principal made each API key, so that a rule about two different people can tell that a key and its maker
    /// are one, as the four-eyes rule of a workflow does. A key made with another key leads to whoever made the first one.
    /// </summary>
    /// <param name="keyIds">The ids of API keys, which are the ids of their principals. One that is repeated counts once.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>
    /// The id of the principal that made each key, by the id of the key, for a revoked or expired key too: an admin user, a
    /// service account, or <see cref="Guid.Empty"/> for the system. An id of no API key has no entry.
    /// </returns>
    ValueTask<IReadOnlyDictionary<Guid, Guid>> KeyMakersAsync(IEnumerable<Guid> keyIds, CancellationToken cancellationToken = default);
}

/// <summary>An active admin user, as <see cref="IUserDirectory"/> gives it.</summary>
public sealed record DirectoryUser
{
    /// <summary>The id of the user, which is the id of its principal.</summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// The name to show for the user, which is its user name. That is the email address of a user who was given no other
    /// name, so log the id instead.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>The email address of the user, or <see langword="null"/> when it has none.</summary>
    public string? Email { get; init; }

    /// <summary>
    /// Gives the id alone, so that a log of a user holds no email address: the name is left out too, since it is often the
    /// address.
    /// </summary>
    /// <returns>The id of the user.</returns>
    public override string ToString() => $"{nameof(DirectoryUser)} {{ Id = {Id} }}";
}
