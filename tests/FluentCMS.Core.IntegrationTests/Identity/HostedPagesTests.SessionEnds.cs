using System.Net;
using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.IntegrationTests.Management;
using FluentCMS.Core.IntegrationTests.Members;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Sites;
using FluentCMS.Jobs;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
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
        // The refresh token used before the end, which OpenIddict takes again for half a minute, gets nothing either.
        (await ThirdPartyRefreshRefusedAsync(Text(other, "refresh_token"))).ShouldBe("invalid_grant");
        (await ThirdPartyRefreshRefusedAsync(Text(otherRenewed, "refresh_token"))).ShouldBe("invalid_grant");
        (await SilentlyAsync(otherDevice)).ShouldContain("error=login_required");
        (await SilentlyAsync(browser)).ShouldContain("?code=");
        (await MeAsync(_host, Text(tokens, "access_token"))).ShouldBe(HttpStatusCode.OK);
        (await ThirdPartyRefreshAsync(Text(tokens, "refresh_token"))).TryGetProperty("access_token", out _).ShouldBeTrue();
        (await SessionIdsAsync(self, user)).ShouldContain(consent);
        (await ActivityAsync(_host, "user.sessions_ended", count: 1, of: row => row.TargetId == user.Id.ToString("D"))).ShouldHaveSingleItem();

        // A token issued while the end was under way is not revoked, and is refused by the end itself.
        await UpdateTokensAsync(user, tokens => tokens.Where(token => token.Type == OpenIddictConstants.TokenTypeIdentifiers.RefreshToken)
            .ExecuteUpdateAsync(set => set.SetProperty(token => token.Status, OpenIddictConstants.Statuses.Valid), Token));
        (await ThirdPartyRefreshRefusedAsync(Text(otherRenewed, "refresh_token"))).ShouldBe("invalid_grant");
    }

    // A token of a consent client from before its entry named the server session does not say which sign-in is the caller's,
    // so every one ends.
    [Fact]
    public async Task AUserWhoseConsentTokenNamesNoSessionEndsItsOwnWithTheOthers()
    {
        var user = await CreateUserAsync(_host, BuiltInRoles.SuperAdminName);
        using var browser = new HostedPagesBrowser(_host, "10.10.0.14");
        await SignInAsync(browser, user.Email);
        var tokens = await ConsentFlowAsync(browser);
        await UpdateTokensAsync(user, rows => rows.ExecuteUpdateAsync(set => set.SetProperty(token => token.Properties, (string?)null), Token));

        using var self = WithToken(_host, Text(tokens, "access_token"));
        (await AdminFixture.SendAsync(self, HttpMethod.Delete, $"users/{user.Id:D}/sessions")).Status.ShouldBe(HttpStatusCode.NoContent);

        (await MeAsync(_host, Text(tokens, "access_token"))).ShouldBe(HttpStatusCode.Unauthorized);
        (await ThirdPartyRefreshRefusedAsync(Text(tokens, "refresh_token"))).ShouldBe("invalid_grant");
        (await SilentlyAsync(browser)).ShouldContain("error=login_required");
    }

    // A code that was on its way when its sign-in ended has an authorization the end did not see, and redeems nothing.
    [Fact]
    public async Task ACodeOfAnEndedSignInRedeemsNothing()
    {
        using var admin = await _host.AsUserAsync(await _host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));
        var editor = await CreateUserAsync(_host);
        using var browser = new HostedPagesBrowser(_host, "10.10.0.15");
        await SignInAsync(browser, editor.Email);
        await CodeFlowAsync(_host, browser);
        var session = (await SessionIdsAsync(admin, editor)).ShouldHaveSingleItem();
        var request = AuthorizeRequest.For(FluentCmsTestHost.OAuthClientId, FluentCmsTestHost.OAuthRedirectUri);
        using var code = await browser.GetAsync(request.Url);

        (await AdminFixture.SendAsync(admin, HttpMethod.Delete, $"users/{editor.Id:D}/sessions/{session}")).Status.ShouldBe(HttpStatusCode.NoContent);

        (await Assert.ThrowsAsync<ShouldAssertException>(() => request.ExchangeAsync(_host, code))).Message.ShouldContain("invalid_grant");
    }

    // A session whose tokens ran out after the list was read still ends, with its browser's sign-in, and says so.
    [Fact]
    public async Task EndingASessionWhoseTokensAreOverEndsItsSignInAndIsARow()
    {
        using var admin = await _host.AsUserAsync(await _host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));
        var editor = await CreateUserAsync(_host);
        using var browser = new HostedPagesBrowser(_host, "10.10.0.16");
        await SignInAsync(browser, editor.Email);
        await CodeFlowAsync(_host, browser);
        var path = $"users/{editor.Id:D}/sessions/{(await SessionIdsAsync(admin, editor)).ShouldHaveSingleItem()}";
        await UpdateTokensAsync(editor, tokens => tokens.ExecuteUpdateAsync(set => set.SetProperty(token => token.Status, OpenIddictConstants.Statuses.Revoked), Token));

        (await AdminFixture.SendAsync(admin, HttpMethod.Delete, path)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await SilentlyAsync(browser)).ShouldContain("error=login_required");
        (await AdminFixture.SendAsync(admin, HttpMethod.Delete, path)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await ActivityAsync(_host, "user.sessions_ended", count: 1, of: row => row.TargetId == editor.Id.ToString("D"))).ShouldHaveSingleItem();
    }

    // The cookie of an ended sign-in is not renewed, neither by the check of the security stamp nor by its use, while one of a
    // sign-in that goes on is. The prune job keeps of the end only up to when a cookie was issued for it to be over.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCookieOfAnEndedSignInIsNotRenewedAndItsRowIsPruned(bool members)
    {
        await using var host = NewHost(new CapturedEmails());
        var (ended, live, _) = await EndedAndLiveAsync(host, members);
        using (ended)
        using (live)
        {
            // Past half of the cookie's life, and past the interval of the stamp check.
            host.Time.Advance(TimeSpan.FromDays(8));
            (await AskAsync(live, members)).ShouldSatisfyAllConditions(asked => asked.Location.ShouldContain("?code="), asked => asked.Renewed.ShouldBeTrue());
            (await AskAsync(ended, members)).ShouldSatisfyAllConditions(asked => asked.Location.ShouldContain("error=login_required"), asked => asked.Renewed.ShouldBeFalse());
            await PruneAsync(host);
            (await EndsAsync(host, members)).ShouldHaveSingleItem().ShouldStartWith("end:");

            host.Time.Advance(TimeSpan.FromDays(8));
            (await AskAsync(live, members)).Location.ShouldContain("?code=");
            await PruneAsync(host);
            (await EndsAsync(host, members)).ShouldHaveSingleItem().ShouldStartWith("old:");
            (await AskAsync(live, members)).Location.ShouldContain("?code=");
            (await AskAsync(ended, members)).Location.ShouldContain("error=login_required");
        }
    }

    // A cookie keeps the life it was issued with, so a host that shortens the lifetimes prunes the end while the cookie still
    // has days to go, and one that lengthens them again takes an old cookie for a young one. Neither brings it back. Nor does
    // the security stamp check, which without a sliding expiration gives the cookie it read a new issue time.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task TheCookieOfAnEndedSignInStaysOverWhateverTheLifetimesBecome(bool members, bool sliding)
    {
        await using var host = NewHost(new CapturedEmails()).WithServices(services => services
            .Configure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, cookie => cookie.SlidingExpiration = sliding)
            .Configure<CookieAuthenticationOptions>(MemberAuthentication.CookieScheme, cookie => cookie.SlidingExpiration = sliding));
        var (ended, live, email) = await EndedAndLiveAsync(host, members);
        using (ended)
        using (live)
        {
            Lifetimes(TimeSpan.FromDays(1));
            host.Time.Advance(TimeSpan.FromHours(36));
            (await AskAsync(live, members)).Location.ShouldContain("?code=");
            host.Time.Advance(TimeSpan.FromDays(1));
            (await AskAsync(live, members)).Location.ShouldContain("?code=");
            await PruneAsync(host);
            await EndedIsOverAsync();

            // A cookie of an admin user is renewed every half hour it is used. A member's is renewed past half of the life it
            // was issued with only, so this one is as old as the ended one and the member signs in again, however often it was used.
            if (members)
            {
                (await AskAsync(live, members)).Location.ShouldContain("error=login_required");
                using var signedIn = await live.SubmitAsync("/account/members/login", MemberTokenTests.Credentials(email, Password));
                signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            }

            (await AskAsync(live, members)).Location.ShouldContain("?code=");

            Lifetimes(TimeSpan.FromDays(14));
            await PruneAsync(host);
            await EndedIsOverAsync();
            (await AskAsync(live, members)).Location.ShouldContain("?code=");
        }

        void Lifetimes(TimeSpan lifetime)
        {
            var clients = host.Services.GetRequiredService<ClientOptions>();
            (clients.SignInCookieLifetime, clients.RefreshTokenLifetime) = (lifetime, lifetime);
            var cookies = host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
            cookies.Get(IdentityConstants.ApplicationScheme).ExpireTimeSpan = lifetime;
            cookies.Get(MemberAuthentication.CookieScheme).ExpireTimeSpan = lifetime;
        }

        // Asked twice, since the first answer may renew the cookie that the second one is given for.
        async Task EndedIsOverAsync()
        {
            foreach (var _ in Enumerable.Range(0, 2))
            {
                (await AskAsync(ended, members)).ShouldSatisfyAllConditions(asked => asked.Location.ShouldContain("error=login_required"), asked => asked.Renewed.ShouldBeFalse());
            }
        }
    }

    // A refresh token that is used goes on past the prune of an end of its user, since each use gives a new one.
    [Fact]
    public async Task TheRefreshTokensOfASignInThatGoesOnOutliveThePruneOfAnEnd()
    {
        await using var host = NewHost(new CapturedEmails());
        var (ended, live, _) = await EndedAndLiveAsync(host, members: false);
        using (ended)
        using (live)
        {
            var refresh = Text(await CodeFlowAsync(host, live), "refresh_token");
            host.Time.Advance(TimeSpan.FromDays(8));
            refresh = await RotatedAsync(host, refresh);
            host.Time.Advance(TimeSpan.FromDays(8));
            await PruneAsync(host);
            (await EndsAsync(host, members: false)).ShouldHaveSingleItem().ShouldStartWith("old:");

            refresh = await RotatedAsync(host, refresh);
            (await RotatedAsync(host, refresh)).ShouldNotBeNullOrEmpty();
        }
    }

    // ASP.NET Core ignores Events where the host names a type for them, so FluentCMS asks the type itself.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCookieOfAnEndedSignInIsNotRenewedWhereTheHostSetsTheEventsByType(bool members)
    {
        await using var host = NewHost(new CapturedEmails()).WithServices(services => services
            .AddScoped<RenewingEvents>()
            .Configure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, cookie => cookie.EventsType = typeof(RenewingEvents))
            .Configure<CookieAuthenticationOptions>(MemberAuthentication.CookieScheme, cookie => cookie.EventsType = typeof(RenewingEvents)));
        var (ended, live, _) = await EndedAndLiveAsync(host, members);
        using (ended)
        using (live)
        {
            (await AskAsync(live, members)).ShouldSatisfyAllConditions(asked => asked.Location.ShouldContain("?code="), asked => asked.Renewed.ShouldBeTrue());
            (await AskAsync(ended, members)).ShouldSatisfyAllConditions(asked => asked.Location.ShouldContain("error=login_required"), asked => asked.Renewed.ShouldBeFalse());
        }
    }

    private sealed class RenewingEvents : CookieAuthenticationEvents
    {
        public override Task ValidatePrincipal(CookieValidatePrincipalContext context)
        {
            context.ShouldRenew = true;
            return Task.CompletedTask;
        }
    }

    // A page of the host's own that makes the cookie again, as ASP.NET Core Identity's pages do after a change.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefreshOfTheSignInMakesNoCookieForAnEndedOne(bool members)
    {
        await using var host = NewHost(new CapturedEmails());
        var (ended, live, _) = await EndedAndLiveAsync(host, members);
        using (ended)
        using (live)
        {
            (await RefreshedAsync(live)).ShouldBeTrue();
            (await RefreshedAsync(ended)).ShouldBeFalse();
        }

        async Task<bool> RefreshedAsync(HostedPagesBrowser browser)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Scheme = "https";
            context.Request.Headers.Cookie = browser.CookieHeader;
            scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
            if (members)
            {
                var signIn = scope.ServiceProvider.GetRequiredService<MemberSignInManager>();
                await signIn.RefreshSignInAsync((await signIn.SignedInAsync()).Member.ShouldNotBeNull());
            }
            else
            {
                var signIn = scope.ServiceProvider.GetRequiredService<CmsSignInManager>();
                var cookie = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
                await signIn.RefreshSignInAsync((await signIn.UserManager.GetUserAsync(cookie.Principal!)).ShouldNotBeNull());
            }

            return context.Response.Headers.SetCookie.Count > 0;
        }
    }

    // Two browsers of one user or member, and the sign-in of the first ended by the id of its session.
    private static async Task<(HostedPagesBrowser Ended, HostedPagesBrowser Live, string Email)> EndedAndLiveAsync(FluentCmsTestHost host, bool members)
    {
        var (id, email) = members
            ? await host.CreateMemberAsync(password: Password, cancellationToken: Token) is var member ? (member.Id, member.Email) : default
            : await CreateUserAsync(host) is var user ? (user.Id, user.Email) : default;
        var (ended, live) = (new HostedPagesBrowser(host, "10.10.1.1"), new HostedPagesBrowser(host, "10.10.1.2"));
        foreach (var browser in (HostedPagesBrowser[])[ended, live])
        {
            using var signedIn = await browser.SubmitAsync(members ? "/account/members/login" : "/account/login", members ? MemberTokenTests.Credentials(email, Password) : Credentials(email, Password));
            signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        (await AskAsync(ended, members)).Location.ShouldContain("?code=");
        await using var scope = host.Services.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<UserSessions>();
        (await sessions.RevokeAsync(id, (await sessions.ListAsync(id, Token)).ShouldHaveSingleItem().Id, members, Token)).ShouldBeTrue();
        return (ended, live, email);
    }

    private static async Task<(string Location, bool Renewed)> AskAsync(HostedPagesBrowser browser, bool members)
    {
        var cookie = members ? MemberAuthentication.CookieName : ".AspNetCore.Identity.Application";
        using var response = await browser.GetAsync(AuthorizeRequest.For(members ? FluentCmsTestHost.OAuthMemberClientId : FluentCmsTestHost.OAuthClientId, FluentCmsTestHost.OAuthRedirectUri, "openid", "none").Url);
        var set = response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];
        return (response.Headers.Location!.OriginalString, set.Any(value => value.StartsWith(cookie + "=", StringComparison.Ordinal) && !value.StartsWith(cookie + "=;", StringComparison.Ordinal)));
    }

    private static async Task PruneAsync(FluentCmsTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var operation = new OperationContext(Principal.System, Origin.Job, new SiteId(DefaultSite.Id), DefaultSite.Locale, null, "prune", host.Time.GetUtcNow());
        await scope.ServiceProvider.GetRequiredService<OidcPruneJob>().ExecuteAsync(new OidcPrunePayload(), new JobContext(Guid.CreateVersion7(), OidcPruneJob.Type, "default", 1, 3, operation, Token));
    }

    private static async Task<List<string?>> EndsAsync(FluentCmsTestHost host, bool members)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        return members
            ? await context.Set<CmsMemberToken>().Where(row => row.LoginProvider == EndedSignIns.Provider).Select(row => row.Value).ToListAsync(Token)
            : await context.Set<IdentityUserToken<Guid>>().Where(row => row.LoginProvider == EndedSignIns.Provider).Select(row => row.Value).ToListAsync(Token);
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

    private async Task UpdateTokensAsync(TestUser user, Func<IQueryable<OpenIddictEntityFrameworkCoreToken<Guid>>, Task<int>> update)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var subject = user.Id.ToString("D");
        (await update(scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<OpenIddictEntityFrameworkCoreToken<Guid>>().Where(token => token.Subject == subject))).ShouldBeGreaterThan(0);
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
