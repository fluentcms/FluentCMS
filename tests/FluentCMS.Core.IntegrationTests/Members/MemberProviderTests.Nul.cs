using System.Net;
using System.Text;
using FluentCMS.Core.IntegrationTests.Identity;
using Shouldly;
using Xunit;
using static FluentCMS.Core.IntegrationTests.Members.MemberProviderFixture;

namespace FluentCMS.Core.IntegrationTests.Members;

// The character U+0000 at the paths of a member provider (#4362), as HostedPagesTests has it for the admin pool.
public sealed partial class MemberProviderTests
{
    [Fact]
    public async Task ASignOutWhoseFormCannotBeReadIsRefused()
    {
        using var browser = new HostedPagesBrowser(fixture.Host, "10.7.9.61");
        using var form = new StringContent("sid=a%00b&iss=c", Encoding.ASCII, "application/x-www-form-urlencoded");

        using var refused = await browser.SendAsync(HttpMethod.Post, $"/account/members/sso/{Corp}/signout", form);

        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ASubjectWithTheCharacterSignsNobodyIn()
    {
        var address = MemberFixture.NewAddress();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.7.9.62");

        using var back = await SignInWithAsync(browser, Corp, new FakeAccount("a\0b", address));
        (await DecideAsync(browser, back)).ShouldContain("Status=external-failed");

        browser.HasCookie(MemberCookie).ShouldBeFalse();
        (await MemberAsync(fixture.Host, address)).ShouldBeNull();
    }
}
