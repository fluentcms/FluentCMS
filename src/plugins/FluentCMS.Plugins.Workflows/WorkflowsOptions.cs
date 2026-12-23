namespace FluentCMS.Plugins.Workflows;

// Bound from FluentCms:Workflows.
public sealed class WorkflowsOptions
{
    public const string Section = "FluentCms:Workflows";

    // How long a notification is kept, read or not.
    public TimeSpan NotificationRetention { get; set; } = TimeSpan.FromDays(90);

    // The address of the admin that the links in emails begin with, such as https://cms.example.com/admin. Unset, it is that
    // of FluentCms:PublicOrigin.
    public string? AdminUrl { get; set; }

    internal bool IsValid => NotificationRetention > TimeSpan.Zero
        && (string.IsNullOrEmpty(AdminUrl) || (Uri.TryCreate(AdminUrl, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) && url.Query.Length == 0 && url.Fragment.Length == 0));
}
