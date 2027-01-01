using System.Net;
using System.Text.Json;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.IntegrationTests.Management;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Identity;

// The end of one session and of a user's own others ends the sign-in on the hosted pages too, in the browsers it concerns
// (#3997). The end of every session of another user is in IdentityEndpointsTests.
public sealed partial class HostedPagesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndingOneSessionEndsTheSignInOfItsBrowserAndNoOther(bool own)
    {
        using var admin = await _host.AsUserAsync(await _host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));
        var editor = await CreateUserAsync(_host);
        using var browser = new HostedPagesBrowser(_host, own ? "10.10.0.1" : "10.10.0.2");
        using var otherDevice = new HostedPagesBrowser(_host, own ? "10.10.0.3" : "10.10.0.4");
        await SignInAsync(browser, editor.Email);
        var tokens = await CodeFlowAsync(_host, browser);
        var session = (await SessionIdsAsync(admin, editor)).ShouldHaveSingleItem();
        var secondApp = await CodeFlowAsync(_host, browser);
        await SignInAsync(otherDevice, editor.Email);
        var other = await CodeFlowAsync(_host, otherDevice);

        using var self = WithToken(_host, Text(other, "access_token"));
        (await AdminFixture.SendAsync(own ? self : admin, HttpMethod.Delete, own ? $"me/sessions/{session}" : $"users/{editor.Id:D}/sessions/{session}")).Status.ShouldBe(HttpStatusCode.NoContent);

        (await RefusedAsync(_host, Text(tokens, "refresh_token"))).ShouldBe("invalid_grant");
        (await MeAsync(_host, Text(tokens, "access_token"))).ShouldBe(HttpStatusCode.Unauthorized);
        (await SilentlyAsync(browser)).ShouldContain("error=login_required");
        using (var asked = await browser.GetAsync(AuthorizeRequest.For(FluentCmsTestHost.OAuthClientId, FluentCmsTestHost.OAuthRedirectUri).Url))
        {
            asked.Headers.Location!.OriginalString.ShouldContain("/account/login?");
        }

        // What another app got in that browser is a session of its own, and so is the other device's sign-in.
        (await MeAsync(_host, Text(secondApp, "access_token"))).ShouldBe(HttpStatusCode.OK);
        (await SilentlyAsync(otherDevice)).ShouldContain("?code=");
        (await RotatedAsync(_host, Text(other, "refresh_token"))).ShouldNotBeNullOrEmpty();

        // The user signs in again in the same second, and the browser's logout still ends what was left there.
        await SignInAsync(browser, editor.Email);
        (await SilentlyAsync(browser)).ShouldContain("?code=");
        await SignOutAsync(browser);
        (await RefusedAsync(_host, Text(secondApp, "refresh_token"))).ShouldBe("invalid_grant");
    }

    [Fact]
    public async Task AUserWhoEndsItsOtherSessionsSignsOutEveryOtherBrowserAndKeepsThisOne()
    {
        var user = await CreateUserAsync(_host, BuiltInRoles.SuperAdminName);
        using var browser = new HostedPagesBrowser(_host, "10.10.0.5");
        using var otherDevice = new HostedPagesBrowser(_host, "10.10.0.6");
        await SignInAsync(browser, user.Email);
        await SignInAsync(otherDevice, user.Email);
        var tokens = await CodeFlowAsync(_host, browser);
        var other = await CodeFlowAsync(_host, otherDevice);

        using var self = WithToken(_host, Text(tokens, "access_token"));
        var path = $"users/{user.Id:D}/sessions";
        (await AdminFixture.SendAsync(self, HttpMethod.Delete, path)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await RefusedAsync(_host, Text(other, "refresh_token"))).ShouldBe("invalid_grant");
        (await SilentlyAsync(otherDevice)).ShouldContain("error=login_required");
        (await SilentlyAsync(browser)).ShouldContain("?code=");
        (await RotatedAsync(_host, Text(tokens, "refresh_token"))).ShouldNotBeNullOrEmpty();

        // The other device signs in again and is ended again; a browser whose own session ended is not back by it.
        await SignInAsync(otherDevice, user.Email);
        (await SilentlyAsync(otherDevice)).ShouldContain("?code=");
        (await AdminFixture.SendAsync(self, HttpMethod.Delete, path)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await SilentlyAsync(otherDevice)).ShouldContain("error=login_required");
        (await SilentlyAsync(browser)).ShouldContain("?code=");
    }

    // All sign-ins through a client with RequireConsent are one session, the consent. A user who ends the others from such a
    // client keeps the tokens of the sign-in it calls with alone.
    [Fact]
    public async Task AUserWhoEndsItsOtherSessionsFromAConsentClientKeepsTheTokensOfThisSignInAlone()
    {
        var user = await CreateUserAsync(_host, BuiltInRoles.SuperAdminName);
        using var browser = new HostedPagesBrowser(_host, "10.10.0.7");
        using var otherDevice = new HostedPagesBrowser(_host, "10.10.0.8");
        await SignInAsync(browser, user.Email);
        await SignInAsync(otherDevice, user.Email);
        var tokens = await ThirdPartyRefreshAsync(Text(await ConsentFlowAsync(browser), "refresh_token"));
        var other = await ConsentFlowAsync(otherDevice);
        var otherRenewed = await ThirdPartyRefreshAsync(Text(other, "refresh_token"));

        using var self = WithToken(_host, Text(tokens, "access_token"));
        var path = $"users/{user.Id:D}/sessions";
        var consent = (await SessionIdsAsync(self, user)).ShouldHaveSingleItem();
        (await AdminFixture.SendAsync(self, HttpMethod.Delete, path)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await MeAsync(_host, Text(other, "access_token"))).ShouldBe(HttpStatusCode.Unauthorized);
        (await MeAsync(_host, Text(otherRenewed, "access_token"))).ShouldBe(HttpStatusCode.Unauthorized);
        (await ThirdPartyRefreshRefusedAsync(Text(otherRenewed, "refresh_token"))).ShouldBe("invalid_grant");
        (await SilentlyAsync(otherDevice)).ShouldContain("error=login_required");
        (await SilentlyAsync(browser)).ShouldContain("?code=");
        (await MeAsync(_host, Text(tokens, "access_token"))).ShouldBe(HttpStatusCode.OK);
        (await ThirdPartyRefreshAsync(Text(tokens, "refresh_token"))).TryGetProperty("access_token", out _).ShouldBeTrue();
        (await SessionIdsAsync(self, user)).ShouldContain(consent);
        (await ActivityAsync(_host, "user.sessions_ended", count: 1, of: row => row.TargetId == user.Id.ToString("D"))).ShouldHaveSingleItem();
    }

    // Ending that session by its id ends the consent with every sign-in it was used in, so the client asks again.
    [Fact]
    public async Task EndingTheSessionOfAConsentClientEndsEverySignInItWasUsedIn()
    {
        using var admin = await _host.AsUserAsync(await _host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));
        var editor = await CreateUserAsync(_host);
        using var browser = new HostedPagesBrowser(_host, "10.10.0.9");
        using var otherDevice = new HostedPagesBrowser(_host, "10.10.0.10");
        using var elsewhere = new HostedPagesBrowser(_host, "10.10.0.11");
        HostedPagesBrowser[] used = [browser, otherDevice];
        List<JsonElement> issued = [];
        await SignInAsync(elsewhere, editor.Email);
        foreach (var at in used)
        {
            await SignInAsync(at, editor.Email);
            issued.Add(await ConsentFlowAsync(at));
        }

        var session = (await SessionIdsAsync(admin, editor)).ShouldHaveSingleItem();
        (await AdminFixture.SendAsync(admin, HttpMethod.Delete, $"users/{editor.Id:D}/sessions/{session}")).Status.ShouldBe(HttpStatusCode.NoContent);

        foreach (var tokens in issued)
        {
            (await MeAsync(_host, Text(tokens, "access_token"))).ShouldBe(HttpStatusCode.Unauthorized);
            (await ThirdPartyRefreshRefusedAsync(Text(tokens, "refresh_token"))).ShouldBe("invalid_grant");
        }

        foreach (var at in used)
        {
            (await SilentlyAsync(at)).ShouldContain("error=login_required");
        }

        (await SilentlyAsync(elsewhere)).ShouldContain("?code=");
        using var asked = await elsewhere.GetAsync(AuthorizeRequest.For(ThirdPartyClientId, ThirdPartyRedirectUri, "openid management").Url);
        asked.Headers.Location!.OriginalString.ShouldStartWith("/account/consent");
    }

    // An authorization whose tokens are all over, as a consent without one, is in no list. The end of every session revokes it
    // with the others and counts it as none, so no row says that a session ended.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAuthorizationTheListDoesNotShowIsRevokedAndIsNoRow(bool own)
    {
        using var admin = await _host.AsUserAsync(await _host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));
        var user = await CreateUserAsync(_host, BuiltInRoles.SuperAdminName);
        using var browser = new HostedPagesBrowser(_host, own ? "10.10.0.12" : "10.10.0.13");
        await SignInAsync(browser, user.Email);
        await CodeFlowAsync(_host, browser);
        await ConsentFlowAsync(browser);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>().RevokeBySubjectAsync(user.Id.ToString("D"), Token);
        }

        (await SessionIdsAsync(admin, user)).ShouldBeEmpty();
        var hidden = await ValidAuthorizationsAsync(user);
        hidden.Count.ShouldBe(2);

        using var self = own ? WithToken(_host, Text(await CodeFlowAsync(_host, browser), "access_token")) : null;
        (await AdminFixture.SendAsync(self ?? admin, HttpMethod.Delete, $"users/{user.Id:D}/sessions")).Status.ShouldBe(HttpStatusCode.NoContent);

        (await ActivityAsync(_host, "user.sessions_ended", count: 0, of: row => row.TargetId == user.Id.ToString("D"))).ShouldBeEmpty();
        var left = await ValidAuthorizationsAsync(user);
        left.Count.ShouldBe(own ? 1 : 0);
        left.ShouldNotContain(id => hidden.Contains(id));
    }

    private async Task<List<string>> ValidAuthorizationsAsync(TestUser user)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        List<string> valid = [];
        await foreach (var authorization in authorizations.FindBySubjectAsync(user.Id.ToString("D"), Token))
        {
            if (await authorizations.HasStatusAsync(authorization, OpenIddictConstants.Statuses.Valid, Token))
            {
                valid.Add((await authorizations.GetIdAsync(authorization, Token))!);
            }
        }

        return valid;
    }

    private static async Task<List<string>> SessionIdsAsync(HttpClient client, TestUser user) =>
        [.. (await AdminFixture.SendAsync(client, HttpMethod.Get, $"users/{user.Id:D}/sessions")).Json["items"]!.AsArray().Select(session => session!["id"]!.GetValue<string>())];

    private static async Task<string> SilentlyAsync(HostedPagesBrowser browser)
    {
        using var response = await browser.GetAsync(AuthorizeRequest.For(FluentCmsTestHost.OAuthClientId, FluentCmsTestHost.OAuthRedirectUri, prompt: "none").Url);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return response.Headers.Location!.OriginalString;
    }
}
