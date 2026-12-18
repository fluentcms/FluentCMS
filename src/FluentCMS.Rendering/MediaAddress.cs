namespace FluentCMS.Rendering;

internal static class MediaAddress
{
    // A media URL as a browser loads it, one relative to the base of the CMS being put below MediaUrl, whose path it keeps.
    // Null for none, and for a URL that is not http or https.
    public static string? Resolve(string? mediaUrl, string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        if (url.StartsWith("//", StringComparison.Ordinal))
        {
            return url;
        }

        // On Unix "/media/..." parses as an absolute file URI.
        if (!url.StartsWith('/') && Uri.TryCreate(url, UriKind.Absolute, out var absolute))
        {
            return IsWeb(absolute) ? url : null;
        }

        if (mediaUrl is null)
        {
            throw new InvalidOperationException($"{RenderingOptions.Section}:MediaUrl is not set, and the media URL '{url.Split('?')[0]}' is relative to it; set it to the base URL a visitor's browser loads media from.");
        }

        return Uri.TryCreate(new Uri(mediaUrl.TrimEnd('/') + "/"), url.TrimStart('/'), out var joined) && IsWeb(joined) ? joined.AbsoluteUri : null;
    }

    private static bool IsWeb(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
}
