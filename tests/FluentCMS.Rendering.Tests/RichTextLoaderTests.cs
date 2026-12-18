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
    public async Task ReadsABatchInTheHostsPageSizeWhenItAllowsFewer()
    {
        var server = new Server(request => request.RequestUri!.Query.Contains("pageSize", StringComparison.Ordinal)
            ? Problem(HttpStatusCode.BadRequest, """{"code":"FCMS2207","errors":[{"path":"pageSize","code":"FCMS2207","message":"At most 50."}]}""")
            : Page([Row(First, ("slug", "one"))]));

        var resolved = await LoadAsync(server, References(("article", [First])));

        server.Requests.Count.ShouldBe(2);
        resolved.PathOf("article", First).ShouldBe("/en/articles/one");
    }

    [Fact]
    public async Task ReadsTheEntryOfASingleton()
    {
        var server = new Server(_ => Json200(Row(First, ("slug", "home")).ToJsonString()));

        (await LoadAsync(server, References(("article", [First])))).PathOf("article", First).ShouldBe("/en/articles/home");
    }

    [Fact]
    public async Task KeepsRenderingWhenATypeCannotBeRead()
    {
        var server = new Server(request => request.RequestUri!.AbsolutePath.EndsWith("/page", StringComparison.Ordinal)
            ? Problem(HttpStatusCode.NotFound, """{"code":"FCMS3104"}""")
            : Page([Row(First, ("slug", "one"))]));

        var resolved = await LoadAsync(server, References(("article", [First]), ("page", [Second])));

        resolved.PathOf("article", First).ShouldBe("/en/articles/one");
        resolved.PathOf("page", Second).ShouldBeNull();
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
        var empty = await LoadAsync(null, RichTextReferences.Find(Json("""{"type":"doc","content":[]}""")));
        empty.PathOf("article", First).ShouldBeNull();

        (await Should.ThrowAsync<InvalidOperationException>(() => LoadAsync(null, References(("article", [First])))))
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
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging();
        services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = "https://www.example.com";
            rendering.Locales.Add("en");
            rendering.Locales.Add("fr");
            rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");
            rendering.Routes.Map("page", ["seo.slug"], entry => $"/{entry.Locale}/{entry["seo.slug"]}");
        });

        if (server is not null)
        {
            services.AddSingleton(new FluentCmsClient(new HttpClient(server) { BaseAddress = new Uri("https://cms.test/") }));
        }

        await using var provider = services.BuildServiceProvider();
        return await provider.GetRequiredService<RichTextLoader>().LoadAsync(references, locale);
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
}
