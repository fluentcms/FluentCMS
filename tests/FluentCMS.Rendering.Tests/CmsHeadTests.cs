using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentCMS.Client;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class CmsHeadTests
{
    private const string Origin = "https://www.example.com";

    private static readonly Guid Id = Guid.Parse("5b0f1d0a-2f0e-4c3e-9c55-0a3f1a6c2b11");

    [Fact]
    public async Task WritesTheHeadOfAnEntry()
    {
        var html = await Render(new() { ["Title"] = "Boats", ["Description"] = "All boats", ["Entry"] = Article("en", "boats") }, suffix: " | Example");

        html.ShouldContain("<title>Boats | Example</title>");
        html.ShouldContain("<meta name=\"description\" content=\"All boats\" />");
        html.ShouldContain($"<link rel=\"canonical\" href=\"{Origin}/en/articles/boats\" />");
        html.ShouldContain("<meta property=\"og:title\" content=\"Boats\" />");
        html.ShouldContain("<meta property=\"og:description\" content=\"All boats\" />");
        html.ShouldContain($"<meta property=\"og:url\" content=\"{Origin}/en/articles/boats\" />");
        html.ShouldContain("<meta property=\"og:type\" content=\"website\" />");
        html.ShouldNotContain("og:locale");
        html.ShouldContain("<meta name=\"twitter:card\" content=\"summary\" />");
        html.ShouldNotContain("hreflang");
        html.ShouldNotContain("robots");
    }

    [Fact]
    public async Task WritesTheAlternatesOfTheTranslationsInTheSitesOrder()
    {
        var html = await Render(new()
        {
            ["Entry"] = Article("fr-CA", "bateaux"),
            ["Translations"] = new[] { Article("de", "boote"), Article("en", "boats") },
        });

        Alternates(html).ShouldBe(
        [
            ("en", $"{Origin}/en/articles/boats"),
            ("fr-CA", $"{Origin}/fr-CA/articles/bateaux"),
            ("x-default", $"{Origin}/en/articles/boats"),
        ]);
        html.ShouldContain($"<link rel=\"canonical\" href=\"{Origin}/fr-CA/articles/bateaux\" />");
        html.ShouldContain("<meta property=\"og:locale\" content=\"fr_CA\" />");
        html.ShouldNotContain("og:locale:alternate");
        html.ShouldNotContain("boote");
    }

    // Facebook ignores a locale without a territory, so none is written for one.
    [Fact]
    public async Task WritesTheOpenGraphLocalesOfTheAlternatesThatHaveARegion()
    {
        var html = await Render(
            new() { ["Entry"] = Article("en-US", "boats"), ["Translations"] = new[] { Article("fr-CA", "bateaux"), Article("de", "boote") } },
            locales: ["en-US", "fr-CA", "de"]);

        Alternates(html).Count().ShouldBe(4);
        html.ShouldContain("<meta property=\"og:locale\" content=\"en_US\" />");
        OtherLocales(html).ShouldBe(["fr_CA"]);
    }

    // An alternate is of the og:locale, so a page that has none writes none.
    [Fact]
    public async Task WritesNoOpenGraphAlternatesForALocaleWithNoRegion()
    {
        var html = await Render(new() { ["Entry"] = Article("en", "boats"), ["Translations"] = new[] { Article("fr-CA", "bateaux") } });

        Alternates(html).Count().ShouldBe(3);
        html.ShouldNotContain("og:locale");
    }

    [Fact]
    public async Task WritesEachOpenGraphLocaleOnce()
    {
        string[] locales = ["en-US", "zh-TW", "zh-Hant-TW"];
        var english = Article("en-US", "boats");
        var chinese = Article("zh-TW", "chuan");
        var traditional = Article("zh-Hant-TW", "chuan-zhi");

        OtherLocales(await Render(new() { ["Entry"] = english, ["Translations"] = new[] { chinese, traditional } }, locales: locales)).ShouldBe(["zh_TW"]);
        OtherLocales(await Render(new() { ["Entry"] = chinese, ["Translations"] = new[] { english, traditional } }, locales: locales)).ShouldBe(["en_US"]);
    }

    [Fact]
    public async Task WritesTheOpenGraphLocaleInItsOwnCase()
    {
        var html = await Render(new() { ["Entry"] = Article("EN-us", "boats") });

        html.ShouldContain("<meta property=\"og:locale\" content=\"en_US\" />", Case.Sensitive);
    }

    [Theory]
    [InlineData("zh-Hant-TW", "zh_TW")]
    [InlineData("es-419", "es_419")]
    [InlineData("sr-Latn", null)]
    [InlineData("en", null)]
    public async Task WritesTheOpenGraphLocaleAsLanguageAndRegion(string locale, string? expected)
    {
        var html = await Render(new() { ["Locale"] = locale });

        if (expected is null)
        {
            html.ShouldNotContain("og:locale");
        }
        else
        {
            html.ShouldContain($"<meta property=\"og:locale\" content=\"{expected}\" />");
        }
    }

    [Fact]
    public async Task LeavesOutATranslationWhoseRouteFieldFellBack()
    {
        var french = Article("fr-CA", "boats");
        french.Fallbacks = new() { Slug = "en" };

        var html = await Render(new() { ["Entry"] = Article("en", "boats"), ["Translations"] = new[] { french } });

        html.ShouldNotContain("hreflang");
    }

    [Fact]
    public async Task WritesEveryLocaleOfAnEntryThatIsNotLocalized()
    {
        var html = await Render(new() { ["Entry"] = Article("", "boats"), ["Locale"] = "fr-ca" });

        html.ShouldContain($"<link rel=\"canonical\" href=\"{Origin}/fr-CA/articles/boats\" />");
        html.ShouldContain($"hreflang=\"en\" href=\"{Origin}/en/articles/boats\"");
        html.ShouldContain($"hreflang=\"fr-CA\" href=\"{Origin}/fr-CA/articles/boats\"");
        html.ShouldContain($"hreflang=\"x-default\" href=\"{Origin}/en/articles/boats\"");
    }

    [Fact]
    public async Task WritesNoCanonicalWhenTheLocaleOfAnEntryThatIsNotLocalizedIsNotGiven()
    {
        var html = await Render(new() { ["Entry"] = Article("", "boats") });

        html.ShouldNotContain("canonical");
        html.ShouldNotContain("og:url");
        html.ShouldNotContain("hreflang");
        html.ShouldNotContain("og:locale");
    }

    [Fact]
    public async Task WritesTheCanonicalThatEveryLocaleGivesWhenNoneIsGiven()
    {
        var html = await Render(new() { ["Entry"] = new Page { Id = Id, Locale = "", Seo = new("boats"), Parent = new(Id) } });

        html.ShouldContain($"<link rel=\"canonical\" href=\"{Origin}/{Id}/boats\" />");
        html.ShouldNotContain("hreflang");
    }

    [Fact]
    public async Task WritesNoXDefaultWhenTheDefaultLocaleHasNoAddress()
    {
        var html = await Render(
            new() { ["Entry"] = Article("fr-CA", "bateaux"), ["Translations"] = new[] { Article("en", ""), Article("de", "boote") } },
            locales: ["en", "fr-CA", "de"]);

        Alternates(html).ShouldBe([("fr-CA", $"{Origin}/fr-CA/articles/bateaux"), ("de", $"{Origin}/de/articles/boote")]);
    }

    // The address of an entry whose route field fell back is no page of its locale, so the sitemap leaves it out and the head
    // names it nowhere; a Path still gives a canonical URL.
    [Fact]
    public async Task LeavesThePageOutOfItsAlternatesAndCanonicalWhenItsOwnEntryFellBack()
    {
        var french = Article("fr-CA", "boats");
        french.Fallbacks = new() { Slug = "en" };

        var html = await Render(
            new() { ["Entry"] = french, ["Translations"] = new[] { Article("en", "boats"), Article("de", "boote") } },
            locales: ["en", "fr-CA", "de"]);

        html.ShouldNotContain("canonical");
        html.ShouldNotContain("og:url");
        Alternates(html).ShouldBe(
        [
            ("en", $"{Origin}/en/articles/boats"),
            ("de", $"{Origin}/de/articles/boote"),
            ("x-default", $"{Origin}/en/articles/boats"),
        ]);
        (await Render(new() { ["Entry"] = french, ["Path"] = "/en/articles/boats" })).ShouldContain($"<link rel=\"canonical\" href=\"{Origin}/en/articles/boats\" />");
    }

    [Fact]
    public async Task ReadsTheIdOfTheClientsRelationAndMedia()
    {
        var entry = new Linked { Id = Id, Locale = "en", Author = new Relation<ArticleEntry>(Id), Cover = new MediaReference(Id) };

        var html = await Render(new() { ["Entry"] = entry });

        html.ShouldContain($"href=\"{Origin}/{Id}/{Id}\"");
    }

    [Fact]
    public async Task ReadsEachEntryOnce()
    {
        var entry = new Counted { Id = Id, Locale = "" };

        await Render(new() { ["Entry"] = entry, ["Locale"] = "en" });

        entry.Reads.ShouldBe(1);
    }

    [Fact]
    public async Task PercentEncodesTheUrlAsTheSitemapDoes()
    {
        var html = await Render(new() { ["Entry"] = Article("en", "été") });

        html.ShouldContain($"href=\"{Origin}/en/articles/%C3%A9t%C3%A9\"");
    }

    [Fact]
    public async Task WritesNoCanonicalForAnEntryWithAnEmptyRouteField()
    {
        var html = await Render(new() { ["Entry"] = Article("en", "") });

        html.ShouldNotContain("canonical");
        html.ShouldNotContain("og:url");
    }

    // A slug an author saved with a space must not fail the page of the entry, nor take a translation with a good one along.
    [Fact]
    public async Task WritesNoAddressForAnEntryWhoseValuesGiveNoPathOfTheSite()
    {
        string[] locales = ["en", "fr-CA", "de"];
        var bad = new ArticleEntry { Id = Id, Locale = "en", Slug = "two words" };
        var french = new ArticleEntry { Id = Id, Locale = "fr-CA", Slug = "bateaux" };
        var german = new ArticleEntry { Id = Id, Locale = "de", Slug = "boote" };
        using var log = new Capture();

        var ofBad = await Render(new() { ["Title"] = "Boats", ["Entry"] = bad, ["Translations"] = new[] { french, german } }, locales: locales, log: log);
        var ofFrench = await Render(new() { ["Entry"] = french, ["Translations"] = new[] { bad, german } }, locales: locales);

        ofBad.ShouldContain("<title>Boats</title>");
        ofBad.ShouldNotContain("canonical");
        Alternates(ofBad).ShouldBe([("fr-CA", $"{Origin}/fr-CA/articles/bateaux"), ("de", $"{Origin}/de/articles/boote")]);
        ofFrench.ShouldContain($"<link rel=\"canonical\" href=\"{Origin}/fr-CA/articles/bateaux\" />");
        Alternates(ofFrench).ShouldBe(Alternates(ofBad));

        // One render asks for the path twice, for the canonical URL and for the alternates.
        log.Entries.Select(entry => entry.Level).ShouldBe([LogLevel.Warning, LogLevel.Debug]);
        log.Entries[0].Message.ShouldContain($"The route of 'article' gave '/en/articles/two words' for the entry {Id}");
    }

    // A type with more than one bad entry names each, up to a limit that a visitor cannot pass.
    [Fact]
    public async Task WarnsOfEachOfTheFirstBadEntriesOfAType()
    {
        using var log = new Capture();
        var warned = new WarnedFailures(TimeProvider.System);
        Guid[] ids = [.. Enumerable.Range(0, WarnedFailures.EntryLimit + 2).Select(_ => Guid.NewGuid())];

        foreach (var id in ids.Concat(ids))
        {
            await Render(new() { ["Entry"] = new ArticleEntry { Id = id, Locale = "en", Slug = "two words" } }, log: log, warned: warned);
        }

        var warnings = log.Entries.Where(entry => entry.Level == LogLevel.Warning).ToList();
        warnings.Count.ShouldBe(WarnedFailures.EntryLimit);
        warnings.Zip(ids).ShouldAllBe(pair => pair.First.Message.Contains(pair.Second.ToString()));
        log.Entries.Count.ShouldBeGreaterThan(ids.Length);
    }

    [Fact]
    public async Task WarnsOfAnotherKindOfFaultOfTheSameEntryInTheSameHour()
    {
        using var log = new Capture();
        var warned = new WarnedFailures(TimeProvider.System);
        var fault = new Exception[] { new FormatException(), new OverflowException() };
        foreach (var thrown in fault.Concat(fault))
        {
            var site = Site(null, null);
            site.Routes.Map("doc", [], entry => throw thrown);
            await Render(new() { ["Entry"] = new Doc { Id = Id, Locale = "en" } }, options: site, log: log, warned: warned);
        }

        var warnings = log.Entries.Where(entry => entry.Level == LogLevel.Warning).ToList();
        warnings.Count.ShouldBe(2);
        warnings[0].Message.ShouldContain("threw FormatException");
        warnings[1].Message.ShouldContain("threw OverflowException");
    }

    [Fact]
    public async Task WritesNoAddressForAnEntryWhoseRouteThrows()
    {
        using var log = new Capture();
        var site = Site(null, null);
        site.Routes.Map("doc", [], entry => throw new FormatException("text of the entry"));

        var html = await Render(new() { ["Title"] = "Boats", ["Entry"] = new Doc { Id = Id, Locale = "en" } }, options: site, log: log);

        html.ShouldContain("<title>Boats</title>");
        html.ShouldNotContain("canonical");
        log.Entries[0].Level.ShouldBe(LogLevel.Warning);
        log.Entries[0].Message.ShouldStartWith($"The route of 'doc' threw FormatException for the entry {Id},");
        log.Entries[0].Message.ShouldNotContain("text of the entry");
    }

    [Fact]
    public async Task LogsTheStackTraceOfARouteThatThrowsWithoutItsMessage()
    {
        using var log = new Capture();
        var site = Site(null, null);
        site.Routes.Map("doc", ["seo.slug"], entry => RouteFailure.PathOf(new RouteEntry(entry.Type, entry.Id, entry.Locale, new Dictionary<string, string?> { ["slug"] = entry["seo.slug"] })));

        await Render(new() { ["Entry"] = new Doc { Id = Id, Locale = "en", Seo = new(RouteFailure.Marker) } }, options: site, log: log);

        log.Entries[0].Level.ShouldBe(LogLevel.Warning);
        RouteFailure.ShouldBeLogged(log.Entries[0].Message, log.Exceptions[0]);
        log.Exceptions.ShouldAllBe(exception => !exception.ToString().Contains(RouteFailure.Marker));
    }

    [Fact]
    public async Task NamesTheFieldThatARouteReadsAndDoesNotList()
    {
        using var log = new Capture();
        var site = Site(null, null);
        site.Routes.Map("doc", ["seo.slug"], entry => $"/{entry["slug"]}");

        await Render(new() { ["Entry"] = new Doc { Id = Id, Locale = "en", Seo = new("boats") } }, options: site, log: log);

        log.Entries[0].Level.ShouldBe(LogLevel.Warning);
        log.Entries[0].Message.ShouldStartWith($"The route of 'doc' reads the field 'slug', which it does not list, for the entry {Id},");
    }

    [Fact]
    public async Task LogsABadPathOnOneLineOfALimitedLength()
    {
        using var log = new Capture();

        await Render(new() { ["Entry"] = new ArticleEntry { Id = Id, Locale = "en", Slug = $"a\r\nfail: b\u2028c\u001b{new string('x', 5000)}" } }, log: log);

        var message = log.Entries[0].Message;
        message.ShouldContain("'/en/articles/a\uFFFD\uFFFDfail: b\uFFFDc\uFFFDxxx");
        message.ShouldContain("xxx...' for the entry");
        message.Length.ShouldBeLessThan(500);
    }

    [Fact]
    public async Task ReadsADottedFieldAndTheIdOfAReference()
    {
        var html = await Render(new() { ["Entry"] = new Page { Id = Id, Locale = "en", Seo = new("boats"), Parent = new(Id) } });

        html.ShouldContain($"href=\"{Origin}/{Id}/boats\"");
    }

    [Fact]
    public async Task TakesThePathOfAPageWithNoEntry()
    {
        var html = await Render(new() { ["Path"] = "/blog", ["NoIndex"] = true, ["OpenGraphType"] = "article" });

        html.ShouldContain($"<link rel=\"canonical\" href=\"{Origin}/blog\" />");
        html.ShouldContain("<meta name=\"robots\" content=\"noindex\">");
        html.ShouldContain("<meta property=\"og:type\" content=\"article\" />");
        html.ShouldNotContain("og:locale");
        html.ShouldNotContain("<title>");
    }

    [Theory]
    [InlineData("//evil.example.com")]
    [InlineData("https://evil.example.com")]
    [InlineData("blog")]
    public async Task RefusesAPathThatIsNotOfTheSite(string path)
    {
        await Should.ThrowAsync<InvalidOperationException>(() => Render(new() { ["Path"] = path }));
    }

    [Fact]
    public async Task RefusesAnEntryOfATypeWithNoRoute()
    {
        var failure = await Should.ThrowAsync<InvalidOperationException>(() => Render(new() { ["Entry"] = new Unrouted() }));

        failure.Message.ShouldContain("'unrouted' has no route");
    }

    [Theory]
    [InlineData(new[] { 320, 960, 1280, 1920 }, 1280, 720)]
    [InlineData(new[] { 1120, 1280 }, 1280, 720)]
    [InlineData(new[] { 320, 640 }, 640, 360)]
    public async Task TakesTheImageSourceNearest1200(int[] widths, int width, int height)
    {
        var html = await Render(new() { ["Image"] = Image(widths) });

        html.ShouldContain($"<meta property=\"og:image\" content=\"https://cms.example.com/media/1/a.jpg?w={width}\" />");
        html.ShouldContain($"<meta property=\"og:image:width\" content=\"{width}\" />");
        html.ShouldContain($"<meta property=\"og:image:height\" content=\"{height}\" />");
        html.ShouldContain("<meta property=\"og:image:alt\" content=\"Boats\" />");
        html.ShouldContain("<meta name=\"twitter:card\" content=\"summary_large_image\" />");
    }

    [Theory]
    [InlineData("//cdn.example.com/a.jpg", "https://cdn.example.com/a.jpg")]
    [InlineData("/media/1/a.jpg", "https://cms.example.com/media/1/a.jpg")]
    public async Task WritesTheOriginalAsAnAbsoluteUrl(string url, string expected)
    {
        var html = await Render(new() { ["Image"] = new ImageAsset { Urls = new MediaUrls(url, null, null) } });

        html.ShouldContain($"<meta property=\"og:image\" content=\"{expected}\" />");
        html.ShouldNotContain("og:image:width");
    }

    [Fact]
    public async Task DrawsNoImageOfAUrlThatIsNotHttp()
    {
        var html = await Render(new() { ["Image"] = new ImageAsset { Urls = new MediaUrls("javascript:alert(1)", null, null) } });

        html.ShouldNotContain("og:image");
        html.ShouldContain("content=\"summary\"");
    }

    [Fact]
    public async Task EncodesWhatThePageGives()
    {
        var html = await Render(new() { ["Title"] = "</title><script>", ["Description"] = "\"><script>", ["OpenGraphType"] = "\"><script>" });

        html.ShouldNotContain("<script>");
    }

    [Fact]
    public async Task WritesTheSameAlternatesAsTheSitemapForTheSameRows()
    {
        var author = new { id = Guid.NewGuid(), type = "author" };
        object[] rows =
        [
            new { id = Id, seo = new { slug = "boats" }, author },
            new { id = Id, seo = new { slug = "été" }, author },
            new { id = Id, seo = new { slug = "boats" }, author, fallbacks = new { seo = "en" } },
        ];
        string[] locales = ["en", "fr-CA", "de"];
        var options = Site(locales: locales);
        options.Routes.Map("doc", ["seo.slug", "author"], entry => $"/{entry.Locale}/{entry["author"]}/{entry["seo.slug"]}").Sitemap = true;
        var cms = new SitemapTests.Delivery();
        for (var index = 0; index < locales.Length; index++)
        {
            cms.List("doc", locales[index], [rows[index]]);
        }

        using var http = new HttpClient(cms) { BaseAddress = new Uri("http://cms.test") };
        var (urls, _) = await Sitemap.ReadAsync(new FluentCmsClient(http), options, new WarnedFailures(TimeProvider.System), NullLogger.Instance, TestContext.Current.CancellationToken);
        var entries = rows.Select((row, index) =>
        {
            var entry = JsonSerializer.SerializeToElement(row).Deserialize<Doc>(JsonSerializerOptions.Web)!;
            entry.Locale = locales[index];
            return entry;
        }).ToList();
        var html = await Render(new() { ["Entry"] = entries[0], ["Translations"] = entries.Skip(1).ToList() }, options: options);

        urls.Count.ShouldBe(2);
        foreach (var url in urls)
        {
            Alternates(html).ShouldBe(url.Alternates);
        }

        html.ShouldContain($"<link rel=\"canonical\" href=\"{urls[0].Location}\" />");
    }

    [Fact]
    public async Task WritesAMomentOfTheRouteAsTheSitemapDoes()
    {
        var options = Site();
        options.Routes.Map("unrouted", ["publishedAt"], entry => $"/{entry["publishedAt"]}");

        var html = await Render(new() { ["Entry"] = new Unrouted { Id = Id, Locale = "en", PublishedAt = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero) } }, options: options);

        html.ShouldContain($"<link rel=\"canonical\" href=\"{Origin}/2026-12-31T10:00:00Z\" />");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WritesNoIndexInPreview(bool active)
    {
        var html = await Render(new() { ["Entry"] = Article("en", "boats") }, preview: new Preview(active));

        html.Contains("<meta name=\"robots\" content=\"noindex\">", StringComparison.Ordinal).ShouldBe(active);
    }

    private static IEnumerable<(string, string)> Alternates(string html) =>
        Regex.Matches(html, "hreflang=\"([^\"]+)\" href=\"([^\"]+)\"").Select(match => (match.Groups[1].Value, match.Groups[2].Value));

    private static IEnumerable<string> OtherLocales(string html) =>
        Regex.Matches(html, "og:locale:alternate\" content=\"([^\"]+)\"").Select(match => match.Groups[1].Value);

    private static ArticleEntry Article(string locale, string slug) => new() { Id = Id, Locale = locale, Slug = slug };

    private static ImageAsset Image(int[] widths) => new()
    {
        Urls = new MediaUrls("/media/1/a.jpg", null, null) { Sources = [.. widths.Select(width => new MediaSource($"/media/1/a.jpg?w={width}", width))] },
        Width = 1920,
        Height = 1080,
        Alt = "Boats",
    };

    private static RenderingOptions Site(string? suffix = null, string[]? locales = null)
    {
        var options = new RenderingOptions { Origin = Origin, MediaUrl = "https://cms.example.com", TitleSuffix = suffix };
        foreach (var locale in locales ?? ["en", "fr-CA"])
        {
            options.Locales.Add(locale);
        }

        options.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");
        options.Routes.Map("page", ["seo.slug", "parent"], entry => $"/{entry["parent"]}/{entry["seo.slug"]}");

        options.Routes.Map("linked", ["author", "cover"], entry => $"/{entry["author"]}/{entry["cover"]}");
        options.Routes.Map("counted", ["slug"], entry => $"/{entry.Locale}/{entry["slug"]}");
        return options;
    }

    private static async Task<string> Render(
        Dictionary<string, object?> parameters, string? suffix = null, string[]? locales = null, RenderingOptions? options = null, IPreviewContext? preview = null, Capture? log = null, WarnedFailures? warned = null)
    {
        options ??= Site(suffix, locales);
        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            if (log is not null)
            {
                logging.SetMinimumLevel(LogLevel.Debug).AddProvider(log);
            }
        });
        services.AddSingleton(warned ?? new WarnedFailures(TimeProvider.System));
        services.AddSingleton<IOptions<RenderingOptions>>(Microsoft.Extensions.Options.Options.Create(options));
        services.AddSingleton<IJSRuntime, NoScript>();
        if (preview is not null)
        {
            services.AddSingleton(preview);
        }

        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Head"] = parameters }))).ToHtmlString());
    }

    private sealed class Capture : ILoggerProvider, ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public List<Exception> Exceptions { get; } = [];

        public ILogger CreateLogger(string categoryName) => categoryName == typeof(CmsHead).FullName ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
            if (exception is not null)
            {
                Exceptions.Add(exception);
            }
        }

        public void Dispose()
        {
        }
    }

    // The head of a page as the app's root writes it.
    private sealed class Host : ComponentBase
    {
        [Parameter]
        public Dictionary<string, object?> Head { get; set; } = [];

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<HeadOutlet>(0);
            builder.CloseComponent();
            builder.OpenComponent<CmsHead>(1);
            builder.AddMultipleAttributes(2, Head!);
            builder.CloseComponent();
        }
    }

    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => throw new NotSupportedException();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new NotSupportedException();
    }

    [ContentType("article")]
    private sealed class ArticleEntry : Entry
    {
        [JsonPropertyName("slug")]
        public string Slug { get; set; } = "";

        [JsonPropertyName("fallbacks")]
        public ArticleFallbacks? Fallbacks { get; set; }
    }

    private sealed class ArticleFallbacks
    {
        [JsonPropertyName("slug")]
        public string? Slug { get; set; }
    }

    [ContentType("page")]
    private sealed class Page : Entry
    {
        public PageSeo? Seo { get; set; }

        public Reference? Parent { get; set; }
    }

    private sealed record PageSeo(string Slug);

    private sealed record Reference(Guid Id);

    [ContentType("linked")]
    private sealed class Linked : Entry
    {
        public Relation<ArticleEntry>? Author { get; set; }

        public MediaReference? Cover { get; set; }
    }

    [ContentType("counted")]
    private sealed class Counted : Entry
    {
        [JsonIgnore]
        public int Reads { get; private set; }

        public string Slug
        {
            get
            {
                Reads++;
                return "boats";
            }
        }
    }

    [ContentType("doc")]
    private sealed class Doc : Entry
    {
        public PageSeo? Seo { get; set; }

        public Relation<ArticleEntry>? Author { get; set; }

        public Dictionary<string, string>? Fallbacks { get; set; }
    }

    private sealed class Preview(bool active) : IPreviewContext
    {
        public bool IsActive => active;

        public PreviewEntry? Entry => null;

        public Task<T?> ReadDraftAsync<T>(ContentQuery? query = null, CancellationToken cancellationToken = default)
            where T : Entry => throw new NotSupportedException();
    }

    [ContentType("unrouted")]
    private sealed class Unrouted : Entry;
}
