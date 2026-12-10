using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Core.Api.Account;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.IntegrationTests.Identity;
using FluentCMS.Events;
using FluentCMS.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Members;

// The member pages at /account/members, driven the way a browser drives them, against the real authorize and token
// endpoints.
public sealed class MemberPagesTests(MemberFixture fixture) : IClassFixture<MemberFixture>
{
    private const string Password = MemberFixture.Password;
    private const string AdminPassword = "An-Administrators-Passphrase-3";
    private const string AdminCookie = ".AspNetCore.Identity.Application";
    private const string MemberCookie = ".FluentCms.Members";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AVisitorRegistersVerifiesAndSignsInThroughTheHostedPagesWithTheCodeFlowAndPkce()
    {
        var address = MemberFixture.NewAddress();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.1");
        var request = AuthorizeRequest.For(FluentCmsTestHost.OAuthMemberClientId, "openid profile email offline_access");

        // The member client's request goes to the member login page, which offers the registration.
        using var challenge = await browser.GetAsync(request.Url);
        challenge.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var login = challenge.Headers.Location!;
        login.AbsolutePath.ShouldBe("/account/members/login");
        (await browser.PageAsync(login.PathAndQuery)).ShouldContain("/account/members/register");

        using (var registered = await browser.SubmitAsync("/account/members/register", new Dictionary<string, string>
        {
            ["Input.Email"] = address,
            ["Input.DisplayName"] = "Page Member",
            ["Input.Password"] = Password,
            ["Input.ConfirmPassword"] = Password,
        }))
        {
            registered.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await registered.Content.ReadAsStringAsync(Token)).ShouldContain("an email with a link to verify it is on its way");
        }

