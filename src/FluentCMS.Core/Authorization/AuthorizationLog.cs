using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Authorization;

// 90xx, the event ids of the identity family (FCMS30xx); roles and their grants have 9050 to 9059.
internal static partial class AuthorizationLog
{
    public const int LocaleLimitsOutsideContentId = 9050;

    [LoggerMessage(EventId = LocaleLimitsOutsideContentId, EventName = "RoleLocaleLimitsOutsideContent", Level = LogLevel.Warning, Message = "These roles hold a grant outside content with a locale limit, which a role saved before FCMS3053 may hold and only content permissions take: {Roles}. The grant is kept and gives nothing, as before, since no check outside content passes a locale; the roles page of the admin marks it invalid, and the role cannot be saved until the grant or its limit is removed. Removing the limit gives the permission to the holders of the role.")]
    public static partial void LocaleLimitsOutsideContent(ILogger logger, string roles);
}
