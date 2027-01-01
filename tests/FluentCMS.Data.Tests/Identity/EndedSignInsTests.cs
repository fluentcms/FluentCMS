using System.Security.Claims;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.Storage;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;

namespace FluentCMS.Data.Tests.Identity;

// The ends of sign-ins on the hosted pages, kept as token rows of the user or member, on every provider (#3997).
public sealed class EndedSignInsTests : IDisposable
{
    private const string Laptop = "1111111111114111a111111111111111";
    private const string Phone = "2222222222224222a222222222222222";

    private readonly IdentityFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEndOfOneServerSessionIsThatSessionsOfThatUserAlone(bool members)
    {
        var (ann, bob) = (await PersonAsync(members, "ann"), await PersonAsync(members, "bob"));

        await EndAsync(signIns => signIns.EndAsync(members, ann, Laptop, Token));

        (await EndedAtAsync(members, ann, Laptop)).ShouldBe(Start);
        (await EndedAtAsync(members, ann, Phone)).ShouldBeNull();
        (await EndedAtAsync(members, ann, null)).ShouldBeNull();
        (await EndedAtAsync(members, bob, Laptop)).ShouldBeNull();

        // A later end of the session takes the place of the earlier one.
        _fixture.Clock.Advance(TimeSpan.FromHours(1));
        await EndAsync(signIns => signIns.EndAsync(members, ann, Laptop, Token));
        (await EndedAtAsync(members, ann, Laptop)).ShouldBe(Start.AddHours(1));
        Rows(members, ann).ShouldBe(1);

        // One in the same second is a second later, as is a sign-in made between the two.
        await EndAsync(signIns => signIns.EndAsync(members, ann, Laptop, Token));
        (await EndedAtAsync(members, ann, Laptop)).ShouldBe(Start.AddHours(1).AddSeconds(1));
    }

    [Fact]
    public async Task AnEndOfTheOthersLeavesTheSessionItKeepsAndWhatEndedItBefore()
    {
        var ann = await PersonAsync(members: false, "ann");

        await EndAsync(signIns => signIns.EndOthersAsync(ann, Laptop, Token));
        (await EndedAtAsync(members: false, ann, Laptop)).ShouldBeNull();
        (await EndedAtAsync(members: false, ann, Phone)).ShouldBe(Start);
        (await EndedAtAsync(members: false, ann, null)).ShouldBe(Start);

        // The phone signed in again and keeps itself: the laptop ends, and the phone's earlier end still holds.
        _fixture.Clock.Advance(TimeSpan.FromHours(1));
        await EndAsync(signIns => signIns.EndOthersAsync(ann, Phone, Token));
        (await EndedAtAsync(members: false, ann, Laptop)).ShouldBe(Start.AddHours(1));
        (await EndedAtAsync(members: false, ann, Phone)).ShouldBe(Start);
        Rows(members: false, ann).ShouldBe(2);

        // However often it ends the others, the rows stay as few. Without a session to keep, each one ends.
        _fixture.Clock.Advance(TimeSpan.FromHours(1));
        await EndAsync(signIns => signIns.EndOthersAsync(ann, Phone, Token));
        Rows(members: false, ann).ShouldBe(2);
        await EndAsync(signIns => signIns.EndOthersAsync(ann, null, Token));
        (await EndedAtAsync(members: false, ann, Phone)).ShouldBe(Start.AddHours(2).AddSeconds(1));
        Rows(members: false, ann).ShouldBe(1);
    }

