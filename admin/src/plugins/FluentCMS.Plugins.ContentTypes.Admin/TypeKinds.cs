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
}

internal static class TypeRoutes
{
    public const string List = "types";
    public const string New = "types/new";
    public const string Import = "types/import";

    // A component or a block may share its name with another type, so its address says which it is. TypeNames.Address knows.
    public static string Type(string name, string kind, string? part, bool shared)
    {
        List<string> query = [];
        if (shared || !TypeKinds.HoldsEntries(kind))
        {
            query.Add($"kind={kind}");
        }

        if (part is not null)
        {
            query.Add($"part={part}");
        }

        return query.Count == 0 ? $"types/{Uri.EscapeDataString(name)}" : $"types/{Uri.EscapeDataString(name)}?{string.Join('&', query)}";
    }
}
