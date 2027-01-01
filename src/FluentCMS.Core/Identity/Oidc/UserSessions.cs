using System.Collections.Immutable;
using System.Security.Claims;
using System.Text.Json;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FluentCMS.Core.Identity.Oidc;

// A session is one sign-in of a user through a client: an OpenIddict authorization, with the refresh tokens that came from it.
internal sealed record UserSession(Guid Id, string? ClientId, string? ClientName, DateTimeOffset? CreatedAt, IReadOnlyList<string> Scopes);

// The session a request came with. A consent is shared by every sign-in through its client, so the session is then the
// consent's tokens that were issued in ServerSession.
internal sealed record CallersSession(string AuthorizationId, string? ServerSession, bool OfConsent);

// The sessions of a user, for the Management API (#2786): the valid authorizations that still hold a token in use, so one
// whose tokens have all expired is over even before the prune job removes it. Revoking one revokes its authorization and
// every token issued under it, so its refresh token is refused at once, and so is an access token on the next request.
// A valid authorization without such a token is no session: it is revoked with the others and never counted. A client with
// RequireConsent issues its tokens under the user's consent, so it is one session, the consent, for all its sign-ins.
internal sealed class UserSessions(
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictApplicationManager applications,
    IOpenIddictTokenManager tokens,
    EndedSignIns signIns,
    TimeProvider time)
{
    // The property of an authorization, or of a token of a consent, that names the server session, the sign-in cookie, it
    // was issued in.
    public const string ServerSessionProperty = "fcms_server_session";

    // Set on an authorization, or a token of a consent, issued from a sign-in with the second factor (amr=mfa).
    public const string MultiFactorProperty = "fcms_mfa";

    // The ad-hoc authorization that OpenIddict would make for a code of the client, marked with the server session the
    // user signed in with, so that the logout of that session finds it, and with whether that sign-in had the second
    // factor. Returns its id.
    public async Task<string> BeginAsync(ClaimsPrincipal principal, object application, string serverSession, CancellationToken cancellationToken = default)
    {
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = await applications.GetIdAsync(application, cancellationToken),
            CreationDate = time.GetUtcNow(),
            Principal = principal,
            Status = Statuses.Valid,
            Subject = principal.GetClaim(Claims.Subject),
            Type = AuthorizationTypes.AdHoc,
        };
        descriptor.Scopes.UnionWith(principal.GetScopes());
        descriptor.Properties[ServerSessionProperty] = JsonSerializer.SerializeToElement(serverSession);
        if (principal.HasClaim(Claims.AuthenticationMethodReference, TokenClaims.MultiFactor))
        {
            descriptor.Properties[MultiFactorProperty] = JsonSerializer.SerializeToElement(true);
        }

        var authorization = await authorizations.CreateAsync(descriptor, cancellationToken);
        return await authorizations.GetIdAsync(authorization, cancellationToken)
            ?? throw new InvalidOperationException("The authorization was stored without an id.");
    }

    // The end of a server session of the user: every valid authorization of the user issued in it, with its tokens. The
    // user's other sessions, and a consent, which is no session's, stay. Without a session id, as for a sign-in from
    // before sessions were marked, nothing ends here. Returns how many live sessions ended.
    public Task<int> EndAsync(string? userId, string? serverSession, CancellationToken cancellationToken = default) =>
        EndAsync(userId, serverSession, singleFactorOnly: false, cancellationToken);

    // A sign-in with the second factor in a server session ends what the session was issued without it (#3228), so that a
    // role that has come to require two-factor holds for the session's access tokens from then on, not only once they
    // expire. What was issued with the second factor stays, as do the user's other sessions.
    // A client with RequireConsent has its codes issued under the consent, so the session's tokens of it are found by the
    // mark ConsentTokenHandler gives them and revoked on their own, the consent left. Returns how many live sessions and
    // tokens of consents ended.
    public async Task<int> EndSingleFactorAsync(string? userId, string? serverSession, CancellationToken cancellationToken = default)
    {
        var ended = await EndAsync(userId, serverSession, singleFactorOnly: true, cancellationToken);
        if (string.IsNullOrEmpty(serverSession) || !Guid.TryParse(userId, out var user))
        {
            return ended;
        }

        List<string> consents = [];
        await foreach (var authorization in authorizations.FindBySubjectAsync(user.ToString("D"), cancellationToken))
        {
            if (await authorizations.HasTypeAsync(authorization, AuthorizationTypes.Permanent, cancellationToken)
                && await authorizations.HasStatusAsync(authorization, Statuses.Valid, cancellationToken)
                && await authorizations.GetIdAsync(authorization, cancellationToken) is { } id)
            {
                consents.Add(id);
            }
        }

        List<object> found = [];
        foreach (var consent in consents)
        {
            found.AddRange(await FindTokensAsync(consent, properties => ServerSessionOf(properties) == serverSession && !IsMultiFactor(properties), cancellationToken));
        }

        if (found.Count > 0)
        {
            await signIns.EndSingleFactorAsync(user, serverSession, cancellationToken);
            ended += await RevokeTokensAsync(found, cancellationToken);
        }

        return ended;
    }

    private async Task<int> EndAsync(string? userId, string? serverSession, bool singleFactorOnly, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(serverSession) || !Guid.TryParse(userId, out var user))
        {
            return 0;
        }

        List<string> ids = [];
        await foreach (var authorization in authorizations.FindBySubjectAsync(user.ToString("D"), cancellationToken))
        {
            if (!await authorizations.HasStatusAsync(authorization, Statuses.Valid, cancellationToken))
            {
                continue;
            }

            var properties = await authorizations.GetPropertiesAsync(authorization, cancellationToken);
            if (ServerSessionOf(properties) == serverSession
                && !(singleFactorOnly && IsMultiFactor(properties))
                && await authorizations.GetIdAsync(authorization, cancellationToken) is { } id)
            {
                ids.Add(id);
            }
        }

        var ended = 0;
        foreach (var id in ids)
        {
            ended += await RevokeAuthorizationAsync(id, cancellationToken) ? 1 : 0;
        }

        return ended;
    }

    public async Task<IReadOnlyList<UserSession>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        List<UserSession> sessions = [];
        await foreach (var authorization in authorizations.FindBySubjectAsync(userId.ToString("D"), cancellationToken))
        {
            if (await authorizations.HasStatusAsync(authorization, Statuses.Valid, cancellationToken)
                && await HasLiveTokenAsync(authorization, cancellationToken))
            {
                sessions.Add(await DescribeAsync(authorization, cancellationToken));
            }
        }

        return [.. sessions.OrderByDescending(session => session.CreatedAt)];
    }

    // One session of a user or member by its id, and the browser's sign-in it was issued in, so that the browser gets no new
    // tokens without a password. Other sessions issued in that sign-in stay, each ended by its own id or with the logout of
    // the browser. A consent ends with every sign-in its live tokens were issued in. One whose tokens were over since it was
    // listed ends as well, and counts. False when the user has no such session, or it ended already.
    public async Task<bool> RevokeAsync(Guid userId, Guid sessionId, bool members, CancellationToken cancellationToken = default)
    {
        var id = sessionId.ToString("D");
        var authorization = await authorizations.FindByIdAsync(id, cancellationToken);
        if (authorization is null
            || await authorizations.GetSubjectAsync(authorization, cancellationToken) != userId.ToString("D")
            || !await authorizations.HasStatusAsync(authorization, Statuses.Valid, cancellationToken))
        {
            return false;
        }

        HashSet<string> serverSessions = new(StringComparer.Ordinal);
        if (ServerSessionOf(await authorizations.GetPropertiesAsync(authorization, cancellationToken)) is { } own)
        {
            serverSessions.Add(own);
        }

        await foreach (var token in tokens.FindByAuthorizationIdAsync(id, cancellationToken))
        {
            if (await IsLiveAsync(token, cancellationToken) && ServerSessionOf(await tokens.GetPropertiesAsync(token, cancellationToken)) is { } marked)
            {
                serverSessions.Add(marked);
            }
        }

        // The sign-ins first, so that none gives a session while the others are revoked.
        foreach (var serverSession in serverSessions)
        {
            await signIns.EndAsync(members, userId, serverSession, cancellationToken);
        }

        var revoked = await authorizations.TryRevokeAsync(authorization, cancellationToken);
        await tokens.RevokeByAuthorizationIdAsync(id, cancellationToken);
        return revoked;
    }

    // Every valid authorization of the user, with its tokens, so that its access tokens stop at once too. Returns how many of
    // them were sessions, as the list shows them.
    public Task<int> RevokeAllAsync(Guid userId, CancellationToken cancellationToken = default) =>
        RevokeAllAsync(userId, keep: null, cancellationToken);

    // The same for an admin user who keeps the session the request came with: every other session ends, and every sign-in on
    // the hosted pages but the one of that session.
    public async Task<int> EndOthersAsync(Guid userId, CallersSession keep, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keep);

        await signIns.EndOthersAsync(userId, keep.ServerSession, cancellationToken);
        return await RevokeAllAsync(userId, keep, cancellationToken);
    }

    // The session of a request by the ids of its bearer token and the authorization of it, or null when it cannot be told
    // from the user's others: no such authorization, or a consent's token from before those were marked.
    public async Task<CallersSession?> CallersAsync(Guid userId, string? authorizationId, string? tokenId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(authorizationId)
            || await authorizations.FindByIdAsync(authorizationId, cancellationToken) is not { } authorization
            || await authorizations.GetSubjectAsync(authorization, cancellationToken) != userId.ToString("D"))
        {
            return null;
        }

        if (!await authorizations.HasTypeAsync(authorization, AuthorizationTypes.Permanent, cancellationToken))
        {
            return new CallersSession(authorizationId, ServerSessionOf(await authorizations.GetPropertiesAsync(authorization, cancellationToken)), OfConsent: false);
        }

        return !string.IsNullOrEmpty(tokenId)
            && await tokens.FindByIdAsync(tokenId, cancellationToken) is { } token
            && ServerSessionOf(await tokens.GetPropertiesAsync(token, cancellationToken)) is { } serverSession
                ? new CallersSession(authorizationId, serverSession, OfConsent: true)
                : null;
    }

    // Whether the user holds a session, as the list shows them, or a token of none, as a direct login's are.
    public async Task<bool> HasLiveAsync(Guid userId, CancellationToken cancellationToken)
    {
        List<object> live = [];
        await foreach (var token in tokens.FindBySubjectAsync(userId.ToString("D"), cancellationToken))
        {
            if (await IsLiveAsync(token, cancellationToken))
            {
                live.Add(token);
            }
        }

        foreach (var token in live)
        {
            if (await tokens.GetAuthorizationIdAsync(token, cancellationToken) is not { } id
                || (await authorizations.FindByIdAsync(id, cancellationToken) is { } authorization
                    && await authorizations.HasStatusAsync(authorization, Statuses.Valid, cancellationToken)))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<int> RevokeAllAsync(Guid userId, CallersSession? keep, CancellationToken cancellationToken)
    {
        List<string> ids = [];
        await foreach (var authorization in authorizations.FindBySubjectAsync(userId.ToString("D"), cancellationToken))
        {
            if (await authorizations.HasStatusAsync(authorization, Statuses.Valid, cancellationToken)
                && await authorizations.GetIdAsync(authorization, cancellationToken) is { } id)
            {
                ids.Add(id);
            }
        }

        var ended = 0;
        foreach (var id in ids)
        {
            if (keep is null || !string.Equals(id, keep.AuthorizationId, StringComparison.OrdinalIgnoreCase))
            {
                ended += await RevokeAuthorizationAsync(id, cancellationToken) ? 1 : 0;
            }
            else if (keep.OfConsent)
            {
                var others = await FindTokensAsync(id, properties => ServerSessionOf(properties) != keep.ServerSession, cancellationToken);
                ended += await RevokeTokensAsync(others, cancellationToken) > 0 ? 1 : 0;
            }
        }

        return ended;
    }

    // Whether the authorization was a session, one with a live token, and is revoked now.
    private async Task<bool> RevokeAuthorizationAsync(string id, CancellationToken cancellationToken)
    {
        if (await authorizations.FindByIdAsync(id, cancellationToken) is not { } authorization)
        {
            return false;
        }

        var live = await HasLiveTokenAsync(authorization, cancellationToken);
        var revoked = await authorizations.TryRevokeAsync(authorization, cancellationToken);
        await tokens.RevokeByAuthorizationIdAsync(id, cancellationToken);
        return live && revoked;
    }

    // The tokens of the authorization whose properties match and that are not revoked yet: a redeemed refresh token is among
    // them, since OpenIddict takes it again until its reuse leeway is over.
    private async Task<List<object>> FindTokensAsync(string authorizationId, Func<ImmutableDictionary<string, JsonElement>, bool> matches, CancellationToken cancellationToken)
    {
        List<object> found = [];
        await foreach (var token in tokens.FindByAuthorizationIdAsync(authorizationId, cancellationToken))
        {
            if (!await tokens.HasStatusAsync(token, Statuses.Revoked, cancellationToken) && matches(await tokens.GetPropertiesAsync(token, cancellationToken)))
            {
                found.Add(token);
            }
        }

        return found;
    }

    // Revokes the tokens and returns how many of them were live.
    private async Task<int> RevokeTokensAsync(List<object> found, CancellationToken cancellationToken)
    {
        var ended = 0;
        foreach (var token in found)
        {
            var live = await IsLiveAsync(token, cancellationToken);
            ended += await tokens.TryRevokeAsync(token, cancellationToken) && live ? 1 : 0;
        }

        return ended;
    }

    private async Task<bool> HasLiveTokenAsync(object authorization, CancellationToken cancellationToken)
    {
        var id = await authorizations.GetIdAsync(authorization, cancellationToken) ?? "";
        await foreach (var token in tokens.FindByAuthorizationIdAsync(id, cancellationToken))
        {
            if (await IsLiveAsync(token, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> IsLiveAsync(object token, CancellationToken cancellationToken) =>
        await tokens.HasStatusAsync(token, Statuses.Valid, cancellationToken)
        && (await tokens.GetExpirationDateAsync(token, cancellationToken) is not { } expires || expires > time.GetUtcNow());

    private static string? ServerSessionOf(ImmutableDictionary<string, JsonElement> properties) =>
        properties.TryGetValue(ServerSessionProperty, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsMultiFactor(ImmutableDictionary<string, JsonElement> properties) =>
        properties.TryGetValue(MultiFactorProperty, out var value) && value.ValueKind == JsonValueKind.True;

    private async Task<UserSession> DescribeAsync(object authorization, CancellationToken cancellationToken)
    {
        var id = Guid.Parse(await authorizations.GetIdAsync(authorization, cancellationToken) ?? "");
        string? clientId = null;
        string? clientName = null;
        if (await authorizations.GetApplicationIdAsync(authorization, cancellationToken) is { } applicationId
            && await applications.FindByIdAsync(applicationId, cancellationToken) is { } application)
        {
            clientId = await applications.GetClientIdAsync(application, cancellationToken);
            clientName = await applications.GetDisplayNameAsync(application, cancellationToken);
        }

        var scopes = await authorizations.GetScopesAsync(authorization, cancellationToken);
        return new UserSession(id, clientId, clientName, await authorizations.GetCreationDateAsync(authorization, cancellationToken), [.. scopes]);
    }
}
