using System.Globalization;
using FluentCMS.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class ContentRoutesTests
{
    private static readonly Guid Id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Fact]
    public void BuildsThePathOfAnEntryFromItsRoute()
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");

        routes.Find("article")!.PathOf(Entry("article", "fr", ("slug", "bonjour"))).ShouldBe("/fr/articles/bonjour");
    }

    [Fact]
    public void FindsNoRouteForATypeWithout()
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => "/");

        routes.Find("page").ShouldBeNull();
        routes.All.ShouldHaveSingleItem().Type.ShouldBe("article");
    }

    [Fact]
    public void ListsEachFieldOnce()
    {
        var route = new RenderingOptions().Routes.Map("article", ["slug", "category", "slug"], entry => "/");

        route.Fields.ShouldBe(["slug", "category"]);
    }

    [Fact]
    public void RefusesASecondRouteForAType()
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => "/");

        Should.Throw<ArgumentException>(() => routes.Map("article", ["id"], entry => "/"))
            .Message.ShouldStartWith("The type 'article' has a route already.");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void RefusesAnEmptyType(string type) =>
        Should.Throw<ArgumentException>(() => new RenderingOptions().Routes.Map(type, [], entry => "/"));

    [Fact]
    public void RefusesAnEmptyField() =>
        Should.Throw<ArgumentException>(() => new RenderingOptions().Routes.Map("article", ["slug", " "], entry => "/"))
            .Message.ShouldStartWith("A field of the route of 'article' is empty.");

    [Theory]
    [InlineData("")]
    [InlineData("articles/hello")]
    [InlineData("//evil.example.com/hello")]
    [InlineData("/\\evil.example.com")]
    [InlineData("https://evil.example.com/hello")]
    [InlineData("/\t/evil.example.com")]
    [InlineData("/\r/evil.example.com")]
    [InlineData("/\n/evil.example.com")]
    [InlineData(" /articles/hello")]
    [InlineData("/articles/hello world")]
    public void RefusesAPathThatIsNotLocal(string path)
    {
        var route = new RenderingOptions().Routes.Map("article", [], entry => path);

        Should.Throw<InvalidOperationException>(() => route.PathOf(Entry("article", "en")))
            .Message.ShouldContain("a path starts with a single '/'");
    }

    [Fact]
    public void RefusesAFieldTheRouteDoesNotList()
    {
        var route = new RenderingOptions().Routes.Map("article", ["slug"], entry => $"/{entry["title"]}");

        Should.Throw<KeyNotFoundException>(() => route.PathOf(Entry("article", "en", ("slug", "hello"))))
            .Message.ShouldBe("The route of 'article' reads the field 'title', which it does not list.");
    }

    [Theory]
    [InlineData("en", "/en/articles/boats")]
    [InlineData("EN", "/en/articles/boats")]
    [InlineData("fr", null)]
    public void GivesThePathOfAnEntryInTheLocaleItWasReadIn(string locale, string? expected) =>
        Articles().PathOf(new ArticleEntry { Id = Id, Locale = "en", Slug = "boats" }, locale).ShouldBe(expected);

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void AnEntryThatIsNotLocalizedHasAPathInEveryLocale(string? locale)
    {
        var article = new ArticleEntry { Id = Id, Locale = locale, Slug = "boats" };

        Articles().PathOf(article, "en").ShouldBe("/en/articles/boats");
        Articles().PathOf(article, "fr").ShouldBe("/fr/articles/boats");
    }

    [Fact]
    public void AnEntryWithoutTheValuesOfItsRouteHasNoPath()
    {
        Articles().PathOf(new ArticleEntry { Id = Id, Locale = "fr" }, "fr").ShouldBeNull();
        Articles().PathOf(new ArticleEntry { Id = Id, Locale = "fr", Slug = "" }, "fr").ShouldBeNull();
        Articles().PathOf(new ArticleEntry { Id = Id, Locale = "fr", Slug = "boats", Fallbacks = new() { ["slug"] = "en" } }, "fr").ShouldBeNull();
        Articles().PathOf(new ArticleEntry { Id = Id, Locale = "fr", Slug = "bateaux", Fallbacks = new() { ["title"] = "en" } }, "fr").ShouldBe("/fr/articles/bateaux");
    }

    [Fact]
    public void AnEntryOfATypeWithoutARouteHasNoPath() =>
        new RenderingOptions().Routes.PathOf(new ArticleEntry { Id = Id, Locale = "en", Slug = "boats" }, "en").ShouldBeNull();

    [Fact]
    public void RefusesWhatIsAMistakeOfTheApp()
    {
        var article = new ArticleEntry { Id = Id, Locale = "en", Slug = "boats" };

        Should.Throw<ArgumentException>(() => Articles().PathOf(article, "en_US")).Message.ShouldStartWith("'en_US' is not a well-formed BCP 47 language tag.");
        Should.Throw<InvalidOperationException>(() => Articles().PathOf(new Entry { Id = Id }, "en")).Message.ShouldStartWith("Entry has no [ContentType] attribute");
    }

    // A bad value of one entry, so that a list page still shows the others.
    [Theory]
    [InlineData("two words")]
    [InlineData("tab\there")]
    [InlineData("line\nbreak")]
    public void AnEntryWhoseValueGivesNoPathOfTheSiteHasNone(string slug) =>
        Articles().PathOf(new ArticleEntry { Id = Id, Locale = "en", Slug = slug }, "en").ShouldBeNull();

    // A route that forgets the '/' gives a path to no entry at all, which looks the same as a bad value of each.
    [Fact]
    public void ARouteThatGivesNoPathOfTheSiteGivesNoEntryOne()
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => $"articles/{entry["slug"]}");

        routes.PathOf(new ArticleEntry { Id = Id, Locale = "en", Slug = "boats" }, "en").ShouldBeNull();
    }

    [Fact]
    public void AnEntryWhoseRouteThrowsHasNoPathUnlessItWasCancelled()
    {
        var article = new ArticleEntry { Id = Id, Locale = "en", Slug = "boats" };
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => entry["title"]!);
        var cancelled = new RenderingOptions().Routes;
        cancelled.Map("article", ["slug"], entry => throw new OperationCanceledException());

        routes.PathOf(article, "en").ShouldBeNull();
        Should.Throw<OperationCanceledException>(() => cancelled.PathOf(article, "en"));
    }

    // A list page that loses its links says why, and asking again for the same entry does not repeat it for an hour.
    [Fact]
    public void LogsWhyAnEntryHasNoPathOnceAnHour()
    {
        var clock = new Clock();
        using var log = new Capture();
        using var app = App(log, clock, routes => routes.Map("article", ["slug"], entry => $"/{entry["slgu"]}"));
        var routes = app.GetRequiredService<IOptions<RenderingOptions>>().Value.Routes;
        var article = new ArticleEntry { Id = Id, Locale = "en", Slug = "boats" };

        routes.PathOf(article, "en").ShouldBeNull();
        routes.PathOf(article, "en").ShouldBeNull();
        clock.Now += WarnedFailures.Window;
        routes.PathOf(article, "en").ShouldBeNull();

        log.Lines.Select(line => line.Level).ShouldBe([LogLevel.Warning, LogLevel.Debug, LogLevel.Warning]);
        log.Lines.ShouldAllBe(line => line.Exception == null
            && line.Message.StartsWith($"The route of 'article' reads the field 'slgu', which it does not list, for the entry {Id}, so PathOf gives no path for it"));
    }

    [Fact]
    public void WarnsOfAnotherKindOfFaultOfTheSameEntryInTheSameHour()
    {
        using var log = new Capture();
        using var app = App(log, new Clock(), routes => routes.Map("article", ["slug"], entry => $"/{int.Parse(entry["slug"]!, CultureInfo.InvariantCulture)}"));
        var routes = app.GetRequiredService<IOptions<RenderingOptions>>().Value.Routes;

        foreach (var slug in new[] { "x", "y", "99999999999", "99999999998" })
        {
            routes.PathOf(new ArticleEntry { Id = Id, Locale = "en", Slug = slug }, "en").ShouldBeNull();
        }

        log.Lines.Select(line => line.Level).ShouldBe([LogLevel.Warning, LogLevel.Debug, LogLevel.Warning, LogLevel.Debug]);
        log.Lines[2].Message.ShouldContain("threw OverflowException");
    }

    [Fact]
    public void LogsTheStackTraceOfARouteThatThrowsWithoutItsMessage()
    {
        using var log = new Capture();
        using var app = App(log, new Clock(), routes => routes.Map("article", ["slug"], RouteFailure.PathOf));

        app.GetRequiredService<IOptions<RenderingOptions>>().Value.Routes.PathOf(new ArticleEntry { Id = Id, Locale = "en", Slug = RouteFailure.Marker }, "en").ShouldBeNull();

        var (level, message, exception) = log.Lines.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Warning);
        RouteFailure.ShouldBeLogged(message, exception.ShouldNotBeNull());
    }

    // No page of the locale is no mistake.
    [Fact]
    public void LogsNothingForAnEntryThatIsNoPageOfTheLocale()
    {
        using var log = new Capture();
        using var app = App(log, new Clock(), routes => routes.Map("article", ["slug"], entry => $"/{entry["slug"]}"));
        var routes = app.GetRequiredService<IOptions<RenderingOptions>>().Value.Routes;

        routes.PathOf(new ArticleEntry { Id = Id, Locale = "en", Slug = "" }, "en").ShouldBeNull();
        routes.PathOf(new ArticleEntry { Id = Id, Locale = "fr", Slug = "bateaux" }, "en").ShouldBeNull();

        log.Lines.ShouldBeEmpty();
    }

    [Fact]
    public void AnEntryWhoseRouteLeavesTheSiteHasNoPath()
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => $"/{entry["slug"]}");

        routes.PathOf(new ArticleEntry { Id = Id, Locale = "en", Slug = "/elsewhere.example.com" }, "en").ShouldBeNull();
        routes.PathOf(new ArticleEntry { Id = Id, Locale = "en", Slug = "here" }, "en").ShouldBe("/here");
    }

    [Theory]
    [InlineData("2026-12-31T10:00:00+00:00", "/2026-12-31T10:00:00Z")]
    [InlineData("2026-12-31T10:00:00.2500000+02:00", "/2026-12-31T08:00:00.25Z")]
    [InlineData("2026-12-31T10:00:00.1234567+00:00", "/2026-12-31T10:00:00.1234567Z")]
    public void AMomentIsWrittenAsTheHostWritesIt(string moment, string expected)
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["publishedAt"], entry => $"/{entry["publishedAt"]}");

        routes.PathOf(new ArticleEntry { Id = Id, Locale = "en", PublishedAt = DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture) }, "en").ShouldBe(expected);
    }

    private static ServiceProvider App(Capture log, Clock clock, Action<ContentRoutes> map)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug).AddProvider(log));
        services.AddSingleton<TimeProvider>(clock);
        services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = "https://www.example.com";
            rendering.Locales.Add("en");
            map(rendering.Routes);
        });
        return services.BuildServiceProvider();
    }

    private static ContentRoutes Articles()
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");
        return routes;
    }

    [ContentType("article")]
    private sealed class ArticleEntry : Entry
    {
        public string? Slug { get; set; }

        public Dictionary<string, string>? Fallbacks { get; set; }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Capture : ILoggerProvider, ILogger
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => categoryName == typeof(ContentRoutes).FullName ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add((logLevel, formatter(state, exception), exception));

        public void Dispose()
        {
        }
    }

    private static RouteEntry Entry(string type, string locale, params (string Name, string? Value)[] fields) =>
        new(type, Id, locale, fields.ToDictionary(field => field.Name, field => field.Value));
}
