using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCMS.Client;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.IntegrationTests;

public sealed class RichTextLoaderTests(RealHost host)
{
    // The references of the article's body: entry links of a collection, to articles in both locales, only in English and
    // with a French row that falls back for its slug, a routed singleton, and an image of the media library.
    [Fact]
    public async Task ResolvesTheLinksAndTheImageOfAStoredBody()
    {
        await using var frontend = await host.StartFrontendAsync();
        var references = await ReferencesAsync(frontend);

        var english = await LoadAsync(frontend, references, "en");

        english.PathOf("article", host.Boats).ShouldBe("/en/articles/boats");
        english.PathOf("article", host.Harbour).ShouldBe("/en/articles/harbour");
        english.PathOf("article", host.Quay).ShouldBe("/en/articles/quay");
        english.PathOf("about", host.AboutId).ShouldBe("/about-us");
        var image = english.ImageOf(host.Image).ShouldNotBeNull();
        image.Width.ShouldBe(1600);
        image.Height.ShouldBe(900);
        image.Alt.ShouldBe("The harbour");
        image.Urls.Sources.Select(source => source.Width).ShouldBe([320, 640, 960, 1280, 1600]);
        frontend.Logs.ShouldBeEmpty();
    }

    // With fields= the host still answers each row's id, which the loader matches the links by, and its fallbacks, which
    // keep a slug read from English out of the French page. A French list has no row of an entry only in English.
    [Fact]
    public async Task ReadsTheRouteFieldsOfALocaleAndLeavesOutARowOfItsFallback()
    {
        await using var frontend = await host.StartFrontendAsync();
        var references = await ReferencesAsync(frontend);

        var french = await LoadAsync(frontend, references, "fr");

        french.PathOf("article", host.Boats).ShouldBe("/fr/articles/bateaux");
        french.PathOf("article", host.Harbour).ShouldBeNull();
        french.PathOf("article", host.Quay).ShouldBeNull();
        french.PathOf("about", host.AboutId).ShouldBe("/about-us");
        frontend.Logs.ShouldBeEmpty();
    }

    // The route's fields are all the loader asks of a linked entry; the read must keep the id and the fallbacks.
    [Fact]
    public async Task TheHostAnswersTheIdAndTheFallbacksOfARowReadWithFields()
    {
        await using var frontend = await host.StartFrontendAsync();
        var cms = frontend.Services.GetRequiredService<FluentCmsClient>();

        var page = await cms.ListAsync<Row>("article", new ContentQuery { Fields = ["slug"], Locale = "fr", Filter = new FieldFilter("id", FilterOperator.In, new[] { host.Quay }) }, RealHost.Token);

        var row = page.Items.ShouldHaveSingleItem();
        row.Id.ShouldBe(host.Quay);
        row.Values.ShouldNotBeNull().Keys.ShouldContain("fallbacks");
        row.Values["fallbacks"].TryGetProperty("slug", out _).ShouldBeTrue();
    }

    private async Task<RichTextReferences> ReferencesAsync(Frontend frontend)
    {
        var cms = frontend.Services.GetRequiredService<FluentCmsClient>();
        var article = await cms.GetAsync<Row>("article", host.Harbour, new ContentQuery { Locale = "en" }, RealHost.Token);
        return RichTextReferences.Find(article.Values!["body"]);
    }

    private static async Task<ResolvedReferences> LoadAsync(Frontend frontend, RichTextReferences references, string locale)
    {
        await using var scope = frontend.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<RichTextLoader>().LoadAsync(references, locale, RealHost.Token);
    }

    private sealed class Row : Entry
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Values { get; set; }
    }
}
