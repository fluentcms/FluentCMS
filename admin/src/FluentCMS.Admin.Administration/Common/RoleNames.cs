using FluentCMS.Admin.Shell;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin.Administration.Common;

// How the areas name a role. A name is unique among the roles of one site only, so a role of a site is named with its site:
// the site's name as GET /me/sites gives it, or its id for a site the caller has no role in.
internal static class RoleNames
{
    // "Author (Main)" in a select or a list of names; a role of every site by its name alone.
    public static string Of(string name, Guid? siteId, IStringLocalizer<CommonResources> texts, AdminContext context) =>
        siteId is not { } site ? name : texts["Common.Roles.OfSite", name, Site(site, context)];

    public static string Of(RoleSummary role, IStringLocalizer<CommonResources> texts, AdminContext context)
    {
        ArgumentNullException.ThrowIfNull(role);
        return Of(role.Name, role.SiteId, texts, context);
    }

    // The note beside a role's name in a combobox or a menu: its site, or "Every site".
    public static string Note(RoleSummary role, IStringLocalizer<CommonResources> texts, AdminContext context)
    {
        ArgumentNullException.ThrowIfNull(role);
        return role.SiteId is { } site ? Site(site, context) : texts["Common.Roles.EverySite"];
    }

    private static string Site(Guid site, AdminContext context) =>
        context.Sites.FirstOrDefault(item => item.Id == site)?.Name ?? site.ToString("D");
}
