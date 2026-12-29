using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

// The webhook endpoint of a real app on a loopback port, whose pages answer how often they were rendered, so a page that
// was evicted answers another number.
public class WebhookTests
{
    private const string Secret = "whsec_0123456789abcdef";

    private static readonly Guid Entry = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Other = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    [Theory]
    [InlineData("content.published")]
    [InlineData("content.unpublished")]
    [InlineData("content.trashed")]
    [InlineData("content.restored")]
    [InlineData("content.purged")]
    public async Task AChangeOfPublishedContentEvictsItsTypeAndEntry(string name)
    {
        await using var site = await Site.StartAsync();

        (await site.SendAsync(Content(name))).ShouldBe((HttpStatusCode.OK, $$"""{"evicted":["article","entry:{{Entry}}"]}"""));

        (await site.EvictedAsync()).ShouldBe(["/articles", "/entry", "/sitemap.xml"]);
    }

    [Theory]
    [InlineData("content.draft_saved")]
    [InlineData("content.version_restored")]
    [InlineData("content.stage_changed")]
    [InlineData("media.uploaded")]
    [InlineData("media.moved")]
    [InlineData("ping")]
    [InlineData("content.of_a_later_version")]
    public async Task AnEventThatChangesNothingPublishedEvictsNothing(string name)
    {
        await using var site = await Site.StartAsync();

        (await site.SendAsync(Content(name))).ShouldBe((HttpStatusCode.OK, """{"evicted":[]}"""));

        (await site.EvictedAsync()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("media.updated")]
    [InlineData("media.replaced")]
    [InlineData("media.deleted")]
    public async Task AChangeOfAnImageEvictsEveryPage(string name)
    {
        await using var site = await Site.StartAsync();

        (await site.SendAsync(Body(name, new { assetId = Other }))).Status.ShouldBe(HttpStatusCode.OK);

        (await site.EvictedAsync()).ShouldBe(["/articles", "/entry", "/untagged"]);
    }

    [Theory]
    [InlineData("type:3f2504e0-4f89-11d3-9a0c-0305e82c3301:article", "/articles", "/sitemap.xml")]
    [InlineData("type:global:article", "/articles", "/sitemap.xml")]
    [InlineData("entry:0f8fad5b-d9cb-469f-a165-70867728950e", "/entry")]
    [InlineData("media:7c9e6679-7425-40de-944b-e07fc1f90ae7", "/articles", "/entry", "/untagged")]
    [InlineData("media-presets:3f2504e0-4f89-11d3-9a0c-0305e82c3301", "/articles", "/entry", "/untagged")]
    [InlineData("site:3f2504e0-4f89-11d3-9a0c-0305e82c3301", "/articles", "/entry", "/untagged", "/sitemap.xml")]
    [InlineData("another")]
    public async Task ATagOfTheCmsEvictsThePagesItStandsFor(string tag, params string[] evicted)
    {
        await using var site = await Site.StartAsync();

        (await site.SendAsync(Body("cache.invalidated", new { tags = new[] { tag }, types = Array.Empty<string>() }))).Status.ShouldBe(HttpStatusCode.OK);

        (await site.EvictedAsync()).ShouldBe(evicted);
    }

    // The removal of the references to a deleted target names the types of the entries beside their entry tags.
    [Fact]
    public async Task ATypeNamedBesideTheTagsIsEvicted()
    {
        await using var site = await Site.StartAsync();

        (await site.SendAsync(Body("cache.invalidated", new { tags = new[] { $"entry:{Other}" }, types = (List<string>)["article"] }))).Status.ShouldBe(HttpStatusCode.OK);

        (await site.EvictedAsync()).ShouldBe(["/articles", "/sitemap.xml"]);
    }

    [Theory]
    [InlineData("content.published", """{"documentId":"0f8fad5b-d9cb-469f-a165-70867728950e"}""")]
    [InlineData("content.published", """{"type":"article","documentId":"one"}""")]
    [InlineData("content.published", "null")]
    [InlineData("cache.invalidated", "{}")]
    public async Task AnEventThatDoesNotNameWhatChangedIsRefused(string name, string data)
    {
        await using var site = await Site.StartAsync();

        (await site.SendAsync($$"""{"event":"{{name}}","data":{{data}}}""")).Status.ShouldBe(HttpStatusCode.BadRequest);

        (await site.EvictedAsync()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"event":1}""")]
    [InlineData("""{"event":"\ud800"}""")]
    public async Task ABodyThatIsNoPayloadIsRefused(string body)
    {
        await using var site = await Site.StartAsync();

        (await site.SendAsync(body)).Status.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ADeliveryThatTheSecretDidNotSignIsRefused()
    {
        await using var site = await Site.StartAsync();
        var body = Content("content.published");
        var now = DateTimeOffset.UtcNow;

        string?[] refused =
        [
            null,
            "",
            "t=1",
            Sign(body, "whsec_another0123456", now),
            Sign(body + " ", Secret, now),
            Sign(body, Secret, now.AddMinutes(-6)),
            Sign(body, Secret, now.AddMinutes(6)),
        ];
        foreach (var signature in refused)
        {
            (await site.SendAsync(body, signature)).ShouldBe((HttpStatusCode.Unauthorized, """{"error":"The signature is not valid."}"""), signature);
        }

        (await site.EvictedAsync()).ShouldBeEmpty();
        site.Logs.Count.ShouldBe(refused.Length);
        site.Logs.ShouldAllBe(line => !line.Contains(Secret));
    }

    // While a secret is rotated, the CMS signs with the new one and the old one.
    [Fact]
    public async Task OneOfSeveralSignaturesIsEnough()
    {
        await using var site = await Site.StartAsync();
        var body = Content("content.published");
        var now = DateTimeOffset.UtcNow;
        var known = Sign(body, Secret, now);
        var unknown = Sign(body, "whsec_another0123456", now);

        (await site.SendAsync(body, $"{unknown},{known[(known.IndexOf(',') + 1)..]}")).Status.ShouldBe(HttpStatusCode.OK);
        (await site.SendAsync(body, $"{known},{unknown[(unknown.IndexOf(',') + 1)..]}")).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(-4)]
    [InlineData(4)]
    public async Task AClockThatIsMinutesApartIsAccepted(int minutes)
    {
        await using var site = await Site.StartAsync();
        var body = Content("ping");

        (await site.SendAsync(body, Sign(body, Secret, DateTimeOffset.UtcNow.AddMinutes(minutes)))).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABodyOverTheLimitIsRefused(bool chunked)
    {
        await using var site = await Site.StartAsync();

        (await site.SendAsync(new string(' ', (1024 * 1024) + 1), chunked: chunked)).Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task WithoutASecretItAnswers404AndTheAppSaysSoAtStart()
    {
        await using var site = await Site.StartAsync(webhook => webhook.Secret = "");

        site.Logs.ShouldHaveSingleItem().ShouldContain("FluentCms:Rendering:Webhook:Secret");
        (await site.SendAsync(Content("content.published"))).ShouldBe((HttpStatusCode.NotFound, """{"error":"The webhook has no secret."}"""));
        (await site.EvictedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task ItIsMappedAtTheConfiguredPath()
    {
        await using var site = await Site.StartAsync(webhook => webhook.Path = "/api/revalidate");

        (await site.SendAsync(Content("ping"))).Status.ShouldBe(HttpStatusCode.NotFound);
        (await site.SendAsync(Content("ping"), path: "/api/revalidate")).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("hook")]
    [InlineData("/")]
    [InlineData("/a/{id}")]
    [InlineData("/a/..")]
    public async Task AMalformedPathStopsTheApp(string path)
    {
        var exception = await Should.ThrowAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => Site.StartAsync(webhook => webhook.Path = path));

        exception.Message.ShouldContain("FluentCms:Rendering:Webhook:Path");
    }

    [Fact]
    public async Task AnAppWithoutAnOutputCacheIsToldSo()
    {
        var exception = await Should.ThrowAsync<InvalidOperationException>(() => Site.StartAsync(outputCache: false));

        exception.Message.ShouldContain("AddOutputCache");
    }

    [Theory]
    [InlineData("t=1,t=2,v1=")]
    [InlineData("v1=")]
    [InlineData("t=,v1=")]
    [InlineData("t=-1,v1=")]
    [InlineData("t=1234567890123,v1=")]
    [InlineData("t=1, v1=")]
    [InlineData("t=1,v2=x,v1=")]
    public void AMalformedSignatureIsNotRead(string start)
    {
        var hex = new string('a', 64);

        WebhookSignature.Parse(start + hex).ShouldBeNull();
        WebhookSignature.Parse("t=1,v1=" + hex).ShouldNotBeNull();
        WebhookSignature.Parse("t=1,v1=" + hex[1..]).ShouldBeNull();
        WebhookSignature.Parse("t=1,v1=g" + hex[1..]).ShouldBeNull();
        WebhookSignature.Parse("t=1" + string.Concat(Enumerable.Repeat(",v1=" + hex, 16))).ShouldBeNull();
    }

    private static string Content(string name) => Body(name, new { type = "article", documentId = Entry, locale = "en", version = 2 });

    private static string Body(string name, object data) =>
        new JsonObject { ["version"] = 1, ["event"] = name, ["data"] = System.Text.Json.JsonSerializer.SerializeToNode(data) }.ToJsonString();

    private static string Sign(string body, string secret, DateTimeOffset at)
    {
        var time = at.ToUnixTimeSeconds();
        return $"t={time},v1={Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{time}.{body}")))}";
    }

    private sealed class Site : IAsyncDisposable
    {
        private static readonly string[] Pages = ["/articles", "/entry", "/untagged", "/sitemap.xml"];

        private readonly WebApplication app;
        private readonly HttpClient http;
        private readonly SitemapTests.Delivery cms;
        private readonly Dictionary<string, string> first = [];
        private int rendered;

        private Site(WebApplication app, SitemapTests.Delivery cms, List<string> logs)
        {
            this.app = app;
            this.cms = cms;
            Logs = logs;
            http = new HttpClient();
        }

        public List<string> Logs { get; }

        public static async Task<Site> StartAsync(Action<WebhookOptions>? configure = null, bool outputCache = true)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            List<string> logs = [];
            builder.Logging.ClearProviders();
            builder.Logging.SetMinimumLevel(LogLevel.Warning).AddProvider(new Capture(logs));
            if (outputCache)
            {
                builder.Services.AddOutputCache();
            }

            var cms = new SitemapTests.Delivery().List("article", "en");
            builder.Services.AddSingleton(new FluentCmsClient(new HttpClient(cms) { BaseAddress = new Uri("http://cms.test") }));
            builder.Services.AddFluentCmsRendering(rendering =>
            {
                rendering.Origin = "https://www.example.com";
                rendering.Locales.Add("en");
                rendering.Routes.Map("article", ["slug"], entry => $"/articles/{entry["slug"]}").Sitemap = true;
                rendering.Webhook.Secret = Secret;
                configure?.Invoke(rendering.Webhook);
            });

            var app = builder.Build();
            var site = new Site(app, cms, logs);
            try
            {
                if (outputCache)
                {
                    app.UseOutputCache();
                }

                app.MapFluentCmsWebhook();
                app.MapFluentCmsSitemap();
                app.MapGet("/articles", site.Render).CacheOutput(policy => policy.Expire(TimeSpan.FromHours(1)).Tag("article"));
                app.MapGet("/entry", site.Render).CacheOutput(policy => policy.Expire(TimeSpan.FromHours(1)).Tag($"entry:{Entry}"));
                app.MapGet("/untagged", site.Render).CacheOutput(policy => policy.Expire(TimeSpan.FromHours(1)));
                await app.StartAsync(TestContext.Current.CancellationToken);
                site.http.BaseAddress = new Uri(app.Urls.First());
                foreach (var page in Pages)
                {
                    site.first[page] = await site.CopyAsync(page);
                    (await site.CopyAsync(page)).ShouldBe(site.first[page], page);
                }

                return site;
            }
            catch
            {
                await site.DisposeAsync();
                throw;
            }
        }

        // The pages that are no longer the copy cached at start.
        public async Task<List<string>> EvictedAsync()
        {
            List<string> evicted = [];
            foreach (var page in Pages)
            {
                if (await CopyAsync(page) != first[page])
                {
                    evicted.Add(page);
                }
            }

            return evicted;
        }

        public Task<(HttpStatusCode Status, string Body)> SendAsync(string body, bool chunked = false, string path = "/fluentcms/webhook") =>
            SendAsync(body, Sign(body, Secret, DateTimeOffset.UtcNow), chunked, path);

        public async Task<(HttpStatusCode Status, string Body)> SendAsync(string body, string? signature, bool chunked = false, string path = "/fluentcms/webhook")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.TransferEncodingChunked = chunked;
            if (signature is not null)
            {
                request.Headers.TryAddWithoutValidation("X-FluentCMS-Signature", signature);
            }

            using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        public async ValueTask DisposeAsync()
        {
            http.Dispose();
            await app.DisposeAsync();
        }

        private IResult Render() => Results.Text($"{Interlocked.Increment(ref rendered)}");

        // A page tells its rendering. The sitemap keeps the list it has read beside its answers, so for it the reads count.
        private async Task<string> CopyAsync(string page)
        {
            using var response = await http.GetAsync(new Uri(page, UriKind.Relative), TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            return page == "/sitemap.xml"
                ? $"{cms.Requests.Count} reads"
                : await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }
    }

    private sealed class Capture(List<string> logs) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (logs)
            {
                logs.Add(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}
