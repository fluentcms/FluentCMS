using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// Checked at start, so that a site with no origin or a malformed locale stops the app instead of writing wrong URLs.
internal sealed partial class RenderingOptionsValidator : IValidateOptions<RenderingOptions>
{
    private const string Section = RenderingOptions.Section;

    // After binding and the app's code: the origin as scheme://host[:port] and the locales in core's casing, so URLs are
    // joined from the origin without a double slash and locales compare with those the Delivery API answers.
    public static void Normalize(RenderingOptions options)
    {
        if (TryNormalizeOrigin(options.Origin, out var origin))
        {
            options.Origin = origin;
        }

        // A variable that is set and empty is a setting left out.
        if (string.IsNullOrEmpty(options.MediaUrl))
        {
            options.MediaUrl = null;
        }
        else if (TryNormalizeMediaUrl(options.MediaUrl, out var mediaUrl))
        {
            options.MediaUrl = mediaUrl;
        }

        for (var index = 0; index < options.Locales.Count; index++)
        {
            if (LocaleTag.TryNormalize(options.Locales[index], out var locale))
            {
                options.Locales[index] = locale;
            }
        }

        if (TryNormalizeAdminOrigin(options.Preview.AdminOrigin, out var adminOrigin))
        {
            options.Preview.AdminOrigin = adminOrigin;
        }
        else if (string.IsNullOrEmpty(options.Preview.AdminOrigin))
        {
            options.Preview.AdminOrigin = null;
        }

        if (string.IsNullOrEmpty(options.Preview.Site))
        {
            options.Preview.Site = null;
        }
    }

    public ValidateOptionsResult Validate(string? name, RenderingOptions options)
    {
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(options.Origin))
        {
            errors.Add($"{Section}:Origin is not set; it is the public origin of the site, such as https://www.example.com.");
        }
        else if (!TryNormalizeOrigin(options.Origin, out _))
        {
            errors.Add($"{Section}:Origin is '{options.Origin}'; it must be an http or https origin with no path, query or fragment, such as https://www.example.com.");
        }

        if (options.MediaUrl is not null && !TryNormalizeMediaUrl(options.MediaUrl, out _))
        {
            errors.Add($"{Section}:MediaUrl is '{options.MediaUrl}'; it must be an http or https URL with no user, query or fragment, such as https://cms.example.com.");
        }

        if (options.Locales.Count == 0)
        {
            errors.Add($"{Section}:Locales is empty; it lists the locales of the site, the default first, such as en.");
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < options.Locales.Count; index++)
        {
            var locale = options.Locales[index];
            if (!LocaleTag.TryNormalize(locale, out _))
            {
                errors.Add($"{Section}:Locales:{index} is '{locale}'; it must be a well-formed BCP 47 language tag, such as en or fr-CA.");
            }
            else if (!seen.Add(locale))
            {
                errors.Add($"{Section}:Locales:{index} is '{locale}', which the list has already.");
            }
        }

        for (var index = 0; index < options.RichText.LinkSchemes.Count; index++)
        {
            var scheme = options.RichText.LinkSchemes[index];
            if (!SafeUrl.IsScheme(scheme))
            {
                errors.Add($"{Section}:RichText:LinkSchemes:{index} is '{scheme}', which is not a URL scheme; give it without the colon, such as sms.");
            }
            else if (SafeUrl.ForbiddenSchemes.Contains(scheme, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"{Section}:RichText:LinkSchemes:{index} is '{scheme}', which can run script or reach local content and is never allowed.");
            }
        }

        ValidatePreview(options.Preview, options.Origin, errors);

        if (!IsEndpointPath(options.Webhook.Path))
        {
            errors.Add($"{Section}:Webhook:Path is '{options.Webhook.Path}'; it must be a path of letters, digits and -._~ segments, such as /fluentcms/webhook.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    // The admin keeps its refresh token on its own origin, so a site there could take it: the two origins differ.
    private static void ValidatePreview(PreviewOptions preview, string? origin, List<string> errors)
    {
        if (!IsEndpointPath(preview.Path))
        {
            errors.Add($"{Section}:Preview:Path is '{preview.Path}'; it must be a path of letters, digits and -._~ segments, such as /fluentcms/preview.");
        }

        if (preview.Site is not null && !SiteName().IsMatch(preview.Site))
        {
            errors.Add($"{Section}:Preview:Site is '{preview.Site}'; it must be the slug or the id of a site of the CMS, such as my-site.");
        }

        if (preview.AdminOrigin is null)
        {
            return;
        }

        if (!TryNormalizeAdminOrigin(preview.AdminOrigin, out var adminOrigin))
        {
            errors.Add($"{Section}:Preview:AdminOrigin is '{preview.AdminOrigin}'; it must be the http or https origin of the admin with no path, query or fragment, such as https://cms.example.com.");
        }
        else if (TryNormalizeAdminOrigin(origin, out var siteOrigin) && adminOrigin == siteOrigin)
        {
            errors.Add($"{Section}:Preview:AdminOrigin is the site's own origin; serve the site and the admin on different origins.");
        }
    }

    // An origin as a browser writes it in a message's origin and in frame-ancestors: the host in its ASCII (punycode) form.
    internal static bool TryNormalizeAdminOrigin(string? text, out string origin)
    {
        origin = "";
        if (!TryNormalizeOrigin(text, out var normalized))
        {
            return false;
        }

        var uri = new Uri(normalized);
        var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost;
        origin = uri.IsDefaultPort ? $"{uri.Scheme}://{host}" : $"{uri.Scheme}://{host}:{uri.Port}";
        return true;
    }

    // \z, not $, which also matches before a final line feed.
    [GeneratedRegex(@"\A(?:/[A-Za-z0-9._~-]+)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex EndpointPath();

    // A slug as the host takes one, or an id; the host reads either in any case.
    [GeneratedRegex(@"\A[A-Za-z0-9]+(?:-[A-Za-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SiteName();

    private static bool IsEndpointPath(string? path) =>
        path is not null && EndpointPath().IsMatch(path) && !path.Split('/').Any(segment => segment is "." or "..");

    // An http or https base URL, which may have a path, kept without its last '/'.
    private static bool TryNormalizeMediaUrl(string text, out string mediaUrl)
    {
        mediaUrl = "";
        if (text.Any(character => char.IsControl(character) || char.IsWhiteSpace(character) || character is '\\' or '?' or '#' or '@')
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !text.StartsWith($"{uri.Scheme}://", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Length == 0)
        {
            return false;
        }

        mediaUrl = uri.AbsoluteUri.TrimEnd('/');
        return true;
    }

    // An http or https origin, with at most a '/' after its authority. Whitespace, control characters and backslashes are
    // refused rather than trimmed or read as slashes.
    internal static bool TryNormalizeOrigin(string? text, out string origin)
    {
        origin = "";
        if (string.IsNullOrEmpty(text) || text.Any(character => char.IsControl(character) || char.IsWhiteSpace(character) || character is '\\' or '?' or '#' or '@'))
        {
            return false;
        }

        var authorityAt = text.IndexOf("://", StringComparison.Ordinal);
        var pathAt = authorityAt < 0 ? -1 : text.IndexOf('/', authorityAt + 3);
        if (authorityAt < 0 || (pathAt >= 0 && pathAt != text.Length - 1))
        {
            return false;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0)
        {
            return false;
        }

        origin = uri.GetLeftPart(UriPartial.Authority);
        return true;
    }
}