    // The cookie and the refresh token last 14 days here, and a day is added for what was under way at the end.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThePruneLeavesOneRowThatRefusesWhatWasIssuedByTheEnd(bool members)
    {
        var ann = await PersonAsync(members, "ann");
        await EndAsync(signIns => signIns.EndAsync(members, ann, Laptop, Token));
        _fixture.Clock.Advance(TimeSpan.FromDays(1));
        await EndAsync(signIns => signIns.EndAsync(members, ann, Phone, Token));

        _fixture.Clock.Advance(TimeSpan.FromDays(14));
        await EndAsync(signIns => signIns.PruneAsync(Token));
        Rows(members, ann).ShouldBe(2);

        _fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        await EndAsync(signIns => signIns.PruneAsync(Token));
        Rows(members, ann).ShouldBe(2);
        (await EndedAtAsync(members, ann, Laptop)).ShouldBeNull();
        (await EndedAtAsync(members, ann, Phone)).ShouldBe(Start.AddDays(1));
        await IssuedByIsOverAsync(Start.AddDays(1));

        // The next prune moves that one row on, one with nothing to do leaves it, and it is never due itself.
        _fixture.Clock.Advance(TimeSpan.FromDays(1));
        await EndAsync(signIns => signIns.PruneAsync(Token));
        Rows(members, ann).ShouldBe(1);
        await IssuedByIsOverAsync(Start.AddDays(2));
        _fixture.Clock.Advance(TimeSpan.FromDays(400));
        await EndAsync(signIns => signIns.PruneAsync(Token));
        Rows(members, ann).ShouldBe(1);
        await IssuedByIsOverAsync(Start.AddDays(2));

        // An end of the others takes the place of other ends, not of this.
        if (!members)
        {
            await EndAsync(signIns => signIns.EndOthersAsync(ann, Laptop, Token));
            Rows(members, ann).ShouldBe(2);
            await IssuedByIsOverAsync(Start.AddDays(2));
        }

        // Whatever server session it names and whenever it says that its sign-in was. One that does not say when it was
        // issued is over too.
        async Task IssuedByIsOverAsync(DateTimeOffset last)
        {
            (await OverAsync(last)).ShouldBe((true, true));
            (await OverAsync(null)).ShouldBe((true, true));
            (await OverAsync(last.AddSeconds(1))).ShouldBe((false, false));
        }

        async Task<(bool Cookie, bool Token)> OverAsync(DateTimeOffset? issuedAt)
        {
            var signedInAt = Start.AddYears(10);
            var token = new ClaimsPrincipal(new ClaimsIdentity()
                .SetClaim(TokenClaims.ConsentSession, Laptop)
                .SetClaim(TokenClaims.SessionStart, signedInAt.ToUnixTimeSeconds()));
            token.SetCreationDate(issuedAt);
            return (
                await _fixture.WithAsync(services => services.GetRequiredService<EndedSignIns>().EndedAsync(members, ann, Laptop, signedInAt, issuedAt, Token)),
                await _fixture.WithAsync(services => services.GetRequiredService<EndedSignIns>().EndedAsync(members, ann, token, isCode: false, Token)));
        }
    }

