using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Client;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Sites;
using FluentCMS.Media;
using FluentCMS.Plugins.Media;
using FluentCMS.Plugins.MultiSite;
using FluentCMS.Schema;
using FluentCMS.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

[assembly: AssemblyFixture(typeof(FluentCMS.Rendering.IntegrationTests.RealHost))]

namespace FluentCMS.Rendering.IntegrationTests;

// One host for the assembly, with English and French (which falls back to English), and the entries the tests read:
// published articles in one or both locales or with a French row that falls back for its slug, a singleton, pages whose route reads a field of a component, an image, and a
// note whose draft differs from its published row. Tests read it and add only drafts of their own.
public sealed class RealHost : IAsyncLifetime
{
    public const string Origin = "https://www.example.com";
    public const string AdminOrigin = "https://admin.example.com";
    public const string NoteSlug = "harbour-hours";

    private static readonly string[] FrenchFallbacks = ["en"];

    private static readonly GetOptions Draft = new() { Status = FluentCMS.Content.QueryStatus.Draft };

    private readonly DirectoryInfo media = Directory.CreateTempSubdirectory("fluentcms-rendering-media-");

    public RealHost()
        : this(multiSite: true)
    {
    }

    internal RealHost(bool multiSite)
    {
        Cms = new FluentCmsTestHost()
            .WithContentTypes(typeof(Article), typeof(About), typeof(Page), typeof(Meeting), typeof(Note))
            .Configure(cms =>
            {
                if (multiSite)
                {
                    cms.AddPlugin<MultiSitePlugin>();
                }
            })
            .WithServices(services => services.PostConfigure<MediaOptions>(options => options.Local.Root = media.FullName));
    }

    public FluentCmsTestHost Cms { get; }

    public HttpClient Management { get; private set; } = default!;

    public string DeliveryKey { get; private set; } = "";

    public Guid Boats { get; private set; }

    public Guid Harbour { get; private set; }

    public Guid Quay { get; private set; }

    public Guid AboutId { get; private set; }

    public Guid Contact { get; private set; }

    public Guid Image { get; private set; }

    public Guid NoteId { get; private set; }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var key = await Cms.CreateApiKeyAsync(ApiKeyClass.Management, "Super Admin", cancellationToken: Token);
        Management = Cms.AsKey(key);
        DeliveryKey = (await Cms.CreateApiKeyAsync(ApiKeyClass.Delivery, "Super Admin", cancellationToken: Token)).Secret;

        using (var locale = await Management.PostAsJsonAsync(new Uri($"/api/management/v1/sites/{DefaultSite.Id}/locales", UriKind.Relative), new { code = "fr", fallbacks = FrenchFallbacks }, Token))
        {
            await EnsureAsync(locale, HttpStatusCode.Created);
        }

        var admin = Cms.As(key);
        using (var png = new MemoryStream(Png(1600, 900)))
        {
            Image = (await admin.RunAsync<IMediaService, IReadOnlyList<MediaAsset>>(service => service.UploadAsync(new MediaUpload(null, [new MediaUploadFile("harbour.png", png)]), Token)))[0].Id;
        }

        await admin.RunAsync<IMediaService, MediaAsset>(service => service.UpdateAsync(Image, new MediaAssetChanges { Alt = "The harbour" }, Token));

        var articles = admin.Content<Article>();
        var french = admin.In("fr").Content<Article>();
        Boats = (await articles.CreateAsync(new Article { Title = "Boats", Slug = "boats" }, Token)).Id;
        await french.UpdateAsync(Boats, new Article { Title = "Bateaux", Slug = "bateaux" }, 0, Token);
        await articles.PublishAsync(Boats, cancellationToken: Token);
        await french.PublishAsync(Boats, cancellationToken: Token);

        // The French row has no slug of its own, so a French read falls back to the English one.
        Quay = (await articles.CreateAsync(new Article { Title = "Quay", Slug = "quay" }, Token)).Id;
        await french.UpdateAsync(Quay, new Article { Title = "Quai" }, 0, Token);
        await articles.PublishAsync(Quay, cancellationToken: Token);
        await french.PublishAsync(Quay, cancellationToken: Token);

        AboutId = (await admin.Content<About>().CreateAsync(new About { Slug = "about-us" }, Token)).Id;
        await admin.Content<About>().PublishAsync(AboutId, cancellationToken: Token);

