using System.Net;
using System.Xml.Linq;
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
