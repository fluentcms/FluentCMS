using System.Net;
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
