using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public partial class CmsRichTextTests
{
    private static readonly string Snapshots = Path.Combine(AppContext.BaseDirectory, "RichText");

    public static TheoryData<string> Documents() =>
        [.. Directory.GetFiles(Snapshots, "*.json").Select(file => Path.GetFileNameWithoutExtension(file)).Order(StringComparer.Ordinal)];

    // Core's documents and the HTML core writes for them, linked from FluentCMS.Core.Tests. Both renderers write the same
    // elements and attributes; what differs on purpose is taken out of core's: a media node, which core writes as a bare
    // <img> and the package draws with CmsImage once it is loaded, and the placeholder of an inline block, which the package
    // replaces with the block's component or nothing.
    [Theory]
    [MemberData(nameof(Documents))]
    public async Task WritesTheElementsCoreWritesForItsDocuments(string document)
    {
        var html = await RenderAsync(Snapshot(document));

        Canonical(html).ShouldBe(Canonical(Core($"{document}.html")));
    }

    // Core's resolved snapshot links an entry at /{type}/{id}, as a route of the app does here.
    [Theory]
    [MemberData(nameof(Documents))]
    public async Task WritesTheEntryLinksCoreWritesOnceResolved(string document)
    {
        var value = Snapshot(document);
        var paths = RichTextReferences.Find(value).Entries
            .SelectMany(pair => pair.Value.Select(id => (pair.Key, id)))
            .ToDictionary(link => link, link => $"/{link.Key}/{link.id}");

        var html = await RenderAsync(value, references: new ResolvedReferences(paths, new Dictionary<Guid, ImageAsset>()));

        Canonical(html).ShouldBe(Canonical(Core($"{document}.resolved.html")));
    }

    // A generated class types rich text as JsonElement?, null for an empty field.
    [Fact]
    public async Task ANullValueRendersNothingAndRefersToNothing()
    {
        var entry = Guid.NewGuid();
        JsonElement? body = Json($$$"""
            {"type":"doc","content":[{"type":"paragraph","content":[
              {"type":"text","marks":[{"type":"entryLink","attrs":{"entryType":"article","entryId":"{{{entry}}}"}}],"text":"link"}
            ]}]}
            """);
        JsonElement? summary = null;

        (await RenderAsync(summary)).ShouldBeEmpty();
        (await RenderAsync(body)).ShouldContain("link");
        RichTextReferences.Find(summary).Entries.ShouldBeEmpty();
        RichTextReferences.Find(body, summary).Entries["article"].ShouldBe([entry]);
        RichTextReferences.Find().Entries.ShouldBeEmpty();
        RichTextReferences.Find(new List<JsonElement> { body!.Value }).Entries["article"].ShouldBe([entry]);
    }

    [Fact]
    public async Task EncodesTextAndAttributes()
    {
        var html = await RenderAsync(Json("""
            {"type":"doc","content":[{"type":"paragraph","content":[
              {"type":"text","text":"<script>alert(\"x\")</script> & more"},
              {"type":"text","marks":[{"type":"link","attrs":{"href":"https://example.com/?a=1&b=\"2\"","title":"\" onmouseover=\"alert(1)"}}],"text":"link"}
            ]}]}
            """));

        html.ShouldNotContain("<script");
        html.ShouldStartWith("<p>&lt;script&gt;alert(&quot;x&quot;)&lt;/script&gt; &amp; more");
        html.ShouldContain("href=\"https://example.com/?a=1&amp;b=&quot;2&quot;\"");
        html.ShouldContain("title=\"&quot; onmouseover=&quot;alert(1)\"");
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JaVaScRiPt:alert(1)")]
    [InlineData("  javascript:alert(1)")]
    [InlineData("java\tscript:alert(1)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("javascript&#58;alert(1)")]
    [InlineData("javascript&#x3A;alert(1)")]
    [InlineData("javascript&colon;alert(1)")]
    [InlineData("&#106;avascript:alert(1)")]
    [InlineData("ftp://example.com/file")]
    public async Task KeepsTheTextOfALinkWithAnUnsafeUrl(string href)
    {
        (await RenderAsync(Linked(href))).ShouldBe("<p>text</p>");
    }

    [Theory]
    [InlineData("https://example.com/a")]
    [InlineData("HTTP://example.com")]
    [InlineData("mailto:a@example.com")]
    [InlineData("tel:+123")]
    [InlineData("/relative/path")]
    [InlineData("relative/path")]
    [InlineData("#anchor")]
    [InlineData("?query=1")]
    [InlineData("//cdn.example.com/x")]
    public async Task KeepsALinkWithASafeUrl(string href)
    {
        (await RenderAsync(Linked(href))).ShouldContain("<a href=");
    }

    [Fact]
    public async Task OnlyOpensALinkInANewTabSafely()
    {
        var html = await RenderAsync(Json("""
            {"type":"doc","content":[{"type":"paragraph","content":[
              {"type":"text","marks":[{"type":"link","attrs":{"href":"/a","target":"_blank","rel":"nofollow","class":"x","onclick":"alert(1)"}}],"text":"a"},
              {"type":"text","marks":[{"type":"link","attrs":{"href":"/b","target":"_top"}}],"text":"b"}
            ]}]}
            """));

        html.ShouldBe("<p><a href=\"/a\" target=\"_blank\" rel=\"noopener noreferrer\">a</a><a href=\"/b\">b</a></p>");
    }

    [Theory]
    [InlineData("c#", "<pre><code class=\"language-c#\">x</code></pre>")]
    [InlineData("x\" onload=\"alert(1)", "<pre><code>x</code></pre>")]
    [InlineData("a b", "<pre><code>x</code></pre>")]
    public async Task WritesTheLanguageOfACodeBlockOnlyAsAName(string language, string expected)
    {
        var html = await RenderAsync(Json($$"""
            {"type":"doc","content":[{"type":"codeBlock","attrs":{"language":{{JsonSerializer.Serialize(language)}}},"content":[{"type":"text","text":"x"}]}]}
            """));

        WebUtility.HtmlDecode(html).ShouldBe(WebUtility.HtmlDecode(expected));
        html.ShouldNotContain("onload=");
    }

    [Fact]
    public async Task RendersTheChildrenOfAnUnknownNodeAndIgnoresAnUnknownMark()
    {
        var html = await RenderAsync(Json("""
            {"type":"doc","content":[
              {"type":"callout","attrs":{"tone":"info"},"content":[{"type":"text","marks":[{"type":"highlight"},{"type":"bold"}],"text":"Hi"}]},
              {"type":"section","content":[{"type":"paragraph","content":[{"type":"text","text":"in"},{"type":"mention","content":[{"type":"text","text":" there"}]}]}]}
            ]}
            """));

        html.ShouldBe("<strong>Hi</strong>\n<p>in there</p>");
    }

    [Fact]
    public async Task RendersNothingForAnEmptyValue()
    {
        (await RenderAsync(default)).ShouldBe("");
        (await RenderAsync(Json("null"))).ShouldBe("");
        (await RenderAsync(Json("""{"type":"doc","content":[]}"""))).ShouldBe("");
    }

    [Fact]
    public async Task RendersTheComponentOfAnInlineBlockAndNothingForAnotherType()
    {
        var html = await RenderAsync(Json("""
            {"type":"doc","content":[
              {"type":"paragraph","content":[{"type":"text","text":"a "},{"type":"inlineBlock","attrs":{"blockType":"callout","id":"b1","data":{"text":"<b>inline</b>"}}}]},
              {"type":"inlineBlock","attrs":{"blockType":"callout","data":{"text":"block"}}},
              {"type":"inlineBlock","attrs":{"blockType":"unknown","data":{"text":"never"}}},
              {"type":"inlineBlock","attrs":{"blockType":"callout"}}
            ]}
            """), configure: rendering => rendering.RichText.Block<Callout>("callout"));

        html.ShouldBe(
            "<p>a <span data-id=\"b1\">&lt;b&gt;inline&lt;/b&gt;</span></p>\n" +
            "<div data-id=\"\">block</div>\n" +
            "\n" +
            "<div data-id=\"\"></div>");
    }

    [Fact]
    public async Task AComponentReplacesABuiltInNodeWithItsChildren()
    {
        var html = await RenderAsync(Json("""
            {"type":"doc","content":[{"type":"heading","attrs":{"level":2,"id":"intro"},"content":[{"type":"text","text":"Hi "},{"type":"text","marks":[{"type":"bold"}],"text":"there"}]}]}
            """), configure: rendering => rendering.RichText.Node<AnchoredHeading>("heading"));

        html.ShouldBe("<h2 id=\"intro\">Hi <strong>there</strong><a href=\"#intro\">#</a></h2>");
    }

    [Fact]
    public async Task WritesTheClassOfEachElement()
    {
        var html = await RenderAsync(Json("""
            {"type":"doc","content":[
              {"type":"heading","attrs":{"level":2},"content":[{"type":"text","marks":[{"type":"link","attrs":{"href":"/a"}}],"text":"T"}]},
              {"type":"codeBlock","attrs":{"language":"js"},"content":[{"type":"text","text":"x"}]},
              {"type":"paragraph","content":[{"type":"text","marks":[{"type":"code"}],"text":"c"}]}
            ]}
            """), configure: rendering =>
            {
                rendering.RichText.Classes["h2"] = "text-2xl \"bold\"";
                rendering.RichText.Classes["A"] = "link";
                rendering.RichText.Classes["pre"] = "code-block";
                rendering.RichText.Classes["code"] = "inline-code";
            });

        html.ShouldBe(
            "<h2 class=\"text-2xl &quot;bold&quot;\"><a href=\"/a\" class=\"link\">T</a></h2>\n" +
            "<pre class=\"code-block\"><code class=\"language-js\">x</code></pre>\n" +
            "<p><code class=\"inline-code\">c</code></p>");
    }

    [Fact]
    public async Task OptionsGivenToOneUseReplaceTheApps()
    {
        var own = new RichTextOptions();
        own.Classes["p"] = "lead";

        var html = await RenderAsync(Json("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"x"}]}]}"""), own, rendering => rendering.RichText.Classes["p"] = "app");

        html.ShouldBe("<p class=\"lead\">x</p>");
    }

    [Fact]
    public async Task BindsTheLinkSchemesAndClassesFromConfiguration()
    {
        Dictionary<string, string?> values = new()
        {
            ["FluentCms:Rendering:RichText:LinkSchemes:0"] = "sms",
            ["FluentCms:Rendering:RichText:Classes:p"] = "body",
        };

        var options = Options(values).RichText;
        options.LinkSchemes.ShouldBe(["sms"]);
        options.Classes["P"].ShouldBe("body");

        (await RenderAsync(Linked("sms:+123"), options)).ShouldBe("<p class=\"body\"><a href=\"sms:&#x2B;123\">text</a></p>");
        (await RenderAsync(Linked("https://example.com"), options)).ShouldBe("<p class=\"body\">text</p>");
    }

    [Theory]
    [InlineData("javascript", "can run script")]
    [InlineData("DATA", "can run script")]
    [InlineData("sms:", "not a URL scheme")]
    [InlineData("", "not a URL scheme")]
    public void RefusesALinkSchemeThatIsNotAllowed(string scheme, string error)
    {
        var failure = Should.Throw<OptionsValidationException>(() => Options(new() { ["FluentCms:Rendering:RichText:LinkSchemes:0"] = scheme }));

        failure.Message.ShouldContain("FluentCms:Rendering:RichText:LinkSchemes:0");
        failure.Message.ShouldContain(error);
    }

    [Fact]
    public async Task OptionsGivenToOneUseNeverAllowAForbiddenScheme()
    {
        var own = new RichTextOptions();
        own.LinkSchemes.Add("JavaScript");
        own.LinkSchemes.Add("data");
        own.LinkSchemes.Add("sms");

        (await RenderAsync(Linked("javascript:alert(1)"), own)).ShouldBe("<p>text</p>");
        (await RenderAsync(Linked("data:text/html,x"), own)).ShouldBe("<p>text</p>");
        (await RenderAsync(Linked("sms:1"), own)).ShouldBe("<p><a href=\"sms:1\">text</a></p>");
    }

    [Fact]
    public async Task AChangeToTheLinkSchemesAfterARenderIsHonoured()
    {
        var own = new RichTextOptions();
        own.LinkSchemes.Add("https");
        (await RenderAsync(Linked("sms:1"), own)).ShouldBe("<p>text</p>");

        own.LinkSchemes.Add("sms");

        (await RenderAsync(Linked("sms:1"), own)).ShouldBe("<p><a href=\"sms:1\">text</a></p>");
    }

    [Fact]
    public async Task GivesAnEntryLinkTheHrefOfItsPathAndCoresFormOfItsId()
    {
        var html = await RenderAsync(Json($$$"""
            {"type":"doc","content":[{"type":"paragraph","content":[
              {"type":"text","marks":[{"type":"entryLink","attrs":{"entryType":"article","entryId":"{{{First.ToString().ToUpperInvariant()}}}"}}],"text":"found"},
              {"type":"text","marks":[{"type":"entryLink","attrs":{"entryType":"article","entryId":"{{{Second}}}"}}],"text":"missing"},
              {"type":"text","marks":[{"type":"entryLink","attrs":{"entryType":"article","entryId":"not-an-id"}}],"text":"broken"}
            ]}]}
            """), references: Resolved(paths: new() { [("article", First)] = "/en/articles/a?b=\"c\"" }));

        html.ShouldBe(
            $"<p><a href=\"/en/articles/a?b=&quot;c&quot;\" data-entry-type=\"article\" data-entry-id=\"{First}\">found</a>" +
            $"<a data-entry-type=\"article\" data-entry-id=\"{Second}\">missing</a>" +
            "<a data-entry-type=\"article\">broken</a></p>");
    }

    [Fact]
    public async Task DrawsALoadedMediaNodeWithCmsImageAndNothingForOneNotLoaded()
    {
        var html = await RenderAsync(Json($$$"""
            {"type":"doc","content":[
              {"type":"media","attrs":{"mediaId":"{{{First}}}","alt":"Node alt","title":"T\""}},
              {"type":"paragraph","content":[{"type":"text","text":"a "},{"type":"media","attrs":{"mediaId":"{{{First}}}"}}]},
              {"type":"media","attrs":{"mediaId":"{{{Second}}}"}}
            ]}
            """), references: Resolved(images: new() { [First] = Asset() }), configure: rendering =>
            {
                rendering.RichText.Classes["figure"] = "figure";
                rendering.RichText.Classes["img"] = "image";
            });

        var image = "src=\"https://cms.example.com/media/1/a.jpg?w=640\" srcset=\"https://cms.example.com/media/1/a.jpg?w=320 320w, https://cms.example.com/media/1/a.jpg?w=640 640w\" sizes=\"100vw\" width=\"640\" height=\"480\"";
        html.ShouldBe(
            $"<figure class=\"figure\"><img {image} alt=\"Node alt\" loading=\"lazy\" decoding=\"async\" title=\"T&quot;\" data-media-id=\"{First}\" class=\"image\" /></figure>\n" +
            $"<p>a <img {image} alt=\"Asset alt\" loading=\"lazy\" decoding=\"async\" data-media-id=\"{First}\" class=\"image\" /></p>\n");
    }

    [Fact]
    public async Task AComponentReplacingAMediaNodeGetsItsImage()
    {
        var html = await RenderAsync(Json($$$"""
            {"type":"doc","content":[{"type":"media","attrs":{"mediaId":"{{{First}}}"}},{"type":"media","attrs":{"mediaId":"{{{Second}}}"}}]}
            """), references: Resolved(images: new() { [First] = Asset() }), configure: rendering => rendering.RichText.Node<Captioned>("media"));

        html.ShouldStartWith("<figure><img src=\"https://cms.example.com/media/1/a.jpg?w=640\"");
        html.ShouldContain($"data-media-id=\"{First}\" /><figcaption>Asset alt</figcaption></figure>");
        html.ShouldEndWith("<figure><figcaption></figcaption></figure>");
    }

    [Theory]
    [InlineData(126, true)]
    [InlineData(127, false)]
    public async Task RendersNothingPastCoresDepthLimit(int depth, bool rendered)
    {
        var html = await RenderAsync(Nested(depth, """{"type":"text","text":"deep"}"""));

        html.Contains("deep", StringComparison.Ordinal).ShouldBe(rendered);
    }

    [Fact]
    public async Task RendersADocumentTooDeepToWalkWithoutOverflowing()
    {
        var html = await RenderAsync(Nested(5_000, """{"type":"text","text":"deep"}"""), configure: rendering => rendering.RichText.Node<Passthrough>("blockquote"));

        html.ShouldNotContain("deep");
    }

    [Fact]
    public void RefusesAComponentThatCannotBeRegistered()
    {
        var options = new RichTextOptions().Block<Callout>("callout");

        Should.Throw<ArgumentException>(() => options.Block<Callout>("callout")).Message.ShouldContain("already");
        Should.Throw<ArgumentException>(() => options.Block<Callout>("not a type"));
        Should.Throw<ArgumentException>(() => options.Block<AnchoredHeading>("other")).Message.ShouldContain("[Parameter] Block");
        Should.Throw<ArgumentException>(() => options.Node<Callout>("heading")).Message.ShouldContain("[Parameter] Node");
        Should.Throw<ArgumentException>(() => options.Node<AnchoredHeading>("text"));
        Should.Throw<ArgumentException>(() => options.Node<AnchoredHeading>("doc"));
        Should.Throw<ArgumentException>(() => options.Node<AnchoredHeading>("inlineBlock"));
    }

    private static readonly Guid First = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // A paragraph holding the node, inside blockquotes nested to the depth; the paragraph is one deeper and the node two.
    internal static JsonElement Nested(int depth, string node)
    {
        var json = new StringBuilder();
        json.Append("""{"type":"doc","content":[""");
        for (var level = 0; level < depth; level++)
        {
            json.Append("""{"type":"blockquote","content":[""");
        }

        json.Append("""{"type":"paragraph","content":[""").Append(node).Append("]}");
        json.Insert(json.Length, "]}", depth);
        json.Append("]}");
        return JsonDocument.Parse(json.ToString(), new JsonDocumentOptions { MaxDepth = 4 * depth + 16 }).RootElement.Clone();
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static JsonElement Snapshot(string document) => Json(File.ReadAllText(Path.Combine(Snapshots, $"{document}.json")));

    private static string Core(string file)
    {
        var core = File.ReadAllText(Path.Combine(Snapshots, file));
        core = MediaElement().Replace(core, "");
        return BlockPlaceholder().Replace(core, "");
    }

    private static ImageAsset Asset() => new()
    {
        Urls = new FluentCMS.Client.MediaUrls("/media/1/a.jpg", null, null) { Sources = [new("/media/1/a.jpg?w=320", 320), new("/media/1/a.jpg?w=640", 640)] },
        Width = 640,
        Height = 480,
        Alt = "Asset alt",
    };

    private static ResolvedReferences Resolved(Dictionary<(string, Guid), string>? paths = null, Dictionary<Guid, ImageAsset>? images = null) =>
        new(paths ?? [], images ?? []);

    private static JsonElement Linked(string href) =>
        Json($$$"""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","marks":[{"type":"link","attrs":{"href":{{{JsonSerializer.Serialize(href)}}}}}],"text":"text"}]}]}""");

    internal static async Task<string> RenderAsync(JsonElement? value, RichTextOptions? options = null, Action<RenderingOptions>? configure = null, ResolvedReferences? references = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging();
        services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = "https://www.example.com";
            rendering.MediaUrl = "https://cms.example.com";
            rendering.Locales.Add("en");
            configure?.Invoke(rendering);
        });

        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(CmsRichText.Value)] = value, [nameof(CmsRichText.Options)] = options, [nameof(CmsRichText.References)] = references });

        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<CmsRichText>(parameters)).ToHtmlString());
    }

    private static RenderingOptions Options(Dictionary<string, string?> values)
    {
        values["FluentCms:Rendering:Origin"] = "https://www.example.com";
        values["FluentCms:Rendering:Locales:0"] = "en";
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        services.AddFluentCmsRendering();
        return services.BuildServiceProvider().GetRequiredService<IOptions<RenderingOptions>>().Value;
    }

    // The two writers encode differently (the render tree encodes more characters, as numeric references) and lay out
    // blank lines between blocks differently when a block renders nothing; the elements, attributes and text are compared.
    private static string Canonical(string html)
    {
        html = html.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        html = BlankBetweenTags().Replace(html, "><");
        html = SelfClosing().Replace(html, ">");
        return CharacterReference().Replace(html, match => WebUtility.HtmlDecode(match.Value) switch
        {
            "&" => "&amp;",
            "<" => "&lt;",
            ">" => "&gt;",
            var character => character,
        });
    }

    [GeneratedRegex("<figure><img [^>]*data-media-id=\"[^\"]*\"></figure>|<img [^>]*data-media-id=\"[^\"]*\">")]
    private static partial Regex MediaElement();

    [GeneratedRegex("<(span|div) data-fcms-block=\"[^\"]*\"[^>]*></\\1>")]
    private static partial Regex BlockPlaceholder();

    [GeneratedRegex(">\\n+<")]
    private static partial Regex BlankBetweenTags();

    [GeneratedRegex("\\s*/>")]
    private static partial Regex SelfClosing();

    [GeneratedRegex("&(#[xX][0-9a-fA-F]+|#[0-9]+|[A-Za-z]+);")]
    private static partial Regex CharacterReference();

    private sealed class Callout : ComponentBase
    {
        [Parameter]
        public RichTextBlock Block { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, Block.IsInline ? "span" : "div");
            builder.AddAttribute(1, "data-id", Block.Id ?? "");
            builder.AddContent(2, Block.Data.TryGetProperty("text", out var text) ? text.GetString() : null);
            builder.CloseElement();
        }
    }

    private sealed class Captioned : ComponentBase
    {
        [Parameter]
        public RichTextNode Node { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "figure");
            builder.AddContent(1, Node.Children);
            builder.OpenElement(2, "figcaption");
            builder.AddContent(3, Node.Image?.Alt);
            builder.CloseElement();
            builder.CloseElement();
        }
    }

    // Renders the children of each node it replaces, so the walk continues in the children's own render.
    private sealed class Passthrough : ComponentBase
    {
        [Parameter]
        public RichTextNode Node { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, Node.Children);
    }

    private sealed class AnchoredHeading : ComponentBase
    {
        [Parameter]
        public RichTextNode Node { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            var id = Node.Attributes.GetProperty("id").GetString();
            builder.OpenElement(0, $"h{Node.Attributes.GetProperty("level").GetInt32()}");
            builder.AddAttribute(1, "id", id);
            builder.AddContent(2, Node.Children);
            builder.OpenElement(3, "a");
            builder.AddAttribute(4, "href", $"#{id}");
            builder.AddContent(5, "#");
            builder.CloseElement();
            builder.CloseElement();
        }
    }
}
