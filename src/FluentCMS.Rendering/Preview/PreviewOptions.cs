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

    // The site of the CMS the app shows, by slug or id: a preview token of another one is refused. It is sent with the reads
    // of a draft only, in place of an X-Cms-Site of the default headers of the app's client. Empty is not set.
    public string? Site { get; set; }
}
