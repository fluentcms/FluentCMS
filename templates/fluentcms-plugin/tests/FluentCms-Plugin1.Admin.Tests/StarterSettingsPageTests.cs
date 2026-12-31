using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Plugins;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FluentCms_Plugin1.Admin.Tests;

// The settings page against a Management API that keeps the settings and their version, as the server does: a save names
// the version it read as If-Match, and one that names an older version is refused with 412.
public sealed class StarterSettingsPageTests : BunitContext
{
    private readonly FakeSettingsApi _api = new();
    private readonly StarterPageTests.FakeToasts _toasts = new();
    private readonly FakeUnsavedChanges _unsaved = new();

    public StarterSettingsPageTests()
    {
        Services.AddLocalization();
        Services.AddSingleton<IAdminPluginServices>(new StarterPageTests.HalfServices(_api));
        Services.AddSingleton<IFlToastService>(_toasts);
        Services.AddSingleton<IUnsavedChanges>(_unsaved);
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void ASaveSendsTheValueWithTheVersionItReadAndSaysSo()
    {
        var page = Open();

        Save(page, "25");

        page.WaitForAssertion(() => Assert.Equal("The settings are saved.", Assert.Single(_toasts.Shown).Title));
        Assert.Equal(["GET", "PUT \"1\" {\"maxNotes\":25}"], _api.Calls);
        Assert.Equal(25, _api.MaxNotes);
        Assert.True(SaveButton(page).HasAttribute("disabled"));
    }

    [Fact]
    public void AValueOutOfRangeIsRefusedAtTheFieldWithoutACall()
    {
        var page = Open();

        Save(page, "0");

        Assert.Equal("Enter a whole number from 1 to 10000.", page.Find(".fl-field__error").TextContent.Trim());
        Assert.Equal(["GET"], _api.Calls);
    }

    [Fact]
    public void TheSameValueSavedMeanwhileIsToldAndLeavesNothingToSave()
    {
        var page = Open();
        _api.SaveTheirs(25);

        Save(page, "25");

        page.WaitForAssertion(() => Assert.Equal("Someone else saved 25 meanwhile, the value you typed.", Assert.Single(_toasts.Shown).Title));
        Assert.Equal(FlTone.Info, _toasts.Shown[0].Tone);
        Assert.Equal(["GET", "PUT \"1\" {\"maxNotes\":25}", "GET"], _api.Calls);
        Assert.Empty(page.FindAll("[role=alert]"));
        Assert.True(SaveButton(page).HasAttribute("disabled"));
    }

    [Fact]
    public void AnotherValueSavedMeanwhileIsShownAndASecondSaveReplacesIt()
    {
        var page = Open();
        _api.SaveTheirs(30);

        Save(page, "25");

        page.WaitForAssertion(() => Assert.Equal("Someone else saved 30 meanwhile. Save again to replace it with your value.", page.Find("[role=alert]").TextContent.Trim()));
        Assert.Empty(_toasts.Shown);
        Assert.False(SaveButton(page).HasAttribute("disabled"));

        page.Find("#starter-settings-form").Submit();

        page.WaitForAssertion(() => Assert.Equal("The settings are saved.", Assert.Single(_toasts.Shown).Title));
        Assert.Equal("PUT \"2\" {\"maxNotes\":25}", _api.Calls[^1]);
        Assert.Equal(25, _api.MaxNotes);
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void LeavingAsksUntilTheValueIsSaved()
    {
        var page = Open();
        Assert.False(_unsaved.Asks);

        page.Find("#starter-settings-form input").Change("25");
        Assert.True(_unsaved.Asks);

        page.Find("#starter-settings-form").Submit();
        page.WaitForAssertion(() => Assert.False(_unsaved.Asks));
    }

    private IRenderedComponent<StarterSettingsPage> Open()
    {
        var page = Render<StarterSettingsPage>();
        page.WaitForAssertion(() => page.Find("#starter-settings-form"));
        return page;
    }

    private static void Save(IRenderedComponent<StarterSettingsPage> page, string value)
    {
        page.Find("#starter-settings-form input").Change(value);
        page.Find("#starter-settings-form").Submit();
    }

    private static AngleSharp.Dom.IElement SaveButton(IRenderedComponent<StarterSettingsPage> page) => page.Find("button[type=submit]");

    // The admin's guard of unsaved changes, for the one form of the page.
    private sealed class FakeUnsavedChanges : IUnsavedChanges, IDisposable
    {
        private Func<bool>? _isChanged;

        public bool Asks => _isChanged?.Invoke() == true;

        public IDisposable Track(Func<bool> isChanged)
        {
            _isChanged = isChanged;
            return this;
        }

        public void Dispose() => _isChanged = null;
    }

    // The settings of the plugin in the site, at a version that each save moves on.
    private sealed class FakeSettingsApi : IManagementApi
    {
        private int _version = 1;

        public int MaxNotes { get; private set; } = 100;

        public List<string> Calls { get; } = [];

        private string Version => $"\"{_version}\"";

        // Another user saves first.
        public void SaveTheirs(int maxNotes) => (MaxNotes, _version) = (maxNotes, _version + 1);

        public Task<ApiResponse<T>> SendAsync<T>(ApiRequest request, JsonTypeInfo<T> answer, CancellationToken cancellationToken)
        {
            Assert.Equal("settings/starter-plugin", request.Path);
            if (request.Method == HttpMethod.Put)
            {
                Calls.Add($"PUT {request.IfMatch} {request.Body?.ToJsonString()}");
                if (request.IfMatch != Version)
                {
                    throw new ApiProblemException(new ApiProblem { Status = 412, Title = "Precondition failed" });
                }

                SaveTheirs(request.Body!["maxNotes"]!.GetValue<int>());
            }
            else
            {
                Calls.Add("GET");
            }

            var body = new JsonObject { ["value"] = new JsonObject { ["maxNotes"] = MaxNotes } };
            return Task.FromResult(new ApiResponse<T>(HttpStatusCode.OK, Version, body.Deserialize(answer)!));
        }

        public Task<ApiResponse> SendAsync(ApiRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new ApiResponse(HttpStatusCode.NoContent, null));
    }
}
