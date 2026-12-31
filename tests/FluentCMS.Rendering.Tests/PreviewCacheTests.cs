using System.Net;
using FluentCMS.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

// The output cache of a real app on a loopback port: a request with a well-formed preview cookie is never answered from
// the cache and its answer never stored, whatever policy the page has, unless the app does not map the preview.
public sealed class PreviewCacheTests : IAsyncLifetime
{
    internal static readonly string Cookie = $"__Host-fluentcms-preview={CookieValue()}";

    private WebApplication app = default!;
    private HttpClient http = default!;
    private int rendered;

    public async ValueTask InitializeAsync() => await StartAsync(mapPreview: true);

    private async Task StartAsync(bool mapPreview)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddOutputCache(cache => cache.AddPolicy("pages", policy => policy.Expire(TimeSpan.FromHours(1))));
        builder.Services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = "https://www.example.com";
            rendering.Locales.Add("en");
            rendering.Routes.Map("article", ["slug"], entry => $"/articles/{entry["slug"]}");
            rendering.Preview.AdminOrigin = "https://cms.example.com";
        });
        builder.Services.AddHttpClient<FluentCmsClient>(client => client.BaseAddress = new Uri("https://cms.example.com/"));

        app = builder.Build();
        app.UseOutputCache();
        if (mapPreview)
        {
            app.MapFluentCmsPreview();
        }

        app.MapGet("/named", Render).CacheOutput("pages");
        app.MapGet("/default", Render).CacheOutput();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(address) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.DisposeAsync();
    }

    [Theory]
    [InlineData("/named")]
    [InlineData("/default")]
    public async Task APreviewIsNeitherServedFromTheCacheNorStored(string path)
    {
        (await GetAsync(path, preview: false)).Body.ShouldBe("1");

        var draft = await GetAsync(path, preview: true);
        draft.Body.ShouldBe("2");
        draft.CacheControl.ShouldBe("no-store");
        draft.Robots.ShouldBe("noindex");
        (await GetAsync(path, preview: true)).Body.ShouldBe("3");

        (await GetAsync(path, preview: false)).Body.ShouldBe("1");
    }

    [Fact]
    public async Task ADraftIsNeverStored()
    {
        (await GetAsync("/default", preview: true)).Body.ShouldBe("1");

        (await GetAsync("/default", preview: false)).Body.ShouldBe("2");
        (await GetAsync("/default", preview: false)).Body.ShouldBe("2");
    }

    [Fact]
    public async Task AMalformedCookieGetsThePublishedPageOfTheCache()
    {
        (await GetAsync("/default", preview: false)).Body.ShouldBe("1");

        var answer = await GetAsync("/default", preview: false, cookie: "__Host-fluentcms-preview=anything");

        answer.Body.ShouldBe("1");
        answer.Robots.ShouldBeNull();
    }

    [Theory]
    [InlineData("/named")]
    [InlineData("/default")]
    public async Task WithoutTheEndpointsTheCookieDoesNotChangeTheCache(string path)
    {
        await DisposeAsync();
        await StartAsync(mapPreview: false);

        var stored = await GetAsync(path, preview: true);
        stored.Body.ShouldBe("1");
        stored.CacheControl.ShouldBeNull();
        stored.Robots.ShouldBeNull();

        (await GetAsync(path, preview: false)).Body.ShouldBe("1");
        (await GetAsync(path, preview: true)).Body.ShouldBe("1");
    }

    [Theory]
    [InlineData("/fluentcms/preview")]
    [InlineData("/FluentCMS/Preview/")]
    [InlineData("/fluentcms/preview/exit")]
    public async Task ThePreviewEndpointsAnswerWithThePreviewHeaders(string path)
    {
        using var response = await http.GetAsync(path, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.SeeOther);
        response.Headers.Location.ShouldBe(new Uri("/", UriKind.Relative));
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        response.Headers.GetValues("X-Robots-Tag").ShouldBe(["noindex"]);
        response.Headers.GetValues("Content-Security-Policy").ShouldBe(["frame-ancestors https://cms.example.com"]);
    }

    private string Render() => Interlocked.Increment(ref rendered).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string CookieValue()
    {
        static string Part(object value) => System.Buffers.Text.Base64Url.EncodeToString(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value));
        var token = $"{Part(new { alg = "RS256" })}.{Part(new { sub = "editor", exp = 4102444800 })}.c2lnbmF0dXJl";
        return Part(new { token, type = "article", id = Guid.NewGuid().ToString("D"), locale = "en" });
    }

    private async Task<(string Body, string? CacheControl, string? Robots)> GetAsync(string path, bool preview, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if ((preview ? Cookie : cookie) is { } value)
        {
            request.Headers.Add("Cookie", value);
        }

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            response.Headers.CacheControl?.ToString(),
            response.Headers.TryGetValues("X-Robots-Tag", out var robots) ? robots.Single() : null);
    }
}
