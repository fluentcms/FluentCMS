namespace FluentCMS.Rendering;

// The URL rule of core's SafeUrl (FluentCMS.Core/RichText/SafeUrl.cs), which this package may not reference: a URL with a
// scheme of the list, in any case, or with no scheme at all. A change to one is made to both.
internal sealed class SafeUrl
{
    public static readonly string[] DefaultSchemes = ["http", "https", "mailto", "tel"];

    // Schemes that run script, embed content or reach the local machine; no configuration allows them.
    public static readonly string[] ForbiddenSchemes = ["javascript", "data", "vbscript", "blob", "file", "about"];

    private readonly HashSet<string> schemes;

    // Options given to one CmsRichText skip the start-up validator, so a scheme that is not one or that is forbidden is dropped.
    public SafeUrl(IEnumerable<string> schemes) =>
        this.schemes = new HashSet<string>(schemes.Where(scheme => IsScheme(scheme) && !ForbiddenSchemes.Contains(scheme, StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);

    public static SafeUrl Default { get; } = new(DefaultSchemes);

    public static bool IsScheme(string? scheme) =>
        !string.IsNullOrEmpty(scheme) && char.IsAsciiLetter(scheme[0]) && scheme.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.');

    public bool IsSafe(string url)
    {
        var trimmed = url.Trim();
        if (trimmed.Any(char.IsControl))
        {
            return false;
        }

        var end = SchemeEnd(trimmed);
        var prefix = end < 0 ? trimmed : trimmed[..end];

        // A character reference such as &#58; can spell the colon once a consumer decodes the URL.
        if (HasCharacterReference(prefix))
        {
            return false;
        }

        return end < 0 || trimmed[end] != ':' || schemes.Contains(prefix);
    }

    private static int SchemeEnd(string url)
    {
        for (var index = 0; index < url.Length; index++)
        {
            if (url[index] is '/' or '?' or ':' || (url[index] == '#' && (index == 0 || url[index - 1] != '&')))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool HasCharacterReference(string text)
    {
        for (var index = text.IndexOf('&', StringComparison.Ordinal); index >= 0; index = text.IndexOf('&', index + 1))
        {
            if (index + 1 < text.Length && (text[index + 1] == '#' || char.IsAsciiLetter(text[index + 1])))
            {
                return true;
            }
        }

        return false;
    }
}
