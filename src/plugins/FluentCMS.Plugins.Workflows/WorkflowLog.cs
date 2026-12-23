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

    [LoggerMessage(EventId = 9334, Level = LogLevel.Warning, Message = "The email of the notification {NotificationId} was not queued, and will not be sent.")]
    public static partial void MailNotQueued(ILogger logger, Guid notificationId, Exception exception);

    [LoggerMessage(EventId = 9335, Level = LogLevel.Warning, Message = "The email of the notification {NotificationId} was not sent, since no email sender is registered (FCMS3008). Set one, or turn email off in the workflows settings.")]
    public static partial void NoEmailSender(ILogger logger, Guid notificationId);

    [LoggerMessage(EventId = 9336, Level = LogLevel.Information, Message = "Removed {Removed} workflow notifications past their retention.")]
    public static partial void Pruned(ILogger logger, int removed);

    [LoggerMessage(EventId = 9337, Level = LogLevel.Warning, Message = "Could not store the schedule of the retention of workflow notifications; trying again.")]
    public static partial void RetentionNotScheduled(ILogger logger, Exception exception);
}
