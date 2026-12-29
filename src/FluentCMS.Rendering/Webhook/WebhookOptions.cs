namespace FluentCMS.Rendering;

// FluentCms:Rendering:Webhook, the target of the CMS's webhook that evicts the app's cached pages.
public sealed class WebhookOptions
{
    internal WebhookOptions()
    {
    }

    // Where MapFluentCmsWebhook maps the endpoint.
    public string Path { get; set; } = "/fluentcms/webhook";

    // The signing secret that the CMS showed when the webhook was created. Without one the endpoint answers 404.
    public string? Secret { get; set; }
}
