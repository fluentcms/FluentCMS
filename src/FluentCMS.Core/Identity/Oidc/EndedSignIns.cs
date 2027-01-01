using System.Globalization;
using System.Security.Claims;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Storage;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FluentCMS.Core.Identity.Oidc;

// The sign-ins on the hosted pages that ended before their cookie did, in both pools. A cookie is checked against its
// user's security stamp alone, which is one for all of the user's browsers, so an end that leaves other browsers signed in
// is a token row of the user or member: the sign-ins of one server session, or those of every server session but one, made
// up to a moment. CmsSignInManager.LiveSignInAsync takes no cookie of such a sign-in, and the token endpoint redeems
// nothing that came from one, whatever the status of the token. A later sign-in over the cookie is newer than the end and
// counts, so it goes on in the same server session, whose logout still finds what was issued in it.
// Each end is a row of its own, so two at once never lose one.
//
// A row may go only when nothing of its sign-ins can be accepted again, then or later. No lifetime tells that: a cookie
// expires as it was told when it was issued, whatever the host sets since, and a host may lengthen a lifetime again. What
// holds is that nothing new is issued for an ended sign-in, no cookie (SignInCookieEvents) and no token, so all of it was
// issued by Margin after the end at the latest. So PruneAsync puts in place of a person's old rows one that stays, Issued:
// it refuses every cookie, code and refresh token of the person issued up to then. By the time of a prune, anything else
// that refuses has been idle for longer than every lifetime the host sets, so it is over by itself unless the host
// shortened one.
internal sealed class EndedSignIns(SystemDbContext context, ClientOptions clients, IOptionsMonitor<CookieAuthenticationOptions> cookies, TimeProvider time)
{
    public const string Provider = "[FluentCms.EndedSignIns]";

    // The sign-ins of one server session, without what other apps hold from them: each is a session of its own.
    private const string One = "end";

    // The sign-ins of one server session with everything they gave.
    private const string Whole = "all";

    // What the sign-ins of one server session without the second factor gave; the cookie is the new sign-in's.
    private const string SingleFactor = "pwd";

    // The sign-ins of every server session but one, with everything they gave.
    private const string Others = "keep";

    // Everything of the person that was issued up to a moment: what is left of the ends that were pruned.
    private const string Issued = "old";

    // For what was under way at the end, and for clocks that differ.
    private static readonly TimeSpan Margin = TimeSpan.FromDays(1);

    // The longest a cookie or refresh token issued now is good for without a use. A host may set the life of a cookie itself.
    private TimeSpan LongestLifetime => new[]
    {
        clients.RefreshTokenLifetime,
        cookies.Get(IdentityConstants.ApplicationScheme).ExpireTimeSpan,
        cookies.Get(MemberAuthentication.CookieScheme).ExpireTimeSpan,
    }.Max();

    public Task EndAsync(bool members, Guid id, string serverSession, CancellationToken cancellationToken) => members
        ? EndAsync<CmsMemberToken>(id, One, serverSession, cancellationToken)
        : EndAsync<IdentityUserToken<Guid>>(id, One, serverSession, cancellationToken);

    public Task EndSingleFactorAsync(Guid userId, string serverSession, CancellationToken cancellationToken) =>
        EndAsync<IdentityUserToken<Guid>>(userId, SingleFactor, serverSession, cancellationToken);

    // Every sign-in of the admin user but those of the server session kept, if one is. This end covers what ended before it,
    // but for the session it keeps, so the earlier rows go.
    public async Task EndOthersAsync(Guid userId, string? kept, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync<IdentityUserToken<Guid>>(userId, cancellationToken);
        var own = rows.FindAll(row => row.Kind == Issued || (row.Kind != Others && row.ServerSession == kept));
        await RemoveAsync<IdentityUserToken<Guid>>(userId, rows.FindAll(row => !own.Contains(row)), cancellationToken);
        if (kept is not null && rows.Where(row => row.Kind == Others && row.ServerSession != kept).Max(row => (long?)row.At) is { } before)
        {
            Add<IdentityUserToken<Guid>>(userId, Whole, kept, before);
        }

        Add<IdentityUserToken<Guid>>(userId, Others, kept ?? "", NextEnd(rows.Max(row => (long?)row.At)));
        await context.SaveChangesAsync(cancellationToken);
    }

    // The last moment, a whole second, up to which a sign-in of the server session has ended, or null.
    public async Task<DateTimeOffset?> EndedAtAsync(bool members, Guid id, string? serverSession, CancellationToken cancellationToken) =>
        EndOf(await ReadAsync(members, id, cancellationToken), serverSession) is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    // Whether the sign-in of a cookie has ended: one made at signedInAt in the server session, of a cookie issued at issuedAt.
    public async Task<bool> EndedAsync(bool members, Guid id, string? serverSession, DateTimeOffset signedInAt, DateTimeOffset? issuedAt, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(members, id, cancellationToken);
        return signedInAt.ToUnixTimeSeconds() <= EndOf(rows, serverSession) || IsIssuedBefore(rows, issuedAt);
    }

