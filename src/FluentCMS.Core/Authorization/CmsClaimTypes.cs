namespace FluentCMS.Core.Authorization;

// The claims an HTTP authentication handler puts on the request's ClaimsPrincipal. The API layer turns them into a Principal.
internal static class CmsClaimTypes
{
    public const string Subject = "sub";
    public const string Name = "name";
    public const string Kind = "fcms_kind";
    public const string Roles = "roles";
    public const string Scope = "scope";
    public const string Sites = "fcms_sites";
    public const string Types = "fcms_types";
    public const string RateLimit = "fcms_rate_limit";

    // The one entry, and the one locale, a preview token reads.
    public const string Entry = "fcms_entry";
    public const string Locale = "fcms_locale";

    // The OAuth client a bearer token was issued to; the request's OperationContext.ClientId.
    public const string ClientId = "client_id";

    // The role of an MCP client that registered itself, on the tokens issued to it: a call through the client is allowed
    // what both the user's roles and this role allow. A claim that names no role leaves the token nothing.
    public const string ClientRole = "fcms_client_role";

    // How a user's bearer token was signed in to, such as "mfa"; a key or a service account has none.
    public const string AuthenticationMethods = "amr";

    // When the user signed in on the hosted pages, in Unix seconds, on a user's bearer token.
    public const string AuthenticationTime = "auth_time";

    // The session, the OpenIddict authorization, a user's bearer token was issued under; it names no token. It stays on the
    // request's ClaimsPrincipal and is not in the Principal, which row rules and plugins read and a scheduled job stores.
    public const string Session = "fcms_session_id";

    // The id of the entry a user's bearer token has in the store, kept out of the Principal in the same way: it tells the
    // tokens of one sign-in from the others of a consent.
    public const string Token = "fcms_token_id";
}
