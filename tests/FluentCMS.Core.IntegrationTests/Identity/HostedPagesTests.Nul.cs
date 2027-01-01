using System.Net;
using System.Text;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Identity;

// The character U+0000 on the hosted pages and at the paths of a provider (#4362): PostgreSQL fails on a query with it, and the
// form reader of ASP.NET Core throws for an encoded one.
public sealed partial class HostedPagesTests
{
    [Theory]
    [InlineData("POST")]
    [InlineData("GET")]
    public async Task ASignOutOfAProviderWhoseFormCannotBeReadIsRefused(string method)
    {
        var ann = FakeIdentity.Of(UniqueAddress("ann")) with { Sid = "idp-session-" + Guid.NewGuid().ToString("N") };
        using var browser = await ProviderSignInAsync(_sso, _idp, ann, Corp);
        using var form = new StringContent("sid=a%00b&iss=c", Encoding.ASCII, "application/x-www-form-urlencoded");

        using var refused = await browser.SendAsync(new HttpMethod(method), $"/account/sso/{Corp}/signout", form);

        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        browser.HasCookie(SignInCookie).ShouldBeTrue();
    }

    [Fact]
    public async Task ACallbackOfAProviderWhoseFormCannotBeReadIsAFailedSignIn()
    {
        using var browser = new HostedPagesBrowser(_sso, "10.3.9.1");
        using var form = new StringContent("code=a%00b&state=c", Encoding.ASCII, "application/x-www-form-urlencoded");

        using var back = await browser.SendAsync(HttpMethod.Post, $"/account/sso/{Corp}", form);

        back.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        back.Headers.Location!.OriginalString.ShouldBe("/account/login?Status=external-failed");
    }

    [Fact]
    public async Task ASubjectOfAProviderWithTheCharacterIsAFailedSignIn()
    {
        using var browser = new HostedPagesBrowser(_sso, "10.3.9.2");

        using var back = await SignInWithProviderAsync(browser, _idp, FakeIdentity.Of(UniqueAddress("nul")) with { Subject = "a\0b" });

        back.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        back.Headers.Location!.OriginalString.ShouldContain("Status=external-failed");
    }

    [Fact]
    public async Task AConsentForAClientWithTheCharacterInItsNameIsForNoClient()
    {
        var editor = await CreateUserAsync(_host);
        using var browser = new HostedPagesBrowser(_host);
        await SignInAsync(browser, editor.Email);

        using var refused = await browser.GetAsync("/account/consent?client_id=a%00b&scope=openid");

        refused.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        refused.Headers.Location!.OriginalString.ShouldBe("/account/error?error=invalid_request");
    }
}
