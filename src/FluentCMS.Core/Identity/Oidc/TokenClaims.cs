using System.Globalization;
using System.Security.Claims;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Identity.Members;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Validation.OpenIddictValidationEvents;

namespace FluentCMS.Core.Identity.Oidc;

// The claims of FluentCMS tokens, on the way out and on the way in. A token carries sub, name, fcms_kind and, for a
// service account, the roles of its client; the user's roles are read from cms_user_role on each request instead. A user's
// tokens carry amr, how the user signed in on the hosted pages, and auth_time, when.
internal static class TokenClaims
{
    // Kept in codes and refresh tokens only, which the server alone reads, so that a password change or reset ends them.
    public const string SecurityStamp = "fcms_security_stamp";

    // When the session began, in Unix seconds, for its absolute lifetime; in codes and refresh tokens only, too.
    public const string SessionStart = "fcms_session_start";

    // The server session, RP-Initiated Logout's sid, in the identity token of a code issued under it: a logout whose hint
    // carries the sid of the cookie's session needs no confirmation.
    public const string ServerSession = "sid";

    // The server session a token of a consent was issued in, with no destination: a consent is no session's, so no token a
    // client reads names it, and its codes and refresh tokens keep it for ConsentTokenHandler.
    public const string ConsentSession = "fcms_session";

    // The authentication method reference Identity gives a sign-in with a second factor.
    public const string MultiFactor = "mfa";

    // The one a password gives.
    public const string Password = "pwd";

    // A new identity, or one that keeps what a code or refresh token carried: its scopes, audiences and session.
    public static ClaimsIdentity Identity(ClaimsPrincipal? from = null) =>
        new(from?.Claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, CmsClaimTypes.Roles);

    // Without methods, a code or refresh token keeps those it carried. clientRole is the role of an MCP client that
    // registered itself, which the evaluator holds the token to, and null for any other client.
    public static ClaimsIdentity ForUser(ClaimsIdentity identity, CmsUser user, string? securityStamp, IEnumerable<string> scopes, Guid? clientRole, IEnumerable<string>? methods = null)
    {
        identity.SetClaim(Claims.Subject, user.Id.ToString("D"))
            .SetClaim(Claims.Name, user.UserName)
            .SetClaim(Claims.Email, user.Email)
            .SetClaim(SecurityStamp, securityStamp)
            .SetClaim(CmsClaimTypes.Kind, nameof(PrincipalKind.AdminUser))
            .SetClaim(CmsClaimTypes.ClientRole, clientRole?.ToString("D"));
        if (methods is not null)
        {
            identity.SetClaims(Claims.AuthenticationMethodReference, [.. methods.Distinct(StringComparer.Ordinal)]);
        }

        identity.SetScopes(scopes);
        identity.SetAudiences(AuthorizationServer.ManagementAudience);
        identity.SetDestinations(Destinations);
        return identity;
    }

    // A member's token: the members audience, the kind Member and no scope beyond openid, profile, email and
    // offline_access, whatever was asked for. It carries no roles and no groups, which are read on each request.
    public static ClaimsIdentity ForMember(ClaimsIdentity identity, CmsMember member, string? securityStamp, IEnumerable<string> scopes, IEnumerable<string>? methods = null)
    {
        identity.SetClaim(Claims.Subject, member.Id.ToString("D"))
            .SetClaim(Claims.Name, member.DisplayName ?? member.Email)
            .SetClaim(Claims.Email, member.Email)
            .SetClaim(SecurityStamp, securityStamp)
            .SetClaim(CmsClaimTypes.Kind, nameof(PrincipalKind.Member))
            .RemoveClaims(CmsClaimTypes.ClientRole)
            .RemoveClaims(CmsClaimTypes.Roles);
        if (methods is not null)
        {
            identity.SetClaims(Claims.AuthenticationMethodReference, [.. methods.Distinct(StringComparer.Ordinal)]);
        }

        identity.SetScopes(scopes.Intersect(AuthorizationServer.MemberScopes, StringComparer.Ordinal));
        identity.SetAudiences(AuthorizationServer.MembersAudience);
        identity.SetDestinations(Destinations);
        return identity;
    }

    public static ClaimsIdentity ForServerSession(ClaimsIdentity identity, string serverSession) =>
        identity.SetClaim(ServerSession, serverSession).SetDestinations(Destinations);

    public static ClaimsIdentity ForConsentSession(ClaimsIdentity identity, string serverSession) =>
        identity.SetClaim(ConsentSession, serverSession).SetDestinations(Destinations);

