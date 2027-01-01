using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.Identity;

// The events of the sign-in cookie of either pool, set after every Configure. They are the host's, as Events or as
// EventsType, but that the cookie of an ended sign-in is not renewed, by its use or by the check of the security stamp, so
// that nothing new is issued for the sign-in and its end can be pruned (EndedSignIns). The end is read only when the
// cookie is due for a renewal.
internal sealed class SignInCookieEvents : CookieAuthenticationEvents
{
    private static readonly object UserIssuedItem = new();
    private static readonly object MemberIssuedItem = new();

    private readonly object _hostItem = new();
    private readonly CookieAuthenticationEvents _host;
    private readonly Type? _hostType;
    private readonly bool _members;

    private SignInCookieEvents(CookieAuthenticationOptions options, bool members)
    {
        (_host, _hostType, _members) = (options.Events, options.EventsType, members);
        OnValidatePrincipal = context => Host(context.HttpContext).ValidatePrincipal(context);
        OnCheckSlidingExpiration = context => Host(context.HttpContext).CheckSlidingExpiration(context);
        OnSigningIn = context => Host(context.HttpContext).SigningIn(context);
        OnSignedIn = context => Host(context.HttpContext).SignedIn(context);
        OnSigningOut = context => Host(context.HttpContext).SigningOut(context);
        OnRedirectToLogin = context => Host(context.HttpContext).RedirectToLogin(context);
        OnRedirectToAccessDenied = context => Host(context.HttpContext).RedirectToAccessDenied(context);
        OnRedirectToLogout = context => Host(context.HttpContext).RedirectToLogout(context);
        OnRedirectToReturnUrl = context => Host(context.HttpContext).RedirectToReturnUrl(context);
    }

    public static void Set(CookieAuthenticationOptions options, bool members)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Events = new SignInCookieEvents(options, members);
        options.EventsType = null;
    }

    // When the cookie of the request was issued, as the browser sent it. The check of the security stamp moves the time in
    // the properties to now where the cookie has no sliding expiration, and a host's events may move it too.
    public static DateTimeOffset? IssuedAt(HttpContext http, AuthenticationProperties properties, bool members)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(properties);

        return http.Items.TryGetValue(members ? MemberIssuedItem : UserIssuedItem, out var issuedAt) ? issuedAt as DateTimeOffset? : properties.IssuedUtc;
    }

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        KeepIssuedAt(context.HttpContext, context.Properties);
        await base.ValidatePrincipal(context);
        context.ShouldRenew = context.ShouldRenew && !await CmsSignInManager.HasEndedAsync(context.HttpContext, context.Principal, context.Properties, _members);
    }

    public override async Task CheckSlidingExpiration(CookieSlidingExpirationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        KeepIssuedAt(context.HttpContext, context.Properties);
        await base.CheckSlidingExpiration(context);
        context.ShouldRenew = context.ShouldRenew && !await CmsSignInManager.HasEndedAsync(context.HttpContext, context.Principal, context.Properties, _members);
    }

    // Before any event of the host's: the first of the two that the handler raises for a request is the one that counts.
    private void KeepIssuedAt(HttpContext http, AuthenticationProperties properties) =>
        http.Items.TryAdd(_members ? MemberIssuedItem : UserIssuedItem, properties.IssuedUtc);

    // A type is resolved once a request, as the handler resolves EventsType.
    private CookieAuthenticationEvents Host(HttpContext http)
    {
        if (_hostType is null)
        {
            return _host;
        }

        if (http.Items.TryGetValue(_hostItem, out var resolved) && resolved is CookieAuthenticationEvents events)
        {
            return events;
        }

        events = (CookieAuthenticationEvents)http.RequestServices.GetRequiredService(_hostType);
        http.Items[_hostItem] = events;
        return events;
    }
}
