using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Configuration;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Tests.Configuration;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests;

public sealed class AdminAppTests : AdminTestContext
{
    private readonly FakeLogger<AdminApp> _logger = new();

    public AdminAppTests()
    {
        UseNeutralResources();
        Services.AddSingleton<ILogger<AdminApp>>(_logger);
    }

    [Fact]
    public async Task AValidConfigurationStartsTheAppAndIsRegistered()
    {
        var handler = new FakeHandler("""{ "apiBaseUrl": "https://cms.example.com" }""");
        await Start(handler);

        var app = Render<AdminApp>();

        app.Find("main#shell-main h1").TextContent.ShouldEndWith(", ada");
        app.FindAll("p[data-member]").ShouldBeEmpty();
        Services.GetRequiredService<AdminConfiguration>().ApiBaseUrl.ShouldBe(new Uri("https://cms.example.com/"));
        handler.Requests.ShouldHaveSingleItem().RequestUri.ShouldBe(new Uri(FakeHandler.AppBase, "config.json"));
    }

    [Theory]
    [InlineData("""{ "clientId": "fluentcms-admin" }""", "apiBaseUrl is required.")]
    [InlineData("""{ "apiBaseUrl": "cms.example.com" }""", "apiBaseUrl must be an absolute http or https URL")]
    public async Task AMissingOrInvalidApiBaseUrlShowsTheErrorPageWithoutARequestToTheApi(string json, string text)
    {
        var handler = new FakeHandler(json);
        await Start(handler);
        var head = Render<HeadOutlet>();

        var app = Render<AdminApp>();

        app.Find("h1").TextContent.ShouldBe("The admin cannot start");
        head.Find("title").TextContent.ShouldBe("The admin cannot start");
        app.Find("p[data-member='apiBaseUrl']").TextContent.ShouldStartWith(text);
        app.FindAll(".fl-app-shell").ShouldBeEmpty();
        Services.GetService<AdminConfiguration>().ShouldBeNull();
        handler.Requests.ShouldHaveSingleItem().RequestUri.ShouldBe(new Uri(FakeHandler.AppBase, "config.json"));
    }

    [Fact]
    public async Task AMissingFileShowsTheErrorPage()
    {
        await Start(new FakeHandler(null));

        var app = Render<AdminApp>();

        app.Find(".fl-alert p").TextContent.ShouldBe("config.json could not be read: the server answered with status 404.");
    }

    [Fact]
    public async Task AnUnknownMemberLogsAWarning()
    {
        await Start(new FakeHandler("""{ "apiBaseUrl": "https://cms.example.com", "theme": "dark", "branding": { "slogan": "x" } }"""));

        Render<AdminApp>();

        _logger.Entries.ShouldBe([(LogLevel.Warning, "UnknownConfigurationMember", "theme"), (LogLevel.Warning, "UnknownConfigurationMember", "branding.slogan")]);
    }

    [Fact]
    public async Task PlainHttpOnARemoteHostLogsAWarning()
    {
        await Start(new FakeHandler("""{ "apiBaseUrl": "http://cms.example.com", "authority": "http://localhost:5000" }"""));

        Render<AdminApp>();

        _logger.Entries.ShouldBe([(LogLevel.Warning, "PlainHttpConfigurationMember", "apiBaseUrl")]);
    }

    [Fact]
    public async Task TheBrandingSetsTheTitleFaviconAndAccentColor()
    {
        await Start(new FakeHandler("""
            { "apiBaseUrl": "https://cms.example.com",
              "branding": { "name": "Acme", "faviconUrl": "favicon.png", "accentColor": "#0f6cbd" } }
            """));
        var head = Render<HeadOutlet>();

        Render<AdminApp>();

        head.Find("title").TextContent.ShouldBe("Acme");
        // In the place of the built-in icon link, which a second link would outweigh by its order only.
        head.FindAll("link[rel='icon']").ShouldBeEmpty();
        OnRenderer(() => Document.Invocations["setIcon"].ToList()).Select(call => call.Arguments.ToArray()).ShouldBe([["favicon.png"]]);
        OnRenderer(() => Document.Invocations["setProperty"].ToList()).Select(call => call.Arguments.ToArray())
            .ShouldBe(
            [
                ["--fl-color-accent", "#0f6cbd"],
                ["--fl-color-on-accent", "#ffffff"],
                ["--fl-color-accent-text", AccentColors.AccentText("#0f6cbd")],
            ]);
    }