        // Not verified yet: the login page refuses, with the answer it gives a wrong password.
        using (var early = await browser.SubmitAsync(login.PathAndQuery, MemberTokenTests.Credentials(address, Password)))
        {
            early.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await early.Content.ReadAsStringAsync(Token)).ShouldContain("Sign-in failed.");
            browser.HasCookie(MemberCookie).ShouldBeFalse();
        }

        // Opening the link changes nothing; the button on the page verifies.
        var link = fixture.Emails.LinkTo(address);
        link.AbsolutePath.ShouldBe("/account/members/verify-email");
        (await browser.PageAsync(link.PathAndQuery)).ShouldContain("Verify the address");
        (await fixture.DirectLoginAsync(address, Password)).Status.ShouldBe(HttpStatusCode.BadRequest);
        using (var verified = await browser.SubmitAsync(link.PathAndQuery, new Dictionary<string, string>()))
        {
            verified.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            verified.Headers.Location!.OriginalString.ShouldBe("/account/members/login?Status=email-verified");
        }

        // Without a provider to offer, the password is the one way in the notice names.
        var notice = WebUtility.HtmlDecode(await browser.PageAsync("/account/members/login?Status=email-verified"));
        notice.ShouldContain("Your email address is verified. Sign in with your password. If your account has no password yet, choose one with \"Forgot your password?\".");
        notice.ShouldNotContain("continue with a provider");

        using var signedIn = await browser.SubmitAsync(login.PathAndQuery, MemberTokenTests.Credentials(address, Password));
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        signedIn.Headers.Location!.OriginalString.ShouldStartWith("/connect/authorize?");
        browser.HasCookie(MemberCookie).ShouldBeTrue();
        browser.HasCookie(AdminCookie).ShouldBeFalse();

        using var done = await browser.FollowAsync(signedIn);
        var tokens = await request.ExchangeAsync(fixture.Host, done);
        var access = MemberTokenTests.Payload(tokens.GetProperty("access_token").GetString()!);
        MemberTokenTests.Audiences(access).ShouldBe(["fluentcms:members"]);
        access.GetProperty("fcms_kind").GetString().ShouldBe("Member");
        access.GetProperty("name").GetString().ShouldBe("Page Member");
        tokens.GetProperty("refresh_token").GetString().ShouldNotBeNullOrEmpty();

        using var member = fixture.Bearer(tokens.GetProperty("access_token").GetString()!);
        (await fixture.MembersAsync(HttpMethod.Get, "me", client: member)).Json["email"]!.GetValue<string>().ShouldBe(address);
        (await MemberFixture.TitlesAsync(member, "perk")).Titles.ShouldBe(["Standard perk"]);

        // The verification link is spent.
        using var again = await browser.SubmitAsync(link.PathAndQuery, new Dictionary<string, string>());
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await again.Content.ReadAsStringAsync(Token)).ShouldContain("The link is not valid");
    }

    [Fact]
    public async Task AnAdminSessionAndAMemberSessionInOneBrowserNeitherSignEachOtherInNorOut()
    {
        var admin = await CreateAdminAsync();
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.2");
        var adminRequest = "/connect/authorize" + AuthorizeRequest.Query(FluentCmsTestHost.OAuthClientId, "openid management");
        var memberRequest = "/connect/authorize" + AuthorizeRequest.Query(FluentCmsTestHost.OAuthMemberClientId, "openid");

        // The admin signs in: the member client is still asked to sign in, on the member pages.
        await SignInAdminAsync(browser, admin.Email);
        browser.HasCookie(AdminCookie).ShouldBeTrue();
        browser.HasCookie(MemberCookie).ShouldBeFalse();
        (await LocationAsync(browser, adminRequest)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?code=");
        (await LocationAsync(browser, memberRequest)).ShouldContain("/account/members/login");

        // The member signs in beside it: each client gets its own pool's code.
        await SignInMemberAsync(browser, address);
        browser.HasCookie(AdminCookie).ShouldBeTrue();
        browser.HasCookie(MemberCookie).ShouldBeTrue();
        (await LocationAsync(browser, adminRequest)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?code=");
        (await LocationAsync(browser, memberRequest)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?code=");

        // The member signs out on its page: the admin session goes on.
        var memberLogout = await browser.PageAsync("/account/members/logout");
        memberLogout.ShouldContain(address);
        using (var signedOut = await browser.PostAsync("/account/members/logout", memberLogout, new Dictionary<string, string>()))
        {
            signedOut.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        browser.HasCookie(MemberCookie).ShouldBeFalse();
        browser.HasCookie(AdminCookie).ShouldBeTrue();
        (await LocationAsync(browser, adminRequest)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?code=");
        (await LocationAsync(browser, memberRequest)).ShouldContain("/account/members/login");

        // The admin signs out on its page: the member session goes on.
        await SignInMemberAsync(browser, address);
        var adminLogout = await browser.PageAsync("/account/logout");
        using (var signedOut = await browser.PostAsync("/connect/logout", adminLogout, new Dictionary<string, string>()))
        {
            signedOut.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        browser.HasCookie(AdminCookie).ShouldBeFalse();
        browser.HasCookie(MemberCookie).ShouldBeTrue();
        (await LocationAsync(browser, memberRequest)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?code=");
        (await LocationAsync(browser, adminRequest)).ShouldContain("/account/login");
    }

    [Fact]
    public async Task ALogoutPageConfirmsOnlyTheEndOfItsOwnPoolsSignIn()
    {
        var admin = await CreateAdminAsync();
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.3");
        await SignInAdminAsync(browser, admin.Email);
        await SignInMemberAsync(browser, address);

        // A link to the member logout page that names the admin client: its button does not end the admin session.
        var crafted = $"/account/members/logout?client_id={FluentCmsTestHost.OAuthClientId}";
        var memberPage = await browser.PageAsync(crafted);
        using (var posted = await browser.PostAsync("/connect/logout", memberPage, new Dictionary<string, string>
        {
            ["client_id"] = FluentCmsTestHost.OAuthClientId,
            [MemberAuthentication.LogoutPageField] = MemberAuthentication.LogoutPageMark,
        }))
        {
            posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            posted.Headers.Location!.OriginalString.ShouldStartWith("/account/logout?");
            posted.Headers.Location!.OriginalString.ShouldNotContain(MemberAuthentication.LogoutPageField);
        }

        browser.HasCookie(AdminCookie).ShouldBeTrue();
        browser.HasCookie(MemberCookie).ShouldBeTrue();

        // A link to the admin logout page that names the member client and forges the member page's mark: the page does not
        // pass the mark on, and without it the button does not end the member session.
        var forged = $"/account/logout?client_id={FluentCmsTestHost.OAuthMemberClientId}&{MemberAuthentication.LogoutPageField}={MemberAuthentication.LogoutPageMark}";
        var adminPage = await browser.PageAsync(forged);
        adminPage.ShouldNotContain(MemberAuthentication.LogoutPageField);
        using (var posted = await browser.PostAsync("/connect/logout", adminPage, new Dictionary<string, string> { ["client_id"] = FluentCmsTestHost.OAuthMemberClientId }))
        {
            posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            posted.Headers.Location!.OriginalString.ShouldStartWith("/account/members/logout?");
        }

        browser.HasCookie(AdminCookie).ShouldBeTrue();
        browser.HasCookie(MemberCookie).ShouldBeTrue();

        // The member client's own logout request, confirmed on the member page, ends the member session alone.
        using (var asked = await browser.GetAsync($"/connect/logout?client_id={FluentCmsTestHost.OAuthMemberClientId}"))
        {
            asked.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            asked.Headers.Location!.OriginalString.ShouldStartWith("/account/members/logout?");
            var page = await browser.PageAsync(asked.Headers.Location!.OriginalString);
            using var confirmed = await browser.PostAsync("/connect/logout", page, new Dictionary<string, string>
            {
                ["client_id"] = FluentCmsTestHost.OAuthMemberClientId,
                [MemberAuthentication.LogoutPageField] = MemberAuthentication.LogoutPageMark,
            });
            confirmed.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        browser.HasCookie(MemberCookie).ShouldBeFalse();
        browser.HasCookie(AdminCookie).ShouldBeTrue();

        // A sign-out by GET changes nothing.
        await SignInMemberAsync(browser, address);
        using (var byGet = await browser.GetAsync("/account/members/logout"))
        {
            byGet.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        browser.HasCookie(MemberCookie).ShouldBeTrue();
    }

    [Fact]
    public async Task AMembersIdTokenAsAHintEndsTheMemberSessionAndLeavesTheAdmins()
    {
        var admin = await CreateAdminAsync();
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.4");
        await SignInAdminAsync(browser, admin.Email);
        await SignInMemberAsync(browser, address);

        var request = AuthorizeRequest.For(FluentCmsTestHost.OAuthMemberClientId, "openid");
        using var code = await browser.GetAsync(request.Url);
        var tokens = await request.ExchangeAsync(fixture.Host, code);

        using var signedOut = await browser.GetAsync("/connect/logout?id_token_hint=" + Uri.EscapeDataString(tokens.GetProperty("id_token").GetString()!));
        signedOut.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        browser.HasCookie(MemberCookie).ShouldBeFalse();
        browser.HasCookie(AdminCookie).ShouldBeTrue();
    }

    [Fact]
    public async Task TheMemberLogoutPageRevokesTheRefreshTokenOfItsSession()
    {
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.20");
        await SignInMemberAsync(browser, address);
        var request = AuthorizeRequest.For(FluentCmsTestHost.OAuthMemberClientId, "openid offline_access");
        using var code = await browser.GetAsync(request.Url);
        var refreshToken = (await request.ExchangeAsync(fixture.Host, code)).GetProperty("refresh_token").GetString()!;

        var page = await browser.PageAsync("/account/members/logout");
        using (var signedOut = await browser.PostAsync("/account/members/logout", page, new Dictionary<string, string>()))
        {
            signedOut.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        (await RefreshAsync(FluentCmsTestHost.OAuthMemberClientId, refreshToken)).ShouldBe(HttpStatusCode.BadRequest);

        // The logout is an activity row of the member, with no token in it (#3207).
        var ended = (await fixture.ActivityAsync("member.sessions_ended", (await fixture.MemberIdAsync(address)).ToString("D"))).ShouldHaveSingleItem();
        ended.ActorType.ShouldBe(PrincipalKind.Member);
        JsonSerializer.Deserialize<Dictionary<string, string?>>(ended.Details!)!["reason"].ShouldBe(SessionEndReasons.SignedOut);
        ended.Details!.ShouldNotContain(refreshToken);
    }

    // The member logout page deletes the cookie of the sign-in whose tokens it revoked even when its activity row cannot
    // be written, and logs the missing row (#3531).
    [Fact]
    public async Task AMemberLogoutWhoseRowCannotBeWrittenStillDeletesItsCookie()
    {
        var failure = new SessionRowFailure();
        var logs = new FluentCMS.Core.IntegrationTests.Diagnostics.LogCapture();
        await using var host = MemberFixture.NewHost(new HostedPagesTests.CapturedEmails(), logs, cms => cms.Services.ConfigureDbContext<FluentCMS.Core.Storage.SystemDbContext>(options => options.AddInterceptors(failure)));
        var member = await host.CreateMemberAsync(password: Password, cancellationToken: Token);
        using var browser = new HostedPagesBrowser(host, "10.8.0.40");
        await SignInMemberAsync(browser, member.Email);
        var request = AuthorizeRequest.For(FluentCmsTestHost.OAuthMemberClientId, "openid offline_access");
        using var code = await browser.GetAsync(request.Url);
        var refreshToken = (await request.ExchangeAsync(host, code)).GetProperty("refresh_token").GetString()!;

        var page = await browser.PageAsync("/account/members/logout");
        using (var signedOut = await browser.PostAsync("/account/members/logout", page, new Dictionary<string, string>()))
        {
            signedOut.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        browser.HasCookie(MemberCookie).ShouldBeFalse();
        (await MemberFixture.TokenAsync(host, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = FluentCmsTestHost.OAuthMemberClientId,
        })).Status.ShouldBe(HttpStatusCode.BadRequest);

        failure.Failed.ShouldBe(1);
        (await MemberFixture.ActivityAsync(host, "member.sessions_ended", member.Id.ToString("D"))).ShouldBeEmpty();
        var missing = logs.Entries.Where(entry => entry.EventId.Id == AccountLog.SessionEndNotRecordedId).ShouldHaveSingleItem();
        missing.Level.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Error);
        ((string?)missing.State["Pool"]).ShouldBe("member");
        ((Guid?)missing.State["Id"]).ShouldBe(member.Id);
        ((string?)missing.State["Reason"]).ShouldBe(SessionEndReasons.SignedOut);
        missing.Message.ShouldNotContain(refreshToken);
        missing.Message.ShouldNotContain(member.Email);
        missing.Exception.ShouldBeNull();
        ((string?)missing.State["ExceptionType"]).ShouldBe(typeof(DbUpdateException).FullName);
    }

    [Fact]
    public async Task TheMemberClientsLogoutRevokesTheMembersSessionAndLeavesTheAdminsTokens()
    {
        var admin = await CreateAdminAsync();
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.21");
        await SignInAdminAsync(browser, admin.Email);
        await SignInMemberAsync(browser, address);
        var adminRequest = AuthorizeRequest.For(FluentCmsTestHost.OAuthClientId, "openid offline_access management");
        using var adminCode = await browser.GetAsync(adminRequest.Url);
        var adminRefresh = (await adminRequest.ExchangeAsync(fixture.Host, adminCode)).GetProperty("refresh_token").GetString()!;
        var memberRequest = AuthorizeRequest.For(FluentCmsTestHost.OAuthMemberClientId, "openid offline_access");
        using var memberCode = await browser.GetAsync(memberRequest.Url);
        var memberRefresh = (await memberRequest.ExchangeAsync(fixture.Host, memberCode)).GetProperty("refresh_token").GetString()!;

        using (var asked = await browser.GetAsync($"/connect/logout?client_id={FluentCmsTestHost.OAuthMemberClientId}"))
        {
            var page = await browser.PageAsync(asked.Headers.Location!.OriginalString);
            using var confirmed = await browser.PostAsync("/connect/logout", page, new Dictionary<string, string>
            {
                ["client_id"] = FluentCmsTestHost.OAuthMemberClientId,
                [MemberAuthentication.LogoutPageField] = MemberAuthentication.LogoutPageMark,
            });
            confirmed.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        (await RefreshAsync(FluentCmsTestHost.OAuthMemberClientId, memberRefresh)).ShouldBe(HttpStatusCode.BadRequest);
        (await RefreshAsync(FluentCmsTestHost.OAuthClientId, adminRefresh)).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnAdminLogoutLeavesTheMembersTokens()
    {
        var admin = await CreateAdminAsync();
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.22");
        await SignInAdminAsync(browser, admin.Email);
        await SignInMemberAsync(browser, address);
        var adminTokens = await CodeFlowAsync(browser, FluentCmsTestHost.OAuthClientId, "openid offline_access management");
        var memberTokens = await CodeFlowAsync(browser, FluentCmsTestHost.OAuthMemberClientId, "openid offline_access");

        var page = await browser.PageAsync("/account/logout");
        using (var signedOut = await browser.PostAsync("/connect/logout", page, new Dictionary<string, string>()))
        {
            signedOut.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        (await RefreshAsync(FluentCmsTestHost.OAuthClientId, adminTokens.GetProperty("refresh_token").GetString()!)).ShouldBe(HttpStatusCode.BadRequest);
        (await RefreshAsync(FluentCmsTestHost.OAuthMemberClientId, memberTokens.GetProperty("refresh_token").GetString()!)).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AMemberSignInOverALiveOneKeepsTheSameMembersSessionAndEndsOnlyAnothers()
    {
        var first = await fixture.RegisterVerifiedAsync();
        var second = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.23");
        using var otherDevice = new HostedPagesBrowser(fixture.Host, "10.8.0.24");
        await SignInMemberAsync(browser, first);
        await SignInMemberAsync(otherDevice, first);
        var before = await CodeFlowAsync(browser, FluentCmsTestHost.OAuthMemberClientId, "openid offline_access");
        var elsewhere = await CodeFlowAsync(otherDevice, FluentCmsTestHost.OAuthMemberClientId, "openid offline_access");

        // The same member signs in again: the browser's session goes on.
        await SignInMemberAsync(browser, first);
        var after = await CodeFlowAsync(browser, FluentCmsTestHost.OAuthMemberClientId, "openid offline_access");
        Sid(after).ShouldBe(Sid(before));
        (await RefreshAsync(FluentCmsTestHost.OAuthMemberClientId, before.GetProperty("refresh_token").GetString()!)).ShouldBe(HttpStatusCode.OK);

        // Another member signs in over it: the first member's session in this browser ends, and its other device's stays.
        await SignInMemberAsync(browser, second);
        (await RefreshAsync(FluentCmsTestHost.OAuthMemberClientId, after.GetProperty("refresh_token").GetString()!)).ShouldBe(HttpStatusCode.BadRequest);
        (await RefreshAsync(FluentCmsTestHost.OAuthMemberClientId, elsewhere.GetProperty("refresh_token").GetString()!)).ShouldBe(HttpStatusCode.OK);
        Sid(await CodeFlowAsync(browser, FluentCmsTestHost.OAuthMemberClientId, "openid offline_access")).ShouldNotBe(Sid(after));
    }

    [Fact]
    public async Task AMemberReauthenticationAnotherSiteCanAskForKeepsTheCookieAndTheSessionUntilTheMemberSignsInAgain()
    {
        const string Client = FluentCmsTestHost.OAuthMemberClientId;
        var address = await fixture.RegisterVerifiedAsync();
        var other = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.25");
        await SignInMemberAsync(browser, address);
        foreach (var prompt in new[] { "&prompt=login", "&max_age=0" })
        {
            fixture.Host.Time.Advance(TimeSpan.FromMinutes(1));
            var tokens = await CodeFlowAsync(browser, Client, "openid offline_access");

            // A top-level GET from another site: the cookie and the session's tokens stay.
            var request = AuthorizeRequest.For(Client, "openid offline_access");
            var login = await AskedToSignInAsync(browser, request.Url + prompt);
            var refreshToken = (await MemberFixture.TokenAsync(fixture.Host, Refresh(Client, tokens.GetProperty("refresh_token").GetString()!))).Json["refresh_token"]!.GetValue<string>();

            // Without a new sign-in the request asks again; the same member's new sign-in gets the code, in the same session.
            await AskedToSignInAsync(browser, QueryHelpers.ParseQuery(login.Query)["ReturnUrl"].ToString());
            using var signedIn = await browser.SubmitAsync(login.PathAndQuery, MemberTokenTests.Credentials(address, Password));
            Sid(await request.ExchangeAsync(fixture.Host, await browser.FollowAsync(signedIn))).ShouldBe(Sid(tokens), prompt);
            (await RefreshAsync(Client, refreshToken)).ShouldBe(HttpStatusCode.OK, prompt);
        }

        // Another member signs in where the request asked: the first member's session in this browser ends.
        fixture.Host.Time.Advance(TimeSpan.FromMinutes(1));
        var before = await CodeFlowAsync(browser, Client, "openid offline_access");
        var asked = AuthorizeRequest.For(Client, "openid offline_access");
        var page = await AskedToSignInAsync(browser, asked.Url + "&prompt=login");
        fixture.Host.Time.Advance(TimeSpan.FromMinutes(1));
        using (var replaced = await browser.SubmitAsync(page.PathAndQuery, MemberTokenTests.Credentials(other, Password)))
        {
            Sid(await asked.ExchangeAsync(fixture.Host, await browser.FollowAsync(replaced))).ShouldNotBe(Sid(before));
        }

        (await ErrorAsync(fixture.Host, Client, before.GetProperty("refresh_token").GetString()!)).ShouldBe("invalid_grant");
    }

    [Fact]
    public async Task AMembersSignInPastTheAbsoluteLifetimeKeepsTheCookieAtAuthorizeUntilTheMemberSignsInAgain()
    {
        const string Client = FluentCmsTestHost.OAuthMemberClientId;
        await using var host = MemberFixture.NewHost(new HostedPagesTests.CapturedEmails(), configure: cms => cms.Clients.AbsoluteSessionLifetime = TimeSpan.FromHours(8));
        var member = await host.CreateMemberAsync(password: Password, cancellationToken: Token);
        using var browser = new HostedPagesBrowser(host, "10.8.0.27");
        await SignInMemberAsync(browser, member.Email);
        host.Time.Advance(TimeSpan.FromHours(7.5));
        var request = AuthorizeRequest.For(Client, "openid offline_access");
        using var code = await browser.GetAsync(request.Url);
        var tokens = await request.ExchangeAsync(host, code);

        // Another site sends the browser to a plain authorize request once the sign-in is past the lifetime: the cookie
        // stays, the access token works until it expires, and the refresh token is refused since the sign-in is as old.
        host.Time.Advance(TimeSpan.FromMinutes(45));
        var again = AuthorizeRequest.For(Client, "openid offline_access");
        var login = await AskedToSignInAsync(browser, again.Url);
        using (var bearer = host.CreateSecureClient())
        {
            bearer.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString());
            (await MemberFixture.SendAsync(bearer, HttpMethod.Get, MemberFixture.Api + "me")).Status.ShouldBe(HttpStatusCode.OK);
        }

        (await ErrorAsync(host, Client, tokens.GetProperty("refresh_token").GetString()!)).ShouldBe("invalid_grant");

        // The member signs in again where the request asked, and the session goes on.
        using var signedIn = await browser.SubmitAsync(login.PathAndQuery, MemberTokenTests.Credentials(member.Email, Password));
        Sid(await again.ExchangeAsync(host, await browser.FollowAsync(signedIn))).ShouldBe(Sid(tokens));
    }

    [Fact]
    public async Task AMemberCookieWithoutTheTimeOfItsSignInIsNoSignInUntilTheMemberSignsInAgain()
    {
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.29");
        browser.SetCookie(await UntimedMemberCookieAsync(fixture.Host, await fixture.MemberIdAsync(address)));

        // Neither a plain request, a positive max_age nor the logins page takes it; the logout page still answers.
        var request = AuthorizeRequest.For(FluentCmsTestHost.OAuthMemberClientId, "openid offline_access");
        var login = await AskedToSignInAsync(browser, request.Url);
        await AskedToSignInAsync(browser, request.Url + "&max_age=600");
        (await LocationAsync(browser, HostedPagePaths.MemberLogins)).ShouldStartWith(HostedPagePaths.MemberLogin + "?");
        using (var logout = await browser.GetAsync(HostedPagePaths.MemberLogout))
        {
            logout.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // A sign-in over it writes the time, and the request gets its code.
        using var signedIn = await browser.SubmitAsync(login.PathAndQuery, MemberTokenTests.Credentials(address, Password));
        (await request.ExchangeAsync(fixture.Host, await browser.FollowAsync(signedIn))).GetProperty("access_token").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task TheMemberPagesSendASignInPastTheAbsoluteLifetimeToTheLoginPageAndKeepTheCookie()
    {
        await using var host = MemberFixture.NewHost(new HostedPagesTests.CapturedEmails(), configure: cms => cms.Clients.AbsoluteSessionLifetime = TimeSpan.FromHours(8));
        var member = await host.CreateMemberAsync(password: Password, cancellationToken: Token);
        using var browser = new HostedPagesBrowser(host, "10.8.0.28");
        await SignInMemberAsync(browser, member.Email);
        using (var logins = await browser.GetAsync(HostedPagePaths.MemberLogins))
        {
            logins.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        host.Time.Advance(TimeSpan.FromHours(8) + TimeSpan.FromMinutes(1));
        (await LocationAsync(browser, HostedPagePaths.MemberLogins)).ShouldStartWith(HostedPagePaths.MemberLogin + "?");
        browser.HasCookie(MemberCookie).ShouldBeTrue();
        using (var logout = await browser.GetAsync(HostedPagePaths.MemberLogout))
        {
            logout.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await SignInMemberAsync(browser, member.Email);
        using var again = await browser.GetAsync(HostedPagePaths.MemberLogins);
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AMembersCodeFlowLateInASignInEndsWithTheSignInAndTheDirectLoginKeepsItsOwnStart()
    {
        await using var host = MemberFixture.NewHost(new HostedPagesTests.CapturedEmails(), configure: cms => cms.Clients.AbsoluteSessionLifetime = TimeSpan.FromHours(8));
        var member = await host.CreateMemberAsync(password: Password, cancellationToken: Token);
        using var browser = new HostedPagesBrowser(host, "10.8.0.26");
        await SignInMemberAsync(browser, member.Email);

        host.Time.Advance(TimeSpan.FromHours(7));
        var request = AuthorizeRequest.For(FluentCmsTestHost.OAuthMemberClientId, "openid offline_access");
        using var code = await browser.GetAsync(request.Url);
        var codeFlow = (await request.ExchangeAsync(host, code)).GetProperty("refresh_token").GetString()!;
        var direct = (await MemberFixture.DirectLoginAsync(host, member.Email, Password)).Json["refresh_token"]!.GetValue<string>();

        // An hour past the sign-in's lifetime: the code flow's session ends with it, the direct login's started at 7 h.
        host.Time.Advance(TimeSpan.FromHours(2));
        (await ErrorAsync(host, FluentCmsTestHost.OAuthMemberClientId, codeFlow)).ShouldBe("invalid_grant");
        var refreshed = await MemberFixture.TokenAsync(host, Refresh(MemberFixture.DirectClientId, direct));
        refreshed.Status.ShouldBe(HttpStatusCode.OK);

        host.Time.Advance(TimeSpan.FromHours(6) + TimeSpan.FromMinutes(1));
        (await ErrorAsync(host, MemberFixture.DirectClientId, refreshed.Json["refresh_token"]!.GetValue<string>())).ShouldBe("invalid_grant");
    }

    // A member cookie that does not say when its sign-in was, as one from before the time was kept.
    private static async Task<string> UntimedMemberCookieAsync(FluentCmsTestHost host, Guid memberId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var signIn = scope.ServiceProvider.GetRequiredService<MemberSignInManager>();
        var principal = await signIn.CreateUserPrincipalAsync((await signIn.UserManager.FindByIdAsync(memberId.ToString()))!);
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(MemberAuthentication.CookieScheme);
        var now = host.Time.GetUtcNow();
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now + options.ExpireTimeSpan }, MemberAuthentication.CookieScheme);
        return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
    }

    // The error of a refresh the token endpoint refuses.
    private static async Task<string?> ErrorAsync(FluentCmsTestHost host, string clientId, string refreshToken)
    {
        var refused = await MemberFixture.TokenAsync(host, Refresh(clientId, refreshToken));
        refused.Status.ShouldBe(HttpStatusCode.BadRequest);
        return refused.Json["error"]?.GetValue<string>();
    }

    // The member login page an authorize request sends the browser to, with the member cookie left as it was.
    private static async Task<Uri> AskedToSignInAsync(HostedPagesBrowser browser, string url)
    {
        using var response = await browser.GetAsync(url);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect, url);
        var login = new Uri(HostedPagesBrowser.OAuthBase, response.Headers.Location!);
        login.AbsolutePath.ShouldBe("/account/members/login", url);
        browser.HasCookie(MemberCookie).ShouldBeTrue(url);
        return login;
    }

    private static Dictionary<string, string> Refresh(string clientId, string refreshToken) => new()
    {
        ["grant_type"] = "refresh_token",
        ["refresh_token"] = refreshToken,
        ["client_id"] = clientId,
    };

    private async Task<JsonElement> CodeFlowAsync(HostedPagesBrowser browser, string clientId, string scope)
    {
        var request = AuthorizeRequest.For(clientId, scope);
        using var code = await browser.GetAsync(request.Url);
        return await request.ExchangeAsync(fixture.Host, code);
    }

    private static string? Sid(JsonElement tokens)
    {
        using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(tokens.GetProperty("id_token").GetString()!.Split('.')[1]));
        return payload.RootElement.GetProperty("sid").GetString();
    }
    private async Task<HttpStatusCode> RefreshAsync(string clientId, string refreshToken)
    {
        using var client = fixture.Host.CreateSecureClient();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = clientId,
        });
        using var refreshed = await client.PostAsync("/connect/token", content, Token);
        return refreshed.StatusCode;
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example/")]
    public async Task AfterSigningInAMemberReturnsOnlyToAPathOfTheHost(string returnUrl)
    {
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.5");

        using var signedIn = await browser.SubmitAsync("/account/members/login?ReturnUrl=" + Uri.EscapeDataString(returnUrl), MemberTokenTests.Credentials(address, Password));

        signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        signedIn.Headers.Location!.OriginalString.ShouldBe("/");
    }

    [Fact]
    public async Task TheMemberPagesRefuseAPostWithoutTheirAntiforgeryTokenAndRunNoScript()
    {
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.6");

        foreach (var page in (string[])["login", "register", "forgot-password", "verify-email", "reset-password?email=a%40example.com&token=t", "logout"])
        {
            using var response = await browser.GetAsync("/account/members/" + page);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, page);
            response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem().ShouldContain("default-src 'none'");
            response.Headers.GetValues("Referrer-Policy").ShouldHaveSingleItem().ShouldBe("no-referrer");

            var path = "/account/members/" + page.Split('?')[0];
            using var forged = await browser.PostAsync(path, MemberTokenTests.Credentials(address, Password));
            forged.StatusCode.ShouldBe(HttpStatusCode.BadRequest, page);
        }

        browser.HasCookie(MemberCookie).ShouldBeFalse();
    }

    [Fact]
    public async Task TheLoginPageGivesEveryRefusalTheSameAnswerAndWritesActivityRows()
    {
        var address = await fixture.RegisterVerifiedAsync();
        var pending = MemberFixture.NewAddress();
        (await fixture.MembersAsync(HttpMethod.Post, "register", $$"""{ "email": "{{pending}}", "password": "{{Password}}" }""")).Status.ShouldBe(HttpStatusCode.Accepted);
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.7");
        var page = await browser.PageAsync("/account/members/login");

        List<string> answers = [];
        foreach (var (email, password) in ((string, string)[])[(address, "Not-The-Password-1"), ("nobody@example.com", Password), (pending, Password)])
        {
            using var refused = await browser.PostAsync("/account/members/login", page, MemberTokenTests.Credentials(email, password));
            refused.StatusCode.ShouldBe(HttpStatusCode.OK);
            var html = await refused.Content.ReadAsStringAsync(Token);
            html.ShouldContain(WebUtility.HtmlEncode(MemberLoginModel.Refused));
            answers.Add(html.Replace(WebUtility.HtmlEncode(email), "", StringComparison.Ordinal).Replace(email, "", StringComparison.Ordinal));
        }

        answers.Select(Strip).Distinct().Count().ShouldBe(1);
        browser.HasCookie(MemberCookie).ShouldBeFalse();

        using (var right = await browser.PostAsync("/account/members/login", page, MemberTokenTests.Credentials(address, Password)))
        {
            right.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        var id = (await fixture.MemberIdAsync(address)).ToString("D");
        var rows = (await fixture.ActivityAsync("member.login_")).Where(row => row.Ip == "10.8.0.7").ToList();
        var failed = rows.Single(row => row.Action == "member.login_failed" && row.TargetId == id);
        failed.ActorType.ShouldBe(PrincipalKind.Anonymous);
        failed.SiteId.ShouldBeNull();
        Details(failed.Details)["reason"].ShouldBe(LoginFailureReasons.InvalidCredentials);
        Details(failed.Details)["method"].ShouldBe(MemberLoginMethods.Password);

        var stranger = rows.Single(row => row.Action == "member.login_failed" && row.TargetId is null);
        Details(stranger.Details)["reason"].ShouldBe(LoginFailureReasons.UnknownUser);
        stranger.Details!.ShouldNotContain("nobody@example.com");

        Details(rows.Single(row => row.Action == "member.login_failed" && row.TargetId is not null && row.TargetId != id).Details)["reason"].ShouldBe(LoginFailureReasons.NotAllowed);

        var succeeded = rows.Single(row => row.Action == "member.login_succeeded");
        succeeded.ActorType.ShouldBe(PrincipalKind.Member);
        succeeded.ActorId.ToString("D").ShouldBe(id);
        Details(succeeded.Details)["method"].ShouldBe(MemberLoginMethods.Password);
    }

    // Identity's normalizer refuses an address of more than 256 characters that is not all ASCII (#3952).
    [Fact]
    public async Task AnAddressTooLongToNormalizeIsAnUnknownAddressOnTheLoginPage()
    {
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.9.52");
        var page = await browser.PageAsync("/account/members/login");

        string[] addresses = [new('é', 300), new string('é', 300) + "@example.com", new string('é', 244) + "@example.com", new string('a', 300) + "@example.com"];
        foreach (var address in addresses)
        {
            using var refused = await browser.PostAsync("/account/members/login", page, MemberTokenTests.Credentials(address, Password));
            refused.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await refused.Content.ReadAsStringAsync(Token)).ShouldContain(WebUtility.HtmlEncode(MemberLoginModel.Refused));
        }

        var rows = (await fixture.ActivityAsync("member.login_failed")).Where(row => row.Ip == "10.8.9.52").ToList();
        rows.Count.ShouldBe(addresses.Length);
        rows.ShouldAllBe(row => row.TargetId == null && !row.Details!.Contains("éé"));
        rows.Select(row => Details(row.Details)["reason"]).ShouldAllBe(reason => reason == LoginFailureReasons.UnknownUser);
    }

    [Fact]
    public async Task AMemberResetsAForgottenPasswordOnThePages()
    {
        var address = await fixture.RegisterVerifiedAsync();
        fixture.Host.Time.Advance(MemberMailLimiter.Window + TimeSpan.FromSeconds(1));
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.8");

        // A known and an unknown address get the same page.
        string known, unknown;
        using (var sent = await browser.SubmitAsync("/account/members/forgot-password", new Dictionary<string, string> { ["Input.Email"] = address }))
        {
            known = await sent.Content.ReadAsStringAsync(Token);
        }

        using (var sent = await browser.SubmitAsync("/account/members/forgot-password", new Dictionary<string, string> { ["Input.Email"] = "nobody@example.com" }))
        {
            unknown = await sent.Content.ReadAsStringAsync(Token);
        }

        Strip(known).ShouldBe(Strip(unknown));
        known.ShouldContain("an email with a link to choose a new password is on its way");

        // The mail goes out from the job each request enqueued, the unknown address's as well.
        fixture.MailsTo(address).ShouldBe(1);
        (await AccountMailJobs.RunAsync(fixture.Host)).ShouldBe(2);
        fixture.MailsTo(address).ShouldBe(2);
        var link = fixture.Emails.LinkTo(address);
        link.AbsolutePath.ShouldBe("/account/members/reset-password");
        using (var reset = await browser.SubmitAsync(link.PathAndQuery, new Dictionary<string, string>
        {
            ["Input.Password"] = MemberFixture.NewPassword,
            ["Input.ConfirmPassword"] = MemberFixture.NewPassword,
        }))
        {
            reset.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            reset.Headers.Location!.OriginalString.ShouldBe("/account/members/login?Status=password-reset");
        }

        using (var old = await browser.SubmitAsync("/account/members/login", MemberTokenTests.Credentials(address, Password)))
        {
            old.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var signedIn = await browser.SubmitAsync("/account/members/login", MemberTokenTests.Credentials(address, MemberFixture.NewPassword));
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        // The link is spent.
        using var again = await browser.SubmitAsync(link.PathAndQuery, new Dictionary<string, string>
        {
            ["Input.Password"] = Password,
            ["Input.ConfirmPassword"] = Password,
        });
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await again.Content.ReadAsStringAsync(Token)).ShouldContain("The link is not valid");
    }

    [Fact]
    public async Task APasswordChangeEndsTheMemberCookieToo()
    {
        var address = await fixture.RegisterVerifiedAsync();
        using var browser = new HostedPagesBrowser(fixture.Host, "10.8.0.9");
        await SignInMemberAsync(browser, address);
        var memberRequest = "/connect/authorize" + AuthorizeRequest.Query(FluentCmsTestHost.OAuthMemberClientId, "openid");
        (await LocationAsync(browser, memberRequest)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?code=");

        var tokens = await fixture.DirectLoginAsync(address, Password);
        using var client = fixture.Bearer(tokens.Json["access_token"]!.GetValue<string>());
        (await fixture.MembersAsync(HttpMethod.Post, "me/change-password", $$"""{ "currentPassword": "{{Password}}", "newPassword": "{{MemberFixture.NewPassword}}" }""", client)).Status.ShouldBe(HttpStatusCode.NoContent);

        // The cookie carries the security stamp the password change replaced.
        (await LocationAsync(browser, memberRequest)).ShouldContain("/account/members/login");
    }

    [Fact]
    public async Task TheMemberRoutesAndPagesTakeTheAuthLimitByClientAddress()
    {
        var emails = new HostedPagesTests.CapturedEmails();
        await using var host = MemberFixture.NewHost(emails)
            .WithServices(services => services.PostConfigure<RateLimitOptions>(limits => limits.Auth.PermitLimit = 3));
        using var one = new HostedPagesBrowser(host, "10.8.1.1");
        using var other = new HostedPagesBrowser(host, "10.8.1.2");

        for (var call = 0; call < 3; call++)
        {
            using var content = new StringContent("""{ "email": "nobody@example.com" }""", Encoding.UTF8, "application/json");
            using var allowed = await one.SendAsync(HttpMethod.Post, MemberFixture.Api + "forgot-password", content);
            allowed.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        using (var content = new StringContent("""{ "email": "nobody@example.com" }""", Encoding.UTF8, "application/json"))
        {
            using var limited = await one.SendAsync(HttpMethod.Post, MemberFixture.Api + "forgot-password", content);
            limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter.ShouldNotBeNull();
        }

        // The pages count in the same bucket of the address, and another address has its own.
        using (var page = await one.GetAsync("/account/members/login"))
        {
            page.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        }

        using (var page = await other.GetAsync("/account/members/login"))
        {
            page.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task TheMemberRoutesAndTheAuthorizationServerAnswerTheMemberOriginsOnly()
    {
        const string App = "https://app.example.com";
        const string AdminApp = "https://admin.example.com";
        var emails = new HostedPagesTests.CapturedEmails();
        await using var host = MemberFixture.NewHost(emails)
            .WithServices(services => services.PostConfigure<SecurityOptions>(security =>
            {
                security.Cors.Members.AllowedOrigins.Add(App);
                security.Cors.Management.AllowedOrigins.Add(AdminApp);
            }));
        using var client = host.CreateSecureClient();

        (await PreflightAsync(client, MemberFixture.Api + "register", App, "POST")).ShouldBe(App);
        (await PreflightAsync(client, MemberFixture.Api + "me", App, "PATCH")).ShouldBe(App);
        (await PreflightAsync(client, MemberFixture.Api + "me/logins/google", App, "DELETE")).ShouldBe(App);
        (await PreflightAsync(client, MemberFixture.Api + "register", AdminApp, "POST")).ShouldBeNull();
        (await PreflightAsync(client, MemberFixture.Api + "register", "https://evil.example", "POST")).ShouldBeNull();

        // /connect and the discovery document answer the member origins beside the Management ones.
        (await PreflightAsync(client, "/connect/token", App, "POST")).ShouldBe(App);
        (await PreflightAsync(client, "/connect/token", AdminApp, "POST")).ShouldBe(AdminApp);
        (await PreflightAsync(client, "/.well-known/openid-configuration", App, "GET")).ShouldBe(App);
        (await PreflightAsync(client, "/connect/token", "https://evil.example", "POST")).ShouldBeNull();

        // The Management API does not answer a member origin.
        (await PreflightAsync(client, MemberFixture.Management + "members", App, "GET")).ShouldBeNull();
        (await PreflightAsync(client, MemberFixture.Management + "members", AdminApp, "GET")).ShouldBe(AdminApp);

        // No credentials are allowed, so a browser sends no cookie to the member routes.
        using var request = new HttpRequestMessage(HttpMethod.Options, MemberFixture.Api + "register");
        request.Headers.Add("Origin", App);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        using var response = await client.SendAsync(request, Token);
        response.Headers.Contains("Access-Control-Allow-Credentials").ShouldBeFalse();
    }

    private static async Task<string?> PreflightAsync(HttpClient client, string url, string origin, string method)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, url);
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", method);
        using var response = await client.SendAsync(request, Token);
        return response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values) ? values.Single() : null;
    }

    private async Task<TestUser> CreateAdminAsync()
    {
        var admin = await fixture.Host.CreateUserAsync(BuiltInRoles.EditorName, cancellationToken: Token);
        await using var scope = fixture.Host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<CmsUserManager>();
        (await users.AddPasswordAsync((await users.FindByIdAsync(admin.Id.ToString()))!, AdminPassword)).Succeeded.ShouldBeTrue();
        return admin;
    }

    private static async Task SignInAdminAsync(HostedPagesBrowser browser, string userName)
    {
        using var response = await browser.SubmitAsync("/account/login", new Dictionary<string, string> { ["Input.UserName"] = userName, ["Input.Password"] = AdminPassword });
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private static async Task SignInMemberAsync(HostedPagesBrowser browser, string address)
    {
        using var response = await browser.SubmitAsync("/account/members/login", MemberTokenTests.Credentials(address, Password));
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    // Where an authorize request sends the browser: the client's redirect URI with a code, or a login page.
    private static async Task<string> LocationAsync(HostedPagesBrowser browser, string url)
    {
        using var response = await browser.GetAsync(url);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return response.Headers.Location!.OriginalString;
    }

    private static Dictionary<string, string?> Details(string? details) =>
        JsonSerializer.Deserialize<Dictionary<string, string?>>(details ?? "{}")!;

    // A page without what differs from request to request: the antiforgery token.
    private static string Strip(string html) =>
        System.Text.RegularExpressions.Regex.Replace(html, "name=\"__RequestVerificationToken\"[^>]*>", "");

    // An authorization code request with PKCE, and the exchange of the code it brings back.
    internal sealed record AuthorizeRequest(string Url, string ClientId, string Verifier)
    {
        public static AuthorizeRequest For(string clientId, string scope)
        {
            var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            return new AuthorizeRequest("/connect/authorize" + Query(clientId, scope, verifier), clientId, verifier);
        }

        public static QueryString Query(string clientId, string scope, string? verifier = null) =>
            QueryString.Create(new Dictionary<string, string?>
            {
                ["client_id"] = clientId,
                ["response_type"] = "code",
                ["redirect_uri"] = FluentCmsTestHost.OAuthRedirectUri,
                ["scope"] = scope,
                ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier ?? "a-verifier-nobody-redeems-a-code-with"))),
                ["code_challenge_method"] = "S256",
                ["state"] = "test",
            });

        public async Task<JsonElement> ExchangeAsync(FluentCmsTestHost host, HttpResponseMessage redirect)
        {
            redirect.StatusCode.ShouldBe(HttpStatusCode.Redirect, await redirect.Content.ReadAsStringAsync(Token));
            var location = redirect.Headers.Location!;
            location.AbsoluteUri.ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri);
            var code = QueryHelpers.ParseQuery(location.Query)["code"].ToString();
            code.ShouldNotBeNullOrEmpty();

            using var client = host.CreateSecureClient();
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = FluentCmsTestHost.OAuthRedirectUri,
                ["client_id"] = ClientId,
                ["code_verifier"] = Verifier,
            });
            using var response = await client.PostAsync("/connect/token", content, Token);
            var body = await response.Content.ReadAsStringAsync(Token);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            return json.RootElement.Clone();
        }
    }
}
