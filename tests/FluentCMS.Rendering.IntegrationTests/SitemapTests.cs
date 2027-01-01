using System.Net;
using System.Xml.Linq;
using FluentCMS.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.IntegrationTests;

public sealed class SitemapTests(RealHost host)
{
    private static readonly XNamespace Ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private static readonly XNamespace Xhtml = "http://www.w3.org/1999/xhtml";

    // A collection in two locales, an article only in English, one whose French row falls back to the English slug, a
    // singleton that is not localized, and pages whose route reads seo.slug, one of which has none.
    [Fact]
    public async Task ListsThePublishedEntriesOfEachRoutedTypeInEachLocale()
    {
        await using var frontend = await host.StartFrontendAsync();
        using var http = frontend.CreateClient();

        using var response = await http.GetAsync(new Uri("/sitemap.xml", UriKind.Relative), RealHost.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var urls = XDocument.Parse(await response.Content.ReadAsStringAsync(RealHost.Token)).Root!.Elements(Ns + "url")
            .ToDictionary(url => url.Element(Ns + "loc")!.Value);
        urls.Keys.ShouldBe(
            [
                $"{RealHost.Origin}/en/articles/boats",
                $"{RealHost.Origin}/fr/articles/bateaux",
                $"{RealHost.Origin}/en/articles/harbour",
                $"{RealHost.Origin}/en/articles/quay",
                $"{RealHost.Origin}/about-us",
                $"{RealHost.Origin}/pages/contact",
            ],
            ignoreOrder: true);

        string[] alternates = ["en", "fr", "x-default"];
        Alternates(urls[$"{RealHost.Origin}/en/articles/boats"]).Keys.ShouldBe(alternates);
        Alternates(urls[$"{RealHost.Origin}/fr/articles/bateaux"])["x-default"].ShouldBe($"{RealHost.Origin}/en/articles/boats");
        Alternates(urls[$"{RealHost.Origin}/en/articles/harbour"]).ShouldBeEmpty();
        Alternates(urls[$"{RealHost.Origin}/en/articles/quay"]).ShouldBeEmpty();
        Alternates(urls[$"{RealHost.Origin}/about-us"]).ShouldBeEmpty();
        urls.Values.ShouldAllBe(url => url.Element(Ns + "lastmod") != null);
        frontend.Logs.ShouldBeEmpty();
    }

    // The entries of a list page in each locale have the paths the sitemap lists and no others.
    [Fact]
    public async Task ThePathOfAnEntryIsTheOneTheSitemapLists()
    {
        await using var frontend = await host.StartFrontendAsync();
        using var http = frontend.CreateClient();
        var cms = frontend.Services.GetRequiredService<FluentCmsClient>();
        var routes = frontend.Services.GetRequiredService<IOptions<RenderingOptions>>().Value.Routes;
        Dictionary<string, List<string?>> paths = [];

        foreach (var locale in new[] { "en", "fr" })
        {
            var query = new ContentQuery { Locale = locale };
            var articles = (await cms.ListAsync<ArticleRead>(query, RealHost.Token)).Items;
            var pages = (await cms.ListAsync<PageRead>(query, RealHost.Token)).Items;
            var about = await cms.GetSingletonAsync<AboutRead>(query, RealHost.Token);
            Entry[] entries = [.. articles, .. pages, about];
            paths[locale] = [.. entries.Select(entry => routes.PathOf(entry, locale))];
        }

        paths["en"].ShouldBe(["/en/articles/boats", "/en/articles/quay", "/en/articles/harbour", "/pages/contact", null, "/about-us"], ignoreOrder: true);
        paths["fr"].ShouldBe(["/fr/articles/bateaux", null, "/pages/contact", null, "/about-us"], ignoreOrder: true);

        var listed = XDocument.Parse(await http.GetStringAsync(new Uri("/sitemap.xml", UriKind.Relative), RealHost.Token)).Root!
            .Elements(Ns + "url").Select(url => url.Element(Ns + "loc")!.Value);
        paths.Values.SelectMany(path => path).OfType<string>().Distinct().Select(path => RealHost.Origin + path).ShouldBe(listed, ignoreOrder: true);
    }

    // A field of the entry, and a system field, which the client also reads into a member for a singleton.
    [Fact]
    public async Task ThePathOfAWholeMomentIsTheOneTheSitemapLists()
    {
        await using var frontend = await host.StartFrontendAsync(routes =>
        {
            routes.Map("meeting", ["startsAt"], entry => $"/meetings/{entry["startsAt"]}").Sitemap = true;
            routes.Map("page", ["publishedAt"], entry => $"/pages/{entry["publishedAt"]}/{entry.Id}").Sitemap = true;
            routes.Map("about", ["publishedAt"], entry => $"/about/{entry["publishedAt"]}").Sitemap = true;
        });
        using var http = frontend.CreateClient();
        var cms = frontend.Services.GetRequiredService<FluentCmsClient>();
        var routes = frontend.Services.GetRequiredService<IOptions<RenderingOptions>>().Value.Routes;

        var meetings = (await cms.ListAsync<MeetingRead>(cancellationToken: RealHost.Token)).Items;
        var pages = (await cms.ListAsync<PageRead>(cancellationToken: RealHost.Token)).Items;
        Entry[] entries = [.. meetings, .. pages, await cms.GetSingletonAsync<AboutRead>(cancellationToken: RealHost.Token)];
        var paths = entries.Select(entry => routes.PathOf(entry, "en").ShouldNotBeNull()).ToList();

        paths.ShouldContain("/meetings/2026-12-31T10:00:00Z");
        paths.ShouldContain("/meetings/2026-12-31T08:00:00.25Z");
        var listed = XDocument.Parse(await http.GetStringAsync(new Uri("/sitemap.xml", UriKind.Relative), RealHost.Token)).Root!
            .Elements(Ns + "url").Select(url => url.Element(Ns + "loc")!.Value);
        paths.Select(path => RealHost.Origin + path).ShouldBe(listed, ignoreOrder: true);
    }

    [Fact]
    public async Task RobotsNamesTheMappedSitemap()
    {
        await using var frontend = await host.StartFrontendAsync();
        using var http = frontend.CreateClient();

        (await http.GetStringAsync(new Uri("/robots.txt", UriKind.Relative), RealHost.Token))
            .ShouldBe($"User-agent: *\nDisallow: /fluentcms/preview\n\nSitemap: {RealHost.Origin}/sitemap.xml\n");
    }

    private static Dictionary<string, string> Alternates(XElement url) =>
        url.Elements(Xhtml + "link").ToDictionary(link => link.Attribute("hreflang")!.Value, link => link.Attribute("href")!.Value);
}
