using FluentCMS.Plugins.Webhooks.Admin.Api;

namespace FluentCMS.Plugins.Webhooks.Admin;

// A save of WebhookForm: the server's answer, and on a create the secret the server made, which the page shows once.
public sealed record WebhookSaved(WebhookRecord Webhook, string? Secret, bool Created);

// A secret to show once on the page of its webhook: the one a create answered, or the one a rotation sent.
internal sealed record WebhookSecret(Guid Webhook, string Secret, bool Rotated);
