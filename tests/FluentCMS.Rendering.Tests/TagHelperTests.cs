using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCMS.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

// The views of TagHelpers/ take the helpers in with @addTagHelper and are compiled by Razor, as an app's are.
public class TagHelperTests
{
    private const string Markup = "\"><script>alert('é&')</script>";

    private static readonly Guid Id = Guid.Parse("5b0f1d0a-2f0e-4c3e-9c55-0a3f1a6c2b11");

    [Fact]
    public async Task RichTextWritesWhatTheComponentWrites()
    {
        var value = JsonSerializer.SerializeToElement(new
        {
            type = "doc",
            content = new object[]
            {
                new { type = "paragraph", content = new object[] { new { type = "text", text = Markup } } },
                new { type = "paragraph", content = new object[] { new { type = "text", text = "Boats", marks = new[] { new { type = "entryLink", attrs = new { entryType = "article", entryId = Id } } } } } },
            },
        });
        var options = new RichTextOptions();
        options.Classes["p"] = "lead";
        var references = new ResolvedReferences(
            new Dictionary<(string Type, Guid Id), string> { [("article", Id)] = "/articles/boats" },
            new Dictionary<Guid, ImageAsset>());

        var (view, component) = await Render<CmsRichText>(
            "RichText",
            new RichTextModel(value, options, references),
            new() { ["Value"] = value, ["Options"] = options, ["References"] = references });

        view.ShouldBe(component);
        view.ShouldContain("<p class=\"lead\">");
        view.ShouldContain("href=\"/articles/boats\"");
        view.ShouldNotContain("<script>");
        view.ShouldNotContain("dropped");
    }

    [Fact]
    public async Task RichTextWithoutOptionsTakesTheAppsAndDrawsNothingOfNoValue()
    {
        var (view, component) = await Render<CmsRichText>("RichText", new RichTextModel(default, null, null), []);

        view.ShouldBe(component);
        view.ShouldBeEmpty();
    }

    [Fact]
    public async Task RichTextGivesAComponentOfTheAppWhatAViewGivesIt()
    {
        var value = JsonSerializer.SerializeToElement(new
        {
            type = "doc",
            content = new[] { new { type = "inlineBlock", attrs = new { blockType = "address", id = "1", data = new { } } } },
        });
        var options = new RichTextOptions().Block<Address>("address");

        var view = await RenderView("RichText", new RichTextModel(value, options, null));

        view.ShouldContain("https://www.example.com/");
    }

    [Theory]
    [InlineData(null, "Harbour", null)]
    [InlineData("50vw", "Harbour & \"quay\"", null)]
    [InlineData(null, "", "hero")]
    public async Task ImageWritesWhatTheComponentWrites(string? sizes, string? alt, string? preset)
    {
        var parameters = new Dictionary<string, object?> { ["Image"] = Image(), ["Alt"] = alt ?? "", ["Preset"] = preset };
        if (sizes is not null)
        {
            parameters["Sizes"] = sizes;
        }

        var (view, component) = await Render<CmsImage>("Image", new ImageModel(Image(), Sizes: sizes, Alt: alt, Preset: preset), parameters);

        view.ShouldBe(component);
        view.ShouldStartWith("<img ");
    }

    // Razor gives a string attribute an empty string where its expression is null.
    [Fact]
    public async Task ImageKeepsItsSizesAndTakesANullAltAsEmpty()
    {
        var view = await RenderView("Image", new ImageModel(Image()));

        view.ShouldContain("sizes=\"100vw\"");
        view.ShouldContain("alt=\"\"");
    }

    [Fact]
    public async Task ImageDrawsNothingForNoImage()
    {
        var view = await RenderView("Image", new ImageModel(null));

        view.ShouldBeEmpty();
    }

