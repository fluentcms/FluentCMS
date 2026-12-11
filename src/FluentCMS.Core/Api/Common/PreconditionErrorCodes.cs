namespace FluentCMS.Core.Api.Common;

// The codes of If-Match, which carries the version a write was based on.
internal static class PreconditionErrorCodes
{
    public const string IfMatchRequired = FluentCMS.Plugins.EntityVersions.IfMatchRequired;
    public const string IfMatchInvalid = FluentCMS.Plugins.EntityVersions.IfMatchInvalid;
}
