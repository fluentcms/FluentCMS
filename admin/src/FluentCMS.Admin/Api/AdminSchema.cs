using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Shell;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin.Api;

// The schema a half reads, with the type's name as the sidebar shows it: the app's ContentType.{name} text reaches a half
// only through it, since a half has its own resources. Without the admin's texts, as in a host of the client alone, a type
// is named as if the app had none.
internal sealed class AdminSchema(SiteMetadata metadata, IStringLocalizer<AdminResources>? text) : IAdminSchema
{
    public Task<SchemaDescription> GetSchemaAsync(CancellationToken cancellationToken = default) => metadata.GetSchemaAsync(cancellationToken);

    public string TypeLabel(SchemaTypeDescription type) => AdminLabels.Type(type, text);
}
