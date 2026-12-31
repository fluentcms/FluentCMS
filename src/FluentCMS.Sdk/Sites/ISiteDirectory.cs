namespace FluentCMS.Sites;

/// <summary>
/// Lists the sites of the instance, for work of a plugin that no caller asked for and that every site needs, such as a job
/// queued for each of them.
/// </summary>
/// <remarks>
/// It checks no permission of its own and needs no current operation. Code that shows sites to its caller uses
/// <see cref="ISiteAdministration"/>, which checks <c>sites.manage</c>.
/// </remarks>
public interface ISiteDirectory
{
    /// <summary>Lists the ids of every site.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The ids, the default site first.</returns>
    Task<IReadOnlyList<SiteId>> ListAsync(CancellationToken cancellationToken = default);
}
