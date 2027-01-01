using System.Globalization;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Identity.Oidc;

// The sign-ins on the hosted pages that ended before their cookie did, in both pools. A cookie is checked against its
// user's security stamp alone, which is one for all of the user's browsers, so an end that leaves other browsers signed in
// is a token row of the user or member: the sign-ins of one server session, or those of every server session but one, made
// up to a moment. CmsSignInManager.LiveSignInAsync takes no cookie of such a sign-in. A later sign-in over the cookie is
// newer than the end and counts, so it goes on in the same server session, whose logout still finds what was issued in it.
// Each end is a row of its own, so two at once never lose one.
internal sealed class EndedSignIns(SystemDbContext context, TimeProvider time)
{
    public const string Provider = "[FluentCms.EndedSignIns]";

    private const string One = "end";
    private const string Others = "keep";

    public Task EndAsync(bool members, Guid id, string serverSession, CancellationToken cancellationToken) => members
        ? EndAsync<CmsMemberToken>(id, serverSession, cancellationToken)
        : EndAsync<IdentityUserToken<Guid>>(id, serverSession, cancellationToken);

    // Every sign-in of the admin user but those of the server session kept, if one is. This end covers what ended before it,
    // but for the session it keeps, so the earlier rows go.
    public async Task EndOthersAsync(Guid userId, string? kept, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync<IdentityUserToken<Guid>>(userId, cancellationToken);
        await RemoveAsync<IdentityUserToken<Guid>>(userId, rows, cancellationToken);
        if (kept is not null && EndOf(rows, kept) is { } before)
        {
            Add<IdentityUserToken<Guid>>(userId, One, kept, before);
        }

        Add<IdentityUserToken<Guid>>(userId, Others, kept ?? "", NextEnd(rows.Max(row => (long?)row.At)));
        await context.SaveChangesAsync(cancellationToken);
    }

    // The last moment, a whole second, up to which a sign-in of the server session has ended, or null.
    public async Task<DateTimeOffset?> EndedAtAsync(bool members, Guid id, string? serverSession, CancellationToken cancellationToken)
    {
        var rows = members ? await ReadAsync<CmsMemberToken>(id, cancellationToken) : await ReadAsync<IdentityUserToken<Guid>>(id, cancellationToken);
        return EndOf(rows, serverSession) is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    }

    // Now, or the second after the end before it: a sign-in that followed that end at once has that second as its time.
    private long NextEnd(long? before) => Math.Max(time.GetUtcNow().ToUnixTimeSeconds(), (before ?? 0) + 1);

    private static long? EndOf(List<Row> rows, string? serverSession) =>
        rows.Where(row => (row.Kind == Others) != (row.ServerSession == serverSession)).Max(row => (long?)row.At);

    private async Task EndAsync<TToken>(Guid id, string serverSession, CancellationToken cancellationToken)
        where TToken : IdentityUserToken<Guid>, new()
    {
        var rows = await ReadAsync<TToken>(id, cancellationToken);
        var earlier = rows.FindAll(row => row.Kind == One && row.ServerSession == serverSession);
        await RemoveAsync<TToken>(id, earlier, cancellationToken);
        Add<TToken>(id, One, serverSession, NextEnd(EndOf(rows, serverSession)));
        await context.SaveChangesAsync(cancellationToken);
    }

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
            Name = Guid.NewGuid().ToString("N"),
            Value = string.Create(CultureInfo.InvariantCulture, $"{kind}:{at}:{serverSession}"),
        });

    private static Row Parse(string name, string? value)
    {
        var parts = (value ?? "").Split(':', 3);
        return parts is [One or Others, var at, var serverSession] && long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? new Row(name, parts[0], seconds, serverSession)
            : throw new InvalidOperationException($"The token row {name} of {Provider} cannot be read.");
    }

    private sealed record Row(string Name, string Kind, long At, string ServerSession);
}
