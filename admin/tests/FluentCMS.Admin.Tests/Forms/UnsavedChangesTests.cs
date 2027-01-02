using System.Collections.Concurrent;
using Bunit;
using Bunit.TestDoubles;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Forms;

// IUnsavedChanges as a page of an admin half uses it: every tracked form counts, one question is asked for all of them in
// the admin's dialog, and nothing is asked once the forms are saved or gone.
public sealed class UnsavedChangesTests : AdminTestContext
{
    private static readonly Guid Shop = new("0193a1b2-0000-7000-8000-00000000a002");

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private AdminContext Context => Services.GetRequiredService<AdminContext>();

    private bool IsTracking => Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms;

    [Fact]
    public void TwoFormsAskOnceUntilBothAreGone()
    {
        var app = Load();
        var page = Track(app, () => true);
        var drawer = Track(app, () => true);
        GuardsTheTab().ShouldBe(true);

        app.InvokeAsync(page.Dispose);
        app.InvokeAsync(page.Dispose);
        Navigation.NavigateTo("system/plugins");

        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        Press(app, "Keep editing");
        app.WaitForAssertion(() => Asks(app).ShouldBeFalse());
        Navigation.Uri.ShouldBe(Navigation.BaseUri);
        GuardsTheTab().ShouldBe(true);

        app.InvokeAsync(drawer.Dispose);
        GuardsTheTab().ShouldBe(false);
        Navigation.NavigateTo("system/plugins");

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/system/plugins"));
        Asks(app).ShouldBeFalse();
    }

    [Fact]
    public async Task AConfirmedLeaveGoesOnAndGivesEveryFormUp()
    {
        var app = Load();
        Track(app, () => true);
        Track(app, () => true);

        Navigation.NavigateTo("system/plugins");
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        await Services.GetRequiredService<BunitNavigationManager>().EndedByAsync(() => Press(app, "Leave"));

        Navigation.Uri.ShouldEndWith("/system/plugins");
        app.WaitForAssertion(() => OnRenderer(() => Document.Invocations.Count(call => call.Identifier == "guardUnload" && call.Arguments[0] is false)).ShouldBe(1));
        app.WaitForAssertion(() => Asks(app).ShouldBeFalse());
    }

    // The signed address of a private file answers a download, which leaves the page as it is.
    [Fact]
    public async Task ALeaveThatStartsADownloadKeepsTheFormsTracked()
    {
        var app = Load();
        Track(app, () => true);

        Navigation.NavigateTo("https://files.example.com/signed", forceLoad: true);
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        var pages = Services.GetRequiredService<BunitNavigationManager>();
        var ended = pages.Records().Length;
        Press(app, "Leave");
        await pages.EndedAsync(ended, NavigationState.Succeeded);

        OnRenderer(() => Document.Invocations.Count(call => call.Identifier == "passUnload")).ShouldBe(1);
        IsTracking.ShouldBeTrue();
        GuardsTheTab().ShouldBe(true);
        Navigation.NavigateTo("system/plugins");
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
    }

    // A page that redirects as it starts does so before it is drawn, which is part of the leave the user confirmed; the
    // page before may be drawn again meanwhile.
    [Fact]
    public async Task AFormTheUserLeftIsAskedAboutAgainOnlyOnceTheNextPageIsDrawn()
    {
        Start();
        var changes = Services.GetRequiredService<UnsavedChanges>();
        using var form = changes.Track(() => true);
        var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Navigation.LocationChanged += (_, _) =>
        {
            changes.Moved();
            moved.TrySetResult();
        };
        Navigation.NavigateTo("system/plugins");
        changes.Asking.ShouldBeTrue();
        changes.Answer(true);
        await moved.Task.WaitAsync(TimeSpan.FromSeconds(30), Xunit.TestContext.Current.CancellationToken);

        changes.PageDrawn();
        IsTracking.ShouldBeFalse();
        Navigation.NavigateTo("users");
        changes.Asking.ShouldBeFalse();
        Navigation.Uri.ShouldEndWith("/users");

        changes.PageReady();
        changes.PageDrawn();
        IsTracking.ShouldBeTrue();
        Navigation.NavigateTo("roles");
        changes.Asking.ShouldBeTrue();
    }

