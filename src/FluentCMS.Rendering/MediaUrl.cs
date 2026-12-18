namespace FluentCMS.Rendering;

internal static class MediaUrl
{
    // A URL of the CMS as a browser loads it: one relative to the base of the CMS is put below CmsUrl, whose path it keeps.
    public static string Resolve(string? cmsUrl, string url)
    {
        // On Unix "/media/..." parses as an absolute file URI.
        if (url.StartsWith("//", StringComparison.Ordinal) || (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && !absolute.IsFile))
        {
            return url;
        }

        if (cmsUrl is null)
        {
            throw new InvalidOperationException($"{RenderingOptions.Section}:CmsUrl is not set, and the media URL '{url.Split('?')[0]}' is relative to it; set it to the public base URL of the CMS.");
        }

        return new Uri(new Uri(cmsUrl.TrimEnd('/') + "/"), url.TrimStart('/')).AbsoluteUri;
    }
}
