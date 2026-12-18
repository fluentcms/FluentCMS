using System.Buffers.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FluentCMS.Rendering;

// What the preview cookie holds: the token as the host issued it and the entry it was issued for. The host proves the
// token on every draft read, so the cookie needs no signature of its own and no store.
internal sealed partial class PreviewSession(string token, PreviewEntry entry)
{
    // __Host-: the browser takes the cookie only with Secure, Path=/ and no Domain, so a sibling subdomain cannot plant one.
    public const string CookieName = "__Host-fluentcms-preview";

    // A browser drops a cookie whose name and value pass 4096 bytes.
    private const int CookieLimit = 4096;

    private const int MinimumTokenLength = 16;

    private static readonly TimeSpan LongestLifetime = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Token { get; } = token;

    public PreviewEntry Entry { get; } = entry;

    // The parts of a preview link or a cookie, each checked: a token shaped as a compact JWT, an entry id, a type the site
    // routes and one of the site's locales.
    public static PreviewSession? Parse(string? token, string? type, string? id, string? locale, RenderingOptions options)
    {
        if (token is null || token.Length < MinimumTokenLength || !TokenShape().IsMatch(token)
            || type is null || options.Routes.Find(type) is null
            || !Guid.TryParseExact(id, "D", out var entry)
            || SiteLocale(locale, options) is not { } siteLocale)
        {
            return null;
        }

        return new PreviewSession(token, new PreviewEntry(type, entry, siteLocale));
    }

    // The template of a type that is not localized has no {locale}, and the host ignores the locale of such a read, so a
    // link without one is of the site's default locale.
    public static string? SiteLocale(string? locale, RenderingOptions options) =>
        string.IsNullOrEmpty(locale) ? options.Locales.FirstOrDefault()
        : LocaleTag.TryNormalize(locale, out var normalized) && options.Locales.Contains(normalized, StringComparer.Ordinal) ? normalized
        : null;

    // The value as base64url of a JSON object, so no character needs escaping in the cookie; null when it would not fit.
    public string? ToCookie()
    {
        var value = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(
            new CookieValue(Token, Entry.Type, Entry.Id.ToString("D"), Entry.Locale), Json));
        return CookieName.Length + 1 + value.Length <= CookieLimit ? value : null;
    }

    public static PreviewSession? FromCookie(string? value, RenderingOptions options)
    {
        if (string.IsNullOrEmpty(value) || value.Length > CookieLimit)
        {
            return null;
        }

        try
        {
            var read = JsonSerializer.Deserialize<CookieValue>(Base64Url.DecodeFromChars(value), Json);
            return read is null ? null : Parse(read.Token, read.Type, read.Id, read.Locale, options);
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    // What is left of the token's life by its exp, read without its signature: the cookie must not outlive the token, and
    // the host checks the signature and the end itself. Null when the token has no exp or has ended.
    public TimeSpan? Lifetime(DateTimeOffset now)
    {
        var payload = Token.Split('.')[1];
        try
        {
            using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(payload));
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("exp", out var exp)
                || !exp.TryGetInt64(out var seconds))
            {
                return null;
            }

            var left = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, 0, DateTimeOffset.MaxValue.ToUnixTimeSeconds())) - now;
            return left < TimeSpan.FromSeconds(1) ? null : left > LongestLifetime ? LongestLifetime : TimeSpan.FromSeconds(Math.Floor(left.TotalSeconds));
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    private sealed record CookieValue(string? Token, string? Type, string? Id, string? Locale);

    // Three base64url parts; \z, not $, which also matches before a final line feed.
    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex TokenShape();
}
