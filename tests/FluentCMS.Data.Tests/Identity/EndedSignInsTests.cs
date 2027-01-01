using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