        // Only in English, and links to itself, the articles of both locales, the singleton and the image.
        Harbour = (await articles.CreateAsync(new Article { Title = "Harbour", Slug = "harbour" }, Token)).Id;
        var harbour = await articles.GetAsync(Harbour, Draft, Token);
        harbour!.Body = new RichText(Body());
        await articles.UpdateAsync(Harbour, harbour, harbour.Version, Token);
        await articles.PublishAsync(Harbour, cancellationToken: Token);

        var pages = admin.Content<Page>();
        Contact = (await pages.CreateAsync(new Page { Title = "Contact", Seo = new PageSeo { Slug = "contact" } }, Token)).Id;
        await pages.PublishAsync(Contact, cancellationToken: Token);
        var noSlug = (await pages.CreateAsync(new Page { Title = "No address" }, Token)).Id;
        await pages.PublishAsync(noSlug, cancellationToken: Token);

        var meetings = admin.Content<Meeting>();
        foreach (var startsAt in new[] { new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 31, 10, 0, 0, 250, TimeSpan.FromHours(2)) })
        {
            await meetings.PublishAsync((await meetings.CreateAsync(new Meeting { StartsAt = startsAt }, Token)).Id, cancellationToken: Token);
        }

        var notes = admin.Content<Note>();
        NoteId = (await notes.CreateAsync(new Note { Title = "Published hours", Slug = NoteSlug }, Token)).Id;
        await notes.PublishAsync(NoteId, cancellationToken: Token);
        var note = await notes.GetAsync(NoteId, Draft, Token);
        note!.Title = "Draft hours";
        await notes.UpdateAsync(NoteId, note, note.Version, Token);
    }

    // Management is null when InitializeAsync failed before it, whose error a failure here would hide.
    public async ValueTask DisposeAsync()
    {
        Management?.Dispose();
        await Cms.DisposeAsync();
        media.Delete(recursive: true);
    }

    // A frontend that reads the host through its FluentCmsClient with the delivery key. Every client of the app, the one
    // preview reads drafts with included, reaches the host's test server.
    public async Task<Frontend> StartFrontendAsync(Action<ContentRoutes>? routes = null, Func<HttpContext?, string?>? site = null, string? previewSite = null, string? key = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        List<string> logs = [];
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning).AddProvider(new Capture(logs));

        // Razor components bring data protection, which warns where no key encryptor exists, as on Linux.
        builder.Logging.AddFilter("Microsoft.AspNetCore.DataProtection", LogLevel.Error);

        var server = (TestServer)Cms.Services.GetRequiredService<IServer>();
        builder.Services.AddSingleton<TimeProvider>(Cms.Time);
        builder.Services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(server.CreateHandler));
        builder.Services.AddHttpClient<FluentCmsClient>((services, http) =>
        {
            http.BaseAddress = server.BaseAddress;
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", key ?? DeliveryKey);
            if (site?.Invoke(services.GetRequiredService<IHttpContextAccessor>().HttpContext) is { } name)
            {
                http.DefaultRequestHeaders.Add("X-Cms-Site", name);
            }
        });
        builder.Services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = Origin;
            rendering.MediaUrl = "https://cms.example.com";
            rendering.Locales.Add("en");
            rendering.Locales.Add("fr");
            rendering.Preview.AdminOrigin = AdminOrigin;
            rendering.Preview.Site = previewSite;
            if (routes is not null)
            {
                routes(rendering.Routes);
                return;
            }

            rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}").Sitemap = true;
            rendering.Routes.Map("about", ["slug"], entry => $"/{entry["slug"]}").Sitemap = true;
            rendering.Routes.Map("page", ["seo.slug"], entry => $"/pages/{entry["seo.slug"]}").Sitemap = true;
            rendering.Routes.Map("note", ["slug"], entry => $"/notes/{entry["slug"]}");
        });

        builder.Services.AddRazorComponents();
        builder.Services.AddSingleton<StreamGate>();

        var app = builder.Build();
        app.UseAntiforgery();
        app.MapFluentCmsSitemap();
        app.MapFluentCmsRobots();
        app.MapFluentCmsPreview();

        // A page of a note: its draft at the draft's path in a preview, else "published", and the preview bridge.
        app.MapGet("/notes/{slug}", async (HttpContext context, IPreviewContext preview) =>
        {
            var draft = await preview.ReadDraftAsync<NoteRead>(cancellationToken: context.RequestAborted);
            await using var renderer = new HtmlRenderer(context.RequestServices, context.RequestServices.GetRequiredService<ILoggerFactory>());
            var bridge = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<PreviewBridge>()).ToHtmlString());
            return Results.Text($"{draft?.Title ?? "published"}|{bridge}");
        });

        app.MapGet("/streamed/notes/{slug}", () => new RazorComponentResult<StreamedNote>());

        await app.StartAsync(Token);
        return new Frontend(app, logs);
    }

    public async Task<string> MintPreviewTokenAsync(string type, Guid id, string? site = null)
    {
        var minted = await PostAsync($"content/{type}/{id}/preview-token", null, site, HttpStatusCode.OK);
        return minted["token"]!.GetValue<string>();
    }

    // A site of its own for a test, by its slug, with a draft of a note.
    public async Task<(string Site, Guid Note)> CreateSiteWithNoteAsync(string noteSlug)
    {
        var site = $"site-{Guid.NewGuid():N}";
        await PostAsync("sites", new { name = "Another", slug = site, defaultLocale = "en" }, null, HttpStatusCode.Created);
        var note = await PostAsync("content/note", new { title = "Another draft", slug = noteSlug }, site, HttpStatusCode.Created);
        return (site, note["id"]!.GetValue<Guid>());
    }

    // A delivery key that reads one site only, given by its slug.
    public async Task<string> CreateDeliveryKeyAsync(string site)
    {
        var sites = await Management.GetFromJsonAsync<JsonNode>(new Uri("/api/management/v1/sites", UriKind.Relative), Token);
        var id = sites!["items"]!.AsArray().Single(row => row!["slug"]!.GetValue<string>() == site)!["id"]!.GetValue<Guid>();
        var created = await PostAsync("api-keys", new { name = $"Key of {site}", @class = "delivery", roleId = BuiltInRoles.SuperAdmin, siteIds = new[] { id } }, null, HttpStatusCode.Created);
        return created["secret"]!.GetValue<string>();
    }

    public async Task PublishAsync(string type, Guid id, string site) => await PostAsync($"content/{type}/{id}/publish", null, site, HttpStatusCode.OK);

    private async Task<JsonNode> PostAsync(string path, object? body, string? site, HttpStatusCode status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/management/v1/{path}") { Content = body is null ? null : JsonContent.Create(body) };
        if (site is not null)
        {
            request.Headers.Add("X-Cms-Site", site);
        }

        using var response = await Management.SendAsync(request, Token);
        return await EnsureAsync(response, status);
    }

    private static async Task<JsonNode> EnsureAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        if (response.StatusCode != status)
        {
            throw new InvalidOperationException($"The host answered {(int)response.StatusCode}: {text}");
        }

        return JsonNode.Parse(text)!;
    }

    private string Body() => JsonSerializer.Serialize(new
    {
        type = "doc",
        content = new object[]
        {
            new
            {
                type = "paragraph",
                content = new object[]
                {
                    Link("Boats", "article", Boats),
                    Link("This page", "article", Harbour),
                    Link("Quay", "article", Quay),
                    Link("About", "about", AboutId),
                },
            },
            new { type = "media", attrs = new { mediaId = Image, alt = "A view" } },
        },
    });

    private static object Link(string text, string type, Guid id) =>
        new { type = "text", text, marks = new[] { new { type = "entryLink", attrs = new { entryType = type, entryId = id } } } };

    // The header of a PNG of that size, which is all the media plugin reads of it.
    private static byte[] Png(int width, int height)
    {
        var header = new byte[25];
        BinaryPrimitives.WriteUInt32BigEndian(header, 13);
        "IHDR"u8.CopyTo(header.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), (uint)height);
        header[16] = 8;
        header[17] = 6;
        return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. header, 0, 0, 0, 0, .. "IEND"u8, 0xAE, 0x42, 0x60, 0x82];
    }

    private sealed class Capture(List<string> logs) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (logs)
            {
                logs.Add($"{logLevel}: {formatter(state, exception)} {exception?.Message}");
            }
        }

        public void Dispose()
        {
        }
    }
}

public sealed class Frontend(WebApplication app, List<string> logs) : IAsyncDisposable
{
    public IServiceProvider Services => app.Services;

    public IReadOnlyList<string> Logs
    {
        get
        {
            lock (logs)
            {
                return [.. logs];
            }
        }
    }

    public HttpClient CreateClient() => app.GetTestClient();

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}