    [Fact]
    public async Task WithoutBrandingNoCustomPropertyIsSet()
    {
        await Start(new FakeHandler("""{ "apiBaseUrl": "https://cms.example.com" }"""));
        var head = Render<HeadOutlet>();

        Render<AdminApp>();

        head.Find("title").TextContent.ShouldBe("FluentCMS");
        head.FindAll("link").ShouldBeEmpty();
        OnRenderer(() => Document.Invocations["setProperty"].ToList()).ShouldBeEmpty();
        OnRenderer(() => Document.Invocations["setIcon"].ToList()).ShouldBeEmpty();
    }

    [Fact]
    public async Task OneShellHoldsTheSkipLinkTheUserMenuTheMainRegionAndTheOnePairOfLiveRegions()
    {
        await Start(new FakeHandler("""{ "apiBaseUrl": "https://cms.example.com" }"""));

        var app = Render<AdminApp>();

        var shell = app.FindAll(".fl-app-shell").ShouldHaveSingleItem();
        shell.QuerySelector("a.fl-app-shell__skip")!.TextContent.ShouldBe("Skip to main content");
        shell.QuerySelector("main#shell-main")!.GetAttribute("tabindex").ShouldBe("-1");
        shell.QuerySelector("header #user-menu-button")!.GetAttribute("popovertarget").ShouldBe("user-menu");
        shell.QuerySelectorAll("#user-menu [role=menuitem]")[^1].TextContent.Trim().ShouldBe("Sign out");
        OnRenderer(() => app.FindComponents<FlToastRegion>().ShouldHaveSingleItem().Instance.Limit).ShouldBe(3);
        app.FindAll("[aria-live]").Select(region => region.GetAttribute("aria-live")).Order().ShouldBe(["assertive", "polite"]);
    }

    [Fact]
    public async Task TheThemeChosenInTheShellIsCarriedToTheDocument()
    {
        await Start(new FakeHandler("""{ "apiBaseUrl": "https://cms.example.com" }"""));
        var app = Render<AdminApp>();
        OnRenderer(() => Document.Invocations["setTheme"].ToList()).ShouldHaveSingleItem().Arguments.ShouldBe([null]);

        await app.InvokeAsync(() => Services.GetRequiredService<ShellTheme>().ChooseAsync(FlTheme.Dark));

        app.WaitForAssertion(() => OnRenderer(() => Document.Invocations["setTheme"].ToList())[^1].Arguments.ShouldBe(["dark"]));
    }

    // The texts of the component library come from the admin's resources where it has them.
    [Fact]
    public async Task TheLibraryReadsItsTextsFromTheAdminsResources()
    {
        await Start(new FakeHandler("""{ "apiBaseUrl": "https://cms.example.com" }"""));

        var texts = Services.GetRequiredService<IFlTextProvider>();

        texts.GetText(FlText.AppShellSkipToContent).ShouldBe("Skip to main content");
        texts.GetText(FlText.AppShellOpenNavigation).ShouldBe("Open the navigation");
        texts.GetText(FlText.Close).ShouldBe("Close");
        texts.GetText(FlText.CommandPaletteRun).ShouldBe("to open");
        texts.GetText(FlText.CommandPaletteEmpty).ShouldBe("Nothing matches “{0}”");
        texts.GetText(FlText.Copied).ShouldBe("Copied");
        texts.GetText(FlText.ValueHidden).ShouldBe("The value is hidden.");
        texts.GetText(FlText.TabStatus).ShouldBe(", {0}");
        texts.GetText(FlText.Remove).ShouldBeNull();
    }

    [Fact]
    public async Task TheErrorPageIsDrawnWithoutTheShell()
    {
        await Start(new FakeHandler("{}"));

        var app = Render<AdminApp>();

        app.Find("main .fl-card h1").TextContent.ShouldBe("The admin cannot start");
        app.FindAll(".fl-app-shell").ShouldBeEmpty();
        app.FindComponents<FlToastRegion>().ShouldBeEmpty();
    }

    // Composes the services as AddFluentCmsAdmin does. The client stays open and is registered for every service that takes an
    // HttpClient, so that a request after start other than the shell's, which the fake Management API answers, goes through
    // the fake handler and shows in its requests.
    private async Task Start(FakeHandler handler)
    {
        var http = handler.CreateClient();
        var startup = await AdminConfigurationLoader.LoadAsync(http, Xunit.TestContext.Current.CancellationToken);
        Services.AddSingleton(http);
        Start(startup);
    }

    private sealed class FakeLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string? Event, string Member)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = (IReadOnlyList<KeyValuePair<string, object?>>)state!;
            Entries.Add((logLevel, eventId.Name, (string)values.Single(value => value.Key == "Member").Value!));
        }
    }
}
