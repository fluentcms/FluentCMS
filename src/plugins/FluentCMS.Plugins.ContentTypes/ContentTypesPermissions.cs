using FluentCMS.Authorization;

namespace FluentCMS.Plugins.ContentTypes;

public sealed class ContentTypesPermissions : IPermissionProvider
{
    public const string Read = "types.read";
    public const string Manage = "types.manage";
    public const string Delete = "types.delete";
    public const string Import = "types.import";

    public IEnumerable<Permission> GetPermissions() =>
    [
        new Permission(Read, "Read and export the definitions of the content types, components and blocks."),
        new Permission(Manage, "Create, change, retire and restore the content types that are not defined in code. Needs types.read."),
        new Permission(Delete, "Delete a retired content type with its entries, or a retired field with its values, for good. Needs types.read."),
        new Permission(Import, "Create and change content types from an exported file. Needs types.read."),
    ];
}
