using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Xml.Linq;
using FluentCMS.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class SitemapTests
{
    private static readonly XNamespace Ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private static readonly XNamespace Xhtml = "http://www.w3.org/1999/xhtml";

    private static readonly Guid First = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Second = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    [Fact]
    public async Task ListsEachEntryInEachLocaleWithItsAlternates()
    {
        var cms = new Delivery()
            .List("article", "en", [Row(First, "hello", "2026-12-01T10:30:00+02:00"), Row(Second, "only-english")])
            .List("article", "fr", [Row(First, "bonjour", "2026-12-03T00:00:00Z")]);
        await using var site = await Site.StartAsync(cms);

        var urls = await site.UrlsAsync();

        urls.Select(url => url.Element(Ns + "loc")!.Value).ShouldBe(
        [
            "https://www.example.com/en/articles/hello",
            "https://www.example.com/fr/articles/bonjour",
            "https://www.example.com/en/articles/only-english",
        ]);
        urls[0].Element(Ns + "lastmod")!.Value.ShouldBe("2026-12-01T08:30:00Z");
        urls[1].Element(Ns + "lastmod")!.Value.ShouldBe("2026-12-03T00:00:00Z");
        Alternates(urls[0]).ShouldBe(
        [
            ("en", "https://www.example.com/en/articles/hello"),
            ("fr", "https://www.example.com/fr/articles/bonjour"),
            ("x-default", "https://www.example.com/en/articles/hello"),
        ]);
        Alternates(urls[1]).ShouldBe(Alternates(urls[0]));
        Alternates(urls[2]).ShouldBeEmpty();
        urls[2].Element(Ns + "lastmod").ShouldBeNull();
    }

    [Fact]
    public async Task ReadsTheRouteFieldsAndPagesByTheCursor()
    {
        var cms = new Delivery()
            .List("article", "en", [Row(First, "one")], [Row(Second, "two")])
            .List("article", "fr");
        await using var site = await Site.StartAsync(cms);

        (await site.UrlsAsync()).Count.ShouldBe(2);

        cms.Requests.ShouldBe(
        [
            "article?fields=slug,updatedAt&locale=en",
            "article?pageSize=100&cursor=1&fields=slug,updatedAt&locale=en",
            "article?fields=slug,updatedAt&locale=fr",
        ]);
    }

    [Fact]
    public async Task LeavesOutARowWhoseRouteFieldFellBackOrIsEmpty()
    {
        var cms = new Delivery()
            .List("article", "en", [Row(First, "hello"), Row(Second, "")])
            .List("article", "fr", [new { id = First, slug = "hello", fallbacks = new { slug = "en" } }]);
        await using var site = await Site.StartAsync(cms);

        var urls = await site.UrlsAsync();

        urls.ShouldHaveSingleItem().Element(Ns + "loc")!.Value.ShouldBe("https://www.example.com/en/articles/hello");
        Alternates(urls[0]).ShouldBeEmpty();
    }

    [Fact]
    public async Task ListsAnAddressThatLocalesShareOnce()
    {
        var cms = new Delivery()
            .List("article", "en", [Row(First, "hello")])
            .List("article", "fr", [Row(First, "bonjour")]);
        await using var site = await Site.StartAsync(cms, routes => routes.Map("article", [], entry => "/about").Sitemap = true);

        var url = (await site.UrlsAsync()).ShouldHaveSingleItem();

        url.Element(Ns + "loc")!.Value.ShouldBe("https://www.example.com/about");
        Alternates(url).ShouldBeEmpty();
    }

    [Fact]
    public async Task ListsASingletonAndSkipsALocaleItHasNoEntryIn()
    {
        var cms = new Delivery().Singleton("home", "en", new { id = First, updatedAt = "2026-12-01T00:00:00Z", publishedAt = "2026-11-30T00:00:00Z" });
        await using var site = await Site.StartAsync(cms, routes => routes.Map("home", ["publishedAt"], entry => "/").Sitemap = true);

        var url = (await site.UrlsAsync()).ShouldHaveSingleItem();

        url.Element(Ns + "loc")!.Value.ShouldBe("https://www.example.com/");
        url.Element(Ns + "lastmod")!.Value.ShouldBe("2026-12-01T00:00:00Z");
    }

    [Fact]
    public async Task ListsOnlyTheTypesWhoseRouteAsksForIt()
    {
        var cms = new Delivery();
        await using var site = await Site.StartAsync(cms, routes => routes.Map("article", ["slug"], entry => "/"));

        (await site.UrlsAsync()).ShouldBeEmpty();
        cms.Requests.ShouldBeEmpty();
    }

    // One slug that an author saved with a space must not take the sitemap of the whole site down.
    [Fact]
    public async Task LeavesOutAnEntryWhoseValuesGiveNoPathOfTheSite()
    {
        var bad = Guid.NewGuid();
        var cms = new Delivery()
            .List("article", "en", [Row(bad, "two words"), Row(First, "hello"), Row(Second, "tab\there")])
            .List("article", "fr", [Row(bad, "deux mots"), Row(First, "bonjour"), Row(Second, "bien")]);
        await using var site = await Site.StartAsync(cms);

        var urls = await site.UrlsAsync();

        urls.Select(url => url.Element(Ns + "loc")!.Value).ShouldBe(
        [
            "https://www.example.com/en/articles/hello",
            "https://www.example.com/fr/articles/bonjour",
            "https://www.example.com/fr/articles/bien",
        ]);
        var (level, message) = site.Logs.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Warning);
        message.ShouldContain("The route of 'article' gives no path of the site for 2 of its entries");
        message.ShouldContain($"it gave '/en/articles/two words' for the entry {bad}.");
    }

    [Fact]
    public async Task LeavesOutAnEntryWhoseRouteThrows()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "x"), Row(Second, "1")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, routes => routes.Map("article", ["slug"], entry => $"/{int.Parse(entry["slug"]!, CultureInfo.InvariantCulture)}").Sitemap = true);

        var urls = await site.UrlsAsync();

        urls.ShouldHaveSingleItem().Element(Ns + "loc")!.Value.ShouldBe("https://www.example.com/1");
        var (level, message) = site.Logs.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Warning);
        message.ShouldContain($"The route of 'article' gives no path of the site for 1 of its entries");
        message.ShouldContain($"it threw FormatException for the entry {First}.");
    }

    [Fact]
    public async Task NamesTheFieldThatARouteReadsAndDoesNotList()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, routes => routes.Map("article", ["slug"], entry => $"/{entry["slgu"]}").Sitemap = true);

        (await site.UrlsAsync()).ShouldBeEmpty();

        var (level, message) = site.Logs.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Warning);
        message.ShouldContain($"it reads the field 'slgu', which it does not list, for the entry {First}.");
    }

    [Fact]
    public async Task LogsTheStackTraceOfARouteThatThrowsWithoutItsMessage()
    {
        var cms = new Delivery().List("article", "en", [Row(First, RouteFailure.Marker)]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, routes => routes.Map("article", ["slug"], RouteFailure.PathOf).Sitemap = true);

        await site.UrlsAsync();

        site.Logs.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        RouteFailure.ShouldBeLogged(site.Logs[0].Message, site.Exceptions.ShouldHaveSingleItem());
    }

    // The route is asked for the last entry when it has thrown for all others.
    [Fact]
    public async Task KeepsWhatTheRouteThrewForAFewEntriesOnly()
    {
        List<WeakReference> thrown = [];
        var kept = 0;
        Guid[] ids = [.. Enumerable.Range(0, 200).Select(_ => Guid.NewGuid())];
        var cms = new Delivery().List("article", "en", [.. ids.Select(id => Row(id, "x")), Row(First, "last")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, routes => routes.Map("article", ["slug"], entry =>
        {
            if (entry["slug"] == "last")
            {
                GC.Collect();
                kept = thrown.Count(exception => exception.IsAlive);
                return "/last";
            }

            var exception = new FormatException();
            thrown.Add(new WeakReference(exception));
            throw exception;
        }).Sitemap = true);

        (await site.UrlsAsync()).ShouldHaveSingleItem();

        // The runtime may still hold the last one or two that were thrown.
        thrown.Count.ShouldBe(ids.Length);
        kept.ShouldBeInRange(1, WarnedFailures.EntryLimit + 2);
        var (level, message) = site.Logs.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Warning);
        message.ShouldContain($"for {ids.Length} of its entries");
        message.ShouldContain($"it threw FormatException for the entry {ids[0]}.");
        site.Exceptions.ShouldHaveSingleItem().Message.ShouldStartWith("System.FormatException, whose message is left out");
    }

    // Many entries of one kind hide no other kind, and each kind has its own count.
    [Fact]
    public async Task WritesALineForEachKindOfFault()
    {
        var cms = new Delivery()
            .List("article", "en", [.. Enumerable.Range(0, WarnedFailures.EntryLimit + 2).Select(_ => Row(Guid.NewGuid(), "x")), Row(First, "99999999999")])
            .List("article", "fr", [Row(First, "x")]);
        await using var site = await Site.StartAsync(
            cms, routes => routes.Map("article", ["slug"], entry => $"/{int.Parse(entry["slug"]!, CultureInfo.InvariantCulture)}").Sitemap = true, outputCache: false);

        await site.UrlsAsync();
        await site.UrlsAsync();

        site.Logs.Select(log => log.Level).ShouldBe([LogLevel.Warning, LogLevel.Warning, LogLevel.Debug, LogLevel.Debug]);
        site.Logs[0].Message.ShouldContain($"for {WarnedFailures.EntryLimit + 2} of its entries");
        site.Logs[1].Message.ShouldContain("for 1 of its entries");
        site.Logs[1].Message.ShouldContain($"it threw OverflowException for the entry {First}.");
    }

    [Fact]
    public async Task LogsABadPathWithoutTheCharactersThatChangeALine()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "a\r\nfail: b\u2028c\u001b\u202ed")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms);

        await site.UrlsAsync();

        site.Logs.ShouldHaveSingleItem().Message.ShouldContain("it gave '/en/articles/a\uFFFD\uFFFDfail: b\uFFFDc\uFFFD\uFFFDd' for the entry");
    }

    [Fact]
    public async Task FailsWhenARouteIsCancelled()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, routes => routes.Map("article", [], entry => throw new OperationCanceledException()).Sitemap = true);

        (await site.StatusAsync("/sitemap.xml")).ShouldBe(HttpStatusCode.InternalServerError);
    }

    // Each request reads the list again there.
    [Fact]
    public async Task WarnsWithoutAnOutputCacheOnlyOfABadEntryThatIsNew()
    {
        var clock = new Clock();
        var cms = new Delivery().List("article", "en", [Row(First, "two words")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, outputCache: false, clock: clock);

        await site.UrlsAsync();
        await site.UrlsAsync();
        cms.List("article", "en", [Row(First, "two words"), Row(Second, "three more words")]);
        await site.UrlsAsync();
        await site.UrlsAsync();
        clock.Advance(WarnedFailures.Window);
        await site.UrlsAsync();

        site.Logs.Select(log => log.Level).ShouldBe([LogLevel.Warning, LogLevel.Debug, LogLevel.Warning, LogLevel.Debug, LogLevel.Warning]);
        site.Logs[2].Message.ShouldContain($"for 2 of its entries");
        site.Logs[2].Message.ShouldContain($"'/en/articles/three more words' for the entry {Second}");
    }

    // A mended route evicts nothing, so an answer without all entries is not kept for long.
    [Theory]
    [InlineData("/sitemap.xml", "urlset", 50_000, null, 5)]
    [InlineData("/sitemap.xml", "urlset", 50_000, 1, 1)]
    [InlineData("/sitemap.xml", "sitemapindex", 1, null, 5)]
    [InlineData("/sitemap-2.xml", "/en/articles/three", 1, null, 5)]
    public async Task KeepsAnAnswerThatLeavesOutABadEntryForAShortTimeOnly(string path, string text, int limit, int? set, int minutes)
    {
        var cms = new Delivery().List("article", "en", [Row(First, "two words"), Row(Second, "two"), Row(Guid.NewGuid(), "three")]).List("article", "fr");
        using var store = new Recording();
        await using var site = await Site.StartAsync(cms, limit: limit, store: store, expire: set is { } value ? TimeSpan.FromMinutes(value) : null);

        (await site.StatusAsync(path)).ShouldBe(HttpStatusCode.OK);
        await store.WrittenAsync(text);

        store.Writes[^1].ValidFor.ShouldBeInRange(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(minutes));
    }

    // The output cache asks the store and not this clock, so a file it does not hold shows whether the list is read again.
    [Theory]
    [InlineData("two words", 4)]
    [InlineData("one", 2)]
    public async Task ReadsAListThatLeavesOutABadEntryAgainAfterAShortTime(string slug, int reads)
    {
        var clock = new Clock();
        var cms = new Delivery().List("article", "en", [Row(First, slug), Row(Second, "two"), Row(Guid.NewGuid(), "three")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, limit: 1, clock: clock);

        await site.StatusAsync("/sitemap.xml");
        clock.Advance(SitemapSource.IncompleteLifetime);
        await site.StatusAsync("/sitemap-1.xml");

        cms.Requests.Count.ShouldBe(reads);
    }

    // A file the output cache does not hold asks for the list, which is read again once its time is over.
    [Fact]
    public async Task KeepsAListThatLeavesOutTheSameEntriesForAsLongAsTheyHaveBeen()
    {
        var clock = new Clock();
        object[] good = [Row(Guid.NewGuid(), "two"), Row(Guid.NewGuid(), "three")];
        var cms = new Delivery().List("article", "en", [Row(First, "two words"), .. good]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, limit: 1, clock: clock);
        await site.StatusAsync("/sitemap-9.xml");

        foreach (var minutes in new[] { 5, 5, 10, 20, 40, 80, 160, 320, 360, 360 })
        {
            await LastsAsync(minutes);
        }

        // A new one among them starts over, and so does one that comes back after the list was complete.
        cms.List("article", "en", [Row(First, "two words"), Row(Second, "three more words"), .. good]);
        await LastsAsync(360);
        await LastsAsync(5);
        cms.List("article", "en", good);
        await LastsAsync(5);
        cms.List("article", "en", [Row(First, "two words"), .. good]);
        await LastsAsync(360);
        await LastsAsync(5);

        Task LastsAsync(int minutes) => ListLastsAsync(site, cms, clock, minutes);
    }

    [Fact]
    public async Task AnEvictionDropsAListThatLastsLongerAndMakesTheNextOneLastNoLonger()
    {
        var clock = new Clock();
        var cms = new Delivery().List("article", "en", [Row(First, "two words"), Row(Second, "two")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, limit: 1, clock: clock);
        await site.StatusAsync("/sitemap-9.xml");
        foreach (var minutes in new[] { 5, 5, 10 })
        {
            await ListLastsAsync(site, cms, clock, minutes);
        }

        // The list lasts 20 minutes now, and none of them has passed.
        foreach (var tag in (string[])["article", "sitemap", "article", "sitemap"])
        {
            var reads = cms.Requests.Count;
            await site.StatusAsync("/sitemap-9.xml");
            cms.Requests.Count.ShouldBe(reads);
            await site.EvictAsync(tag);
            await site.StatusAsync("/sitemap-9.xml");
            cms.Requests.Count.ShouldBe(reads + 2);
        }

        await ListLastsAsync(site, cms, clock, 20);
        await ListLastsAsync(site, cms, clock, 40);
    }

    private static async Task ListLastsAsync(Site site, Delivery cms, Clock clock, int minutes)
    {
        var reads = cms.Requests.Count;
        clock.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
        await site.StatusAsync("/sitemap-9.xml");
        cms.Requests.Count.ShouldBe(reads, $"after {minutes} minutes less a second");
        clock.Advance(TimeSpan.FromSeconds(1));
        await site.StatusAsync("/sitemap-9.xml");
        cms.Requests.Count.ShouldBe(reads + 2, $"after {minutes} minutes");
    }

    // The check runs after the answer is sent, so its failure is the server's to log.
    [Fact]
    public async Task AStoreThatFailsInTheLastCheckOfTheListIsLoggedOnceAndFailsNoRequest()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one")]).List("article", "fr");
        using var store = new Recording { FailReadAfter = "/en/articles/one" };
        await using var site = await Site.StartAsync(cms, store: store);

        (await site.UrlsAsync()).ShouldHaveSingleItem();
        (await site.ErrorAsync()).ShouldBeOfType<IOException>().Message.ShouldBe(Recording.Failure);

        (await site.UrlsAsync()).ShouldHaveSingleItem();
        cms.Requests.Count.ShouldBe(2);
        site.HasError.ShouldBeFalse();
    }

    // The eviction comes after the handler's last check of the list and before the output cache stores the answer.
    [Theory]
    [InlineData("/sitemap.xml", "sitemapindex")]
    [InlineData("/sitemap-1.xml", "/en/articles/one")]
    public async Task KeepsNoAnswerStoredAfterTheEvictionOfItsList(string path, string text)
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two")]).List("article", "fr");
        using var store = new Recording { EvictBefore = (text, "article") };
        await using var site = await Site.StartAsync(cms, limit: 1, store: store);

        await site.StatusAsync(path);
        await store.EvictedAsync("sitemap:");
        await site.StatusAsync(path);

        cms.Requests.Count.ShouldBe(4);
    }

    // An answer made from a newer list stays when the one before it is found to be stale.
    [Fact]
    public async Task AnAnswerCarriesATagOfItsListAlone()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one")]).List("article", "fr");
        using var store = new Recording();
        await using var site = await Site.StartAsync(cms, store: store);

        await site.UrlsAsync();
        await store.WrittenAsync("urlset");
        await site.EvictAsync("article");
        await site.UrlsAsync();
        await store.WrittenAsync(2);

        var tags = store.Writes.Select(write => write.Tags.Where(tag => tag.StartsWith("sitemap:", StringComparison.Ordinal)).ToList()).ToList();
        tags.Select(own => own.Count).ShouldBe([0, 1, 0, 1]);
        tags[1].ShouldNotBe(tags[3]);
    }

    [Fact]
    public async Task EscapesTheAddresses()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "a&b<c>\"d\"é")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms);

        var xml = await site.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken);

        xml.ShouldContain("<loc>https://www.example.com/en/articles/a&amp;b%3Cc%3E%22d%22%C3%A9</loc>");
        XDocument.Parse(xml).Root!.Name.ShouldBe(Ns + "urlset");
    }

    [Fact]
    public async Task SplitsIntoAnIndexOfNumberedFilesPastTheLimit()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two"), Row(Guid.NewGuid(), "three")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, limit: 2);

        var index = XDocument.Parse(await site.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken)).Root!;

        index.Name.ShouldBe(Ns + "sitemapindex");
        index.Elements(Ns + "sitemap").Select(file => file.Element(Ns + "loc")!.Value)
            .ShouldBe(["https://www.example.com/sitemap-1.xml", "https://www.example.com/sitemap-2.xml"]);
        (await site.UrlsAsync("/sitemap-1.xml")).Count.ShouldBe(2);
        (await site.UrlsAsync("/sitemap-2.xml")).ShouldHaveSingleItem().Element(Ns + "loc")!.Value.ShouldEndWith("/three");
        (await site.StatusAsync("/sitemap-3.xml")).ShouldBe(HttpStatusCode.NotFound);
        (await site.StatusAsync("/sitemap-0.xml")).ShouldBe(HttpStatusCode.NotFound);
        cms.Requests.Count.ShouldBe(2);
    }

    // The route's constraint takes each of these as a number, and the output cache would keep a copy under each path.
    [Theory]
    [InlineData("/sitemap-01.xml")]
    [InlineData("/sitemap-001.xml")]
    [InlineData("/sitemap-00.xml")]
    [InlineData("/sitemap-0.xml")]
    [InlineData("/sitemap-+1.xml")]
    [InlineData("/sitemap--1.xml")]
    [InlineData("/sitemap-%201.xml")]
    [InlineData("/sitemap-1%20.xml")]
    [InlineData("/sitemap-1%09.xml")]
    public async Task ANumberThatIsNotWrittenAsTheIndexWritesItIsNotFound(string path)
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two")]).List("article", "fr");
        using var store = new Recording();
        await using var site = await Site.StartAsync(cms, limit: 1, store: store);

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head, HttpMethod.Post })
        {
            using var request = new HttpRequestMessage(method, path);
            using var answer = await site.Http.SendAsync(request, TestContext.Current.CancellationToken);
            answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        cms.Requests.ShouldBeEmpty();
        store.Writes.ShouldBeEmpty();
        (await site.UrlsAsync("/sitemap-1.xml")).ShouldHaveSingleItem();
    }

    // Two instances of an app on one output cache, each with a list of its own: the second read it after entries were gone,
    // and answers a file that the index of the first names.
    [Fact]
    public async Task AFileTheCachedIndexNamesIsThereOnAnInstanceWithFewerFiles()
    {
        using var store = new Recording();
        var before = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two"), Row(Guid.NewGuid(), "three")]).List("article", "fr");
        await using var one = await Site.StartAsync(before, limit: 1, store: store);
        var after = new Delivery().List("article", "en", [Row(First, "one")]).List("article", "fr");
        await using var other = await Site.StartAsync(after, limit: 1, store: store);

        // The output cache stores the index after it has sent it.
        var index = await one.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken);
        await store.WrittenAsync("sitemapindex");

        (await other.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken)).ShouldBe(index);
        index.ShouldContain("/sitemap-3.xml");
        (await other.UrlsAsync("/sitemap-1.xml")).ShouldHaveSingleItem().Element(Ns + "loc")!.Value.ShouldEndWith("/one");
        (await other.UrlsAsync("/sitemap-3.xml")).ShouldBeEmpty();
        (await other.StatusAsync("/sitemap-4.xml")).ShouldBe(HttpStatusCode.NotFound);

        // What the other instance answered is not kept, so the first still answers its own file.
        (await one.UrlsAsync("/sitemap-3.xml")).ShouldHaveSingleItem().Element(Ns + "loc")!.Value.ShouldEndWith("/three");

        await other.EvictAsync("article");
        (await other.StatusAsync("/sitemap-3.xml")).ShouldBe(HttpStatusCode.NotFound);
    }

    // The list of the second fits one file, which it serves from the output cache like any other.
    [Fact]
    public async Task AFileWithUrlsThatOnlyTheCachedIndexNamesIsKept()
    {
        using var store = new Recording();
        var before = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two"), Row(Guid.NewGuid(), "three")]).List("article", "fr");
        await using var one = await Site.StartAsync(before, limit: 2, store: store);
        var after = new Delivery().List("article", "en", [Row(First, "only")]).List("article", "fr");
        await using var other = await Site.StartAsync(after, limit: 2, store: store);
        await one.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken);
        await store.WrittenAsync("sitemapindex");

        var file = await other.Http.GetStringAsync("/sitemap-1.xml", TestContext.Current.CancellationToken);
        await store.WrittenAsync("/en/articles/only");

        (await one.Http.GetStringAsync("/sitemap-1.xml", TestContext.Current.CancellationToken)).ShouldBe(file);
    }

    [Theory]
    [InlineData(null, 6)]
    [InlineData(1, 1)]
    public async Task KeepsTheFilesOfAnIndexForTheWholeLifetimeUnderItsTags(int? set, int hours)
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two")]).List("article", "fr");
        using var store = new Recording();
        await using var site = await Site.StartAsync(cms, limit: 1, store: store, expire: set is { } value ? TimeSpan.FromHours(value) : null);

        await site.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken);
        await store.WrittenAsync("sitemapindex");

        var files = store.Files;
        files.Select(write => write.Key).ShouldBe(["FluentCMS.Rendering.Sitemap:File:1", "FluentCMS.Rendering.Sitemap:File:2"]);
        files.ShouldAllBe(write => write.ValidFor == TimeSpan.FromHours(hours));
        files.ShouldAllBe(write => write.Tags.SequenceEqual(new[] { "sitemap", "article" }));

        // The index lasts as long as what is left of its list.
        store.Writes[^1].ValidFor.ShouldBeLessThan(TimeSpan.FromHours(hours));
    }

    // The endpoint's own policy turns the cache on again for a preview, and only a policy that runs after the handler refuses
    // to store the answer.
    [Fact]
    public async Task ARequestWithAPreviewCookieKeepsNoFileOfTheIndex()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two")]).List("article", "fr");
        using var store = new Recording();
        await using var site = await Site.StartAsync(cms, limit: 1, store: store, preview: true);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/sitemap.xml");
            request.Headers.Add("Cookie", PreviewCacheTests.Cookie);
            using var answer = await site.Http.SendAsync(request, TestContext.Current.CancellationToken);
            answer.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("/sitemap-2.xml");
        }

        // What marks the list as current, for its one read.
        store.Writes.ShouldHaveSingleItem().Key.ShouldNotContain("File");
        cms.Requests.Count.ShouldBe(2);

        await site.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken);
        store.Files.Count.ShouldBe(2);
    }

    // An index of fewer files, whether the output cache takes it or not, forgets no file that the cached one names: a HEAD has
    // a copy of its own, and a request with credentials has none.
    [Theory]
    [InlineData("HEAD", false)]
    [InlineData("GET", true)]
    public async Task AShorterIndexOfAnotherInstanceForgetsNoFileOfTheCachedOne(string method, bool credentials)
    {
        using var store = new Recording();
        var before = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two"), Row(Guid.NewGuid(), "three")]).List("article", "fr");
        await using var one = await Site.StartAsync(before, limit: 1, store: store);
        var after = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two")]).List("article", "fr");
        await using var other = await Site.StartAsync(after, limit: 1, store: store);
        await one.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken);
        await store.WrittenAsync("sitemapindex");

        using var request = new HttpRequestMessage(new HttpMethod(method), "/sitemap.xml");
        if (credentials)
        {
            request.Headers.Add("Authorization", "Basic dXNlcjpwYXNz");
        }

        using var response = await other.Http.SendAsync(request, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        after.Requests.Count.ShouldBe(2);

        (await other.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken)).ShouldContain("/sitemap-3.xml");
        (await other.UrlsAsync("/sitemap-3.xml")).ShouldBeEmpty();
    }

    // Whichever index the output cache ends with, each file it names is there on both instances.
    [Fact]
    public async Task TwoIndexesBuiltAtTheSameMomentForgetNoFileOfEither()
    {
        using var store = new Recording();
        var more = new Delivery { Gate = new() }.List("article", "en", [Row(First, "one"), Row(Second, "two"), Row(Guid.NewGuid(), "three")]).List("article", "fr");
        var fewer = new Delivery { Gate = new() }.List("article", "en", [Row(First, "one"), Row(Second, "two")]).List("article", "fr");
        await using var one = await Site.StartAsync(more, limit: 1, store: store);
        await using var other = await Site.StartAsync(fewer, limit: 1, store: store);

        var indexes = Task.WhenAll(
            one.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken),
            other.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken));
        await Task.WhenAll(more.Started.Task, fewer.Started.Task);
        more.Gate!.SetResult();
        fewer.Gate!.SetResult();
        var written = await indexes;

        written[0].ShouldContain("/sitemap-3.xml");
        written[1].ShouldNotContain("/sitemap-3.xml");

        // The one with the shorter list first, since the other's answers are kept for both.
        foreach (var site in new[] { other, one })
        {
            (await site.StatusAsync("/sitemap-1.xml")).ShouldBe(HttpStatusCode.OK);
            (await site.StatusAsync("/sitemap-2.xml")).ShouldBe(HttpStatusCode.OK);
            (await site.StatusAsync("/sitemap-3.xml")).ShouldBe(HttpStatusCode.OK);
            (await site.StatusAsync("/sitemap-4.xml")).ShouldBe(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task ReadsOnceForRequestsThatArriveTogether()
    {
        var cms = new Delivery { Gate = new() }.List("article", "en", [Row(First, "one"), Row(Second, "two")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, limit: 1);

        var index = site.Http.GetStringAsync("/sitemap.xml", TestContext.Current.CancellationToken);
        await cms.Started.Task;
        var file = site.Http.GetStringAsync("/sitemap-1.xml", TestContext.Current.CancellationToken);
        cms.Gate!.SetResult();
        await Task.WhenAll(index, file);

        cms.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task KeepsNoCopyOfAListEvictedWhileItWasRead()
    {
        var cms = new Delivery { Gate = new() }.List("article", "en", [Row(First, "one")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms);

        var first = site.UrlsAsync();
        await cms.Started.Task;
        await site.EvictAsync("article");
        cms.Gate!.SetResult();
        (await first).ShouldHaveSingleItem();

        await site.UrlsAsync();
        cms.Requests.Count.ShouldBe(4);
    }

    [Theory]
    [InlineData(null, 6)]
    [InlineData(1, 1)]
    public async Task KeepsTheAnswerForSixHoursUnlessTheAppSetsAnotherDuration(int? set, int hours)
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one")]).List("article", "fr");
        using var store = new Recording();
        await using var site = await Site.StartAsync(cms, store: store, expire: set is { } value ? TimeSpan.FromHours(value) : null);

        await site.UrlsAsync();

        // The list's marker and the answer, which the output cache stores after it has sent it.
        await store.WrittenAsync(2);
        store.Writes.Count.ShouldBe(2);
        store.Writes.ShouldAllBe(write => write.ValidFor > TimeSpan.FromHours(hours) - TimeSpan.FromMinutes(1) && write.ValidFor <= TimeSpan.FromHours(hours));
    }

    [Fact]
    public async Task ReadsTheRestInTheHostsPageSizeWhenItRefusesAHundred()
    {
        var cms = new Delivery { MaxPageSize = 50 }
            .List("article", "en", [Row(First, "one")], [Row(Second, "two")], [Row(Guid.NewGuid(), "three")])
            .List("article", "fr");
        await using var site = await Site.StartAsync(cms);

        (await site.UrlsAsync()).Count.ShouldBe(3);

        cms.Requests.ShouldBe(
        [
            "article?fields=slug,updatedAt&locale=en",
            "article?pageSize=100&cursor=1&fields=slug,updatedAt&locale=en",
            "article?cursor=1&fields=slug,updatedAt&locale=en",
            "article?cursor=2&fields=slug,updatedAt&locale=en",
            "article?fields=slug,updatedAt&locale=fr",
        ]);
    }

    [Fact]
    public async Task LogsATypeThatNoLocaleAnswersAsAnErrorAndAMissingTranslationForDebugging()
    {
        var cms = new Delivery().Singleton("home", "en", new { id = First });
        await using var site = await Site.StartAsync(cms, routes =>
        {
            routes.Map("home", [], entry => "/").Sitemap = true;
            routes.Map("artcle", [], entry => $"/{entry.Id}").Sitemap = true;
        });

        (await site.UrlsAsync()).ShouldHaveSingleItem();

        site.Logs.Count.ShouldBe(2);
        site.Logs.ShouldContain(log => log.Level == LogLevel.Debug && log.Message.Contains("'home' in the locale 'fr'"));
        site.Logs.ShouldContain(log => log.Level == LogLevel.Error && log.Message.Contains("'artcle'"));
    }

    // Each request reads the list again there.
    [Fact]
    public async Task LogsATypeThatNoLocaleAnswersAsAnErrorOnceAnHourWithoutAnOutputCache()
    {
        var clock = new Clock();
        await using var site = await Site.StartAsync(new Delivery(), outputCache: false, clock: clock);

        await site.UrlsAsync();
        await site.UrlsAsync();
        clock.Advance(WarnedFailures.Window);
        await site.UrlsAsync();

        site.Logs.Select(log => log.Level).ShouldBe([LogLevel.Error, LogLevel.Debug, LogLevel.Error]);
        site.Logs.ShouldAllBe(log => log.Message.Contains("no entry of 'article'"));
    }

    [Fact]
    public async Task HasNoNumberedFileUnderTheLimit()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one"), Row(Second, "two")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, limit: 2);

        (await site.UrlsAsync()).Count.ShouldBe(2);
        (await site.StatusAsync("/sitemap-1.xml")).ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/sitemap.xml", HttpStatusCode.MethodNotAllowed)]
    [InlineData("/sitemap-1.xml", HttpStatusCode.MethodNotAllowed)]
    [InlineData("/sitemap-x.xml", HttpStatusCode.NotFound)]
    [InlineData("/missing", HttpStatusCode.NotFound)]
    public async Task RefusesAnotherMethodOnlyAtItsOwnAddresses(string path, HttpStatusCode expected)
    {
        var cms = new Delivery();
        await using var site = await Site.StartAsync(cms);

        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
        {
            using var request = new HttpRequestMessage(method, path);
            using var answer = await site.Http.SendAsync(request, TestContext.Current.CancellationToken);

            answer.StatusCode.ShouldBe(expected);
            answer.Content.Headers.Allow.ShouldBe(expected == HttpStatusCode.MethodNotAllowed ? ["GET", "HEAD"] : []);
        }

        cms.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepsTheAnswerInTheOutputCacheUntilATypeIsEvicted()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one")]).List("article", "fr");
        using var store = new Recording();
        await using var site = await Site.StartAsync(cms, store: store);

        // Each read of the list writes its marker and the answer, which is stored after it is sent: an eviction before
        // that would leave it in the cache.
        await site.UrlsAsync();
        await store.WrittenAsync(2);
        await site.UrlsAsync("/sitemap.xml?again=1");
        cms.Requests.Count.ShouldBe(2);

        foreach (var tag in (string[])["article", "sitemap"])
        {
            await site.EvictAsync(tag);
            var before = cms.Requests.Count;
            await site.UrlsAsync();
            cms.Requests.Count.ShouldBe(before + 2);
            await store.WrittenAsync(2);
        }
    }

    [Fact]
    public async Task AnswersWithoutTheOutputCache()
    {
        var cms = new Delivery().List("article", "en", [Row(First, "one")]).List("article", "fr");
        await using var site = await Site.StartAsync(cms, outputCache: false);

        (await site.UrlsAsync()).ShouldHaveSingleItem();
        (await site.UrlsAsync()).ShouldHaveSingleItem();
        cms.Requests.Count.ShouldBe(4);
    }

    [Fact]
    public async Task FailsWhenTheDeliveryApiRefuses()
    {
        var cms = new Delivery { Refusal = HttpStatusCode.Unauthorized };
        await using var site = await Site.StartAsync(cms);

        (await site.StatusAsync("/sitemap.xml")).ShouldBe(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task WritesRobotsInProduction()
    {
        await using var site = await Site.StartAsync(new Delivery(), configuration: new()
        {
            ["FluentCms:Rendering:Robots:Lines:0"] = "Disallow: /search",
        });

        using var response = await site.Http.GetAsync("/robots.txt", TestContext.Current.CancellationToken);

        response.Content.Headers.ContentType!.ToString().ShouldBe("text/plain; charset=utf-8");
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe(
            "User-agent: *\nDisallow: /fluentcms/preview\nDisallow: /search\n\nSitemap: https://www.example.com/sitemap.xml\n");
    }

    [Fact]
    public async Task RobotsDisallowsThePreviewPathOfTheOptions()
    {
        await using var site = await Site.StartAsync(new Delivery(), configuration: new()
        {
            ["FluentCms:Rendering:Preview:Path"] = "/drafts/preview",
        });

        (await site.Http.GetStringAsync("/robots.txt", TestContext.Current.CancellationToken)).ShouldBe(
            "User-agent: *\nDisallow: /drafts/preview\n\nSitemap: https://www.example.com/sitemap.xml\n");
    }

    [Fact]
    public async Task RobotsNamesNoSitemapThatTheAppDoesNotMap()
    {
        await using var site = await Site.StartAsync(new Delivery(), sitemap: false);

        (await site.Http.GetStringAsync("/robots.txt", TestContext.Current.CancellationToken)).ShouldBe("User-agent: *\nDisallow: /fluentcms/preview\n");
        (await site.StatusAsync("/sitemap.xml")).ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(false, "User-agent: *\nDisallow: /\n\nSitemap: https://www.example.com/sitemap.xml\n")]
    [InlineData(true, "User-agent: *\nDisallow: /fluentcms/preview\nAllow: /\n\nSitemap: https://www.example.com/sitemap.xml\n")]
    public async Task DisallowsTheSiteOutsideProductionUnlessAnOptionSaysOtherwise(bool index, string expected)
    {
        await using var site = await Site.StartAsync(new Delivery(), environment: "Staging", configuration: new()
        {
            ["FluentCms:Rendering:Robots:IndexOutsideProduction"] = index.ToString(),
            ["FluentCms:Rendering:Robots:Lines:0"] = "Allow: /",
        });

        (await site.Http.GetStringAsync("/robots.txt", TestContext.Current.CancellationToken)).ShouldBe(expected);
    }

    [Fact]
    public async Task ReadsARouteFieldOfAComponent()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        var cms = new Delivery()
            .List("article", "en", [new { id = first, seo = new { slug = "boats" } }, new { id = second, seo = new { slug = "" } }])
            .List("article", "fr", [new { id = first, seo = new { slug = "boats" }, fallbacks = new { seo = "en" } }]);
        await using var site = await Site.StartAsync(cms, routes => routes.Map("article", ["seo.slug"], entry => $"/{entry.Locale}/{entry["seo.slug"]}").Sitemap = true);

        var urls = await site.UrlsAsync();

        urls.ShouldHaveSingleItem().Element(Ns + "loc")!.Value.ShouldBe("https://www.example.com/en/boats");
    }

    private static object Row(Guid id, string slug, string? updatedAt = null) => new { id, slug, updatedAt };

    private static (string, string)[] Alternates(XElement url) =>
        [.. url.Elements(Xhtml + "link").Select(link => ((string)link.Attribute("hreflang")!, (string)link.Attribute("href")!))];

    // The list route of the Delivery API: the pages of a type in a locale, or a singleton's entry. Anything else is a 404.
    internal sealed class Delivery : HttpMessageHandler
    {
        private readonly Dictionary<string, object[]> answers = [];

        public List<string> Requests { get; } = [];

        public HttpStatusCode? Refusal { get; init; }

        public int MaxPageSize { get; init; } = 100;

        // Holds every answer until it is set.
        public TaskCompletionSource? Gate { get; init; }

        public TaskCompletionSource Started { get; } = new();

        public Delivery List(string type, string locale, params object[][] pages)
        {
            answers[$"{type}/{locale}"] = pages.Length == 0
                ? [new { items = Array.Empty<object>() }]
                : [.. pages.Select((items, index) => new { items, pageSize = 100, nextCursor = index + 1 < pages.Length ? $"{index + 1}" : null })];
            return this;
        }

        public Delivery Singleton(string type, string locale, object entry)
        {
            answers[$"{type}/{locale}"] = [entry];
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var type = request.RequestUri!.Segments[^1];
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            lock (Requests)
            {
                Requests.Add($"{type}{request.RequestUri.Query}");
            }

            Started.TrySetResult();
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            if (Refusal is { } status)
            {
                return Answer(status, new { code = "FCMS3101" });
            }

            if (query.TryGetValue("pageSize", out var size) && int.Parse(size.ToString(), System.Globalization.CultureInfo.InvariantCulture) > MaxPageSize)
            {
                return Answer(HttpStatusCode.BadRequest, new { code = "FCMS2207", errors = new[] { new { path = "pageSize", code = "FCMS2207" } } });
            }

            var page = query.TryGetValue("cursor", out var cursor) ? int.Parse(cursor.ToString(), System.Globalization.CultureInfo.InvariantCulture) : 0;
            return answers.TryGetValue($"{type}/{query["locale"]}", out var pages)
                ? Answer(HttpStatusCode.OK, pages[page])
                : Answer(HttpStatusCode.NotFound, new { code = "FCMS3104" });
        }

        private static HttpResponseMessage Answer(HttpStatusCode status, object body) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }

    // The framework's store in memory, which records its writes and lets a test wait for them.
    private sealed class Recording : IOutputCacheStore, IDisposable
    {
        private readonly ServiceProvider services = new ServiceCollection().AddOptions().AddOutputCache().BuildServiceProvider();
        private readonly SemaphoreSlim written = new(0);
        private readonly Channel<string> evicted = Channel.CreateUnbounded<string>();
        private readonly IOutputCacheStore inner;
        private readonly List<Write> writes = [];

        public Recording() => inner = services.GetRequiredService<IOutputCacheStore>();

        // Evicts the tag once, just before the write of an answer that holds the text.
        public (string Text, string Tag)? EvictBefore { get; set; }

        public const string Failure = "The store is gone.";

        // Fails one read, the first after the write of an answer that holds the text.
        public string? FailReadAfter { get; set; }

        private bool failRead;

        public sealed record Write(string Key, byte[] Value, string[] Tags, TimeSpan ValidFor);

        public IReadOnlyList<Write> Writes
        {
            get
            {
                lock (writes)
                {
                    return [.. writes];
                }
            }
        }

        // The entries that keep the files an index names.
        public IReadOnlyList<Write> Files => [.. Writes.Where(write => write.Key.StartsWith("FluentCMS.Rendering.Sitemap:File:", StringComparison.Ordinal))];

        // Waits for that many writes more.
        public async Task WrittenAsync(int writes)
        {
            for (; writes > 0; writes--)
            {
                (await written.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ShouldBeTrue();
            }
        }

        // Waits for the write of an answer that holds the text.
        public async Task WrittenAsync(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            while (true)
            {
                await WrittenAsync(1);
                if (Writes.Any(write => write.Value.AsSpan().IndexOf(bytes) >= 0))
                {
                    return;
                }
            }
        }

        // Waits for the eviction of a tag that starts so.
        public async Task EvictedAsync(string start)
        {
            do
            {
                (await evicted.Reader.WaitToReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ShouldBeTrue();
            }
            while (evicted.Reader.TryRead(out var tag) && !tag.StartsWith(start, StringComparison.Ordinal));
        }

        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
        {
            if (failRead)
            {
                failRead = false;
                throw new IOException(Failure);
            }

            return inner.GetAsync(key, cancellationToken);
        }

        public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
        {
            if (EvictBefore is { } before && value.AsSpan().IndexOf(Encoding.UTF8.GetBytes(before.Text)) >= 0)
            {
                EvictBefore = null;
                await inner.EvictByTagAsync(before.Tag, cancellationToken);
            }

            await inner.SetAsync(key, value, tags, validFor, cancellationToken);
            if (FailReadAfter is { } text && value.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0)
            {
                FailReadAfter = null;
                failRead = true;
            }

            lock (writes)
            {
                writes.Add(new Write(key, value, tags ?? [], validFor));
            }

            written.Release();
        }

        public async ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
        {
            await inner.EvictByTagAsync(tag, cancellationToken);
            evicted.Writer.TryWrite(tag);
        }

        public void Dispose()
        {
            written.Dispose();
            services.Dispose();
        }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan time) => now += time;
    }

    // The warnings and errors of the package, and its debug messages.
    private sealed class Capture(List<(LogLevel Level, string Message)> logs, List<Exception> exceptions, ChannelWriter<Exception?> errors) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => categoryName == "FluentCMS.Rendering.Sitemap" ? this : new Errors(errors);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (logs)
            {
                logs.Add((logLevel, formatter(state, exception)));
                if (exception is not null)
                {
                    exceptions.Add(exception);
                }
            }
        }

        public void Dispose()
        {
        }

        // The errors of any other category, such as the server's.
        private sealed class Errors(ChannelWriter<Exception?> errors) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    errors.TryWrite(exception);
                }
            }
        }
    }

    // A frontend app on a loopback port, with the site https://www.example.com in en and fr.
    private sealed class Site : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly ChannelReader<Exception?> errors;

        private Site(WebApplication app, List<(LogLevel Level, string Message)> logs, List<Exception> exceptions, ChannelReader<Exception?> errors)
        {
            this.app = app;
            this.errors = errors;
            Logs = logs;
            Exceptions = exceptions;
            Http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        }

        public HttpClient Http { get; }

        public List<(LogLevel Level, string Message)> Logs { get; }

        // Of the same lines.
        public List<Exception> Exceptions { get; }

        public bool HasError => errors.TryPeek(out _);

        // Waits for an error that another category than the sitemap's logs.
        public async Task<Exception?> ErrorAsync() =>
            await errors.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        public async Task EvictAsync(string tag) =>
            await app.Services.GetRequiredService<IOutputCacheStore>().EvictByTagAsync(tag, TestContext.Current.CancellationToken);

        public static async Task<Site> StartAsync(
            Delivery cms,
            Action<ContentRoutes>? routes = null,
            int? limit = null,
            bool outputCache = true,
            string environment = "Production",
            Dictionary<string, string?>? configuration = null,
            IOutputCacheStore? store = null,
            TimeSpan? expire = null,
            bool sitemap = true,
            bool preview = false,
            TimeProvider? clock = null)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(configuration ?? [])
            {
                ["FluentCms:Rendering:Origin"] = "https://www.example.com",
                ["FluentCms:Rendering:Locales:0"] = "en",
                ["FluentCms:Rendering:Locales:1"] = "fr",
            });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            List<(LogLevel Level, string Message)> logs = [];
            List<Exception> exceptions = [];
            var errors = Channel.CreateUnbounded<Exception?>();
            builder.Logging.ClearProviders();
            builder.Logging.SetMinimumLevel(LogLevel.Debug).AddProvider(new Capture(logs, exceptions, errors.Writer));
            builder.Services.AddHttpClient<FluentCmsClient>(http => http.BaseAddress = new Uri("http://cms.test")).ConfigurePrimaryHttpMessageHandler(() => cms);
            builder.Services.AddFluentCmsRendering(rendering =>
            {
                if (routes is null)
                {
                    rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}").Sitemap = true;
                }
                else
                {
                    routes(rendering.Routes);
                }

                rendering.Preview.AdminOrigin = "https://cms.example.com";
                rendering.SitemapUrlLimit = limit ?? rendering.SitemapUrlLimit;
            });
            if (store is not null)
            {
                builder.Services.AddSingleton(store);
            }

            if (clock is not null)
            {
                builder.Services.AddSingleton(clock);
            }

            if (outputCache)
            {
                builder.Services.AddOutputCache();
            }

            var app = builder.Build();
            if (outputCache)
            {
                app.UseOutputCache();
            }

            if (sitemap)
            {
                var endpoints = app.MapFluentCmsSitemap();
                if (expire is { } duration)
                {
                    endpoints.CacheOutput(policy => policy.Expire(duration));
                }
            }

            if (preview)
            {
                app.MapFluentCmsPreview();
            }

            app.MapFluentCmsRobots();
            await app.StartAsync(TestContext.Current.CancellationToken);
            return new Site(app, logs, exceptions, errors.Reader);
        }

        public async Task<List<XElement>> UrlsAsync(string path = "/sitemap.xml")
        {
            using var response = await Http.GetAsync(path, TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            response.Content.Headers.ContentType!.ToString().ShouldBe("application/xml; charset=utf-8");
            var root = XDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Root!;
            root.Name.ShouldBe(Ns + "urlset");
            return [.. root.Elements(Ns + "url")];
        }

        public async Task<HttpStatusCode> StatusAsync(string path)
        {
            using var response = await Http.GetAsync(path, TestContext.Current.CancellationToken);
            return response.StatusCode;
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await app.DisposeAsync();
        }
    }
}