    [Fact]
    public async Task ImageWritesItsOtherAttributesOnTheImgEncodedOnce()
    {
        var (view, component) = await Render<CmsImage>(
            "ImageAttributes",
            new ImageModel(Image(), Class: "cover", Caption: Markup),
            new()
            {
                ["Image"] = Image(),
                ["class"] = "cover",
                ["title"] = "Boats & harbours",
                ["data-caption"] = Markup,
                ["data-none"] = "",
                ["loading"] = "eager",
                ["hidden"] = true,
            });

        view.ShouldBe(component);
        view.ShouldContain("title=\"Boats &amp; harbours\"");
        view.ShouldNotContain("<script>");
        view.ShouldNotContain("lazy");
    }

    [Fact]
    public async Task HeadWritesWhatTheComponentWritesForAnEntry()
    {
        var entry = new Article { Id = Id, Locale = "fr-CA", Slug = "bateaux" };
        Article[] translations = [new() { Id = Id, Locale = "en", Slug = "boats" }];
        var model = new HeadModel(Markup, Markup, Image(), entry, translations, OpenGraphType: "article");

        var (view, component) = await RenderHead(model, new()
        {
            ["Title"] = Markup,
            ["Description"] = Markup,
            ["Image"] = model.Image,
            ["Entry"] = entry,
            ["Translations"] = translations,
            ["OpenGraphType"] = "article",
        });

        view.ShouldBe(component);
        view.ShouldContain("<title>");
        view.ShouldContain("href=\"https://www.example.com/fr-CA/articles/bateaux\"");
        view.ShouldContain("hreflang=\"en\"");
        view.ShouldContain("content=\"article\"");
        view.ShouldNotContain("<script>");
    }

    [Fact]
    public async Task HeadWritesWhatTheComponentWritesForAPath()
    {
        var model = new HeadModel(Path: "/blog", Locale: "fr-ca", NoIndex: true);

        var (view, component) = await RenderHead(model, new() { ["Path"] = "/blog", ["Locale"] = "fr-ca", ["NoIndex"] = true });

        view.ShouldBe(component);
        view.ShouldContain("content=\"noindex\"");
        view.ShouldContain("content=\"website\"");
        view.ShouldContain("content=\"fr_CA\"");
    }

    [Fact]
    public async Task HeadStandsBesideTheAppsHeadOutletAndAnother()
    {
        var view = await RenderView("HeadTwice", model: null);

        view.ShouldContain("<title>First</title>");
        view.ShouldContain("<title>Second</title>");
    }

    // A request of a draft preview: CmsHead takes noindex from the request's IPreviewContext, which the view's page did not ask.
    [Fact]
    public async Task HeadOfAPreviewIsNotIndexed()
    {
        var model = new HeadModel(Title: "Boats", Path: "/boats");

        var preview = await RenderView("Head", model, PreviewCookie());
        var published = await RenderView("Head", model, cookie: null);

        preview.ShouldContain("content=\"noindex\"");
        published.ShouldNotContain("noindex");
    }

    [Fact]
    public async Task HeadWritesInTheHeadOfTheLayoutFromASection()
    {
        var view = await RenderView("HeadInLayout", model: null);

        var head = view[view.IndexOf("<head>", StringComparison.Ordinal)..view.IndexOf("</head>", StringComparison.Ordinal)];
        head.ShouldContain("<title>Boats</title>");
        head.ShouldContain("href=\"https://www.example.com/boats\"");
        var body = view[view.IndexOf("<body>", StringComparison.Ordinal)..];
        body.ShouldContain("<p>Harbour</p>");
        body.ShouldNotContain("<title>");
    }

