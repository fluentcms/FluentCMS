using System.Web;
using Microsoft.AspNetCore.Components;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// The kinds and origins as the API names them, and the key of each kind in definitions.
internal static class TypeKinds
{
    public const string Collection = "collection";
    public const string Singleton = "singleton";
    public const string Component = "component";
    public const string Block = "block";

    public const string Runtime = "runtime";

    public static IReadOnlyList<string> All { get; } = [Collection, Singleton, Component, Block];

    public static bool HoldsEntries(string kind) => kind is Collection or Singleton;

    public static string Key(string kind) => kind + "s";
}

internal static class TypesPermissions
{
    public const string Read = "types.read";
    public const string Manage = "types.manage";
    public const string Delete = "types.delete";
    public const string Import = "types.import";

    // Of the page of roles, which the page of the types leads to.
    public const string Roles = "roles.manage";
}

internal static class TypeRoutes
{
    public const string List = "types";
    public const string New = "types/new";
    public const string Import = "types/import";

    // A type of the host's code may have the name of a page, and its address then says its kind.
    public static bool IsPage(string name) => name is "new" or "import";

    // The type an address names, or null for another page. Its kind is null when the address does not say it.
    public static (string Name, string? Kind)? Read(NavigationManager navigation, string address)
    {
        var uri = navigation.ToAbsoluteUri(address);
        var types = navigation.ToAbsoluteUri(List + "/").AbsolutePath;
        return uri.GetLeftPart(UriPartial.Authority) == new Uri(navigation.BaseUri).GetLeftPart(UriPartial.Authority)
            && uri.AbsolutePath.StartsWith(types, StringComparison.OrdinalIgnoreCase)
            ? (Uri.UnescapeDataString(uri.AbsolutePath[types.Length..]), HttpUtility.ParseQueryString(uri.Query)["kind"])
            : null;
    }

    // A component or a block may share its name with another type, so its address says which it is. TypeNames.Address knows.
    public static string Type(string name, string kind, string? part, string? field, bool shared)
    {
        List<string> query = [];
        if (shared || !TypeKinds.HoldsEntries(kind) || IsPage(name))
        {
            query.Add($"kind={kind}");
        }

        if (part is not null)
        {
            query.Add($"part={part}");
        }

        if (field is not null)
        {
            query.Add($"field={Uri.EscapeDataString(field)}");
        }

        return query.Count == 0 ? $"types/{Uri.EscapeDataString(name)}" : $"types/{Uri.EscapeDataString(name)}?{string.Join('&', query)}";
    }
}
