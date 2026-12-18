using System.Text.Json;
using FluentCMS.Client;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class CmsImageTests
{
    private const string Cms = "https://cms.example.com";

    [Fact]
    public async Task WritesTheSourcesTheDimensionsAndTheAssetsAlt()
    {
        var html = await Render(new() { ["Image"] = Asset(320, 640, 1600) });

        html.ShouldBe(
            "<img src=\"https://cms.example.com/media/1/a%20b.jpg?w=640&amp;sig=s\" "
            + "srcset=\"https://cms.example.com/media/1/a%20b.jpg?w=320&amp;sig=s 320w, https://cms.example.com/media/1/a%20b.jpg?w=640&amp;sig=s 640w, https://cms.example.com/media/1/a%20b.jpg?w=1600&amp;sig=s 1600w\" "
            + "sizes=\"100vw\" width=\"1600\" height=\"900\" alt=\"Boats\" loading=\"lazy\" decoding=\"async\" />");
    }

    [Theory]
    [InlineData(new[] { 320, 1280, 1920 }, 1280)]
    [InlineData(new[] { 1600, 1920 }, 1600)]
    public async Task TakesTheLargestSourceUpTo1280ForSrc(int[] widths, int expected)
    {
        var html = await Render(new() { ["Image"] = Asset(widths) });

        html.ShouldStartWith($"<img src=\"{Cms}/media/1/a%20b.jpg?w={expected}&amp;sig=s\"");
    }

    [Theory]
    [InlineData(new[] { 1920, 640, 1280, 320 }, 1280)]
    [InlineData(new[] { 1920, 1600 }, 1600)]
    public async Task ChoosesSrcWhateverTheOrderOfTheSources(int[] widths, int expected)
    {
        var html = await Render(new() { ["Image"] = Asset(widths) });

        html.ShouldStartWith($"<img src=\"{Cms}/media/1/a%20b.jpg?w={expected}&amp;sig=s\"");
    }

    [Fact]
    public async Task TakesSourcesThatAreNullAsNone()
    {
        var built = new ImageAsset { Urls = new MediaUrls("/media/1/a.jpg", null, null) { Sources = null! } };
        var read = new ImageAsset { Urls = JsonSerializer.Deserialize<MediaUrls>("""{"original":"/media/1/a.jpg","sources":null}""", JsonSerializerOptions.Web)! };

        foreach (var image in new[] { built, read })
        {
            var html = await Render(new() { ["Image"] = image });

            html.ShouldBe($"<img src=\"{Cms}/media/1/a.jpg\" loading=\"lazy\" decoding=\"async\" />");
        }
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData(" JavaScript:alert(1)")]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("file:///etc/passwd")]
    public async Task DrawsNothingOfAUrlThatIsNotHttp(string url)
    {
        var bad = new ImageAsset { Urls = new MediaUrls(url, null, null) };
        var mixed = new ImageAsset
        {
            Urls = new MediaUrls("/media/1/a.jpg", new Dictionary<string, string> { ["hero"] = url }, null) { Sources = [new MediaSource(url, 320)] },
        };

        (await Render(new() { ["Image"] = bad })).ShouldBeEmpty();
        (await Render(new() { ["Image"] = mixed, ["Preset"] = "hero" })).ShouldBe($"<img src=\"{Cms}/media/1/a.jpg\" loading=\"lazy\" decoding=\"async\" />");
    }

    [Fact]
    public async Task FallsBackToTheOriginalWithNoSources()
    {
        var html = await Render(new() { ["Image"] = Asset(), ["Sizes"] = "50vw" });

        html.ShouldBe("<img src=\"https://cms.example.com/media/1/original/a%20b.jpg?sig=s\" width=\"1600\" height=\"900\" alt=\"Boats\" loading=\"lazy\" decoding=\"async\" />");
    }

    [Fact]
    public async Task WritesThePresetAloneWithoutTheAssetsDimensions()
    {
        var html = await Render(new() { ["Image"] = Asset(320, 640), ["Preset"] = "hero" });

        html.ShouldBe("<img src=\"https://cms.example.com/media/1/a%20b.jpg?preset=hero&amp;sig=s\" alt=\"Boats\" loading=\"lazy\" decoding=\"async\" />");
    }

    [Fact]
    public async Task DrawsTheImageAsWithNoPresetWhenItLacksThePreset()
    {
        var html = await Render(new() { ["Image"] = Asset(320), ["Preset"] = "card" });

        html.ShouldContain("srcset=");
        html.ShouldContain("width=\"1600\"");
    }

    [Fact]
    public async Task LetsThePageSetSizesAndItsOwnAttributes()
    {
        var html = await Render(new() { ["Image"] = Asset(320), ["Sizes"] = "50vw", ["loading"] = "eager", ["class"] = "cover" });

        html.ShouldContain("sizes=\"50vw\"");
        html.ShouldContain("loading=\"eager\"");
        html.ShouldNotContain("lazy");
        html.ShouldContain("class=\"cover\"");
    }

    [Theory]
    [InlineData("Harbour", "Boats", "alt=\"Harbour\"")]
    [InlineData("", "Boats", "alt=\"\"")]
    [InlineData(null, "Boats", "alt=\"Boats\"")]
    public async Task PrefersThePagesAlt(string? page, string? asset, string expected)
    {
        var html = await Render(new() { ["Image"] = Asset(asset), ["Alt"] = page });

        html.ShouldContain(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task LeavesAltOutWhenNeitherSaysOne(string? asset)
    {
        var html = await Render(new() { ["Image"] = Asset(asset) });

        html.ShouldNotContain("alt=");
    }

    [Fact]
    public async Task EncodesTheAttributes()
    {
        var html = await Render(new() { ["Image"] = Asset("\"><script>") });

        html.ShouldNotContain("<script>");
        html.ShouldContain("alt=\"&quot;&gt;&lt;script&gt;\"");
    }

    [Fact]
    public async Task DrawsNothingForNoImage()
    {
        (await Render(new() { ["Image"] = null })).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("https://cms.example.com/cms/", "/media/1/a.jpg", "https://cms.example.com/cms/media/1/a.jpg")]
    [InlineData("http://localhost:5000", "media/1/a.jpg", "http://localhost:5000/media/1/a.jpg")]
    [InlineData("https://cms.example.com", "https://cdn.example.com/a.jpg", "https://cdn.example.com/a.jpg")]
    [InlineData(null, "//cdn.example.com/a.jpg", "//cdn.example.com/a.jpg")]
    public async Task PutsARelativeUrlBelowTheMediaUrl(string? mediaUrl, string url, string expected)
    {
        var image = new ImageAsset { Urls = new MediaUrls(url, null, null) };

        var html = await Render(new() { ["Image"] = image }, mediaUrl);

        html.ShouldStartWith($"<img src=\"{expected}\"");
    }

    [Fact]
    public async Task RefusesARelativeUrlWithNoMediaUrl()
    {
        var failure = await Should.ThrowAsync<InvalidOperationException>(() => Render(new() { ["Image"] = Asset(320) }, mediaUrl: null));

        failure.Message.ShouldContain("FluentCms:Rendering:MediaUrl is not set");
        failure.Message.ShouldNotContain("sig=");
    }

    [Fact]
    public void AdaptsAPopulatedImageOfTheClient()
    {
        var urls = new MediaUrls("/media/1/original/a.jpg", null, null);
        var media = new MediaReference(Guid.NewGuid()) { MimeType = "image/jpeg", Width = 4, Height = 3, Alt = "Boats", Urls = urls };

        var image = ImageAsset.From(media).ShouldNotBeNull();

        image.Urls.ShouldBe(urls);
        (image.Width, image.Height, image.Alt).ShouldBe((4, 3, "Boats"));
    }

    [Fact]
    public void AdaptsNoImageFromWhatHasNone()
    {
        var urls = new MediaUrls("/media/1/original/a.pdf", null, null);

        ImageAsset.From(null).ShouldBeNull();
        ImageAsset.From(new MediaReference(Guid.NewGuid())).ShouldBeNull();
        ImageAsset.From(new MediaReference(Guid.NewGuid()) { MimeType = "application/pdf", Urls = urls }).ShouldBeNull();
    }

    private static ImageAsset Asset(params int[] widths) => Asset("Boats", widths);

    private static ImageAsset Asset(string? alt, params int[] widths) => new()
    {
        Urls = new MediaUrls(
            "/media/1/original/a%20b.jpg?sig=s",
            new Dictionary<string, string> { ["hero"] = "/media/1/a%20b.jpg?preset=hero&sig=s" },
            null)
        {
            Sources = [.. widths.Select(width => new MediaSource($"/media/1/a%20b.jpg?w={width}&sig=s", width))],
        },
        Width = 1600,
        Height = 900,
        Alt = alt,
    };

    private static async Task<string> Render(Dictionary<string, object?> parameters, string? mediaUrl = Cms)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOptions<RenderingOptions>>(Microsoft.Extensions.Options.Options.Create(new RenderingOptions { MediaUrl = mediaUrl }));

        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CmsImage>(ParameterView.FromDictionary(parameters))).ToHtmlString().Trim());
    }
}
