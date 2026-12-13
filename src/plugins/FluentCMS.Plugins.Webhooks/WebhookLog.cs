using Microsoft.Extensions.Logging;

namespace FluentCMS.Plugins.Webhooks;

// Event ids 9240 to 9259. A line names the webhook and the delivery, never its URL, secret or headers.
internal static partial class WebhookLog
{
    [LoggerMessage(EventId = 9240, Level = LogLevel.Information, Message = "Webhook {WebhookId} delivery {DeliveryId} attempt {Attempt} of {Event} succeeded with {StatusCode} in {DurationMs} ms.")]
    public static partial void Delivered(ILogger logger, Guid webhookId, Guid deliveryId, int attempt, string @event, int? statusCode, long durationMs);

    [LoggerMessage(EventId = 9241, Level = LogLevel.Warning, Message = "Webhook {WebhookId} delivery {DeliveryId} attempt {Attempt} of {Event} failed: {Error} The next attempt is at {RetryAt:u}.")]
    public static partial void Failed(ILogger logger, Guid webhookId, Guid deliveryId, int attempt, string @event, string? error, DateTimeOffset retryAt);

    [LoggerMessage(EventId = 9242, Level = LogLevel.Warning, Message = "Webhook {WebhookId} delivery {DeliveryId} attempt {Attempt} of {Event} failed, and no attempt follows: {Error}")]
    public static partial void Dead(ILogger logger, Guid webhookId, Guid deliveryId, int attempt, string @event, string? error);

    [LoggerMessage(EventId = 9243, Level = LogLevel.Information, Message = "Webhook {WebhookId} delivery {DeliveryId} attempt {Attempt} was not sent: the webhook is deleted.")]
    public static partial void WebhookGone(ILogger logger, Guid webhookId, Guid deliveryId, int attempt);

    [LoggerMessage(EventId = 9244, Level = LogLevel.Information, Message = "Webhook retention removed {Removed} attempts from the delivery log.")]
    public static partial void Pruned(ILogger logger, int removed);

    [LoggerMessage(EventId = 9245, Level = LogLevel.Error, Message = "Could not register the recurring jobs of the webhooks plugin; until they are registered, old attempts stay in the delivery log and a queue whose wake-up was lost waits for its next delivery.")]
    public static partial void RecurringNotScheduled(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 9246, Level = LogLevel.Debug, Message = "Webhook {WebhookId} delivery {DeliveryId} attempt {Attempt} waits until {RunAt:u}: an attempt to the webhook is in flight.")]
    public static partial void Deferred(ILogger logger, Guid webhookId, Guid deliveryId, int attempt, DateTimeOffset runAt);

    [LoggerMessage(EventId = 9247, Level = LogLevel.Warning, Message = "Webhook {WebhookId} delivery {DeliveryId} attempt {Attempt}, claimed at {ClaimedAt:u}, was never recorded and counts as failed.")]
    public static partial void TakenOver(ILogger logger, Guid webhookId, Guid deliveryId, int attempt, DateTimeOffset claimedAt);

    [LoggerMessage(EventId = 9248, Level = LogLevel.Information, Message = "Protected the headers of {Count} webhooks that were stored before headers were protected.")]
    public static partial void HeadersProtected(ILogger logger, int count);

    [LoggerMessage(EventId = 9249, Level = LogLevel.Error, Message = "Could not protect the headers of the webhooks stored before headers were protected; they stay readable in the database until it succeeds or the webhook is saved.")]
    public static partial void HeadersNotProtected(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 9250, Level = LogLevel.Warning, Message = "Webhook {WebhookId} was disabled: every attempt to it since {FailingSince:u} failed.")]
    public static partial void Disabled(ILogger logger, Guid webhookId, DateTimeOffset failingSince);

    [LoggerMessage(EventId = 9251, Level = LogLevel.Information, Message = "Removed {Webhooks} webhooks and {Attempts} delivery attempts of the deleted site {SiteId}.")]
    public static partial void SiteRemoved(ILogger logger, int webhooks, int attempts, Guid siteId);

    [LoggerMessage(EventId = 9252, Level = LogLevel.Warning, Message = "Woke the queues of {Count} webhooks whose attempts waited with none in flight.")]
    public static partial void QueuesWoken(ILogger logger, int count);

    [LoggerMessage(EventId = 9253, Level = LogLevel.Information, Message = "Webhook {WebhookId} delivery {DeliveryId} attempt {Attempt} was not sent: the site {SiteId} of the webhook is deleted.")]
    public static partial void SiteGone(ILogger logger, Guid webhookId, Guid deliveryId, int attempt, Guid siteId);

    [LoggerMessage(EventId = 9254, Level = LogLevel.Information, Message = "Webhook {WebhookId} delivery {DeliveryId} attempt {Attempt} was not sent: the webhook is disabled.")]
    public static partial void SkippedDisabled(ILogger logger, Guid webhookId, Guid deliveryId, int attempt);
}