    private static string PreviewCookie()
    {
        static string Part(object value) => System.Buffers.Text.Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(value));
        var token = $"{Part(new { alg = "RS256" })}.{Part(new { sub = "editor", exp = 4102444800 })}.c2lnbmF0dXJl";
        return Part(new { token, type = "article", id = Id.ToString("D"), locale = "en" });
    }

    private static ImageAsset Image() => new()
    {
        Urls = new MediaUrls("/media/1/a.jpg", new Dictionary<string, string> { ["hero"] = "/media/1/a.jpg?preset=hero&sig=s" }, null)
        {
            Sources = [new MediaSource("/media/1/a.jpg?w=320&sig=s", 320), new MediaSource("/media/1/a.jpg?w=1280&sig=s", 1280)],
        },
        Width = 1920,
        Height = 1080,
        Alt = "Boats",
    };

    private static async Task<(string View, string Component)> Render<TComponent>(string view, object model, Dictionary<string, object?> parameters)
        where TComponent : IComponent
    {
        await using var app = App();
        await using var scope = app.Services.CreateAsyncScope();

        return (await RenderView(scope.ServiceProvider, view, model), await RenderComponent<TComponent>(scope.ServiceProvider, parameters));
    }

    private static async Task<(string View, string Component)> RenderHead(HeadModel model, Dictionary<string, object?> parameters)
    {
        await using var app = App();
        await using var scope = app.Services.CreateAsyncScope();

        return (
            await RenderView(scope.ServiceProvider, "Head", model),
            await RenderComponent<HeadPage>(scope.ServiceProvider, new() { ["Head"] = parameters }));
    }

    private static async Task<string> RenderView(string view, object? model, string? cookie = null)
    {
        await using var app = App();
        await using var scope = app.Services.CreateAsyncScope();

        return await RenderView(scope.ServiceProvider, view, model, cookie);
    }

    private static WebApplication App()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = typeof(TagHelperTests).Assembly.GetName().Name });
        builder.Services.AddControllersWithViews();
        builder.Services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = "https://www.example.com";
            rendering.MediaUrl = "https://cms.example.com";
            rendering.Locales.Add("en");
            rendering.Locales.Add("fr-CA");
            rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");
        });
        return builder.Build();
    }

    private static async Task<string> RenderView(IServiceProvider services, string view, object? model, string? cookie = null)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("www.example.com");
        if (cookie is not null)
        {
            context.Request.Headers.Cookie = $"__Host-fluentcms-preview={cookie}";
            services.GetRequiredService<PreviewMapped>().IsMapped = true;
        }

        services.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
        var found = services.GetRequiredService<IRazorViewEngine>().GetView(null, $"/TagHelpers/{view}.cshtml", isMainPage: true);
        found.EnsureSuccessful(null);

        await using var writer = new StringWriter();
        var viewContext = new ViewContext(
            new ActionContext(context, new Microsoft.AspNetCore.Routing.RouteData(), new ActionDescriptor()),
            found.View!,
            new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model },
            new TempDataDictionary(context, services.GetRequiredService<ITempDataProvider>()),
            writer,
            new HtmlHelperOptions());
        await found.View!.RenderAsync(viewContext);

        return writer.ToString().Trim();
    }

    private static async Task<string> RenderComponent<TComponent>(IServiceProvider services, Dictionary<string, object?> parameters)
        where TComponent : IComponent
    {
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters))).ToHtmlString().Trim());
    }

    // The head of a page as the app's root writes it.
    private sealed class HeadPage : ComponentBase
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

    private sealed class Address : ComponentBase
    {
        [Inject]
        private NavigationManager Navigation { get; set; } = default!;

        [Parameter]
        public RichTextBlock Block { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, Navigation.Uri);
    }

    [ContentType("article")]
    private sealed class Article : Entry
    {
        [JsonPropertyName("slug")]
        public string Slug { get; set; } = "";
    }
}

public sealed record RichTextModel(JsonElement? Value, RichTextOptions? Options, ResolvedReferences? References);

public sealed record ImageModel(ImageAsset? Image, string? Sizes = null, string? Alt = null, string? Preset = null, string? Class = null, string? Caption = null);

public sealed record HeadModel(
    string? Title = null,
    string? Description = null,
    ImageAsset? Image = null,
    Entry? Entry = null,
    IEnumerable<Entry>? Translations = null,
    string? Path = null,
    string? Locale = null,
    bool NoIndex = false,
    string? OpenGraphType = null);