    public static ClaimsIdentity ForServiceAccount(ClaimsIdentity identity, Guid applicationId, string name, IEnumerable<Guid> roles, IEnumerable<string> scopes)
    {
        identity.SetClaim(Claims.Subject, applicationId.ToString("D"))
            .SetClaim(Claims.Name, name)
            .SetClaim(CmsClaimTypes.Kind, nameof(PrincipalKind.ServiceAccount));
        foreach (var role in roles)
        {
            identity.AddClaim(new Claim(CmsClaimTypes.Roles, role.ToString("D")));
        }

        identity.SetScopes(scopes);
        identity.SetAudiences(AuthorizationServer.ManagementAudience);
        identity.SetDestinations(Destinations);
        return identity;
    }

    // What a validated access token becomes on a request: the claims the request bridge reads and nothing of OpenIddict's.
    public static ClaimsPrincipal ForRequest(ClaimsPrincipal token)
    {
        var identity = new ClaimsIdentity(token.Identity?.AuthenticationType ?? "Bearer", CmsClaimTypes.Name, CmsClaimTypes.Roles);
        Add(identity, CmsClaimTypes.Subject, token.GetClaim(Claims.Subject));
        Add(identity, CmsClaimTypes.Name, token.GetClaim(Claims.Name));
        Add(identity, CmsClaimTypes.Kind, token.GetClaim(CmsClaimTypes.Kind));
        Add(identity, CmsClaimTypes.ClientId, token.GetClaim(Claims.ClientId) ?? token.GetPresenters().FirstOrDefault());
        Add(identity, CmsClaimTypes.ClientRole, token.GetClaim(CmsClaimTypes.ClientRole));
        Add(identity, CmsClaimTypes.AuthenticationTime, token.GetClaim(Claims.AuthenticationTime));
        Add(identity, CmsClaimTypes.Session, token.GetAuthorizationId());
        Add(identity, CmsClaimTypes.Token, token.GetTokenId());

        var scopes = token.GetScopes();
        Add(identity, CmsClaimTypes.Scope, scopes.IsDefaultOrEmpty ? null : string.Join(' ', scopes));

        foreach (var role in token.GetClaims(CmsClaimTypes.Roles))
        {
            identity.AddClaim(new Claim(CmsClaimTypes.Roles, role));
        }

        foreach (var method in token.GetClaims(Claims.AuthenticationMethodReference))
        {
            identity.AddClaim(new Claim(CmsClaimTypes.AuthenticationMethods, method));
        }

        return new ClaimsPrincipal(identity);
    }

    // RequestPrincipal joins the values of a claim with spaces.
    public static bool SignedInWithSecondFactor(Principal principal) =>
        principal.Claim(CmsClaimTypes.AuthenticationMethods)?.Split(' ').Contains(MultiFactor, StringComparer.Ordinal) == true;

    // When the user of a bearer token signed in on the hosted pages. A token from before access tokens carried it has none.
    public static DateTimeOffset? SignedInAt(Principal principal) =>
        long.TryParse(principal.Claim(CmsClaimTypes.AuthenticationTime), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    private static IEnumerable<string> Destinations(Claim claim) => claim.Type switch
    {
        Claims.Name when claim.Subject?.HasScope(Scopes.Profile) == true => [OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken],
        Claims.Email when claim.Subject?.HasScope(Scopes.Email) == true => [OpenIddictConstants.Destinations.IdentityToken],
        Claims.AuthenticationMethodReference or Claims.AuthenticationTime => [OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken],
        ServerSession => [OpenIddictConstants.Destinations.IdentityToken],
        Claims.Name or CmsClaimTypes.Kind or CmsClaimTypes.Roles or CmsClaimTypes.ClientRole => [OpenIddictConstants.Destinations.AccessToken],
        _ => [],
    };

    private static void Add(ClaimsIdentity identity, string type, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            identity.AddClaim(new Claim(type, value));
        }
    }
}

// Replaces the principal of a validated access token with the one TokenClaims makes of it, once OpenIddict has checked it.
internal sealed class BearerClaimsHandler : IOpenIddictValidationHandler<ProcessAuthenticationContext>
{
    public static OpenIddictValidationHandlerDescriptor Descriptor { get; } =
        OpenIddictValidationHandlerDescriptor.CreateBuilder<ProcessAuthenticationContext>()
            .UseSingletonHandler<BearerClaimsHandler>()
            .SetOrder(OpenIddictValidationHandlers.ValidateAccessToken.Descriptor.Order + 1_000)
            .SetType(OpenIddictValidationHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(ProcessAuthenticationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.AccessTokenPrincipal is { } principal)
        {
            context.AccessTokenPrincipal = TokenClaims.ForRequest(principal);
        }

        return ValueTask.CompletedTask;
    }
}
