using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using Bunit.TestDoubles;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Lists;
using FluentCMS.Admin.Pickers;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Shell;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Plugins;

// The shell with the sample half of the tests as the app's one admin half: its manifest from the gathered file, and its
// assembly from a loader that counts the loads.
public sealed class AdminPluginLoadingTests : AdminTestContext
{
    private const string Permission = "reviews.notes.manage";

    private static readonly Guid Shop = new("0193a1b2-0000-7000-8000-00000000a002");

    private readonly CountingLoader loader = new();

    private readonly CapturingLogger log = new();

    public AdminPluginLoadingTests() => UseNeutralResources();

    private static CancellationToken Token => Xunit.TestContext.Current.CancellationToken;

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private AdminContext Context => Services.GetRequiredService<AdminContext>();

    private AdminPlugins Plugins => Services.GetRequiredService<AdminPlugins>();

    private static AdminPluginManifest Sample => AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));

    private static AdminPluginManifest Half(string name) => AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "halves", $"{name}.json")));

    [Fact]
    public void WithoutThePermissionThePageAnswersNoAccessWithoutLoadingTheHalf()
    {
        var app = Load(enabled: true, route: "reviews", permitted: false);

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("No access"));
        loader.Loads.ShouldBe(0);
    }

    // The menu item's page is named by the item under its section; a page below it, which the half cannot name, has none.
    [Theory]
    [InlineData("reviews", new[] { "Content", "Reviews" })]
    [InlineData("reviews/new", new string[0])]
    public void APageOfAHalfThatAMenuItemLinksToIsNamedByTheItemInTheBreadcrumbs(string route, string[] expected)
    {
        var app = Load(enabled: true, route: route, also: ["reviews.notes.create"]);

        app.WaitForAssertion(() => app.FindAll("header .fl-breadcrumb li").Select(item => item.TextContent.Trim()).ShouldBe(expected));
    }

    // The MCP and media halves name their pages' groups to the shell (#3610): the group links to its first item the user may
    // open, here not the instance-only clients, and not when that item is the page shown. The halves never finish loading,
    // since the manifests name the crumbs.
    [Theory]
    [InlineData("mcp/prompts", new[] { "Administration", "MCP", "Prompts" }, "mcp/instructions")]
    [InlineData("mcp/instructions", new[] { "Administration", "MCP", "Instructions" }, null)]
    [InlineData("media/presets", new[] { "Media", "Image presets" }, "media")]
    public void APageOfAHalfIsNamedUnderTheGroupItNamesInTheBreadcrumbs(string route, string[] expected, string? link)
    {
        loader.Gate = new TaskCompletionSource();
        Services.AddSingleton(new AdminPluginCatalog([Half("mcp"), Half("media")], []));

        var app = Load(enabled: true, route: route, catalog: false, also: ["mcp.manage", "media.read", "media.presets.manage"], plugins: ["mcp", "media"]);

        app.WaitForAssertion(() => app.FindAll("header .fl-breadcrumb li").Select(item => item.TextContent.Trim()).ShouldBe(expected));
        app.FindAll("header .fl-breadcrumb a").Select(item => item.GetAttribute("href")).ShouldBe(link is null ? [] : [link]);
    }

    // Two halves of the rating type: each registry warns once, naming both, and the first by name gives the editor.
    [Fact]
    public async Task TwoHalvesOfOneFieldTypeAreNamedOnceInAWarningAndTheFirstByNameIsUsed()
    {
        Services.AddSingleton(new AdminPluginCatalog([Sample with { Name = "zeta", Assembly = "Missing" }, Sample], []));
        Load(enabled: true, catalog: false, plugins: ["reviews", "zeta"]);
        var editors = Services.GetRequiredService<FieldEditorRegistry>();
        Services.GetRequiredService<ListCellRegistry>();
        Plugins.Declare(new FieldEditorRegistry());

        (await editors.FindAsync("rating", Token))!.Editor.ShouldBe(typeof(RatingEditor));
        log.Entries.Where(entry => entry.Event == "PluginFieldComponentConflict").Select(entry => entry.Message).ShouldBe(
        [
            "The admin halves reviews, zeta each give the editor of the field type rating; a site uses the one of the first of them whose plugin is enabled in it.",
            "The admin halves reviews, zeta each give the list cell of the field type rating; a site uses the one of the first of them whose plugin is enabled in it.",
        ], ignoreOrder: true);
        loader.Loads.ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSamplesNewReviewShowsOnlyWithTheCreatePermission(bool create)
    {
        var app = Load(enabled: true, route: "reviews", also: create ? ["reviews.notes.create"] : null);

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));
        app.FindAll("main .fl-page-header__actions a[href='reviews/new']").Count.ShouldBe(create ? 1 : 0);
    }

    [Fact]
    public void TheFirstVisitOfAPageLoadsTheHalfOnceAndRunsConfigureOnceIntoAProviderOfItsOwn()
    {
        var app = Load(enabled: true, route: "reviews");

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));
        Navigation.NavigateTo("");
        Navigation.NavigateTo("reviews");
        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));

        loader.Loads.ShouldBe(1);
        Plugins.Assemblies.ShouldBe([typeof(ReviewsAdminPlugin).Assembly]);
        var provider = Plugins.ProviderOf(typeof(ReviewsPage));
        provider.GetService<ReviewsApi>().ShouldNotBeNull().ShouldBeSameAs(provider.GetService<ReviewsApi>());
        Services.GetService<ReviewsApi>().ShouldBeNull();
        provider.GetService<IAdminContext>().ShouldBeSameAs(Context);
        provider.GetRequiredService<IOptions<ManagementApiOptions>>().Value.ApiBaseUrl
            .ShouldBe(Services.GetRequiredService<IOptions<ManagementApiOptions>>().Value.ApiBaseUrl);
        provider.GetServices<IConfigureOptions<ManagementApiOptions>>().Count()
            .ShouldBe(Services.GetServices<IConfigureOptions<ManagementApiOptions>>().Count());
    }

    [Fact]
    public void InASiteWhereThePluginIsDisabledThePageIsNotFoundAndTheHalfIsNeverLoaded()
    {
        var app = Load(enabled: false, route: "reviews");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Page not found"));
        loader.Loads.ShouldBe(0);
    }

    [Fact]
    public async Task AHalfLoadedInOneSiteShowsNothingInASiteWhereItsPluginIsDisabled()
    {
        Management.AddSite(Shop, "Shop", "shop");
        Management.Grant(Shop, ["schema.read", Permission]);
        var app = Load(enabled: true, route: "reviews");
        app.WaitForAssertion(() => app.Find("main .fl-card__title"));

        await app.InvokeAsync(() => Context.SwitchSiteAsync(Shop));

        Plugins.Gate("reviews").ShouldBe(PluginPageGate.NotFound);
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Page not found"));
    }

    [Fact]
    public async Task AfterASwitchToASiteWhereTheUserLacksThePermissionThePageAnswersNoAccess()
    {
        Management.AddSite(Shop, "Shop", "shop");
        Management.Plugins[Shop] = [Plugin("reviews", enabled: true)];
        var app = Load(enabled: true, route: "reviews");
        app.WaitForAssertion(() => app.Find("main .fl-card__title"));

        await app.InvokeAsync(() => Context.SwitchSiteAsync(Shop));

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("No access"));
        Navigation.Uri.ShouldEndWith("/reviews");
    }

    [Fact]
    public async Task AfterASwitchToASiteWhereThePluginIsEnabledItsPageLoadsTheHalf()
    {
        Management.AddSite(Shop, "Shop", "shop", isDefault: true);
        Management.Grant(Shop, ["schema.read", Permission]);
        Management.Plugins[Shop] = [Plugin("reviews", enabled: true)];
        var app = Load(enabled: false, route: "reviews");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Page not found"));
        loader.Loads.ShouldBe(0);

        await app.InvokeAsync(() => Context.SwitchSiteAsync(Shop));

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));
        loader.Loads.ShouldBe(1);
    }

    [Fact]
    public void ADeepLinkWhoseFirstReadOfThePluginsFailedShowsThePageOnceARetryReadsThemWithoutANavigation()
    {
        var failing = true;
        Management.Answer = (method, path) => failing && path == "plugins" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        var app = Load(enabled: true, route: "reviews", ready: false);
        app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Failed));
        loader.Loads.ShouldBe(0);
        failing = false;

        app.Settle();
        app.FindAll("main button").Single(button => button.TextContent.Trim() == "Try again").Click();

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"), TimeSpan.FromSeconds(10));
        var history = Services.GetRequiredService<BunitNavigationManager>().History;
        history.Where(entry => entry.Options.ReplaceHistoryEntry).ShouldHaveSingleItem().Uri.ShouldEndWith("reviews");
        HeadingFocuses().ShouldBe(0);
        loader.Loads.ShouldBe(1);
    }

    [Fact]
    public async Task APageAnsweredNoAccessIsShownWhenALocaleWhoseAccessGrantsItIsChosenWhileTheShellStaysReady()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.Grant(MainSite, ["schema.read", Permission]);
        Management.LocaleAccess[(MainSite, "fr")] = Management.Access[MainSite];
        var app = Load(enabled: true, route: "reviews", permitted: false);
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("No access"));

        await app.InvokeAsync(() => Context.UseLocaleAsync("fr"));

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"), TimeSpan.FromSeconds(10));
        Context.Status.ShouldBe(ShellStatus.Ready);
        HeadingFocuses().ShouldBe(0);
        loader.Loads.ShouldBe(1);
    }

    [Fact]
    public async Task ADeepLinkAnsweredDuringASiteSwitchMadeOutsideTheSwitcherShowsThePageOnceTheSwitchHasRead()
    {
        Management.AddSite(Shop, "Shop", "shop");
        Management.Grant(Shop, ["schema.read", Permission]);
        Management.Plugins[Shop] = [Plugin("reviews", enabled: true)];
        var app = Load(enabled: false);
        var held = Management.HoldSite[Shop] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task switching = null!;
        await app.InvokeAsync(() => { switching = Context.SwitchSiteAsync(Shop); });
        await app.InvokeAsync(() => Navigation.NavigateTo("reviews"));
        Plugins.Gate("reviews").ShouldBe(PluginPageGate.NotFound);
        loader.Loads.ShouldBe(0);

        held.SetResult();

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"), TimeSpan.FromSeconds(10));
        switching.IsCompletedSuccessfully.ShouldBeTrue();
        loader.Loads.ShouldBe(1);
    }

    [Fact]
    public async Task TheRegistriesAnswerAFieldTypeOfTheHalfOnceTheyHaveLoadedIt()
    {
        Load(enabled: true);
        var editors = Services.GetRequiredService<FieldEditorRegistry>();
        var cells = Services.GetRequiredService<ListCellRegistry>();
        var filters = Services.GetRequiredService<ListFilterRegistry>();
        var rating = new SchemaFieldDescription { Name = "stars", Type = "rating", Validation = new(), Settings = [] };

        editors.Find("rating").ShouldBeNull();
        cells.CellFor("rating").ShouldBe(typeof(TextListCell));
        cells.Shows(rating).ShouldBeTrue();
        filters.Find(rating).ShouldBeNull();
        loader.Loads.ShouldBe(0);

        (await editors.FindAsync("rating", Token)).ShouldNotBeNull().Editor.ShouldBe(typeof(RatingEditor));
        (await cells.CellForAsync("rating", Token)).ShouldBe(typeof(RatingCell));
        (await filters.FindAsync(rating, Token)).ShouldNotBeNull().Operators.ShouldBe([FilterOperator.Equal, FilterOperator.GreaterThan]);
        editors.Find("rating").ShouldNotBeNull().Editor.ShouldBe(typeof(RatingEditor));
        loader.Loads.ShouldBe(1);
    }

    [Fact]
    public async Task WhileThePluginIsDisabledTheRegistriesKnowNoneOfItsFieldTypesAndLoadNothing()
    {
        Load(enabled: false);
        var rating = new SchemaFieldDescription { Name = "stars", Type = "rating", Validation = new(), Settings = [] };

        (await Services.GetRequiredService<FieldEditorRegistry>().FindAsync("rating", Token)).ShouldBeNull();
        (await Services.GetRequiredService<ListCellRegistry>().CellForAsync("rating", Token)).ShouldBe(typeof(TextListCell));
        Services.GetRequiredService<ListCellRegistry>().Shows(rating).ShouldBeFalse();
        (await Services.GetRequiredService<ListFilterRegistry>().FindAsync(rating, Token)).ShouldBeNull();
        loader.Loads.ShouldBe(0);
    }

    [Fact]
    public async Task AServiceOfAHalfIsFoundByItsInterfaceAndLoadsTheHalf()
    {
        Load(enabled: true);
        var services = Services.GetRequiredService<IAdminPluginServices>();

        var picker = await services.FindAsync<IMediaPicker>(Token);

        picker.ShouldBeOfType<SampleMediaPicker>();
        (await services.FindAsync<IMediaPicker>(Token)).ShouldBeSameAs(picker);
        (await services.FindAsync<IRelationPicker>(Token)).ShouldBeNull();
        loader.Loads.ShouldBe(1);
    }

    [Fact]
    public async Task NoServiceIsFoundOfADisabledPlugin()
    {
        Load(enabled: false);

        (await Services.GetRequiredService<IAdminPluginServices>().FindAsync<IMediaPicker>(Token)).ShouldBeNull();
        loader.Loads.ShouldBe(0);
    }

    [Fact]
    public void AHalfThatFailsToLoadShowsAnErrorWithARetryThatLoadsItAgain()
    {
        loader.Failures = 1;

        var app = Load(enabled: true, route: "reviews");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("This page could not load"));
        app.Settle();
        app.FindAll("main button").Single(button => button.TextContent.Trim() == "Try again").Click();
        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));
        loader.Loads.ShouldBe(2);
    }

    [Fact]
    public async Task TwoFirstUsesAtOnceLoadTheHalfAndRunConfigureOnce()
    {
        loader.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = Load(enabled: true);

        // On the renderer's dispatcher, as a component asks, so that no wait of the test holds their continuations.
        Task<IMediaPicker?> picker = null!;
        Task<FieldEditorRegistration?> editor = null!;
        await app.InvokeAsync(() =>
        {
            picker = Services.GetRequiredService<IAdminPluginServices>().FindAsync<IMediaPicker>(Token).AsTask();
            editor = Services.GetRequiredService<FieldEditorRegistry>().FindAsync("rating", Token).AsTask();
        });
        Navigation.NavigateTo("reviews");
        loader.Gate.SetResult();

        (await picker).ShouldBeOfType<SampleMediaPicker>();
        (await editor).ShouldNotBeNull();
        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));
        loader.Loads.ShouldBe(1);
        ReviewsAdminPlugin.ConfiguredFor(Services.GetRequiredService<ListFilterRegistry>()).ShouldBe(1);
    }

    // Every order of three first uses, a service, a field editor and the router's navigation to the half's page, with the
    // held load ending after the first, the second or the third.
    public static TheoryData<string> Orders()
    {
        string[][] uses = [["service", "editor", "page"], ["service", "page", "editor"], ["editor", "service", "page"], ["editor", "page", "service"], ["page", "service", "editor"], ["page", "editor", "service"]];
        return [.. uses.SelectMany(order => Enumerable.Range(1, 3).Select(end => string.Join(',', order[..end].Append("end").Concat(order[end..]))))];
    }

    [Theory]
    [MemberData(nameof(Orders))]
    public async Task FirstUsesInAnyOrderAroundTheEndOfTheLoadLoadTheHalfAndRunConfigureOnce(string order)
    {
        loader.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = Load(enabled: true);
        Task<IMediaPicker?> picker = null!;
        List<Task> started = [];

        foreach (var step in order.Split(','))
        {
            if (step == "end")
            {
                loader.Gate.SetResult();
                await Task.WhenAll(started);
                Plugins.IsLoaded(Sample).ShouldBeTrue();
                continue;
            }

            // Each on the renderer's dispatcher, as a component or the router asks.
            await app.InvokeAsync(() => started.Add(step switch
            {
                "service" => picker = Services.GetRequiredService<IAdminPluginServices>().FindAsync<IMediaPicker>(Token).AsTask(),
                "editor" => Services.GetRequiredService<FieldEditorRegistry>().FindAsync("rating", Token).AsTask(),
                _ => Plugins.NavigateAsync("reviews", Token),
            }));
            loader.Loads.ShouldBe(1);
        }

        await Task.WhenAll(started);
        (await picker).ShouldBeOfType<SampleMediaPicker>();
        loader.Loads.ShouldBe(1);
        ReviewsAdminPlugin.ConfiguredFor(Services.GetRequiredService<ListFilterRegistry>()).ShouldBe(1);
    }

    [Fact]
    public async Task AFailedLoadIsKeptUntilTheNextNavigationAndAServiceOfTheHalfThenThrows()
    {
        loader.Failures = 1;
        Load(enabled: true);
        var services = Services.GetRequiredService<IAdminPluginServices>();
        var editors = Services.GetRequiredService<FieldEditorRegistry>();

        await Should.ThrowAsync<InvalidOperationException>(services.FindAsync<IMediaPicker>(Token).AsTask());
        await Should.ThrowAsync<HttpRequestException>(editors.FindAsync("rating", Token).AsTask());
        await Should.ThrowAsync<InvalidOperationException>(services.FindAsync<IMediaPicker>(Token).AsTask());
        loader.Loads.ShouldBe(1);

        Navigation.NavigateTo("system/plugins");

        (await services.FindAsync<IMediaPicker>(Token)).ShouldBeOfType<SampleMediaPicker>();
        loader.Loads.ShouldBe(2);
    }

    [Fact]
    public void ProviderOfATypeOutsideALoadedHalfFails()
    {
        Load(enabled: true);

        Should.Throw<InvalidOperationException>(() => Plugins.ProviderOf(typeof(ReviewsPage)));
        Should.Throw<InvalidOperationException>(() => Plugins.ProviderOf(typeof(AdminApp)));
    }

    [Fact]
    public void APageTheRendererCannotCreateShowsAnErrorInTheLayoutAndTheRestOfTheAdminWorks()
    {
        var app = Load(enabled: true, route: "reviews/misinjected");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("This page could not be shown"));
        NotCreated().ShouldBe([$"{typeof(MisinjectedPage).FullName}.Api"]);

        Navigation.NavigateTo("reviews");

        app.WaitForAssertion(() => app.Find("main .fl-card dd").TextContent.ShouldBe("0"));
    }

    // A half has the user's formats through the contract (spec 4.17): the moment of the page in the time zone and the culture
    // of dates of the preferences.
    [Fact]
    public void APageOfAHalfShowsAMomentInTheUsersTimeZoneThroughTheContract()
    {
        Management.Preferences = new JsonObject { ["culture"] = null, ["timeZone"] = "Pacific/Kiritimati", ["dateFormat"] = "de-DE", ["numberFormat"] = null };

        var app = Load(enabled: true, route: "reviews/0193a1b2-0000-7000-8000-00000000a001");

        var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Kiritimati");
        var expected = TimeZoneInfo.ConvertTime(ReviewPage.Written, zone).DateTime.ToString("g", System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
        app.WaitForAssertion(() => app.Find("main .review-written time").TextContent.ShouldBe(expected));
        app.Find("main .review-written").TextContent.ShouldEndWith("Pacific/Kiritimati");
    }

    // Blazor keeps the page from one of its routes to the other, with its handle of IUnsavedChanges and its changes.
    [Fact]
    public async Task AFormThatSurvivesALeaveIsAskedAboutAgain()
    {
        var app = Load(enabled: true, route: "reviews/new", also: ["reviews.notes.create"]);
        app.WaitForAssertion(() => app.Find("main .review-note"));
        app.Find("main .review-note").Input("Good");
        GuardsTheTab().ShouldBe(true);

        var pages = Services.GetRequiredService<BunitNavigationManager>();
        Navigation.NavigateTo("reviews/0193a1b2-0000-7000-8000-00000000a001");
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        await pages.EndedByAsync(() => Leave(app));

        // bUnit ends the navigation the question held off the renderer's thread, so the router does not draw it (NavigationEnd);
        // the same address again, which nothing asks about, draws the page.
        Navigation.NavigateTo("reviews/0193a1b2-0000-7000-8000-00000000a001");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Review"));
        app.Find("main .review-note").GetAttribute("value").ShouldBe("Good");

        app.WaitForAssertion(() => GuardsTheTab().ShouldBe(true));
        Navigation.NavigateTo("reviews/new");
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        await pages.EndedByAsync(() => Leave(app));
        Navigation.NavigateTo("reviews/new");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("New review"));

        app.WaitForAssertion(() => GuardsTheTab().ShouldBe(true));
        app.Find("main .review-note").Input("");
        GuardsTheTab().ShouldBe(false);
    }

    [Theory]
    [InlineData("reviews", "FluentCMS.Admin.Plugins.Sample.ReviewsPage")]
    [InlineData("reviews/new", "FluentCMS.Admin.Plugins.Sample.ReviewPage")]
    [InlineData("Reviews/0193a1b2-0000-7000-8000-00000000a001?tab=1", "FluentCMS.Admin.Plugins.Sample.ReviewPage")]
    [InlineData("reviews/a/b", null)]
    public void ARouteMatchesThePageOfItsTemplate(string route, string? type) =>
        AdminPluginRoutes.Match(Sample.Pages, route)?.Type.ShouldBe(type);

    [Fact]
    public void TheMoreLiteralTemplateWins() =>
        AdminPluginRoutes.Match(Sample.Pages, "reviews/new")!.Permission.ShouldBe("reviews.notes.create");

    private object? GuardsTheTab() => OnRenderer(() => Document.Invocations.Last(call => call.Identifier == "guardUnload").Arguments[0]);

    private bool Asks(IRenderedComponent<AdminApp> app) => OnRenderer(() => UnsavedDialog(app).Instance.Open);

    private static void Leave(IRenderedComponent<AdminApp> app)
    {
        app.Settle();
        app.InvokeAsync(() => UnsavedDialog(app).FindAll("footer button").Single(button => button.TextContent.Trim() == "Leave").Click()).GetAwaiter().GetResult();
    }

    private static IRenderedComponent<FlDialog> UnsavedDialog(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == "unsaved-changes-dialog");

    // The property each logged problem of a class the renderer cannot create names, once it points to ProviderOf.
    private List<string> NotCreated() =>
    [
        .. log.Entries.Where(entry => entry.Event == "PluginComponentNotCreated").Select(entry =>
        {
            entry.Message.ShouldContain("IAdminPluginServices.ProviderOf");
            var start = entry.Message.IndexOf(": ", StringComparison.Ordinal) + 2;
            return entry.Message[start..entry.Message.IndexOf(' ', start)];
        }),
    ];

    private IRenderedComponent<AdminApp> Load(bool enabled, string route = "", bool catalog = true, bool permitted = true, bool ready = true, AdminPluginManifest? manifest = null, string[]? also = null, string[]? plugins = null)
    {
        if (catalog)
        {
            Services.AddSingleton(new AdminPluginCatalog([manifest ?? Sample], []));
        }

        Services.AddSingleton<ILogger<AdminPlugins>>(log);
        Services.AddScoped<IAdminAssemblyLoader>(_ => loader);
        Management.Grant(MainSite, [.. permitted ? ["schema.read", Permission] : (string[])["schema.read"], .. also ?? []]);
        Management.Plugins[MainSite] = [.. (plugins ?? ["reviews"]).Select(name => Plugin(name, enabled))];
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        if (ready)
        {
            app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Ready));
        }

        app.Settle();
        return app;
    }

    private sealed class CapturingLogger : ILogger<AdminPlugins>
    {
        public List<(string? Event, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries)
            {
                Entries.Add((eventId.Name, formatter(state, exception)));
            }
        }
    }

    // The assembly of the sample half is in the test's process already, so a load only counts, or fails as often as asked.
    private sealed class CountingLoader : IAdminAssemblyLoader
    {
        public int Loads { get; private set; }

        public int Failures { get; set; }

        // A load waits for it while set, so that several uses meet one load in progress.
        public TaskCompletionSource? Gate { get; set; }

        public async Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken)
        {
            Loads++;
            await (Gate?.Task ?? Task.CompletedTask);
            await Task.Yield();
            if (Failures > 0)
            {
                Failures--;
                throw new HttpRequestException("The half's file did not download.");
            }

            assemblyName.ShouldBe("FluentCMS.Admin.Plugins.Sample");
            return typeof(ReviewsAdminPlugin).Assembly;
        }
    }
}
