using Microsoft.AspNetCore.Http;

namespace FluentCMS.Rendering;

// The admin frames the site from another site: only SameSite=None reaches the frame, and Partitioned (CHIPS) keeps the
// cookie where third-party cookies are blocked. Both need Secure, which browsers also take from http://localhost.
internal static class PreviewCookie
{
    public static bool IsPresent(HttpRequest request) => request.Cookies.ContainsKey(PreviewSession.CookieName);

    public static PreviewSession? Read(HttpRequest request, RenderingOptions options) =>
        PreviewSession.FromCookie(request.Cookies[PreviewSession.CookieName], options);

    public static void Start(HttpResponse response, string value, TimeSpan lifetime) =>
        response.Cookies.Append(PreviewSession.CookieName, value, Options(lifetime));

    // Expired with the attributes it was set with, since a partitioned cookie is deleted only so.
    public static void End(HttpResponse response) =>
        response.Cookies.Append(PreviewSession.CookieName, "", Options(null));

    private static CookieOptions Options(TimeSpan? lifetime)
    {
        var options = new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.None,
            Path = "/",
            IsEssential = true,
        };

        // CookieOptions has no property for it in .NET 10.
        options.Extensions.Add("Partitioned");
        if (lifetime is { } maxAge)
        {
            options.MaxAge = maxAge;
        }
        else
        {
            options.Expires = DateTimeOffset.UnixEpoch;
        }

        return options;
    }
}
