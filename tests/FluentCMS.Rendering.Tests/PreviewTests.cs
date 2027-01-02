using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using FluentCMS.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public sealed class PreviewTests : IDisposable
{
    private const string AdminOrigin = "https://cms.example.com";
    private const string DeliveryKey = "delivery-key-0123456789";

    private static readonly Guid Id = Guid.Parse("0b0e2c55-6f2a-4d4e-9d7a-2f5a7d0e1a01");
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeHost host = new();
    private readonly CapturingLogger log = new();

    public void Dispose()
    {
        host.Dispose();
        log.Dispose();
    }

    [Fact]
    public async Task StartSetsTheCookieAndRedirectsToTheDraftsRoute()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, status = "draft", locale = "en", slug = "draft-slug" });
        var token = Token(Now.AddMinutes(10));

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={token}&slug=other");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status303SeeOther);
        context.Response.Headers.Location.ToString().ShouldBe("/en/articles/draft-slug");
        context.Response.Headers.CacheControl.ToString().ShouldBe("no-store");

        var request = host.Requests.ShouldHaveSingleItem();
        request.Uri.ShouldBe($"https://cms.example.com/api/delivery/v1/article/{Id}?fields=slug&status=draft&locale=en");
        request.Authorization.ShouldBe($"Preview {token}");
    }

    // A system field, which the client reads into a member, and a field of the type: both as the host writes them.
    [Theory]
    [InlineData("dated")]
    [InlineData("meeting")]
    public async Task TheRedirectWritesAMomentAsTheHostDoes(string type)
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, publishedAt = "2026-12-31T10:00:00Z", startsAt = "2026-12-31T10:00:00Z" });

        var context = await StartAsync($"type={type}&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");

        context.Response.Headers.Location.ToString().ShouldBe($"/{type}/2026-12-31T10:00:00Z");
    }

    [Fact]
    public async Task ARouteReadsTheIdOfARelationOfTheDraft()
    {
        var author = Guid.NewGuid();
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, author = new { id = author, type = "author" } });

        var context = await StartAsync($"type=bylined&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");

        context.Response.Headers.Location.ToString().ShouldBe($"/by/{author}");
    }

    [Fact]
    public async Task TheCookieIsHttpOnlySecureSameSiteNonePartitionedAndEndsWithTheToken()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });
        var token = Token(Now.AddMinutes(10));

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={token}");

        var cookie = context.Response.Headers.SetCookie.ToString();
        cookie.ShouldStartWith("__Host-fluentcms-preview=");
        var attributes = cookie.Split("; ").Skip(1).Select(attribute => attribute.ToLowerInvariant()).ToList();
        attributes.ShouldBe(["max-age=600", "path=/", "secure", "samesite=none", "httponly", "partitioned"], ignoreOrder: true);
        cookie.ShouldNotContain(token);
    }

    [Fact]
    public async Task TheCookieHoldsTheTokenAndTheEntryForThePreviewContext()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });
        var token = Token(Now.AddMinutes(10));
        var started = await StartAsync($"type=article&id={Id}&locale=en&token={token}");

        var preview = PreviewContextOf(CookieOf(started), "/en/articles/a");

        preview.IsActive.ShouldBeTrue();
        preview.Entry.ShouldNotBeNull().Type.ShouldBe("article");
        preview.Entry.Id.ShouldBe(Id);
        preview.Entry.Locale.ShouldBe("en");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "FCMS3028")]
    [InlineData(HttpStatusCode.Unauthorized, null)]
    [InlineData(HttpStatusCode.Forbidden, null)]
    [InlineData(HttpStatusCode.BadRequest, "FCMS3028")]
    [InlineData(HttpStatusCode.NotFound, "FCMS2001")]
    public async Task ARefusedTokenAnswers401WithoutACookie(HttpStatusCode status, string? code)
    {
        host.Answer = _ => Problem(status, code);

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        Body(context).ShouldContain("refused");
        context.Response.Headers.SetCookie.ShouldBeEmpty();
        context.Response.Headers.Location.ShouldBeEmpty();
    }

    [Fact]
    public async Task APostedTokenStartsThePreviewAsTheAddressDoes()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, status = "draft", locale = "en", slug = "draft-slug" });
        var token = Token(Now.AddMinutes(10));

        var context = await PostAsync($"type=article&id={Id}&locale=en&token=posted", $"token={token}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status303SeeOther);
        context.Response.Headers.Location.ToString().ShouldBe("/en/articles/draft-slug");
        host.Requests.ShouldHaveSingleItem().Authorization.ShouldBe($"Preview {token}");
        PreviewContextOf(CookieOf(context), "/en/articles/draft-slug").Entry.ShouldNotBeNull().Id.ShouldBe(Id);
    }

    // The token of the address is one that would start the preview, so only the body can be what refuses it.
    [Theory]
    [InlineData("", "application/x-www-form-urlencoded")]
    [InlineData("other=1", "application/x-www-form-urlencoded")]
    [InlineData("token=posted", "application/x-www-form-urlencoded")]
    [InlineData("token={token}", "text/plain")]
    [InlineData("token={token}", null)]
    [InlineData("token={token}&token={token}", "application/x-www-form-urlencoded")]
    [InlineData("a=1&b=1&c=1&d=1&e=1&f=1&g=1&h=1&token={token}", "application/x-www-form-urlencoded")]
    public async Task APostWithoutATokenInItsFormAnswers400(string body, string? contentType)
    {
        var token = Token(Now.AddMinutes(10));

        var context = await PostAsync($"type=article&id={Id}&locale=en&token={token}", body.Replace("{token}", token), contentType: contentType);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        context.Response.Headers.SetCookie.ShouldBeEmpty();
        host.Requests.ShouldBeEmpty();
    }

    // Each value is one the form may have, so only the size of the whole body can be what refuses it.
    [Fact]
    public async Task APostOverTheLimitAnswers400()
    {
        var padding = new string('a', 9 * 1024);

        var context = await PostAsync($"type=article&id={Id}&locale=en", $"token={Token(Now.AddMinutes(10))}&a={padding}&b={padding}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        host.Requests.ShouldBeEmpty();
    }

    // A chunked body says no length, so the server is told the limit and counts it.
    [Fact]
    public async Task TheServerIsToldTheLimitOfAPost()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });
        var limit = new BodySizeFeature();

        var context = await PostAsync($"type=article&id={Id}&locale=en", $"token={Token(Now.AddMinutes(10))}", withLength: false, limit: limit);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status303SeeOther);
        limit.MaxRequestBodySize.ShouldBe(16 * 1024);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("document")]
    public async Task APostOutsideAFrameIsRefused(string? fetchDest)
    {
        var context = await PostAsync($"type=article&id={Id}&locale=en", $"token={Token(Now.AddMinutes(10))}", fetchDest);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
        context.Response.Headers.SetCookie.ShouldBeEmpty();
        host.Requests.ShouldBeEmpty();
    }

    // Answered as the published page, the pane would show that page as the draft.
    [Fact]
    public async Task APostThatBecameAGetSaysThatTheTokenWasDropped()
    {
        var context = await StartAsync($"type=article&id={Id}&locale=en&token=posted");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        Body(context).ShouldContain("redirect");
        context.Response.Headers.Location.ShouldBeEmpty();
        host.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ATokenInTheAddressIsLoggedOnceAndAPostedOneNever()
    {
        log.Minimum = LogLevel.Information;
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });
        var token = Token(Now.AddMinutes(10));
        using var services = Services();

        await PostAsync($"type=article&id={Id}&locale=en&token=posted", $"token={token}", services: services);
        Hints().ShouldBeEmpty();

        await StartAsync($"type=article&id={Id}&locale=en&token={token}", services: services);
        await StartAsync($"type=article&id={Id}&locale=en&token={token}", services: services);

        Hints().ShouldHaveSingleItem().ShouldContain(" {token:post} in place of {token} ");
        log.Messages.ShouldAllBe(message => !message.Contains(token));

        IEnumerable<string> Hints() => log.Messages.Where(message => message.Contains("token:post"));
    }

    // A field of the route that the type does not have is the app's mistake: no other token would be accepted.
    [Fact]
    public async Task AQueryTheHostRefusesIsLoggedAsTheAppsAndNotAsTheToken()
    {
        host.Answer = _ => Problem(HttpStatusCode.BadRequest, "FCMS2202");
        var token = Token(Now.AddMinutes(10));

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={token}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status500InternalServerError);
        Body(context).ShouldNotContain("refused");
        context.Response.Headers.SetCookie.ShouldBeEmpty();
        var message = log.Messages.ShouldHaveSingleItem();
        message.ShouldContain("'article', not the token");
        message.ShouldContain("400 (FCMS2202)");
        message.ShouldNotContain(token);
    }

    [Theory]
    [InlineData("my-site", HttpStatusCode.Forbidden, "FCMS3121", "403 (FCMS3121). The draft was read in the site 'my-site' of FluentCms:Rendering:Preview:Site: the token is of another site, or no site has this slug or id.")]
    [InlineData("my-site", HttpStatusCode.Unauthorized, "FCMS3029", "401 (FCMS3029). The draft was read in the site 'my-site' of FluentCms:Rendering:Preview:Site.")]
    [InlineData(null, HttpStatusCode.Forbidden, "FCMS3121", "403 (FCMS3121). The token is not of the site that the app's client names in X-Cms-Site, or no site has that slug or id.")]
    [InlineData(null, HttpStatusCode.Unauthorized, "FCMS3029", "401 (FCMS3029).")]
    public async Task ARefusedTokenIsLoggedWithTheCodeOfTheHostAndTheStatedSite(string? site, HttpStatusCode status, string code, string expected)
    {
        host.Answer = _ => Problem(status, code);
        var token = Token(Now.AddMinutes(10));

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={token}", services: Services(rendering => rendering.Preview.Site = site));

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        log.Messages.ShouldHaveSingleItem().ShouldBe($"Preview: the FluentCMS host refused the token for the draft of 'article': the host answered {expected}");
    }

    // Anyone can send a made-up token, so the same refusal is no warning at each start, and one for another reason is.
    [Fact]
    public async Task ARefusalThatRepeatsIsAWarningOnce()
    {
        var code = "FCMS3029";
        host.Answer = _ => Problem(HttpStatusCode.Unauthorized, code);
        using var services = Services();

        await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", services: services);
        await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(11))}", services: services);
        log.Messages.ShouldHaveSingleItem().ShouldContain("FCMS3029");

        await StartAsync($"type=page&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", services: services);
        code = "FCMS3121";
        await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", services: services);
        log.Messages.Count.ShouldBe(3);
        log.Messages[1].ShouldContain("'page'");
        log.Messages[2].ShouldContain("FCMS3121");
    }

    [Fact]
    public async Task AQueryTheHostRefusesFailsTheDraftReadRatherThanHidingTheDraft()
    {
        host.Answer = request => request.RequestUri!.Query.Contains("nope", StringComparison.Ordinal)
            ? Problem(HttpStatusCode.BadRequest, "FCMS2202")
            : Json(HttpStatusCode.OK, new { id = Id, slug = "a" });
        var preview = PreviewContextOf(CookieValue(Token(Now.AddMinutes(10))), "/en/articles/a");

        var problem = await Should.ThrowAsync<FluentCmsProblemException>(() =>
            preview.ReadDraftAsync<Article>(new ContentQuery { Fields = ["nope"] }, TestContext.Current.CancellationToken));

        problem.Code.ShouldBe("FCMS2202");
    }

    [Theory]
    [InlineData("document")]
    [InlineData("empty")]
    [InlineData(null)]
    public async Task AStartOutsideAFrameIsRefused(string? fetchDest)
    {
        var context = await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", fetchDest);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
        context.Response.Headers.SetCookie.ShouldBeEmpty();
        host.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEndedTokenAnswers401WithoutAskingTheHost()
    {
        var context = await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddSeconds(-1))}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        Body(context).ShouldContain("ended");
        context.Response.Headers.SetCookie.ShouldBeEmpty();
        host.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ATokenWithoutAnEndAnswers401()
    {
        var token = $"{Part(new { alg = "none" })}.{Part(new { sub = "editor" })}.signature";

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={token}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        host.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheCookieLastsNoLongerThanADay()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddDays(30))}");

        context.Response.Headers.SetCookie.ToString().ShouldContain("max-age=86400");
    }

    [Theory]
    [InlineData("type=article&id={id}&locale=en&token=short")]
    [InlineData("type=article&id={id}&locale=en&token=not-a-jwt-but-long-enough")]
    [InlineData("type=article&id={id}&locale=en&token={token}%0A")]
    [InlineData("type=article&id=nope&locale=en&token={token}")]
    [InlineData("type=post&id={id}&locale=en&token={token}")]
    [InlineData("type=article&id={id}&locale=de&token={token}")]
    [InlineData("id={id}&locale=en&token={token}")]
    [InlineData("type=article&id={id}&locale=&token={token}%00")]
    public async Task AMalformedLinkAnswers400WithoutAskingTheHost(string query)
    {
        var context = await StartAsync(query.Replace("{id}", Id.ToString()).Replace("{token}", Token(Now.AddMinutes(10))));

        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        context.Response.Headers.SetCookie.ShouldBeEmpty();
        host.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("\\evil.example")]
    [InlineData("\t/evil.example")]
    public async Task ADraftWhoseRouteLeavesTheSiteIsNotRedirectedTo(string slug)
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug });

        var context = await StartAsync($"type=page&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        context.Response.Headers.Location.ShouldBeEmpty();
        context.Response.Headers.SetCookie.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARouteThatThrowsAnswers400()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });

        var context = await StartAsync($"type=broken&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        context.Response.Headers.SetCookie.ShouldBeEmpty();
    }

    [Fact]
    public async Task AStartWhoseRouteThrowsIsLoggedWithTheStackTraceAndNothingOfTheDraft()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = RouteFailure.Marker });
        using var services = Services(rendering => rendering.Routes.Map("failing", ["slug"], RouteFailure.PathOf));

        await StartAsync($"type=failing&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", services: services);

        RouteFailure.ShouldBeLogged(log.Messages.ShouldHaveSingleItem(), log.Exceptions.ShouldHaveSingleItem());
    }

    // A route may take the name of a field from a value, so no name is told from one.
    [Theory]
    [InlineData("alone")]
    [InlineData("nested")]
    [InlineData("aggregate")]
    public async Task AStartWhoseRouteReadsAFieldItDoesNotListIsLoggedWithoutItsName(string shape)
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = RouteFailure.Marker });
        using var services = Services(rendering => rendering.Routes.Map("mistyped", ["slug"], entry =>
        {
            try
            {
                return ReadByValue(entry);
            }
            catch (KeyNotFoundException exception) when (shape != "alone")
            {
                throw shape == "nested" ? new InvalidOperationException("", exception) : new AggregateException(new FormatException(), exception);
            }
        }));

        await StartAsync($"type=mistyped&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", services: services);

        var message = log.Messages.ShouldHaveSingleItem();
        message.ShouldNotContain(RouteFailure.Marker);
        message.ShouldContain("FluentCMS.Rendering.UnlistedFieldException, whose message is left out");
        message.ShouldContain($"{nameof(ReadByValue)}(");
        if (shape == "alone")
        {
            message.ShouldStartWith(
                $"Preview: the route of 'mistyped' reads a field that it does not list (the log names it for a published entry, and not for a draft) for the entry {Id}, so its draft cannot be previewed;");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string ReadByValue(RouteEntry entry) => entry[entry["slug"]!]!;

    [Fact]
    public async Task AnUnfinishedDraftIsNoWarning()
    {
        string? slug = null;
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug });
        using var services = Services(rendering =>
        {
            rendering.Routes.Map("lowered", ["slug"], entry => $"/{entry["slug"]!.ToLowerInvariant()}");
            rendering.Routes.Map("numbered", ["slug"], entry => $"/{int.Parse(entry["slug"]!, CultureInfo.InvariantCulture)}");
            rendering.Routes.Map("faulty", ["slug"], entry => $"/{default(string)!.Trim()}");
        });

        foreach (var type in new[] { "lowered", "numbered", "faulty" })
        {
            var context = await StartAsync($"type={type}&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", services: services);
            context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        }

        log.Messages.ShouldBeEmpty();
        log.Minimum = LogLevel.Information;
        var other = Guid.NewGuid();
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = other, slug });
        await StartAsync($"type=lowered&id={other}&locale=en&token={Token(Now.AddMinutes(10))}", services: services);
        log.Messages.ShouldContain(message => message.StartsWith($"Preview: the route of 'lowered' threw NullReferenceException for the entry {other},"));
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug });

        // With a value in every field it is a fault of the route, which the unfinished drafts before it do not hide.
        log.Minimum = LogLevel.Warning;
        log.Messages.Clear();
        slug = "a";
        await StartAsync($"type=faulty&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", services: services);
        log.Messages.ShouldHaveSingleItem().ShouldContain("threw NullReferenceException");
    }

    // The path holds what the draft says, which nobody published.
    [Fact]
    public async Task AStartWhoseRouteLeavesTheSiteIsLoggedWithoutThePath()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = $"//{RouteFailure.Marker}" });

        await StartAsync($"type=page&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");

        var message = log.Messages.ShouldHaveSingleItem();
        message.ShouldStartWith($"Preview: the route of 'page' gave a path that is not local to the site for the entry {Id}, so its draft cannot be previewed;");
        message.ShouldNotContain(RouteFailure.Marker);
    }

    [Fact]
    public async Task AStartWithoutAPathIsAWarningOnceAnHourForAnEntryAndAKindOfFault()
    {
        var slug = "x";
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug });
        var clock = new SetTime(Now);
        using var services = Services(
            rendering => rendering.Routes.Map("numbered", ["slug"], entry => $"/{int.Parse(entry["slug"]!, CultureInfo.InvariantCulture)}"),
            more: collection => collection.AddSingleton<TimeProvider>(clock));

        await WarnsAsync(1);
        await WarnsAsync(0);
        slug = "99999999999";
        await WarnsAsync(1);
        await WarnsAsync(0);
        clock.Now += WarnedFailures.Window;
        await WarnsAsync(1);

        async Task WarnsAsync(int times)
        {
            log.Messages.Clear();
            var context = await StartAsync($"type=numbered&id={Id}&locale=en&token={Token(Now.AddHours(3))}", services: services);
            context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
            log.Messages.Count.ShouldBe(times);
        }
    }

    [Fact]
    public async Task ALinkWithoutALocaleIsOfTheSitesDefaultLocale()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });

        var context = await StartAsync($"type=article&id={Id}&token={Token(Now.AddMinutes(10))}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status303SeeOther);
        context.Response.Headers.Location.ToString().ShouldBe("/en/articles/a");
        host.Requests.ShouldHaveSingleItem().Uri.ShouldEndWith("locale=en");
    }

    [Theory]
    [InlineData("/site", "/site/evil.com")]
    [InlineData("/site/", "/site/evil.com")]
    [InlineData("/", "/evil.com")]
    public async Task TheRedirectOfTheStartStaysBelowThePathBase(string pathBase, string expected)
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "evil.com" });

        var context = HttpContextWith(null, "/fluentcms/preview", $"type=root&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");
        context.Request.PathBase = pathBase;
        context.Request.Headers["Sec-Fetch-Dest"] = "iframe";
        await PreviewEndpointRouteBuilderExtensions.StartAsync(context);

        context.Response.Headers.Location.ToString().ShouldBe(expected);
    }

    [Theory]
    [InlineData("/site", "/site/evil.com")]
    [InlineData("/site/", "/site/evil.com")]
    [InlineData("/", "/evil.com")]
    public async Task TheRedirectOfExitStaysBelowThePathBase(string pathBase, string expected)
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "evil.com" });

        var context = HttpContextWith(null, "/fluentcms/preview/exit", $"type=root&id={Id}&locale=en");
        context.Request.PathBase = pathBase;
        await PreviewEndpointRouteBuilderExtensions.ExitAsync(context);

        context.Response.Headers.Location.ToString().ShouldBe(expected);
    }

    [Theory]
    [InlineData("/site", "/site/")]
    [InlineData("/site/", "/site/")]
    [InlineData("/", "/")]
    public async Task ExitGoesToTheRootBelowThePathBase(string pathBase, string expected)
    {
        var context = HttpContextWith(null, "/fluentcms/preview/exit");
        context.Request.PathBase = pathBase;
        await PreviewEndpointRouteBuilderExtensions.ExitAsync(context);

        context.Response.Headers.Location.ToString().ShouldBe(expected);
    }

    [Theory]
    [InlineData("", "/en/a", "/en/a")]
    [InlineData("/", "/en/a", "/en/a")]
    [InlineData("/site/", "/en/a", "/site/en/a")]
    [InlineData("//", "/evil.com", "/")]
    [InlineData("", "/caf\u00e9", "/caf%C3%A9")]
    [InlineData("", "/a\\b", "/a%5Cb")]
    public void ALocationNeverNamesAnotherHost(string pathBase, string path, string expected) =>
        PreviewEndpointRouteBuilderExtensions.LocationOf(new PathString(pathBase.Length == 0 ? null : pathBase), path).ShouldBe(expected);

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"id\": 5}")]
    public async Task AMalformedAnswerOfTheHostGives502(string body)
    {
        host.Answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status502BadGateway);
        context.Response.Headers["X-Robots-Tag"].ToString().ShouldBe("noindex");
    }

    [Fact]
    public async Task ExitAfterAMalformedAnswerGoesToTheRoot()
    {
        host.Answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json", Encoding.UTF8, "application/json") };

        var context = await ExitAsync($"type=article&id={Id}&locale=en", cookie: null);

        context.Response.Headers.Location.ToString().ShouldBe("/");
    }

    [Fact]
    public async Task TheEndpointsWriteThePreviewHeadersThemselves()
    {
        var context = await ExitAsync("", cookie: null);

        context.Response.Headers.CacheControl.ToString().ShouldBe("no-store");
        context.Response.Headers["X-Robots-Tag"].ToString().ShouldBe("noindex");
        context.Response.Headers.ContentSecurityPolicy.ToString().ShouldBe($"frame-ancestors {AdminOrigin}");
    }

    [Fact]
    public async Task ARedirectOutsideAsciiIsEscaped()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "café" });

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");

        context.Response.Headers.Location.ToString().ShouldBe("/en/articles/caf%C3%A9");
    }

    [Fact]
    public async Task AHostThatDoesNotAnswerGives502AndTheLogHasNoToken()
    {
        host.Answer = _ => throw new HttpRequestException("connection refused");
        var token = Token(Now.AddMinutes(10));

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={token}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status502BadGateway);
        context.Response.Headers.SetCookie.ShouldBeEmpty();
        log.Messages.ShouldHaveSingleItem().ShouldNotContain(token);
    }

    // A 400 without a code is not the API's answer to the app's query, such as a proxy's.
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task AnErrorOfTheHostGives502(HttpStatusCode status)
    {
        host.Answer = _ => Problem(status, null);

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}");

        context.Response.StatusCode.ShouldBe(StatusCodes.Status502BadGateway);
        log.Messages.ShouldHaveSingleItem().ShouldContain($"could not check the token: the host answered {(int)status}");
    }

    [Fact]
    public async Task ExitEndsTheCookieAndGoesToThePublishedPageWithTheKey()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "published-slug" });

        var context = await ExitAsync("", CookieValue(Token(Now.AddMinutes(10))));

        context.Response.StatusCode.ShouldBe(StatusCodes.Status303SeeOther);
        context.Response.Headers.Location.ToString().ShouldBe("/en/articles/published-slug");
        var cookie = context.Response.Headers.SetCookie.ToString().ToLowerInvariant();
        cookie.ShouldStartWith("__host-fluentcms-preview=;");
        cookie.ShouldContain("expires=thu, 01 jan 1970");
        cookie.ShouldContain("partitioned");
        cookie.ShouldContain("samesite=none");

        var request = host.Requests.ShouldHaveSingleItem();
        request.Uri.ShouldBe($"https://cms.example.com/api/delivery/v1/article/{Id}?fields=slug&locale=en");
        request.Authorization.ShouldBe($"ApiKey {DeliveryKey}");
    }

    [Fact]
    public async Task ExitGoesToTheRootWhenTheEntryIsNotPublished()
    {
        host.Answer = _ => Problem(HttpStatusCode.NotFound, "FCMS2001");

        var context = await ExitAsync($"type=article&id={Id}&locale=en", cookie: null);

        context.Response.Headers.Location.ToString().ShouldBe("/");
        context.Response.Headers.SetCookie.ToString().ShouldStartWith("__Host-fluentcms-preview=;");
    }

    // The entry is published, and still nothing of it but its type and id is in the log.
    [Theory]
    [InlineData("failing", "threw InvalidOperationException")]
    [InlineData("mistyped", "reads a field that it does not list")]
    [InlineData("leaving", "gave a path that is not local to the site")]
    public async Task ExitToTheRootForAnEntryWithoutAPathIsLoggedOnceAndNotAsAWarning(string type, string reason)
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = RouteFailure.Marker });
        using var services = Services(rendering =>
        {
            rendering.Routes.Map("failing", ["slug"], RouteFailure.PathOf);
            rendering.Routes.Map("mistyped", ["slug"], ReadByValue);
            rendering.Routes.Map("leaving", ["slug"], entry => $"//{entry["slug"]}");
        });
        var other = Guid.NewGuid();
        await ExitAsync();
        Lines().ShouldBeEmpty();

        log.Minimum = LogLevel.Information;
        await ExitAsync();
        Lines().ShouldBeEmpty();
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = other, slug = RouteFailure.Marker });
        await ExitAsync(other);
        await ExitAsync(other);

        var message = Lines().ShouldHaveSingleItem();
        message.ShouldStartWith($"Preview: the route of '{type}' {reason}");
        message.ShouldContain($"for the published entry {other}, so the end of its preview went to the site's root");
        message.ShouldNotContain(RouteFailure.Marker);

        // The client of the host logs its requests at the same level.
        IEnumerable<string> Lines() => log.Messages.Where(line => line.StartsWith("Preview:", StringComparison.Ordinal));

        async Task ExitAsync(Guid? id = null)
        {
            var context = HttpContextWith(null, "/fluentcms/preview/exit", $"type={type}&id={id ?? Id}&locale=en", services: services);
            await PreviewEndpointRouteBuilderExtensions.ExitAsync(context);
            context.Response.Headers.Location.ToString().ShouldBe("/");
        }
    }

    [Fact]
    public async Task ExitWithoutALocaleReadsTheDefaultLocale()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "published-slug" });

        var context = await ExitAsync($"type=article&id={Id}", cookie: null);

        context.Response.Headers.Location.ToString().ShouldBe("/en/articles/published-slug");
        host.Requests.ShouldHaveSingleItem().Uri.ShouldEndWith("locale=en");
    }

    [Fact]
    public async Task ExitWithoutAnEntryGoesToTheRoot()
    {
        var context = await ExitAsync("", cookie: null);

        context.Response.Headers.Location.ToString().ShouldBe("/");
        host.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheTemplateWithoutItsTokenEndsThePreviewAndShowsThePublishedPage()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "published-slug" });

        var context = await StartAsync($"type=article&id={Id}&locale=en");

        context.Response.Headers.Location.ToString().ShouldBe("/en/articles/published-slug");
        context.Response.Headers.SetCookie.ToString().ShouldStartWith("__Host-fluentcms-preview=;");
        host.Requests.ShouldHaveSingleItem().Authorization.ShouldBe($"ApiKey {DeliveryKey}");
    }

    [Fact]
    public async Task TheDraftIsReadWithTheTokenAtItsOwnPath()
    {
        var token = Token(Now.AddMinutes(10));
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a", title = "Draft title" });

        var draft = await PreviewContextOf(CookieValue(token), "/en/articles/a").ReadDraftAsync<Article>(cancellationToken: TestContext.Current.CancellationToken);

        draft.ShouldNotBeNull().Title.ShouldBe("Draft title");
        host.Requests.Count.ShouldBe(2);
        host.Requests.ShouldAllBe(request => request.Authorization == $"Preview {token}");
        host.Requests[1].Uri.ShouldBe($"https://cms.example.com/api/delivery/v1/article/{Id}?status=draft&locale=en");
    }

    [Fact]
    public async Task TheDraftIsNotShownAtAnotherPath()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });

        var draft = await PreviewContextOf(CookieValue(Token(Now.AddMinutes(10))), "/en/articles/b").ReadDraftAsync<Article>(cancellationToken: TestContext.Current.CancellationToken);

        draft.ShouldBeNull();
        host.Requests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task TheDraftIsNotReadForAnotherType()
    {
        var draft = await PreviewContextOf(CookieValue(Token(Now.AddMinutes(10))), "/en/articles/a").ReadDraftAsync<Page>(cancellationToken: TestContext.Current.CancellationToken);

        draft.ShouldBeNull();
        host.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARouteThatThrowsShowsNoDraft()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });
        var cookie = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { token = Token(Now.AddMinutes(10)), type = "broken", id = Id.ToString("D"), locale = "en" }));

        var draft = await PreviewContextOf(cookie, "/a").ReadDraftAsync<Entry>(cancellationToken: TestContext.Current.CancellationToken);

        draft.ShouldBeNull();
    }

    [Fact]
    public async Task ARefusedTokenShowsNoDraft()
    {
        host.Answer = _ => Problem(HttpStatusCode.Unauthorized, "FCMS3028");

        var draft = await PreviewContextOf(CookieValue(Token(Now.AddMinutes(10))), "/en/articles/a").ReadDraftAsync<Article>(cancellationToken: TestContext.Current.CancellationToken);

        draft.ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("e30")]
    public void AMalformedCookieIsNoPreview(string value)
    {
        var preview = PreviewContextOf(value, "/");

        preview.IsActive.ShouldBeFalse();
        preview.Entry.ShouldBeNull();
    }

    [Fact]
    public async Task WithoutTheEndpointsTheCookieIsNoPreviewAndItsTokenIsNotSent()
    {
        var preview = PreviewContextOf(CookieValue(Token(Now.AddMinutes(10))), "/en/articles/a", mapped: false);

        var draft = await preview.ReadDraftAsync<Article>(cancellationToken: TestContext.Current.CancellationToken);

        draft.ShouldBeNull();
        preview.IsActive.ShouldBeFalse();
        preview.Entry.ShouldBeNull();
        host.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheBridgeNamesTheEntryAndTheAdminButNotTheToken()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });
        var token = Token(Now.AddMinutes(10));

        var html = await RenderBridgeAsync(CookieValue(token), "/en/articles/a");

        html.ShouldContain($"<fluentcms-preview data-admin-origin=\"{AdminOrigin}\" data-type=\"article\" data-id=\"{Id}\" data-locale=\"en\"></fluentcms-preview>");
        html.ShouldContain("<script type=\"module\" src=\"_content/FluentCMS.Rendering/preview-bridge.js\"></script>");
        html.ShouldNotContain(token);
        html.ShouldNotContain(DeliveryKey);
    }

    [Fact]
    public async Task TheBridgeWritesNothingWithoutAPreview()
    {
        (await RenderBridgeAsync(cookie: null)).ShouldBeEmpty();
    }

    // The admin hears "ready" only from the page that shows the draft, not from every page the visitor opens in the frame.
    [Fact]
    public async Task TheBridgeWritesNothingOnAnotherPageOfThePreview()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a" });

        (await RenderBridgeAsync(CookieValue(Token(Now.AddMinutes(10))), "/en/articles/other")).ShouldBeEmpty();
        host.Requests.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TheBridgeWritesNothingWhenTheDraftIsNotShown(HttpStatusCode status)
    {
        host.Answer = _ => Problem(status, status == HttpStatusCode.Unauthorized ? "FCMS3029" : null);

        (await RenderBridgeAsync(CookieValue(Token(Now.AddMinutes(10))), "/en/articles/a")).ShouldBeEmpty();
    }

    [Fact]
    public async Task TheBridgeAndThePageReadThePathOfTheDraftOnce()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, slug = "a", title = "Draft" });
        var context = HttpContextWith(CookieValue(Token(Now.AddMinutes(10))), "/en/articles/a");
        context.RequestServices.GetRequiredService<IHttpContextAccessor>().HttpContext = context;

        var draft = await context.RequestServices.GetRequiredService<IPreviewContext>().ReadDraftAsync<Article>(cancellationToken: TestContext.Current.CancellationToken);
        var html = await RenderBridgeAsync(context);

        draft.ShouldNotBeNull().Title.ShouldBe("Draft");
        html.ShouldStartWith("<fluentcms-preview ");
        host.Requests.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(true, "/en/articles/a")]
    [InlineData(false, "/fluentcms/preview")]
    [InlineData(false, "/fluentcms/preview/exit")]
    public async Task APreviewAnswerIsNeverStoredIndexedOrFramedElsewhere(bool withCookie, string path)
    {
        var context = await RunPipelineAsync(path, withCookie ? CookieValue(Token(Now.AddMinutes(10))) : null, mapped: true);

        var headers = context.Response.Headers;
        headers.CacheControl.ToString().ShouldBe("no-store");
        headers["X-Robots-Tag"].ToString().ShouldBe("noindex");
        headers["Referrer-Policy"].ToString().ShouldBe("no-referrer");
        headers.ContentSecurityPolicy.ToArray().ShouldBe(["default-src 'self'", $"frame-ancestors {AdminOrigin}"]);
        headers.ETag.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAnswerWithoutAPreviewKeepsItsHeaders(bool mapped)
    {
        var context = await RunPipelineAsync("/en/articles/a", mapped ? null : CookieValue(Token(Now.AddMinutes(10))), mapped);

        var headers = context.Response.Headers;
        headers.CacheControl.ToString().ShouldBe("public, max-age=60");
        headers.ContainsKey("X-Robots-Tag").ShouldBeFalse();
        headers.ContentSecurityPolicy.ToString().ShouldBe("default-src 'self'");
    }

    // A cookie of the name that the start did not set, such as one a script of the site wrote, is no preview.
    [Theory]
    [InlineData("not base64!")]
    [InlineData("e30")]
    public async Task AMalformedCookieChangesNeitherTheHeadersNorTheCache(string cookie)
    {
        var context = await RunPipelineAsync("/en/articles/a", cookie, mapped: true);

        context.Response.Headers.CacheControl.ToString().ShouldBe("public, max-age=60");
        context.Response.Headers.ContainsKey("X-Robots-Tag").ShouldBeFalse();

        var cache = new OutputCacheContext { HttpContext = HttpContextWith(cookie) };
        cache.EnableOutputCaching = cache.AllowCacheLookup = cache.AllowCacheStorage = true;
        await new PreviewCachePolicy().CacheRequestAsync(cache, TestContext.Current.CancellationToken);
        await new PreviewCachePolicy().ServeResponseAsync(cache, TestContext.Current.CancellationToken);

        (cache.EnableOutputCaching, cache.AllowCacheLookup, cache.AllowCacheStorage).ShouldBe((true, true, true));
        cache.CacheVaryByRules.VaryByValues.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheCachePolicySkipsTheCacheForARequestWithTheCookie()
    {
        var policy = new PreviewCachePolicy();
        var preview = new OutputCacheContext { HttpContext = HttpContextWith(CookieValue(Token(Now.AddMinutes(10)))) };
        preview.EnableOutputCaching = preview.AllowCacheLookup = preview.AllowCacheStorage = true;
        var visitor = new OutputCacheContext { HttpContext = HttpContextWith(null) };
        visitor.EnableOutputCaching = visitor.AllowCacheLookup = visitor.AllowCacheStorage = true;

        await policy.CacheRequestAsync(preview, TestContext.Current.CancellationToken);
        await policy.CacheRequestAsync(visitor, TestContext.Current.CancellationToken);

        (preview.EnableOutputCaching, preview.AllowCacheLookup, preview.AllowCacheStorage).ShouldBe((false, false, false));
        var token = Token(Now.AddMinutes(10));
        preview.CacheVaryByRules.VaryByValues["fluentcms-preview"].ShouldBe(PreviewCachePolicy.VaryValue(CookieValue(token)));
        preview.CacheVaryByRules.VaryByValues["fluentcms-preview"].ShouldNotContain(token);
        PreviewCachePolicy.VaryValue(CookieValue(Token(Now.AddMinutes(11)))).ShouldNotBe(PreviewCachePolicy.VaryValue(CookieValue(token)));
        visitor.CacheVaryByRules.VaryByValues.ShouldBeEmpty();
        (visitor.EnableOutputCaching, visitor.AllowCacheLookup, visitor.AllowCacheStorage).ShouldBe((true, true, true));

        preview.AllowCacheStorage = true;
        await policy.ServeResponseAsync(preview, TestContext.Current.CancellationToken);
        preview.AllowCacheStorage.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, "client-site", "client-site")]
    [InlineData("my-site", null, "my-site")]
    [InlineData("my-site", "client-site", "my-site")]
    [InlineData("", "client-site", "client-site")]
    public async Task TheDraftIsReadInTheSiteTheAppStatesElseInTheOneOfItsClient(string? stated, string? client, string? expected)
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, status = "draft", locale = "en", slug = "draft-slug" });

        var context = await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", services: Services(rendering => rendering.Preview.Site = stated, client));

        context.Response.StatusCode.ShouldBe(StatusCodes.Status303SeeOther);
        host.Requests.ShouldHaveSingleItem().Sites.ShouldBe(expected is null ? [] : [expected]);
    }

    // The draft is read on a client of the package's own, so a handler of the app's client names no site there, and one that
    // runs on every client of the app has the last word.
    [Theory]
    [InlineData(false, null, null)]
    [InlineData(false, "my-site", "my-site")]
    [InlineData(true, null, "handler-site")]
    [InlineData(true, "my-site", "handler-site")]
    public async Task AHandlerNamesTheSiteOfTheDraftOnlyWhereItRunsOnEveryClient(bool everyClient, string? stated, string? expected)
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, status = "draft", locale = "en", slug = "draft-slug" });
        using var services = Services(rendering => rendering.Preview.Site = stated, more: services =>
        {
            if (everyClient)
            {
                services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler(() => new SiteHandler("handler-site")));
            }
            else
            {
                services.AddHttpClient<FluentCmsClient>().AddHttpMessageHandler(() => new SiteHandler("handler-site"));
            }
        });

        await StartAsync($"type=article&id={Id}&locale=en&token={Token(Now.AddMinutes(10))}", services: services);
        host.Requests.ShouldHaveSingleItem().Sites.ShouldBe(expected is null ? [] : [expected]);

        // The app's own reads go through the handler either way.
        await PreviewEndpointRouteBuilderExtensions.ExitAsync(HttpContextWith(null, "/fluentcms/preview/exit", $"type=article&id={Id}&locale=en", services: services));
        host.Requests[^1].Sites.ShouldBe(["handler-site"]);
    }

    // Published reads go through the app's own client.
    [Fact]
    public async Task ThePublishedReadOfTheExitDoesNotTakeTheStatedSite()
    {
        host.Answer = _ => Json(HttpStatusCode.OK, new { id = Id, status = "published", locale = "en", slug = "hello" });
        var context = HttpContextWith(null, "/fluentcms/preview/exit", $"type=article&id={Id}&locale=en", services: Services(rendering => rendering.Preview.Site = "my-site", "client-site"));

        await PreviewEndpointRouteBuilderExtensions.ExitAsync(context);

        context.Response.Headers.Location.ToString().ShouldBe("/en/articles/hello");
        host.Requests.ShouldHaveSingleItem().Sites.ShouldBe(["client-site"]);
    }

    [Theory]
    [InlineData("my-site")]
    [InlineData("0b0e2c55-6f2a-4d4e-9d7a-2f5a7d0e1a01")]
    public void TakesASiteByItsSlugOrItsId(string site) =>
        Options(rendering => rendering.Preview.Site = site).Preview.Site.ShouldBe(site);

    [Theory]
    [InlineData(" ")]
    [InlineData("my site")]
    [InlineData("my-site\r\nX-Other: 1")]
    [InlineData("one,two")]
    [InlineData("https://www.example.com")]
    public void RefusesASiteThatIsNoSlugAndNoId(string site)
    {
        var failure = Should.Throw<OptionsValidationException>(() => Options(rendering => rendering.Preview.Site = site));

        failure.Failures.ShouldHaveSingleItem().ShouldContain($"FluentCms:Rendering:Preview:Site is '{site}'");
    }

    [Theory]
    [InlineData("https://CMS.Example.com:443/", "https://cms.example.com")]
    [InlineData("http://localhost:5001", "http://localhost:5001")]
    [InlineData("https://bücher.example", "https://xn--bcher-kva.example")]
    public void TheAdminOriginIsWrittenAsABrowserWritesIt(string adminOrigin, string expected) =>
        Options(rendering => rendering.Preview.AdminOrigin = adminOrigin).Preview.AdminOrigin.ShouldBe(expected);

    [Theory]
    [InlineData("cms.example.com", "Preview:AdminOrigin is 'cms.example.com'")]
    [InlineData("https://cms.example.com/admin", "Preview:AdminOrigin is 'https://cms.example.com/admin'")]
    [InlineData("https://www.example.com", "Preview:AdminOrigin is the site's own origin")]
    public void RefusesAnAdminOriginThatIsNotAnotherOrigin(string adminOrigin, string error)
    {
        var failure = Should.Throw<OptionsValidationException>(() => Options(rendering => rendering.Preview.AdminOrigin = adminOrigin));

        failure.Failures.ShouldHaveSingleItem().ShouldContain($"FluentCms:Rendering:{error}");
    }

    [Theory]
    [InlineData("")]
    [InlineData("preview")]
    [InlineData("/preview/")]
    [InlineData("//evil.example")]
    [InlineData("/a/../b")]
    [InlineData("/pre view")]
    public void RefusesAPreviewPathThatIsNotALocalPath(string path)
    {
        var failure = Should.Throw<OptionsValidationException>(() => Options(rendering => rendering.Preview.Path = path));

        failure.Failures.ShouldHaveSingleItem().ShouldContain("FluentCms:Rendering:Preview:Path");
    }

    [Fact]
    public void MappingThePreviewNeedsTheAdminOrigin()
    {
        var app = App(adminOrigin: null);

        Should.Throw<InvalidOperationException>(() => app.MapFluentCmsPreview()).Message.ShouldContain("Preview:AdminOrigin is not set");
    }

    [Fact]
    public void MappingThePreviewNeedsTheAppsClient()
    {
        var app = App(AdminOrigin, client: false);

        Should.Throw<InvalidOperationException>(() => app.MapFluentCmsPreview()).Message.ShouldContain("AddHttpClient<FluentCmsClient>");
    }

    [Fact]
    public void MapsTheStartAndExitEndpoints()
    {
        var app = App(AdminOrigin);

        app.MapFluentCmsPreview();

        var patterns = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText);
        patterns.ShouldBe(["/fluentcms/preview/", "/fluentcms/preview/", "/fluentcms/preview/exit"], ignoreOrder: true);
    }

    private ServiceProvider Services(Action<RenderingOptions>? configure = null, string? clientSite = null, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging(logging => logging.AddProvider(log));
        services.AddSingleton<TimeProvider>(new FixedTime(Now));
        services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = "https://www.example.com";
            rendering.Locales.Add("en");
            rendering.Locales.Add("fr");
            rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");
            rendering.Routes.Map("page", ["slug"], entry => entry["slug"]!);
            rendering.Routes.Map("root", ["slug"], entry => $"/{entry["slug"]}");
            rendering.Routes.Map("bylined", ["author"], entry => $"/by/{entry["author"]}");
            rendering.Routes.Map("dated", ["publishedAt"], entry => $"/dated/{entry["publishedAt"]}");
            rendering.Routes.Map("meeting", ["startsAt"], entry => $"/meeting/{entry["startsAt"]}");
            rendering.Routes.Map("broken", ["slug"], entry => throw new FormatException(entry["slug"]));
            rendering.Preview.AdminOrigin = AdminOrigin;
            configure?.Invoke(rendering);
        });
        services.AddHttpClient<FluentCmsClient>(http =>
        {
            http.BaseAddress = new Uri("https://cms.example.com/");
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("ApiKey", DeliveryKey);
            if (clientSite is not null)
            {
                http.DefaultRequestHeaders.Add("X-Cms-Site", clientSite);
            }
        }).ConfigurePrimaryHttpMessageHandler(() => host);
        services.AddHttpClient(PreviewReader.ClientName).ConfigurePrimaryHttpMessageHandler(() => host);
        more?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private RenderingOptions Options(Action<RenderingOptions> configure) =>
        Services(configure).GetRequiredService<IOptions<RenderingOptions>>().Value;

    private DefaultHttpContext HttpContextWith(string? cookie, string path = "/", string query = "", bool mapped = true, ServiceProvider? services = null)
    {
        var context = new DefaultHttpContext { RequestServices = (services ?? Services()).CreateScope().ServiceProvider };
        context.RequestServices.GetRequiredService<PreviewMapped>().IsMapped = mapped;
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query.Length == 0 ? "" : "?" + query);
        context.Response.Body = new MemoryStream();
        if (cookie is not null)
        {
            context.Request.Headers.Cookie = $"__Host-fluentcms-preview={cookie}";
        }

        return context;
    }

    private async Task<HttpContext> PostAsync(string query, string body, string? fetchDest = "iframe", string? contentType = "application/x-www-form-urlencoded", bool withLength = true, ServiceProvider? services = null, BodySizeFeature? limit = null)
    {
        var context = HttpContextWith(null, "/fluentcms/preview", query, services: services);
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Request.Method = HttpMethods.Post;
        context.Request.Body = new MemoryStream(bytes);
        context.Request.ContentType = contentType;
        context.Request.ContentLength = withLength ? bytes.Length : null;
        if (limit is not null)
        {
            context.Features.Set<IHttpMaxRequestBodySizeFeature>(limit);
        }

        if (fetchDest is not null)
        {
            context.Request.Headers["Sec-Fetch-Dest"] = fetchDest;
        }

        await PreviewEndpointRouteBuilderExtensions.PostAsync(context);
        return context;
    }

    private async Task<HttpContext> StartAsync(string query, string? fetchDest = "iframe", ServiceProvider? services = null)
    {
        var context = HttpContextWith(null, "/fluentcms/preview", query, services: services);
        if (fetchDest is not null)
        {
            context.Request.Headers["Sec-Fetch-Dest"] = fetchDest;
        }

        await PreviewEndpointRouteBuilderExtensions.StartAsync(context);
        return context;
    }

    private async Task<HttpContext> ExitAsync(string query, string? cookie)
    {
        var context = HttpContextWith(cookie, "/fluentcms/preview/exit", query);
        await PreviewEndpointRouteBuilderExtensions.ExitAsync(context);
        return context;
    }

    private IPreviewContext PreviewContextOf(string? cookie, string path, bool mapped = true)
    {
        var context = HttpContextWith(cookie, path, mapped: mapped);
        context.RequestServices.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
        return context.RequestServices.GetRequiredService<IPreviewContext>();
    }

    private async Task<string> RenderBridgeAsync(string? cookie, string path = "/")
    {
        var context = HttpContextWith(cookie, path);
        context.RequestServices.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
        return await RenderBridgeAsync(context);
    }

    private static async Task<string> RenderBridgeAsync(HttpContext context)
    {
        await using var renderer = new HtmlRenderer(context.RequestServices, context.RequestServices.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<PreviewBridge>()).ToHtmlString());
    }

    // The pipeline of the startup filter around an app that writes its own caching and policy headers.
    private async Task<HttpContext> RunPipelineAsync(string path, string? cookie, bool mapped)
    {
        var context = HttpContextWith(cookie, path, mapped: mapped);
        var response = new StartingResponseFeature();
        context.Features.Set<IHttpResponseFeature>(response);

        var filter = context.RequestServices.GetServices<IStartupFilter>().OfType<PreviewHeaders>().Single();
        var app = new ApplicationBuilder(context.RequestServices);
        filter.Configure(builder => builder.Run(inner =>
        {
            inner.Response.Headers.CacheControl = "public, max-age=60";
            inner.Response.Headers.ETag = "\"1\"";
            inner.Response.Headers.ContentSecurityPolicy = "default-src 'self'";
            return Task.CompletedTask;
        }))(app);

        await app.Build()(context);
        await response.StartAsync();
        return context;
    }

    private static WebApplication App(string? adminOrigin, bool client = true)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = "https://www.example.com";
            rendering.Locales.Add("en");
            rendering.Preview.AdminOrigin = adminOrigin;
        });
        if (client)
        {
            builder.Services.AddHttpClient<FluentCmsClient>(http => http.BaseAddress = new Uri("https://cms.example.com/"));
        }

        return builder.Build();
    }

    private static string CookieValue(string token)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new { token, type = "article", id = Id.ToString("D"), locale = "en" });
        return Base64Url.EncodeToString(json);
    }

    private static string CookieOf(HttpContext context)
    {
        var cookie = context.Response.Headers.SetCookie.ToString();
        return cookie[(cookie.IndexOf('=') + 1)..cookie.IndexOf(';')];
    }

    private static string Token(DateTimeOffset expires) =>
        $"{Part(new { alg = "RS256", typ = "fcms-preview+jwt" })}.{Part(new { sub = "editor", exp = expires.ToUnixTimeSeconds() })}.c2lnbmF0dXJl";

    private static string Part(object value) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(value));

    private static string Body(HttpContext context) => Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    private static HttpResponseMessage Json(HttpStatusCode status, object value) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string? code) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { status = (int)status, title = "Refused", code }), Encoding.UTF8, "application/problem+json"),
        };

    [ContentType("article")]
    private sealed class Article : Entry
    {
        public string? Slug { get; set; }

        public string? Title { get; set; }
    }

    [ContentType("page")]
    private sealed class Page : Entry
    {
    }

    private sealed record HostRequest(string Uri, string? Authorization, IReadOnlyList<string> Sites);

    private sealed class FakeHost : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        public List<HostRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new HostRequest(
                request.RequestUri!.ToString(),
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("X-Cms-Site", out var sites) ? [.. sites] : []));
            return Task.FromResult(Answer(request));
        }
    }

    private sealed class SiteHandler(string site) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Remove("X-Cms-Site");
            request.Headers.Add("X-Cms-Site", site);
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SetTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StartingResponseFeature : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> starting = [];

        public override void OnStarting(Func<object, Task> callback, object state) => starting.Add((callback, state));

        public async Task StartAsync()
        {
            for (var index = starting.Count - 1; index >= 0; index--)
            {
                await starting[index].Callback(starting[index].State);
            }
        }
    }

    private sealed class BodySizeFeature : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;

        public long? MaxRequestBodySize { get; set; } = 30_000_000;
    }

    private sealed class CapturingLogger : ILoggerProvider, ILogger
    {
        public List<string> Messages { get; } = [];

        public List<Exception> Exceptions { get; } = [];

        public LogLevel Minimum { get; set; } = LogLevel.Warning;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= Minimum;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Messages.Add(formatter(state, exception) + exception);
                if (exception is not null)
                {
                    Exceptions.Add(exception);
                }
            }
        }

        public void Dispose()
        {
        }
    }
}
