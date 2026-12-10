using System.Text.Json.Nodes;
using FluentCMS.Admin.Shell;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin.Administration.Roles;

// The limits of a grant as tags, "Locales: de, fr" (A15, A18): each member the server knows by its label, a site by its name,
// a media folder by its name where the caller reads it, and a member the admin does not know as it was written.
internal static class LimitTexts
{
    private static readonly string[] Members = ["sites", "locales", "fields", "rowRule", "resources"];

    public static IReadOnlyList<string> Tags(GrantDraft grant, GrantCatalogue catalogue, AdminContext context, IStringLocalizer<RolesResources> l)
    {
        if (grant.Constraints is not { } constraints)
        {
            return [];
        }

        List<string> tags = [];
        foreach (var member in Members)
        {
            var value = member switch
            {
                "sites" => Strings(constraints, member)?.Select(site => SiteName(context, site)),
                "rowRule" => Rule(constraints) is { } rule ? [rule] : null,
                "resources" => Strings(constraints, member)?.Select(resource => Resource(grant, resource, catalogue)),
                _ => Strings(constraints, member),
            };
            if (value?.ToList() is { Count: > 0 } shown)
            {
                tags.Add(l["Roles.Limits.Tag", l[$"Roles.Constraints.{Label(member)}"], string.Join(", ", shown)]);
            }
        }

        foreach (var (name, value) in constraints.Where(pair => pair.Value is not null && !Members.Contains(pair.Key)))
        {
            tags.Add(l["Roles.Limits.Tag", name, value!.ToJsonString()]);
        }

        return tags;
    }

    public static IReadOnlyList<string>? Strings(JsonObject? constraints, string name) =>
        constraints?[name] is JsonArray items ? [.. items.Select(item => item?.ToString() ?? string.Empty)] : null;

    public static string? Rule(JsonObject? constraints) =>
        constraints?["rowRule"] is JsonValue rule && rule.TryGetValue<string>(out var name) ? name : null;

    // The site's name as GET /me/sites gives it, or its id for a site the caller has no role in.
    public static string SiteName(AdminContext context, string id) =>
        Guid.TryParse(id, out var site) && context.Sites.FirstOrDefault(item => item.Id == site) is { } found ? found.Name : id;

    // A media folder by its name where the caller reads it, any other resource by its id.
    public static string Resource(GrantDraft grant, string id, GrantCatalogue catalogue) =>
        GrantCatalogue.NamesFolders(grant.Permission, grant.Constraints) && catalogue.Folders?.GetValueOrDefault(id) is { } name ? name : id;

    private static string Label(string member) => member switch
    {
        "sites" => "Sites",
        "locales" => "Locales",
        "fields" => "Fields",
        "rowRule" => "RowRule",
        _ => "Resources",
    };
}
