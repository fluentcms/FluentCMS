using System.Text.Json.Serialization;
using FluentCMS.Client;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.IntegrationTests;

public sealed class HeadTests(RealHost host)
{
    // A read with Fields still has the entry's locale, which CmsHead matches the translations by (#4203).
    [Fact]
    public async Task EntriesReadWithFieldsGiveTheirAlternates()
    {
        await using var frontend = await host.StartFrontendAsync();
        var cms = frontend.Services.GetRequiredService<FluentCmsClient>();
        var english = await cms.GetAsync<ArticleSlug>("article", host.Boats, new ContentQuery { Locale = "en", Fields = ["slug"] }, RealHost.Token);
        var french = await cms.GetAsync<ArticleSlug>("article", host.Boats, new ContentQuery { Locale = "fr", Fields = ["slug"] }, RealHost.Token);

        english.Locale.ShouldBe("en");
        french.Locale.ShouldBe("fr");
        var html = await RenderAsync(frontend, new() { ["Entry"] = french, ["Translations"] = new Entry[] { english, french } });

        html.ShouldContain($"<link rel=\"canonical\" href=\"{RealHost.Origin}/fr/articles/bateaux\"");
        html.ShouldContain($"hreflang=\"en\" href=\"{RealHost.Origin}/en/articles/boats\"");
        html.ShouldContain($"hreflang=\"fr\" href=\"{RealHost.Origin}/fr/articles/bateaux\"");
        html.ShouldContain($"hreflang=\"x-default\" href=\"{RealHost.Origin}/en/articles/boats\"");
    }

    private static async Task<string> RenderAsync(Frontend frontend, Dictionary<string, object?> head)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(frontend.Services.GetRequiredService<IOptions<RenderingOptions>>());
        services.AddSingleton<IJSRuntime, NoScript>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Page>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Head"] = head }))).ToHtmlString());
    }

    [ContentType("article")]
    private sealed class ArticleSlug : Entry
    {
        [JsonPropertyName("slug")]
        public string? Slug { get; set; }
    }

    // The head of a page as the app's root writes it.
    private sealed class Page : ComponentBase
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
}
