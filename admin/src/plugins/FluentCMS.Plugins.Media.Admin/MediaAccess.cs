using FluentCMS.Admin;

namespace FluentCMS.Plugins.Media.Admin;

// What the library offers a user, as admin/design/s4-media-handoff.md maps each action to a permission. A grant limited to
// some folders offers its actions everywhere: the access does not name the folders, and the server answers for each one.
internal sealed record MediaAccess(bool Upload, bool Update, bool Delete, bool ManageFolders)
{
    public static MediaAccess Of(IAdminAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        return new(
            access.AllowsForSomeResources(MediaPermissions.Upload),
            access.AllowsForSomeResources(MediaPermissions.Update),
            access.AllowsForSomeResources(MediaPermissions.Delete),
            access.AllowsForSomeResources(MediaPermissions.ManageFolders));
    }

    // The check boxes and "Move" of the selection.
    public bool Select => Update;

    // The panel's Move, "Replace the file", the focal point, the alt text and the details form.
    public bool Edit => Update;
}
