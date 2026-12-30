using FluentCMS.Admin.Api;

namespace FluentCMS.Admin;

/// <summary>
/// The schema of the site the shell shows, in the content locale, as the admin read it with <c>GET /schema</c>: the types the
/// user may read, the components and the blocks. A field editor that holds blocks or links of its own, such as rich text, reads
/// it here rather than again.
/// </summary>
public interface IAdminSchema
{
    /// <summary>Gets the schema, read once for the site and the locale and kept until the host serves another one.</summary>
    /// <param name="cancellationToken">Stops waiting for it.</param>
    /// <returns>The schema.</returns>
    Task<SchemaDescription> GetSchemaAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The name of a content type as the sidebar shows it: the app's text <c>ContentType.{name}</c> in the interface culture,
    /// else the type's display name, else its name as words, such as "Site settings" for <c>site-settings</c>.
    /// </summary>
    /// <param name="type">A type of the schema.</param>
    /// <returns>The name to show.</returns>
    string TypeLabel(SchemaTypeDescription type);
}
