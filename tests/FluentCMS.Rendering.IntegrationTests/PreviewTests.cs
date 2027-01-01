using System.Net;
using FluentCMS.Client;
using FluentCMS.Core.Sites;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.IntegrationTests;

public sealed class PreviewTests(RealHost host)
{
    private const string CookieName = "__Host-fluentcms-preview";

    // The token the host mints for the note is proved by the draft read, the cookie keeps it, and the page at the draft's
    // path reads the draft with it and writes the bridge; the published page stays published.
    [Fact]
    public async Task ATokenMintedByTheHostShowsTheDraftAtItsPath()
    {
        await using var frontend = await host.StartFrontendAsync();
        using var http = frontend.CreateClient();
        var token = await host.MintPreviewTokenAsync("note", host.NoteId);

        using var start = await StartAsync(http, $"type=note&id={host.NoteId}&token={token}");

        start.StatusCode.ShouldBe(HttpStatusCode.SeeOther, await start.Content.ReadAsStringAsync(RealHost.Token));
        start.Headers.Location!.ToString().ShouldBe($"/notes/{RealHost.NoteSlug}");
        var cookie = CookieOf(start);

        var draft = await PageAsync(http, $"/notes/{RealHost.NoteSlug}", cookie);
        draft.ShouldStartWith("Draft hours|<fluentcms-preview ");
        draft.ShouldContain($"data-id=\"{host.NoteId}\"");
        draft.ShouldNotContain(token);

        (await PageAsync(http, "/notes/elsewhere", cookie)).ShouldBe("published|");
        (await PageAsync(http, $"/notes/{RealHost.NoteSlug}", cookie: null)).ShouldBe("published|");
        frontend.Logs.ShouldBeEmpty();
    }

    // The app has antiforgery on, as a Blazor app does: a post of the admin comes from another site and has no such token.
    [Fact]
    public async Task APostedTokenShowsTheDraft()
    {
        await using var frontend = await host.StartFrontendAsync();
        using var http = frontend.CreateClient();
        var token = await host.MintPreviewTokenAsync("note", host.NoteId);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/fluentcms/preview?type=note&id={host.NoteId}&token=posted")
        {
            Content = new FormUrlEncodedContent([new("token", token)]),
        };
        request.Headers.Add("Sec-Fetch-Dest", "iframe");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        request.Headers.Add("Origin", "null");

        using var start = await http.SendAsync(request, RealHost.Token);

        start.StatusCode.ShouldBe(HttpStatusCode.SeeOther, await start.Content.ReadAsStringAsync(RealHost.Token));
        (await PageAsync(http, $"/notes/{RealHost.NoteSlug}", CookieOf(start))).ShouldStartWith("Draft hours|");
        frontend.Logs.ShouldBeEmpty();
    }

