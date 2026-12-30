using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The preview of A-29 for the class's editor, on showcase, the one type with a preview template, whose page the browser
// answers itself from the preview origin of config.json: the pane hands on a message of its frame's window only. The rest of
// the preview is in the component tests of the admin.
public sealed class PreviewTests(EndToEndHost host) : BrowserTest(host)
{
    private const string Template = EndToEndHost.PreviewOrigin + "/showcase/{id}?preview={token}";
    private const string PostingTemplate = EndToEndHost.PreviewOrigin + "/preview?id={id}&t={token:post}";

    // A frame inside the page is of the preview origin too, so only its window tells its ready from the page's, which says none.
    [Fact]
    public async Task AReadyFromAnotherWindowOfThePreviewOriginIsIgnored()
    {
        using var api = await Host.ManagementClientAsync();
        await SetTemplateAsync(api, Template);
        var id = await CreateAsync(api, $"Showcase {Mark}");

        var browser = await OpenBrowserAsync();
        var admin = Host.Origin.GetLeftPart(UriPartial.Authority);
        var tab = await SignedInTabAsync(browser, $"content/showcase/{id:D}");
        var open = OpenButton(tab);
        await Expect(open).ToBeVisibleAsync();
        await tab.Page.RouteAsync($"{EndToEndHost.PreviewOrigin}/**", route => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = 200,
            ContentType = "text/html",
            Body = route.Request.Url.EndsWith("/nested", StringComparison.Ordinal) ? Nested(admin) : """<!doctype html><title>Showcase</title><iframe src="/nested"></iframe>""",
        }));

        await open.ClickAsync();

        var pane = tab.Page.Locator("#preview-pane");
        await Expect(tab.Page.FrameLocator("#preview-pane iframe").FrameLocator("iframe").Locator("#state")).ToHaveTextAsync("posted");
        await Expect(pane.Locator(".fl-alert")).ToHaveTextAsync(Repository.EditorText("Content.Preview.Silent"));
        await Expect(pane).Not.ToHaveAttributeAsync("data-ready", "true");
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // The host's own policy lets the form go, and the frame, not a tab of its own, takes the answer.
    [Fact]
    public async Task ATokenIsPostedIntoTheFrameAndIsInNoAddress()
    {
        using var api = await Host.ManagementClientAsync();
        await SetTemplateAsync(api, PostingTemplate);
        var id = await CreateAsync(api, $"Showcase {Mark}");

        var browser = await OpenBrowserAsync();
        var admin = Host.Origin.GetLeftPart(UriPartial.Authority);
        var tab = await SignedInTabAsync(browser, $"content/showcase/{id:D}");
        await Expect(OpenButton(tab)).ToBeVisibleAsync();
        var sent = new System.Collections.Concurrent.ConcurrentQueue<(string Method, string Url, string? Body)>();
        await tab.Page.RouteAsync($"{EndToEndHost.PreviewOrigin}/**", route =>
        {
            sent.Enqueue((route.Request.Method, route.Request.Url, route.Request.PostData));
            return route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "text/html", Body = Ready(admin) });
        });

        await OpenButton(tab).ClickAsync();

        await Expect(tab.Page.Locator("#preview-pane")).ToHaveAttributeAsync("data-ready", "true");
        await Expect(tab.Page.FrameLocator("#preview-pane iframe").Locator("#state")).ToHaveTextAsync("ready");
        var (method, url, body) = sent.ShouldHaveSingleItem();
        (method, url).ShouldBe(("POST", $"{EndToEndHost.PreviewOrigin}/preview?id={id:D}&t=posted"));
        body.ShouldNotBeNull().ShouldStartWith("t=ey");
        tab.Page.Context.Pages.Count.ShouldBe(1);
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // The header of an admin hosted apart, as its operator wrote it before form-action named the preview origins.
    [Fact]
    public async Task APostThePolicyBlocksIsSaidWithTheOrigin()
    {
        using var api = await Host.ManagementClientAsync();
        await SetTemplateAsync(api, PostingTemplate);
        var id = await CreateAsync(api, $"Showcase {Mark}");

        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, $"content/showcase/{id:D}");
        await Expect(OpenButton(tab)).ToBeVisibleAsync();
        await tab.Page.RouteAsync($"**/content/showcase/{id:D}", async route =>
        {
            if (route.Request.ResourceType != "document")
            {
                await route.ContinueAsync();
                return;
            }

            var answer = await route.FetchAsync();
            var headers = new Dictionary<string, string>(answer.Headers, StringComparer.OrdinalIgnoreCase);
            var allowed = $"form-action 'self' {EndToEndHost.PreviewOrigin}";
            headers["content-security-policy"].ShouldContain(allowed);
            headers["content-security-policy"] = headers["content-security-policy"].Replace(allowed, "form-action 'self'", StringComparison.Ordinal);
            await route.FulfillAsync(new RouteFulfillOptions { Response = answer, Headers = headers });
        });
        await tab.Page.ReloadAsync();

        await OpenButton(tab).ClickAsync();

        await Expect(tab.Page.Locator("#preview-pane .fl-alert")).ToHaveTextAsync(Repository.EditorText("Content.Preview.Blocked").Replace("{0}", EndToEndHost.PreviewOrigin, StringComparison.Ordinal));
        await Expect(tab.Page.Locator("#preview-pane iframe")).ToHaveCountAsync(0);
        tab.Page.Context.Pages.Count.ShouldBe(1);
    }

    private static ILocator OpenButton(AdminTab tab) =>
        tab.Page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Preview.Open"), Exact = true });

    // A page of version 2: it says ready as it loads and answers hello.
    private static string Ready(string admin) => $$"""
        <!doctype html>
        <html lang="en">
        <head><meta charset="utf-8"><title>Draft</title></head>
        <body>
        <p id="state">loading</p>
        <script>
        const ready = () => parent.postMessage({ protocol: "fluentcms-preview", version: 2, type: "ready", url: location.href }, {{System.Text.Json.JsonSerializer.Serialize(admin)}});
        addEventListener("message", event => { if (event.data?.type === "hello") { ready(); } });
        ready();
        document.getElementById("state").textContent = "ready";
        </script>
        </body>
        </html>
        """;

    private static string Nested(string admin) => $$"""
        <!doctype html>
        <html lang="en">
        <head><meta charset="utf-8"><title>Nested</title></head>
        <body>
        <p id="state">loading</p>
        <script>
        top.postMessage({ protocol: "fluentcms-preview", version: 1, type: "ready", url: location.href }, {{System.Text.Json.JsonSerializer.Serialize(admin)}});
        document.getElementById("state").textContent = "posted";
        </script>
        </body>
        </html>
        """;

    // The instance's defaults, so that every site has the template; a run that set it before writes it again on its version.
    private static async Task SetTemplateAsync(HttpClient api, string template)
    {
        const string area = "api/management/v1/settings/preview/defaults";
        using var read = await api.GetAsync(new Uri(area, UriKind.Relative), TestContext.Current.CancellationToken);
        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = new JsonObject { ["templates"] = new JsonObject { ["showcase"] = template } }.ToJsonString();
        using var write = new HttpRequestMessage(HttpMethod.Put, new Uri(area, UriKind.Relative)) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        write.Headers.IfMatch.Add(read.Headers.ETag ?? new EntityTagHeaderValue("\"0\""));
        using var written = await api.SendAsync(write, TestContext.Current.CancellationToken);
        written.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static async Task<Guid> CreateAsync(HttpClient api, string title)
    {
        using var created = await api.PostAsync(
            new Uri("api/management/v1/content/showcase", UriKind.Relative),
            new StringContent(new JsonObject { ["title"] = title }.ToJsonString(), Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var location = created.Headers.Location.ShouldNotBeNull().OriginalString;
        return Guid.Parse(location[(location.LastIndexOf('/') + 1)..]);
    }
}