    // A host may set the life of its sign-in cookie itself, longer than the lifetimes of FluentCMS.
    [Fact]
    public async Task ThePruneWaitsForTheLifeTheHostGaveTheCookie()
    {
        var ann = await PersonAsync(members: false, "ann");
        await EndAsync(signIns => signIns.EndAsync(members: false, ann, Laptop, Token));
        _fixture.Clock.Advance(TimeSpan.FromDays(31));

        await PruneAsync(cookieLife: TimeSpan.FromDays(30));
        (await EndedAtAsync(members: false, ann, Laptop)).ShouldBe(Start);
        await PruneAsync(cookieLife: TimeSpan.FromDays(29));
        (await EndedAtAsync(members: false, ann, Laptop)).ShouldBeNull();

        Task PruneAsync(TimeSpan cookieLife) => _fixture.WithAsync(async services =>
        {
            services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme).ExpireTimeSpan = cookieLife;
            await services.GetRequiredService<EndedSignIns>().PruneAsync(Token);
            return true;
        });
    }

    // An end that cannot be stored leaves the ends before it.
    [Fact]
    public async Task AnEndThatFailsLosesNoEarlierEnd()
    {
        var ann = await PersonAsync(members: false, "ann");
        await EndAsync(signIns => signIns.EndAsync(members: false, ann, Laptop, Token));
        await EndAsync(signIns => signIns.EndAsync(members: false, ann, Phone, Token));

        await FailAsync(signIns => signIns.EndAsync(members: false, ann, Laptop, Token));
        await FailAsync(signIns => signIns.EndOthersAsync(ann, null, Token));

        (await EndedAtAsync(members: false, ann, Laptop)).ShouldBe(Start);
        (await EndedAtAsync(members: false, ann, Phone)).ShouldBe(Start);

        Task FailAsync(Func<EndedSignIns, Task> end) => _fixture.WithAsync(async services =>
        {
            services.GetRequiredService<SystemDbContext>().SavingChanges += (_, _) => throw new InvalidOperationException("The database is away.");
            await Should.ThrowAsync<InvalidOperationException>(() => end(services.GetRequiredService<EndedSignIns>()));
            return true;
        });
    }

    // What the token endpoint asks. The end of one server session by its id leaves the refresh tokens of other apps, and the
    // end of the others keeps an earlier end of the session it keeps.
    [Fact]
    public async Task ATokenIsOverWithTheSignInItCameFrom()
    {
        var ann = await PersonAsync(members: false, "ann");

        await EndAsync(signIns => signIns.EndAsync(members: false, ann, Laptop, Token));
        (await OverAsync(Laptop, Start, isCode: true)).ShouldBeTrue();
        (await OverAsync(Laptop, Start, isCode: false)).ShouldBeFalse();
        (await OverAsync(Laptop, Start.AddSeconds(1), isCode: true)).ShouldBeFalse();
        (await OverAsync(Phone, Start, isCode: true)).ShouldBeFalse();

        await EndAsync(signIns => signIns.EndSingleFactorAsync(ann, Phone, Token));
        (await OverAsync(Phone, Start, isCode: false)).ShouldBeTrue();
        (await OverAsync(Phone, Start, isCode: false, "mfa")).ShouldBeFalse();
        (await EndedAtAsync(members: false, ann, Phone)).ShouldBeNull();

        await EndAsync(signIns => signIns.EndOthersAsync(ann, Laptop, Token));
        (await OverAsync(Phone, Start, isCode: false, "mfa")).ShouldBeTrue();
        (await OverAsync(null, Start, isCode: false)).ShouldBeTrue();
        (await OverAsync(Laptop, Start, isCode: false)).ShouldBeFalse();

        _fixture.Clock.Advance(TimeSpan.FromHours(1));
        await EndAsync(signIns => signIns.EndOthersAsync(ann, Phone, Token));
        (await OverAsync(Phone, Start, isCode: false, "mfa")).ShouldBeTrue();
        (await OverAsync(Phone, Start.AddMinutes(1), isCode: false)).ShouldBeFalse();
        (await OverAsync(Laptop, Start.AddHours(1), isCode: false)).ShouldBeTrue();

        Task<bool> OverAsync(string? serverSession, DateTimeOffset signedInAt, bool isCode, string method = "pwd")
        {
            var identity = new ClaimsIdentity()
                .SetClaim(TokenClaims.ConsentSession, serverSession)
                .SetClaim(TokenClaims.SessionStart, signedInAt.ToUnixTimeSeconds())
                .SetClaims(OpenIddictConstants.Claims.AuthenticationMethodReference, [method]);
            return _fixture.WithAsync(services => services.GetRequiredService<EndedSignIns>().EndedAsync(members: false, ann, new ClaimsPrincipal(identity), isCode, Token));
        }
    }

    private async Task<Guid> PersonAsync(bool members, string name)
    {
        if (!members)
        {
            return (await _fixture.CreateUserAsync(name)).Id;
        }

        var member = new CmsMember { Email = $"{name}@example.com" };
        Succeeded(await _fixture.WithAsync(services => services.GetRequiredService<MemberManager>().CreateAsync(member)));
        return member.Id;
    }

    private Task<bool> EndAsync(Func<EndedSignIns, Task> end) => _fixture.WithAsync(async services =>
    {
        await end(services.GetRequiredService<EndedSignIns>());
        return true;
    });

    private Task<DateTimeOffset?> EndedAtAsync(bool members, Guid id, string? serverSession) =>
        _fixture.WithAsync(services => services.GetRequiredService<EndedSignIns>().EndedAtAsync(members, id, serverSession, Token));

    private int Rows(bool members, Guid id) => _fixture.Read(context => members ? Count<CmsMemberToken>(context, id) : Count<IdentityUserToken<Guid>>(context, id));

    private static int Count<TToken>(SystemDbContext context, Guid id)
        where TToken : IdentityUserToken<Guid> =>
        context.Set<TToken>().AsNoTracking().Count(token => token.UserId == id && token.LoginProvider == EndedSignIns.Provider);
}