    [Fact]
    public void AFormThatCannotSayWhetherItIsChangedIsAskedAboutAndLogged()
    {
        var log = new CapturingLogger();
        Services.AddSingleton<ILogger<UnsavedChanges>>(log);
        var app = Load();
        Track(app, () => throw new InvalidOperationException("The form is gone."));
        Track(app, () => true);

        Navigation.NavigateTo("system/plugins");

        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        Navigation.Uri.ShouldBe(Navigation.BaseUri);
        log.Events.ShouldBe(["UnsavedChangesNotRead"]);
    }

    // A page that saves and goes on in one step has not been drawn since, so its handle is still held.
    [Fact]
    public void AFormWithoutAChangeAtTheMomentOfLeavingIsNotAskedAbout()
    {
        var changed = true;
        var app = Load();
        Track(app, () => changed);

        changed = false;
        Navigation.NavigateTo("system/plugins");

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/system/plugins"));
        Asks(app).ShouldBeFalse();
    }

    [Fact]
    public void AnotherQuestionThatKeepsThePageKeepsTheFormsTracked()
    {
        var app = Load();
        Track(app, () => true);
        var other = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = Navigation.RegisterLocationChangingHandler(async context =>
        {
            await other.Task;
            context.PreventNavigation();
        });

        Navigation.NavigateTo("system/plugins");
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        Press(app, "Leave");
        app.WaitForAssertion(() => Asks(app).ShouldBeFalse());
        other.SetResult();

        // The other question stays open beside this one: a handler that prevents at once closes this one again.
        other = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Navigation.NavigateTo("system/plugins");
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        IsTracking.ShouldBeTrue();
        Navigation.Uri.ShouldBe(Navigation.BaseUri);
    }

    [Fact]
    public void ASiteSwitchAsksAndGivesUpAFormThatGoesWithThePage()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        var page = Track(app, () => true);
        // As the page of the form is dropped while the new site loads.
        Context.Changed += () => page.Dispose();

        SwitchToShop(app);

        IsTracking.ShouldBeFalse();
        Navigation.NavigateTo("system/plugins");
        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/system/plugins"));
        Asks(app).ShouldBeFalse();
    }

    // A form of an overlay, which a site switch does not drop: its handle is held all along.
    [Fact]
    public void AFormThatSurvivesASiteSwitchIsAskedAboutAgain()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        Track(app, () => true);

        SwitchToShop(app);

        app.WaitForAssertion(() => IsTracking.ShouldBeTrue());
        Asks(app).ShouldBeFalse();
        Navigation.NavigateTo("system/plugins");
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
    }

    private void SwitchToShop(IRenderedComponent<AdminApp> app)
    {
        app.FindAll("#site-menu [role=menuitemradio]").Single(item => item.TextContent.Contains("Shop", StringComparison.Ordinal)).Click();
        var dialog = Dialog(app, "switch-site-dialog");
        OnRenderer(() => dialog.Instance.Open).ShouldBeTrue();
        dialog.FindAll("button").Single(button => button.TextContent.Trim() == "Switch site").Click();

        app.WaitForAssertion(() => Context.Site!.Id.ShouldBe(Shop));
        app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Ready));
    }

    private IRenderedComponent<AdminApp> Load()
    {
        UseNeutralResources();
        Start();
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Ready));
        app.Settle();
        return app;
    }

    private IDisposable Track(IRenderedComponent<AdminApp> app, Func<bool> isChanged) =>
        app.InvokeAsync(() => Services.GetRequiredService<IUnsavedChanges>().Track(isChanged)).GetAwaiter().GetResult();

    private bool Asks(IRenderedComponent<AdminApp> app) => OnRenderer(() => Dialog(app, "unsaved-changes-dialog").Instance.Open);

    private static void Press(IRenderedComponent<AdminApp> app, string text)
    {
        app.Settle();
        app.InvokeAsync(() => Dialog(app, "unsaved-changes-dialog").FindAll("footer button").Single(button => button.TextContent.Trim() == text).Click()).GetAwaiter().GetResult();
    }

    private object? GuardsTheTab() => OnRenderer(() => Document.Invocations.Last(call => call.Identifier == "guardUnload").Arguments[0]);

    private static IRenderedComponent<FlDialog> Dialog(IRenderedComponent<AdminApp> app, string id) =>
        app.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == id);

    private sealed class CapturingLogger : ILogger<UnsavedChanges>
    {
        public ConcurrentQueue<string?> Events { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Events.Enqueue(eventId.Name);
    }
}