    // Whether the sign-in a code or refresh token came from has ended. One read by the primary key of the token table. The
    // end of one session by its id leaves the refresh tokens that other apps hold from the same sign-in, but no code, which
    // may have been on its way when the sign-in ended. A token that does not say when its sign-in was counts as before any end.
    public async Task<bool> EndedAsync(bool members, Guid id, ClaimsPrincipal token, bool isCode, CancellationToken cancellationToken)
    {
        var serverSession = token.GetClaim(TokenClaims.ConsentSession) ?? token.GetClaim(TokenClaims.ServerSession) ?? "";
        var multiFactor = token.HasClaim(Claims.AuthenticationMethodReference, TokenClaims.MultiFactor);
        var signedInAt = long.TryParse(token.GetClaim(TokenClaims.SessionStart), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;
        var rows = await ReadAsync(members, id, cancellationToken);
        return IsIssuedBefore(rows, token.GetCreationDate()) || rows.Exists(row => signedInAt <= row.At && row.Kind switch
        {
            Others => row.ServerSession != serverSession,
            One => isCode && row.ServerSession == serverSession,
            SingleFactor => !multiFactor && row.ServerSession == serverSession,
            Whole => row.ServerSession == serverSession,
            _ => false,
        });
    }

    // Puts one row in place of the old ones of each person, in both pools, as the invariant above has it.
    public async Task PruneAsync(CancellationToken cancellationToken)
    {
        var threshold = (time.GetUtcNow() - LongestLifetime - Margin).ToUnixTimeSeconds();
        await PruneAsync<IdentityUserToken<Guid>>(threshold, cancellationToken);
        await PruneAsync<CmsMemberToken>(threshold, cancellationToken);
    }

    // The new row is stored before the old ones go, so that a prune that stops halfway leaves too many and never too few.
    private async Task PruneAsync<TToken>(long threshold, CancellationToken cancellationToken)
        where TToken : IdentityUserToken<Guid>, new()
    {
        var name = NameAt(threshold);
        var due = await context.Set<TToken>().AsNoTracking()
            .Where(token => token.LoginProvider == Provider && token.Name.CompareTo(name) < 0)
            .Select(token => token.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var id in due)
        {
            var old = (await ReadAsync<TToken>(id, cancellationToken)).FindAll(row => row.Kind == Issued || row.At < threshold);
            if (old.Exists(row => row.Kind != Issued))
            {
                Add<TToken>(id, Issued, "", old.Max(row => row.Kind == Issued ? row.At : row.At + (long)Margin.TotalSeconds));
                await context.SaveChangesAsync(cancellationToken);
                await RemoveAsync<TToken>(id, old, cancellationToken);
            }
        }
    }

    private static bool IsIssuedBefore(List<Row> rows, DateTimeOffset? issuedAt) =>
        rows.Exists(row => row.Kind == Issued && (issuedAt is null || issuedAt.Value.ToUnixTimeSeconds() <= row.At));

    // Now, or the second after the end before it: a sign-in that followed that end at once has that second as its time.
    private long NextEnd(long? before) => Math.Max(time.GetUtcNow().ToUnixTimeSeconds(), (before ?? 0) + 1);

    private static long? EndOf(List<Row> rows, string? serverSession) =>
        rows.Where(row => row.Kind is not (SingleFactor or Issued) && (row.Kind == Others) != (row.ServerSession == serverSession)).Max(row => (long?)row.At);

    private async Task EndAsync<TToken>(Guid id, string kind, string serverSession, CancellationToken cancellationToken)
        where TToken : IdentityUserToken<Guid>, new()
    {
        var rows = await ReadAsync<TToken>(id, cancellationToken);
        await RemoveAsync<TToken>(id, rows.FindAll(row => row.Kind == kind && row.ServerSession == serverSession), cancellationToken);
        Add<TToken>(id, kind, serverSession, NextEnd(EndOf(rows, serverSession)));
        await context.SaveChangesAsync(cancellationToken);
    }

    private Task<List<Row>> ReadAsync(bool members, Guid id, CancellationToken cancellationToken) =>
        members ? ReadAsync<CmsMemberToken>(id, cancellationToken) : ReadAsync<IdentityUserToken<Guid>>(id, cancellationToken);

    private async Task<List<Row>> ReadAsync<TToken>(Guid id, CancellationToken cancellationToken)
        where TToken : IdentityUserToken<Guid>
    {
        var stored = await context.Set<TToken>().AsNoTracking()
            .Where(token => token.UserId == id && token.LoginProvider == Provider)
            .Select(token => new { token.Name, token.Value })
            .ToListAsync(cancellationToken);
        return [.. stored.Select(token => Parse(token.Name, token.Value))];
    }

    private async Task RemoveAsync<TToken>(Guid id, List<Row> rows, CancellationToken cancellationToken)
        where TToken : IdentityUserToken<Guid>
    {
        if (rows.Count > 0)
        {
            List<string> names = [.. rows.Select(row => row.Name)];
            await context.Set<TToken>()
                .Where(token => token.UserId == id && token.LoginProvider == Provider && names.Contains(token.Name))
                .ExecuteDeleteAsync(cancellationToken);
        }
    }

    private void Add<TToken>(Guid id, string kind, string serverSession, long at)
        where TToken : IdentityUserToken<Guid>, new() =>
        context.Add(new TToken
        {
            UserId = id,
            LoginProvider = Provider,
            Name = $"{(kind == Issued ? Issued : NameAt(at))}-{Guid.NewGuid():N}",
            Value = string.Create(CultureInfo.InvariantCulture, $"{kind}:{at}:{serverSession}"),
        });

    // The name of an end starts with its time in a fixed number of digits, so that the database can compare it. The row that
    // stays has a letter there, which comes after every digit, so a prune does not find it due.
    private static string NameAt(long at) => at.ToString("D12", CultureInfo.InvariantCulture);

    private static Row Parse(string name, string? value)
    {
        var parts = (value ?? "").Split(':', 3);
        return parts is [One or Whole or SingleFactor or Others or Issued, var at, var serverSession] && long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? new Row(name, parts[0], seconds, serverSession)
            : throw new InvalidOperationException($"The token row {name} of {Provider} cannot be read.");
    }

    private sealed record Row(string Name, string Kind, long At, string ServerSession);
}
