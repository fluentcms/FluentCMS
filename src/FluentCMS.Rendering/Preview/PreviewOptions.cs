namespace FluentCMS.Rendering;

// FluentCms:Rendering:Preview, the draft preview that the admin frames from its own origin.
public sealed class PreviewOptions
{
    internal const string DefaultPath = "/fluentcms/preview";

    internal PreviewOptions()
    {
    }

    // Where MapFluentCmsPreview maps the start endpoint; the exit endpoint is below it, at {Path}/exit.
    public string Path { get; set; } = DefaultPath;

    // The origin of the FluentCMS admin, the only one that may frame a preview and that the bridge speaks to.
    public string? AdminOrigin { get; set; }
}
