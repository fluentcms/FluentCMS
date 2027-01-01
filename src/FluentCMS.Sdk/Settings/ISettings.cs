using FluentCMS.Sites;

namespace FluentCMS.Settings;

/// <summary>
/// Reads and writes the settings of one area. A read gives the settings of the site if it has any, otherwise the instance
/// defaults if there are any, otherwise a new instance of the class, whose property values are the code defaults. The
/// choice is of a whole document and never of single properties, with one exception: a secret property that the site does
/// not set itself is not copied into its settings, and a read gives the value the instance defaults hold at that time, so a
/// secret replaced there reaches every site that inherits it (<see cref="ResolveAsync"/> tells which ones). Reads are cached
/// for a short time and are not checked against permissions, because they are for code that runs in the host; whatever shows
/// settings to a person must check <c>settings.{area}.manage</c> first.
/// </summary>
/// <typeparam name="T">The settings class, marked with <see cref="SettingsAttribute"/> and added with <c>cms.Settings.Add</c>.</typeparam>
public interface ISettings<T>
    where T : class
{
    /// <summary>
    /// How long a read may be answered from the cache, which is <c>cms.Settings.CacheDuration</c> of the host: the same for
    /// every area, and fixed when the host starts. A write drops the cache of the instance that makes it at once, and another
    /// instance may read the settings from before the write for this long after it. Code that holds something made from the
    /// settings, where several instances may put it, waits this long before it counts on all of them having read the change.
    /// <see cref="TimeSpan.Zero"/>, the default of an implementation that does not say, is no cache.
    /// </summary>
    TimeSpan CacheDuration => TimeSpan.Zero;

    /// <summary>Gets the settings that apply to a site.</summary>
    /// <param name="site">The site.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A new instance, which the caller may change without affecting anyone else.</returns>
    /// <exception cref="Content.ValidationException">There is no such site.</exception>
    ValueTask<T> GetAsync(SiteId site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the settings that apply to a site, as <see cref="GetAsync"/> does, and from the same read the secret properties
    /// whose values the site takes from the instance defaults. Code that sends a secret to a place the site's settings name,
    /// such as an endpoint, asks it whether the secret is the site's own: one the site inherits is the operator's.
    /// </summary>
    /// <param name="site">The site.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The settings, and the inherited secret properties: every one of them for a site with no settings of its own.</returns>
    /// <exception cref="Content.ValidationException">There is no such site.</exception>
    ValueTask<ResolvedSettings<T>> ResolveAsync(SiteId site, CancellationToken cancellationToken = default);

    /// <summary>Gets the instance defaults, which apply to every site that has no settings of its own.</summary>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A new instance; the code defaults when no instance default was set.</returns>
    ValueTask<T> GetDefaultAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the settings of a site, which then no longer follow the instance defaults. The write is the whole document, it is
    /// atomic, and when two writes meet the last one stands. Every secret property of the value, a <see langword="null"/> one
    /// included, is the site's own from then on; since a read gives the secrets a site inherits, writing back a value that was
    /// read makes them its own. <see cref="ResetAsync"/> makes a site inherit them again. A stored secret that the Data
    /// Protection key ring cannot unprotect is replaced too. Raises <c>SettingsChangedEvent</c> and records an activity row.
    /// </summary>
    /// <param name="site">The site.</param>
    /// <param name="value">The new settings.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A task that completes when the settings are stored and readers have been told.</returns>
    /// <exception cref="SettingsAccessDeniedException">The principal of the operation has no <c>settings.{area}.manage</c> for the site.</exception>
    /// <exception cref="Content.ValidationException">There is no such site, or the value breaks a validation attribute of the class.</exception>
    /// <exception cref="InvalidOperationException">There is no operation, or the caller is inside a transaction that it owns or under an ambient <see cref="System.Transactions.TransactionScope"/>.</exception>
    ValueTask SetAsync(SiteId site, T value, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the instance defaults. It needs <c>settings.{area}.manage</c> from a grant with no site limit. Every secret
    /// property of the value is written, so a stored secret that the Data Protection key ring cannot unprotect is replaced too.
    /// </summary>
    /// <param name="value">The new defaults.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A task that completes when the defaults are stored and readers have been told.</returns>
    /// <exception cref="SettingsAccessDeniedException">The principal holds the permission only for some sites, or not at all.</exception>
    /// <exception cref="Content.ValidationException">The value breaks a validation attribute of the class.</exception>
    /// <exception cref="InvalidOperationException">There is no operation, or the caller is inside a transaction that it owns or under an ambient <see cref="System.Transactions.TransactionScope"/>.</exception>
    ValueTask SetDefaultAsync(T value, CancellationToken cancellationToken = default);

    /// <summary>Removes the settings of a site, so that it follows the instance defaults again. Nothing happens, and no event is raised, when the site had none.</summary>
    /// <param name="site">The site.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A task that completes when the settings are removed and readers have been told.</returns>
    /// <exception cref="SettingsAccessDeniedException">The principal of the operation has no <c>settings.{area}.manage</c> for the site.</exception>
    /// <exception cref="Content.ValidationException">There is no such site.</exception>
    ValueTask ResetAsync(SiteId site, CancellationToken cancellationToken = default);

    /// <summary>Removes the instance defaults, so that sites without settings of their own get the code defaults again. It needs the same grant as <see cref="SetDefaultAsync"/>.</summary>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A task that completes when the defaults are removed and readers have been told.</returns>
    /// <exception cref="SettingsAccessDeniedException">The principal holds the permission only for some sites, or not at all.</exception>
    ValueTask ResetDefaultAsync(CancellationToken cancellationToken = default);
}