    // The draft page is an ordinary page of the app, answered to the cookie the start set.
    [Fact]
    public async Task TheDraftPageIsNeverStoredOrIndexed()
    {
        await using var frontend = await host.StartFrontendAsync();
        using var http = frontend.CreateClient();
        var token = await host.MintPreviewTokenAsync("note", host.NoteId);
        using var start = await StartAsync(http, $"type=note&id={host.NoteId}&token={token}");

        using var request = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        request.Headers.Add("Cookie", $"{CookieName}={CookieOf(start)}");
        using var draft = await http.SendAsync(request, RealHost.Token);

        (await draft.Content.ReadAsStringAsync(RealHost.Token)).ShouldStartWith("Draft hours|");
        draft.Headers.GetValues("X-Robots-Tag").ShouldBe(["noindex"]);
        draft.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    // The host writes a moment with a Z: the redirect, the path of the draft the page compares its own with, and PathOf agree.
    [Fact]
    public async Task ADraftAtAPathWithAWholeMomentShowsThere()
    {
        await using var frontend = await host.StartFrontendAsync(routes => routes.Map("note", ["createdAt"], entry => $"/notes/{entry["createdAt"]}"));
        using var http = frontend.CreateClient();
        var published = await frontend.Services.GetRequiredService<FluentCmsClient>().GetAsync<NoteRead>("note", host.NoteId, null, RealHost.Token);
        var token = await host.MintPreviewTokenAsync("note", host.NoteId);

        using var start = await StartAsync(http, $"type=note&id={host.NoteId}&token={token}");

        start.StatusCode.ShouldBe(HttpStatusCode.SeeOther, await start.Content.ReadAsStringAsync(RealHost.Token));
        var location = start.Headers.Location!.ToString();
        location.ShouldEndWith("Z");
        location.ShouldBe(frontend.Services.GetRequiredService<IOptions<RenderingOptions>>().Value.Routes.PathOf(published, "en"));
        (await PageAsync(http, location, CookieOf(start))).ShouldStartWith("Draft hours|<fluentcms-preview ");
    }

    // Under [StreamRendering] the bridge and its script reach the page in a streamed update, which blazor.web.js puts into
    // the document node by node, so the module runs.
    [Fact]
    public async Task AStreamingPageSendsTheBridgeInAStreamedUpdate()
    {
        await using var frontend = await host.StartFrontendAsync(routes => routes.Map("note", ["slug"], entry => $"/streamed/notes/{entry["slug"]}"));
        using var http = frontend.CreateClient();
        var token = await host.MintPreviewTokenAsync("note", host.NoteId);
        using var start = await StartAsync(http, $"type=note&id={host.NoteId}&token={token}");

        using var request = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        request.Headers.Add("Cookie", $"{CookieName}={CookieOf(start)}");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, RealHost.Token).WaitAsync(TimeSpan.FromSeconds(30), RealHost.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(RealHost.Token));
        var initial = "";
        var buffer = new char[4096];
        while (!initial.Contains("loading", StringComparison.Ordinal))
        {
            var read = await reader.ReadAsync(buffer, RealHost.Token);
            read.ShouldBeGreaterThan(0);
            initial += new string(buffer, 0, read);
        }

        frontend.Services.GetRequiredService<StreamGate>().Open();
        var update = await reader.ReadToEndAsync(RealHost.Token);

        initial.ShouldNotContain("fluentcms-preview");
        update.ShouldStartWith("<blazor-ssr><template blazor-component-id=");
        update.ShouldContain("Draft hours");
        update.ShouldContain("<fluentcms-preview data-admin-origin=");
        update.ShouldContain("<script type=\"module\" src=\"_content/FluentCMS.Rendering/preview-bridge.js\"></script>");
    }

