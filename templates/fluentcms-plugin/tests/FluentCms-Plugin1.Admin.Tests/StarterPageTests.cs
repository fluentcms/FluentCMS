using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Bunit;
using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Plugins;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FluentCms_Plugin1.Admin.Tests;

// The page with the half's services as the admin builds them: the plugin's Configure into a provider of the half, over the
// admin's services, here a Management API that answers the notes, the user's formats and the toasts.
public sealed class StarterPageTests : BunitContext
{
    private const string Note = """{ "id": "0193a1c4-6b2e-7c3a-9f1d-2a4b6c8d0e1f", "text": "Hello", "createdAt": "2026-11-17T10:00:00Z" }""";

    private readonly FakeManagementApi _api = new();
    private readonly FakeToasts _toasts = new();

    public StarterPageTests()
    {
        Services.AddLocalization();
        Services.AddSingleton<IAdminPluginServices>(new HalfServices(_api));
        Services.AddSingleton<IAdminFormats>(new FakeFormats());
        Services.AddSingleton<IFlToastService>(_toasts);
        // The component library asks where it runs, and its dialog opens through the browser.
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void ThePageListsTheNotesOfTheSite()
    {
        _api.Notes = $"[{Note}]";

        var page = Render<StarterPage>();

        page.WaitForAssertion(() => Assert.Equal(["Hello", "2026-11-17 10:00"], page.FindAll("tbody td").Select(cell => cell.TextContent.Trim())));
        Assert.Equal("1", page.Find(".fl-page-header__count").TextContent);
        Assert.Equal("GET starter-plugin/notes", Assert.Single(_api.Calls));
    }

    [Fact]
    public void APageWithoutNotesSaysSo()
    {
        var page = Render<StarterPage>();

        page.WaitForAssertion(() => Assert.Equal("This site has no notes yet.", page.Find(".fl-empty-state__title").TextContent));
        Assert.Empty(page.FindAll("table"));
    }

    [Fact]
    public void ARefusedReadIsShownOnThePage()
    {
        _api.Refusal = new ApiProblem { Status = 403, Title = "Forbidden" };

        var page = Render<StarterPage>();

        page.WaitForAssertion(() => Assert.Equal("Forbidden", page.Find("[role=alert]").TextContent.Trim()));
    }

    [Fact]
    public void AnAddedNoteIsPostedToldAndTheNotesAreReadAgain()
    {
        var page = Render<StarterPage>();
        page.WaitForAssertion(() => page.Find(".fl-empty-state__title"));

        Add(page, "Hello");
        _api.Notes = $"[{Note}]";
        page.Find("#starter-add-form").Submit();

        page.WaitForAssertion(() => Assert.Equal("Hello", page.Find("tbody td").TextContent));
        Assert.Equal(["GET starter-plugin/notes", "POST starter-plugin/notes", "GET starter-plugin/notes"], _api.Calls);
        Assert.Equal("Hello", _api.Posted?["text"]?.GetValue<string>());
        Assert.Equal("The note is added.", Assert.Single(_toasts.Shown).Title);
    }

    [Fact]
    public void ABlankNoteIsRefusedAtTheFieldWithoutACall()
    {
        var page = Render<StarterPage>();
        page.WaitForAssertion(() => page.Find(".fl-empty-state__title"));

        Add(page, "   ");
        page.Find("#starter-add-form").Submit();

        Assert.Equal("A note has 1 to 500 characters.", page.Find("#starter-add-form .fl-field__error").TextContent.Trim());
        Assert.Equal(["GET starter-plugin/notes"], _api.Calls);
    }

    [Theory]
    [InlineData(409, "Too many notes", "The site has 100 notes, the most its settings allow.")]
    [InlineData(503, "Notes busy", "Other notes were being added; try again.")]
    public void ARefusedNoteShowsTheServersProblemInTheDialog(int status, string title, string detail)
    {
        var page = Render<StarterPage>();
        page.WaitForAssertion(() => page.Find(".fl-empty-state__title"));

        Add(page, "Hello");
        _api.PostRefusal = new ApiProblem { Status = status, Title = title, Detail = detail };
        page.Find("#starter-add-form").Submit();

        page.WaitForAssertion(() => Assert.Contains(title, page.Find("#starter-add-form [role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Contains(detail, page.Find("#starter-add-form [role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Empty(_toasts.Shown);
    }

    [Fact]
    public void AFailedCallIsShownInTheDialog()
    {
        var page = Render<StarterPage>();
        page.WaitForAssertion(() => page.Find(".fl-empty-state__title"));

        Add(page, "Hello");
        _api.PostFailure = new HttpRequestException("No connection.");
        page.Find("#starter-add-form").Submit();

        page.WaitForAssertion(() => Assert.Equal("The note could not be added.", page.Find("#starter-add-form [role=alert]").TextContent.Trim()));
        Assert.Empty(_toasts.Shown);
    }

    // The template's server writes its validation problem as ASP.NET Core does, errors by field, which the admin's client
    // does not read: the page shows its own text of the server's one rule.
    [Fact]
    public void ATextTheServerRefusesShowsTheTemplatesOwnTextAtTheField()
    {
        var page = Render<StarterPage>();
        page.WaitForAssertion(() => page.Find(".fl-empty-state__title"));

        Add(page, "Hello");
        _api.PostRefusal = new ApiProblem { Status = 400, Title = "One or more validation errors occurred." };
        page.Find("#starter-add-form").Submit();

        page.WaitForAssertion(() => Assert.Equal("A note has 1 to 500 characters.", page.Find("#starter-add-form .fl-field__error").TextContent.Trim()));
        Assert.Empty(page.FindAll("#starter-add-form [role=alert]"));
    }

    private static void Add(IRenderedComponent<StarterPage> page, string text)
    {
        page.FindAll(".fl-page-header__actions button")[0].Click();
        page.Find("#starter-add-form textarea").Input(text);
    }

    internal sealed class HalfServices(IManagementApi api) : IAdminPluginServices
    {
        private readonly IServiceProvider _provider = Provider(api);

        public IServiceProvider ProviderOf(Type type) => _provider;

        public ValueTask<TService?> FindAsync<TService>(CancellationToken cancellationToken = default)
            where TService : class => ValueTask.FromResult<TService?>(null);

        private static ServiceProvider Provider(IManagementApi api)
        {
            var services = new ServiceCollection().AddSingleton(api);
            new StarterAdminPlugin().Configure(new Builder(services));
            return services.BuildServiceProvider();
        }
    }

    private sealed class Builder(IServiceCollection services) : IAdminPluginBuilder
    {
        public string Name => StarterAdminPlugin.Name;

        public IServiceCollection Services => services;

        public FluentCMS.Admin.Lists.ListFilterRegistry Filters { get; } = new();
    }

    private sealed class FakeManagementApi : IManagementApi
    {
        public string Notes { get; set; } = "[]";

        public ApiProblem? Refusal { get; set; }

        public ApiProblem? PostRefusal { get; set; }

        public HttpRequestException? PostFailure { get; set; }

        public JsonNode? Posted { get; private set; }

        public List<string> Calls { get; } = [];

        public Task<ApiResponse<T>> SendAsync<T>(ApiRequest request, JsonTypeInfo<T> answer, CancellationToken cancellationToken)
        {
            Calls.Add($"{request.Method} {request.Path}");
            if (request.Method == HttpMethod.Post)
            {
                Posted = request.Body;
                if (PostFailure is not null)
                {
                    throw PostFailure;
                }

                if (PostRefusal is not null)
                {
                    throw new ApiProblemException(PostRefusal);
                }

                return Task.FromResult(new ApiResponse<T>(HttpStatusCode.Created, null, JsonSerializer.Deserialize(Note, answer)!));
            }

            if (Refusal is not null)
            {
                throw new ApiProblemException(Refusal);
            }

            return Task.FromResult(new ApiResponse<T>(HttpStatusCode.OK, null, JsonSerializer.Deserialize(Notes, answer)!));
        }

        public Task<ApiResponse> SendAsync(ApiRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new ApiResponse(HttpStatusCode.NoContent, null));
    }

    private sealed class FakeFormats : IAdminFormats
    {
        public string TimeZoneId => "UTC";

        public string FormatDate(DateTimeOffset value) => value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        public string FormatTime(DateTimeOffset value) => value.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        public string FormatDateTime(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        public string FormatNumber(decimal value, int? decimals = null) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    internal sealed class FakeToasts : IFlToastService
    {
        public List<FlToastMessage> Shown { get; } = [];

        public long Show(FlToastMessage message)
        {
            Shown.Add(message);
            return Shown.Count;
        }

        public bool Dismiss(long id) => false;

        public bool Announce(string message, bool assertive = false) => false;
    }
}
