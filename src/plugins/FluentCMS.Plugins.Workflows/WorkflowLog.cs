using Microsoft.Extensions.Logging;

namespace FluentCMS.Plugins.Workflows;

// Event ids 9330 to 9339. A line names the type, the entry and the site, and never holds a comment.
internal static partial class WorkflowLog
{
    [LoggerMessage(EventId = 9330, Level = LogLevel.Information, Message = "{Type} {DocumentId} in the locale '{Locale}' was at the stage '{Stage}', which the workflow '{Workflow}' no longer has, so it starts at the first stage.")]
    public static partial void StageLost(ILogger logger, string type, Guid documentId, string locale, string stage, string workflow);

    [LoggerMessage(EventId = 9331, Level = LogLevel.Information, Message = "Removed {Removed} workflow rows of the deleted site {SiteId}.")]
    public static partial void SiteRemoved(ILogger logger, int removed, Guid siteId);

    [LoggerMessage(EventId = 9332, Level = LogLevel.Information, Message = "Removed {Removed} states of {Type}, which no longer uses the workflow '{Workflow}' in site {SiteId}.")]
    public static partial void Detached(ILogger logger, int removed, string type, string workflow, Guid? siteId);

    [LoggerMessage(EventId = 9333, Level = LogLevel.Warning, Message = "Could not look for the states of types that no longer use their workflow; trying again.")]
    public static partial void DetachedNotRemoved(ILogger logger, Exception exception);
}