    [Fact]
    public async Task ATokenWithAnotherSignatureIsRefused()
    {
        await using var frontend = await host.StartFrontendAsync();
        using var http = frontend.CreateClient();
        var token = await host.MintPreviewTokenAsync("note", host.NoteId);
        var forged = token[..(token.LastIndexOf('.') + 1)] + "c2lnbmF0dXJlLW9mLWFub3RoZXIta2V5";

        using var start = await StartAsync(http, $"type=note&id={host.NoteId}&token={forged}");

        start.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await start.Content.ReadAsStringAsync(RealHost.Token)).ShouldContain("refused");
        start.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }

    // The link names an entry that the token was not minted for.
    [Fact]
    public async Task ATokenOfAnotherEntryIsRefused()
    {
        await using var frontend = await host.StartFrontendAsync();
        using var http = frontend.CreateClient();
        var token = await host.MintPreviewTokenAsync("article", host.Boats);

        using var start = await StartAsync(http, $"type=note&id={host.NoteId}&token={token}");

        start.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        start.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }

    // InitializeAsync can fail before it has made a client.
    [Fact]
    public async Task AHostThatWasNotInitializedIsDisposedWithoutAnError()
    {
        var single = new RealHost(multiSite: false);

        await Should.NotThrowAsync(async () => await single.DisposeAsync());
    }

    // Every other test has the multi-site plugin in its host.
    [Fact]
    public async Task AHostWithoutTheMultiSitePluginServesTheSitemapAndAPreview()
    {
        await using var single = new RealHost(multiSite: false);
        await single.InitializeAsync();
        await using var frontend = await single.StartFrontendAsync();
        using var http = frontend.CreateClient();
        var token = await single.MintPreviewTokenAsync("note", single.NoteId);

        using var start = await StartAsync(http, $"type=note&id={single.NoteId}&token={token}");

        start.StatusCode.ShouldBe(HttpStatusCode.SeeOther, await start.Content.ReadAsStringAsync(RealHost.Token));
        (await PageAsync(http, $"/notes/{RealHost.NoteSlug}", CookieOf(start))).ShouldStartWith("Draft hours|");
        (await PageAsync(http, "/sitemap.xml", cookie: null)).ShouldContain($"{RealHost.Origin}/fr/articles/bateaux");
        frontend.Logs.ShouldBeEmpty();
    }

    // The app names its site on its client, and the host refuses a token of another site there; the frontend of the token's
    // own site takes it.
    [Fact]
    public async Task ATokenOfAnotherSiteIsRefusedWhereTheAppNamesItsSite()
    {
        var (site, note) = await host.CreateSiteWithNoteAsync("another-note");
        var token = await host.MintPreviewTokenAsync("note", note, site);
        await using var frontend = await host.StartFrontendAsync(site: _ => DefaultSite.Slug);
        await using var own = await host.StartFrontendAsync(site: _ => site);
        using var http = frontend.CreateClient();
        using var ownHttp = own.CreateClient();

        using var refused = await StartAsync(http, $"type=note&id={note}&token={token}");
        using var started = await StartAsync(ownHttp, $"type=note&id={note}&token={token}");

        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        refused.Headers.Contains("Set-Cookie").ShouldBeFalse();
        started.StatusCode.ShouldBe(HttpStatusCode.SeeOther, await started.Content.ReadAsStringAsync(RealHost.Token));
        (await PageAsync(ownHttp, "/notes/another-note", CookieOf(started))).ShouldStartWith("Another draft|");

        // A cookie that holds the token without a start here, as the frontend of its own site set it.
        (await PageAsync(http, "/notes/another-note", CookieOf(started))).ShouldBe("published|");
    }

    // An app whose client names no site, as one that relies on the binding of its key or on a host name, states it in
    // Preview:Site, by slug or id. Without it such an app still starts a preview with a token of another site.
    [Fact]
    public async Task ATokenOfAnotherSiteIsRefusedWhereTheAppStatesItsSite()
    {
        var (site, note) = await host.CreateSiteWithNoteAsync("a-note-of-the-stated-site");
        var token = await host.MintPreviewTokenAsync("note", note, site);
        await using var own = await host.StartFrontendAsync(previewSite: site);
        await using var bySlug = await host.StartFrontendAsync(previewSite: DefaultSite.Slug);
        await using var byId = await host.StartFrontendAsync(previewSite: DefaultSite.Id.ToString());
        await using var overTheClient = await host.StartFrontendAsync(site: _ => site, previewSite: DefaultSite.Slug);
        await using var misspelled = await host.StartFrontendAsync(previewSite: "no-such-site");
        await using var silent = await host.StartFrontendAsync();
        using var ownHttp = own.CreateClient();
        using var silentHttp = silent.CreateClient();

        using var started = await StartAsync(ownHttp, $"type=note&id={note}&token={token}");
        using var unstated = await StartAsync(silentHttp, $"type=note&id={note}&token={token}");

        started.StatusCode.ShouldBe(HttpStatusCode.SeeOther, await started.Content.ReadAsStringAsync(RealHost.Token));
        (await PageAsync(ownHttp, "/notes/a-note-of-the-stated-site", CookieOf(started))).ShouldStartWith("Another draft|");
        unstated.StatusCode.ShouldBe(HttpStatusCode.SeeOther);

        foreach (var other in new[] { bySlug, byId, overTheClient, misspelled })
        {
            using var http = other.CreateClient();
            using var refused = await StartAsync(http, $"type=note&id={note}&token={token}");

            refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            refused.Headers.Contains("Set-Cookie").ShouldBeFalse();
            (await PageAsync(http, "/notes/a-note-of-the-stated-site", CookieOf(started))).ShouldBe("published|");
        }

        misspelled.Logs.ShouldHaveSingleItem().ShouldContain("403 (FCMS3121). The draft was read in the site 'no-such-site' of FluentCms:Rendering:Preview:Site");
    }

    // The app names no site on its client: its key reads one site only, whose published pages it gets, and the option states
    // the same site for the draft, which is read with the token and never with the key.
    [Fact]
    public async Task AnAppWithAKeyOfOneSiteStatesTheSameSiteForItsPreview()
    {
        var (site, note) = await host.CreateSiteWithNoteAsync("a-note-of-the-bound-key");
        var token = await host.MintPreviewTokenAsync("note", note, site);
        var otherToken = await host.MintPreviewTokenAsync("note", host.NoteId);
        await using var frontend = await host.StartFrontendAsync(previewSite: site, key: await host.CreateDeliveryKeyAsync(site));
        using var http = frontend.CreateClient();

        using var started = await StartAsync(http, $"type=note&id={note}&token={token}");
        using var refused = await StartAsync(http, $"type=note&id={host.NoteId}&token={otherToken}");

        started.StatusCode.ShouldBe(HttpStatusCode.SeeOther, await started.Content.ReadAsStringAsync(RealHost.Token));
        (await PageAsync(http, "/notes/a-note-of-the-bound-key", CookieOf(started))).ShouldStartWith("Another draft|");
        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        frontend.Logs.ShouldHaveSingleItem().ShouldContain("403 (FCMS3121)");

        // The exit goes to a published page of the key's site, and the note of the other site is none.
        await host.PublishAsync("note", note, site);
        (await ExitLocationAsync(http, note)).ShouldBe("/notes/a-note-of-the-bound-key");
        (await ExitLocationAsync(http, host.NoteId)).ShouldBe("/");
    }

    // The callback of the app's client runs for each request, so an app that serves several sites names the one of the request.
    [Fact]
    public async Task ATokenIsHeldToTheSiteTheAppNamesForTheRequest()
    {
        var (site, note) = await host.CreateSiteWithNoteAsync("a-note-of-the-request");
        var token = await host.MintPreviewTokenAsync("note", note, site);
        await using var frontend = await host.StartFrontendAsync(site: context => context?.Request.Headers["X-Test-Site"]);
        using var ownHttp = frontend.CreateClient();
        ownHttp.DefaultRequestHeaders.Add("X-Test-Site", site);
        using var otherHttp = frontend.CreateClient();
        otherHttp.DefaultRequestHeaders.Add("X-Test-Site", DefaultSite.Slug);

        using var started = await StartAsync(ownHttp, $"type=note&id={note}&token={token}");
        using var refused = await StartAsync(otherHttp, $"type=note&id={note}&token={token}");

        started.StatusCode.ShouldBe(HttpStatusCode.SeeOther, await started.Content.ReadAsStringAsync(RealHost.Token));
        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // A route that reads a field the type does not have: the host answers 400 for the app's query, which is not the token.
    [Fact]
    public async Task ARouteFieldTheTypeDoesNotHaveIsNotATokenRefused()
    {
        await using var frontend = await host.StartFrontendAsync(routes => routes.Map("note", ["path"], entry => $"/notes/{entry["path"]}"));
        using var http = frontend.CreateClient();
        var token = await host.MintPreviewTokenAsync("note", host.NoteId);

        using var start = await StartAsync(http, $"type=note&id={host.NoteId}&token={token}");

        start.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await start.Content.ReadAsStringAsync(RealHost.Token)).ShouldNotContain("refused");
        var log = frontend.Logs.ShouldHaveSingleItem();
        log.ShouldContain("'note', not the token");
        log.ShouldContain("400 (FCMS2202)");
        log.ShouldNotContain(token);
    }

    private static async Task<HttpResponseMessage> StartAsync(HttpClient http, string query)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/fluentcms/preview?{query}");
        request.Headers.Add("Sec-Fetch-Dest", "iframe");
        return await http.SendAsync(request, RealHost.Token);
    }

    private static async Task<string> ExitLocationAsync(HttpClient http, Guid note)
    {
        using var response = await http.GetAsync(new Uri($"/fluentcms/preview/exit?type=note&id={note}", UriKind.Relative), RealHost.Token);
        return response.Headers.Location!.ToString();
    }

    private static async Task<string> PageAsync(HttpClient http, string path, string? cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", $"{CookieName}={cookie}");
        }

        using var response = await http.SendAsync(request, RealHost.Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync(RealHost.Token);
    }

    private static string CookieOf(HttpResponseMessage response)
    {
        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(CookieName + "=", StringComparison.Ordinal));
        return cookie[(CookieName.Length + 1)..cookie.IndexOf(';', StringComparison.Ordinal)];
    }
}
