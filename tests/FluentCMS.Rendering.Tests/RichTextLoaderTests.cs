using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class RichTextLoaderTests
{
    private static readonly Guid First = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Image = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void FindsTheEntryLinksByTypeAndTheMediaOfSeveralValues()
    {
        var references = RichTextReferences.Find(
            Json($$$"""
                {"type":"doc","content":[{"type":"paragraph","content":[
                  {"type":"text","marks":[{"type":"bold"},{"type":"entryLink","attrs":{"entryType":"article","entryId":"{{{First.ToString().ToUpperInvariant()}}}"}}],"text":"a"},
                  {"type":"text","marks":[{"type":"entryLink","attrs":{"entryType":"article","entryId":"{{{First}}}"}}],"text":"again"},
                  {"type":"text","marks":[{"type":"entryLink","attrs":{"entryType":"page","entryId":"{{{Second:N}}}"}}],"text":"not an id"},
                  {"type":"text","marks":[{"type":"entryLink","attrs":{"entryId":"{{{Second}}}"}}],"text":"no type"},
                  {"type":"media","attrs":{"mediaId":"{{{Image}}}"}}
                ]}]}
                """),
            Json($$$"""{"type":"doc","content":[{"type":"callout","content":[{"type":"text","marks":[{"type":"entryLink","attrs":{"entryType":"page","entryId":"{{{Second}}}"}}],"text":"p"}]}]}"""),
            Json("null"),
            default);

        references.Entries.Keys.ShouldBe(["article", "page"], ignoreOrder: true);
        references.Entries["article"].ShouldBe([First]);
        references.Entries["page"].ShouldBe([Second]);
        references.Media.ShouldBe([Image]);
    }

    [Theory]
    [InlineData(126, true)]
    [InlineData(127, false)]
    public void FindsNothingPastTheDepthThatCmsRichTextRenders(int depth, bool found)
    {
        var references = RichTextReferences.Find(CmsRichTextTests.Nested(depth, $$$"""{"type":"text","marks":[{"type":"entryLink","attrs":{"entryType":"article","entryId":"{{{First}}}"}}],"text":"deep"}"""));

        references.Entries.ContainsKey("article").ShouldBe(found);
    }

    [Fact]
    public void FindsNothingInADocumentTooDeepToWalk()
    {
        RichTextReferences.Find(CmsRichTextTests.Nested(5_000, """{"type":"text","text":"deep"}""")).Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReadsOneListPerTypeInBatchesWithTheFieldsOfItsRoute()
    {
        var articles = Enumerable.Range(0, 150).Select(index => new Guid(index, 0, 0, new byte[8])).ToList();
        var server = new Server(request => Page(Ids(request).Select(id => Row(id, ("slug", $"s{articles.IndexOf(id)}")))));

        var resolved = await LoadAsync(server, References(("article", articles), ("page", [Second]), ("author", [First])));

        var reads = server.Requests.Select(request => request.RequestUri!).ToList();
        reads.Count.ShouldBe(3);
        reads.Select(uri => uri.AbsolutePath).ShouldBe(["/api/delivery/v1/article", "/api/delivery/v1/article", "/api/delivery/v1/page"], ignoreOrder: true);
        var articleReads = reads.Where(uri => uri.AbsolutePath.EndsWith("/article", StringComparison.Ordinal)).Select(uri => Uri.UnescapeDataString(uri.Query)).ToList();
        articleReads.ShouldAllBe(query => query.Contains("fields=slug") && query.Contains("locale=en"));
        articleReads.Select(query => query.Contains("pageSize=99")).ShouldBe([true, false], ignoreOrder: true);
        articleReads.Select(query => query.Contains("pageSize=51")).ShouldBe([false, true], ignoreOrder: true);
        server.Requests.Sum(request => Ids(request).Count).ShouldBe(151);

        resolved.PathOf("article", articles[0]).ShouldBe("/en/articles/s0");
        resolved.PathOf("article", articles[149]).ShouldBe("/en/articles/s149");
        resolved.PathOf("page", Second).ShouldBeNull();
        resolved.PathOf("author", First).ShouldBeNull();
    }

    // "a b" gives a path with a space, which the route's rule refuses.
    [Fact]
    public async Task LeavesOutAnEntryThatIsNoPageOfTheLocale()
    {
        Guid empty = Guid.NewGuid(), fallback = Guid.NewGuid(), unasked = Guid.NewGuid();
        var server = new Server(_ => Page(
        [
            Row(First, ("slug", "a b")),
            Row(Second, ("slug", "fine")),
            Row(empty, ("slug", "")),
            Row(fallback, ("slug", "english"), ("fallbacks", new JsonObject { ["slug"] = "en" })),
            Row(unasked, ("slug", "x")),
        ]));

        var resolved = await LoadAsync(server, References(("article", [First, Second, empty, fallback])));

        resolved.PathOf("article", Second).ShouldBe("/en/articles/fine");
        resolved.PathOf("article", First).ShouldBeNull();
        resolved.PathOf("article", empty).ShouldBeNull();
        resolved.PathOf("article", fallback).ShouldBeNull();
        resolved.PathOf("article", unasked).ShouldBeNull();
    }

    [Fact]
    public async Task ReadsTheFieldsOfARouteByTheirPathAndTheLocaleOfThePage()
    {
        var server = new Server(_ => Page([Row(Second, ("seo", new JsonObject { ["slug"] = "about" }))]));

        var resolved = await LoadAsync(server, References(("page", [Second])), "FR");

        Uri.UnescapeDataString(server.Requests.Single().RequestUri!.Query).ShouldContain("fields=seo.slug");
        Uri.UnescapeDataString(server.Requests.Single().RequestUri!.Query).ShouldContain("locale=fr");
        resolved.PathOf("page", Second).ShouldBe("/fr/about");
        await Should.ThrowAsync<ArgumentException>(() => LoadAsync(server, References(("page", [Second])), "not a locale"));
    }

    [Fact]
    public async Task FollowsTheCursorOfABatch()
    {
        var server = new Server(request => request.RequestUri!.Query.Contains("cursor=next", StringComparison.Ordinal)
            ? Page([Row(Second, ("slug", "two"))])
            : Page([Row(First, ("slug", "one"))], "next"));

        var resolved = await LoadAsync(server, References(("article", [First, Second])));

        server.Requests.Count.ShouldBe(2);
        resolved.PathOf("article", First).ShouldBe("/en/articles/one");
        resolved.PathOf("article", Second).ShouldBe("/en/articles/two");
    }

    [Fact]
    public async Task ReadsNoMorePagesOfABatchThanItHasIds()
    {
        var server = new Server(_ => Page([], "again"));

        await LoadAsync(server, References(("article", [First, Second])));

        server.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task ReadsTheRestOfABatchInTheHostsPageSizeWhenItAllowsFewer()
    {
        var server = new Server(request => request.RequestUri!.Query switch
        {
            var query when query.Contains("pageSize", StringComparison.Ordinal) => Problem(HttpStatusCode.BadRequest, """{"code":"FCMS2207","errors":[{"path":"pageSize","code":"FCMS2207","message":"At most 50."}]}"""),
            var query when query.Contains("cursor=next", StringComparison.Ordinal) => Page([Row(Second, ("slug", "two"))]),
            _ => Page([Row(First, ("slug", "one"))], "next"),
        });

        await using var provider = Provider(server);
        var resolved = await LoadAsync(provider, References(("article", [First, Second])));
        await LoadAsync(provider, References(("article", [First])));

        server.Requests.Select(request => request.RequestUri!.Query.Contains("pageSize", StringComparison.Ordinal)).ShouldBe([true, false, false, false]);
        resolved.PathOf("article", First).ShouldBe("/en/articles/one");
        resolved.PathOf("article", Second).ShouldBe("/en/articles/two");
    }

    [Fact]
    public async Task ShrinksTheBatchWhileTheHostRefusesItsFilter()
    {
        var articles = Enumerable.Range(0, 150).Select(index => new Guid(index, 0, 0, new byte[8])).ToList();
        var server = new Server(request => Ids(request) is { Count: > 40 }
            ? Problem(HttpStatusCode.BadRequest, """{"code":"FCMS2207","errors":[{"path":"filter","code":"FCMS2207","message":"Too many nodes."}]}""")
            : Page(Ids(request).Select(id => Row(id, ("slug", $"s{articles.IndexOf(id)}")))));

        var resolved = await LoadAsync(server, References(("article", articles)));

        articles.ShouldAllBe(id => resolved.PathOf("article", id) == $"/en/articles/s{articles.IndexOf(id)}");
        server.Requests.Select(request => Ids(request).Count).Take(3).ShouldBe([99, 49, 24]);
        server.Requests.Count.ShouldBe(2 + 7);
    }

    // Core refuses a filter, a sort or a page size on a singleton's list route with FCMS2201, as this fake does.
    [Fact]
    public async Task ReadsASingletonWholeAndRemembersItIsOne()
    {
        var server = new Server(request => request.RequestUri!.Query.Contains("filter[", StringComparison.Ordinal) || request.RequestUri!.Query.Contains("pageSize", StringComparison.Ordinal)
            ? Problem(HttpStatusCode.BadRequest, """{"code":"FCMS2201","errors":[{"path":"filter[id][in]","code":"FCMS2201","message":"'filter[id][in]' does not apply to a single entry."},{"path":"pageSize","code":"FCMS2201","message":"'pageSize' does not apply to a single entry."}]}""")
            : Json200(Row(First, ("slug", "home")).ToJsonString()));

        await using var provider = Provider(server);
        var resolved = await LoadAsync(provider, References(("article", [First, Second])));
        var again = await LoadAsync(provider, References(("article", [Second])));

        server.Requests.Select(request => Uri.UnescapeDataString(request.RequestUri!.Query)).ShouldBe([$"?filter[id][in]={First},{Second}&pageSize=2&fields=slug&locale=en", "?fields=slug&locale=en", "?fields=slug&locale=en"]);
        resolved.PathOf("article", First).ShouldBe("/en/articles/home");
        resolved.PathOf("article", Second).ShouldBeNull();
        again.PathOf("article", First).ShouldBeNull();
    }

    // The host writes a moment with a Z, and the client reads a system field of a singleton into a member. A host refuses the
    // filter on a singleton, and one that ignored it would answer the entry at once.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WritesAMomentInThePathOfASingletonAsTheHostDoes(bool refusesTheFilter)
    {
        var server = new Server(request => refusesTheFilter && request.RequestUri!.Query.Contains("filter[", StringComparison.Ordinal)
            ? Problem(HttpStatusCode.BadRequest, """{"code":"FCMS2201","errors":[{"path":"filter[id][in]","code":"FCMS2201","message":"'filter[id][in]' does not apply to a single entry."}]}""")
            : Json200(Row(First, ("publishedAt", "2026-12-31T10:00:00.25Z")).ToJsonString()));

        var resolved = await LoadAsync(server, References(("dated", [First])));

        server.Requests.Count.ShouldBe(refusesTheFilter ? 2 : 1);
        resolved.PathOf("dated", First).ShouldBe("/dated/2026-12-31T10:00:00.25Z");
    }

    [Fact]
    public async Task KeepsRenderingWhenATypeCannotBeRead()
    {
        var server = new Server(request => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/page", StringComparison.Ordinal) => Problem(HttpStatusCode.NotFound, """{"code":"FCMS3104"}"""),
            var path when path.EndsWith("/broken", StringComparison.Ordinal) => Json200("not json"),
            var path when path.EndsWith("/odd", StringComparison.Ordinal) => Json200("""{"items":[1,"x",null,[]],"nextCursor":7}"""),
            _ => Page([Row(First, ("slug", "one"))]),
        });

        var resolved = await LoadAsync(server, References(("article", [First]), ("page", [Second]), ("broken", [Second]), ("odd", [Second])));

        resolved.PathOf("article", First).ShouldBe("/en/articles/one");
        resolved.PathOf("page", Second).ShouldBeNull();
        resolved.PathOf("broken", Second).ShouldBeNull();
        resolved.PathOf("odd", Second).ShouldBeNull();
    }

    [Fact]
    public async Task WarnsOnceOfATypeThatCannotBeRead()
    {
        var server = new Server(_ => Problem(HttpStatusCode.NotFound, """{"code":"FCMS3104"}"""));
        var log = new Log();

        await using var provider = Provider(server, log);
        await LoadAsync(provider, References(("article", [First])));
        await LoadAsync(provider, References(("article", [First])));
        await LoadAsync(provider, References(("page", [First])));

        log.Entries.ShouldBe([(LogLevel.Warning, "article"), (LogLevel.Debug, "article"), (LogLevel.Warning, "page")]);
    }

    [Fact]
    public async Task ALinkToAnEntryWhoseRouteThrowsHasNoPath()
    {
        var server = new Server(_ => Page([Row(First, ("slug", "x")), Row(Second, ("slug", "1"))]));
        var log = new Log();

        await using var provider = Provider(server, log);
        var resolved = await LoadAsync(provider, References(("numbered", [First, Second])));

        resolved.PathOf("numbered", First).ShouldBeNull();
        resolved.PathOf("numbered", Second).ShouldBe("/1");
        log.Entries.ShouldBe([(LogLevel.Warning, "numbered")]);
    }

    [Fact]
    public async Task WarnsOfAnotherKindOfFaultOfTheSameEntryInTheSameHour()
    {
        var slug = "x";
        var server = new Server(_ => Page([Row(First, ("slug", slug))]));
        var log = new Log();

        await using var provider = Provider(server, log);
        await LoadAsync(provider, References(("numbered", [First])));
        slug = "99999999999";
        await LoadAsync(provider, References(("numbered", [First])));
        await LoadAsync(provider, References(("numbered", [First])));

        log.Entries.ShouldBe([(LogLevel.Warning, "numbered"), (LogLevel.Warning, "numbered"), (LogLevel.Debug, "numbered")]);
        log.Lines[1].Message.ShouldContain("threw OverflowException");
    }

    [Fact]
    public async Task LogsTheStackTraceOfARouteThatThrowsWithoutItsMessage()
    {
        var server = new Server(_ => Page([Row(First, ("slug", RouteFailure.Marker))]));
        var log = new Log();

        await using var provider = Provider(server, log);
        await LoadAsync(provider, References(("failing", [First])));

        log.Entries.ShouldBe([(LogLevel.Warning, "failing")]);
        var (message, exception) = log.Lines.ShouldHaveSingleItem();
        RouteFailure.ShouldBeLogged(message, exception.ShouldNotBeNull());
    }

    [Fact]
    public async Task NamesTheFieldThatARouteReadsAndDoesNotList()
    {
        var server = new Server(_ => Page([Row(First, ("slug", "one"))]));
        var log = new Log();

        await using var provider = Provider(server, log);
        await LoadAsync(provider, References(("mistyped", [First])));

        log.Entries.ShouldBe([(LogLevel.Warning, "mistyped")]);
        log.Lines[0].Message.ShouldStartWith($"The route of 'mistyped' reads the field 'slgu', which it does not list, for the entry {First},");
    }

    [Fact]
    public async Task LogsABadPathWithoutTheCharactersThatChangeALine()
    {
        var server = new Server(_ => Page([Row(First, ("slug", "a\r\nfail: b\u2028c\u001b\u202ed"))]));
        var log = new Log();

        await using var provider = Provider(server, log);
        await LoadAsync(provider, References(("article", [First])));

        log.Lines.ShouldHaveSingleItem().Message.ShouldContain("gave '/en/articles/a\uFFFD\uFFFDfail: b\uFFFDc\uFFFD\uFFFDd' for the entry");
    }

    [Fact]
    public async Task ReadsEachMediaNodeFromTheDeliveryMediaRoute()
    {
        Guid hidden = Guid.NewGuid(), document = Guid.NewGuid(), gone = Guid.NewGuid();
        var server = new Server(request =>
        {
            var id = Guid.Parse(request.RequestUri!.Segments[^1]);
            return id == gone
                ? Problem(HttpStatusCode.NotFound, """{"code":"FCMS6101"}""")
                : Json200(JsonSerializer.Serialize(new
                {
                    id,
                    fileName = "a.jpg",
                    mimeType = id == document ? "application/pdf" : "image/jpeg",
                    width = 1600,
                    height = 900,
                    alt = "Boats",
                    isPrivate = id == hidden,
                    urls = new { original = $"/media/{id}/a.jpg", sources = new[] { new { url = $"/media/{id}/a.jpg?w=320", width = 320 } } },
                }, JsonSerializerOptions.Web));
        });

        var resolved = await LoadAsync(server, RichTextReferences.Find(Json($$$"""
            {"type":"doc","content":[{"type":"media","attrs":{"mediaId":"{{{Image}}}"}},{"type":"media","attrs":{"mediaId":"{{{hidden}}}"}},
              {"type":"media","attrs":{"mediaId":"{{{document}}}"}},{"type":"media","attrs":{"mediaId":"{{{gone}}}"}}]}
            """)));

        server.Requests.Select(request => request.RequestUri!.AbsolutePath).ShouldBe(new[] { Image, hidden, document, gone }.Select(id => $"/api/delivery/v1/media/{id}"), ignoreOrder: true);
        var image = resolved.ImageOf(Image).ShouldNotBeNull();
        (image.Width, image.Height, image.Alt, image.Urls.Original).ShouldBe((1600, 900, "Boats", $"/media/{Image}/a.jpg"));
        image.Urls.Sources.Single().Width.ShouldBe(320);
        resolved.ImageOf(hidden).ShouldBeNull();
        resolved.ImageOf(document).ShouldBeNull();
        resolved.ImageOf(gone).ShouldBeNull();
    }

    [Fact]
    public async Task NeedsTheAppsClientOnlyForSomethingToRead()
    {
        var empty = await LoadAsync((Server?)null, RichTextReferences.Find(Json("""{"type":"doc","content":[]}""")));
        empty.PathOf("article", First).ShouldBeNull();

        (await Should.ThrowAsync<InvalidOperationException>(() => LoadAsync((Server?)null, References(("article", [First])))))
            .Message.ShouldContain("AddHttpClient<FluentCmsClient>");
    }

    [Fact]
    public async Task ALoadedLinkAndImageRenderInCmsRichText()
    {
        var value = Json($$$"""
            {"type":"doc","content":[
              {"type":"paragraph","content":[{"type":"text","marks":[{"type":"entryLink","attrs":{"entryType":"article","entryId":"{{{First}}}"}}],"text":"read"}]},
              {"type":"media","attrs":{"mediaId":"{{{Image}}}","alt":"Sea"}}
            ]}
            """);
        var server = new Server(request => request.RequestUri!.AbsolutePath.Contains("/media/", StringComparison.Ordinal)
            ? Json200($$$"""{"id":"{{{Image}}}","mimeType":"image/png","isPrivate":false,"urls":{"original":"/media/{{{Image}}}/a.png"}}""")
            : Page([Row(First, ("slug", "one"))]));

        var resolved = await LoadAsync(server, RichTextReferences.Find(value));
        var html = await CmsRichTextTests.RenderAsync(value, references: resolved);

        html.ShouldBe(
            $"<p><a href=\"/en/articles/one\" data-entry-type=\"article\" data-entry-id=\"{First}\">read</a></p>\n" +
            $"<figure><img src=\"https://cms.example.com/media/{Image}/a.png\" alt=\"Sea\" loading=\"lazy\" decoding=\"async\" data-media-id=\"{Image}\" /></figure>");
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static RichTextReferences References(params (string Type, List<Guid> Ids)[] links) =>
        RichTextReferences.Find(Json(new JsonObject
        {
            ["type"] = "doc",
            ["content"] = new JsonArray(new JsonObject
            {
                ["type"] = "paragraph",
                ["content"] = new JsonArray([.. links.SelectMany(link => link.Ids.Select(id => (JsonNode)new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = "x",
                    ["marks"] = new JsonArray(new JsonObject { ["type"] = "entryLink", ["attrs"] = new JsonObject { ["entryType"] = link.Type, ["entryId"] = id.ToString() } }),
                }))]),
            }),
        }.ToJsonString()));

    private static async Task<ResolvedReferences> LoadAsync(Server? server, RichTextReferences references, string? locale = null)
    {
        await using var provider = Provider(server);
        return await LoadAsync(provider, references, locale);
    }

    private static Task<ResolvedReferences> LoadAsync(ServiceProvider provider, RichTextReferences references, string? locale = null) =>
        provider.GetRequiredService<RichTextLoader>().LoadAsync(references, locale);

    private static ServiceProvider Provider(Server? server, Log? log = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging(logging =>
        {
            if (log is not null)
            {
                logging.SetMinimumLevel(LogLevel.Debug).AddProvider(log);
            }
        });
        services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = "https://www.example.com";
            rendering.Locales.Add("en");
            rendering.Locales.Add("fr");
            rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");
            rendering.Routes.Map("page", ["seo.slug"], entry => $"/{entry.Locale}/{entry["seo.slug"]}");
            rendering.Routes.Map("broken", ["slug"], entry => $"/broken/{entry["slug"]}");
            rendering.Routes.Map("odd", ["slug"], entry => $"/odd/{entry["slug"]}");
            rendering.Routes.Map("numbered", ["slug"], entry => $"/{int.Parse(entry["slug"]!, System.Globalization.CultureInfo.InvariantCulture)}");
            rendering.Routes.Map("failing", ["slug"], RouteFailure.PathOf);
            rendering.Routes.Map("mistyped", ["slug"], entry => $"/{entry["slgu"]}");
            rendering.Routes.Map("dated", ["publishedAt"], entry => $"/dated/{entry["publishedAt"]}");
        });

        if (server is not null)
        {
            services.AddSingleton(new FluentCmsClient(new HttpClient(server) { BaseAddress = new Uri("https://cms.test/") }));
        }

        return services.BuildServiceProvider();
    }

    private static List<Guid> Ids(HttpRequestMessage request)
    {
        var query = Uri.UnescapeDataString(request.RequestUri!.Query);
        var start = query.IndexOf("filter[id][in]=", StringComparison.Ordinal);
        if (start < 0)
        {
            return [];
        }

        var value = query[(start + "filter[id][in]=".Length)..].Split('&')[0];
        return [.. value.Split(',').Select(Guid.Parse)];
    }

    private static JsonObject Row(Guid id, params (string Name, JsonNode? Value)[] fields)
    {
        var row = new JsonObject { ["id"] = id.ToString(), ["locale"] = "en" };
        foreach (var (name, value) in fields)
        {
            row[name] = value;
        }

        return row;
    }

    private static HttpResponseMessage Page(IEnumerable<JsonObject> rows, string? next = null) =>
        Json200(new JsonObject { ["items"] = new JsonArray([.. rows]), ["nextCursor"] = next }.ToJsonString());

    private static HttpResponseMessage Json200(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/problem+json") };

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        private readonly Lock sync = new();

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (sync)
            {
                Requests.Add(request);
            }

            return Task.FromResult(answer(request));
        }
    }

    private sealed class Log : ILoggerProvider
    {
        public List<(LogLevel Level, string? Type)> Entries { get; } = [];

        public List<(string Message, Exception? Exception)> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(Log log, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (category == typeof(RichTextLoader).FullName && state is IReadOnlyList<KeyValuePair<string, object?>> values)
                {
                    lock (log.Entries)
                    {
                        log.Entries.Add((logLevel, values.FirstOrDefault(value => value.Key == "Type").Value as string));
                        log.Lines.Add((formatter(state, exception), exception));
                    }
                }
            }
        }
    }
}
