using Bunit;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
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
    public void AConfirmedLeaveGoesOnAndGivesEveryFormUp()
    {
        var app = Load();
        Track(app, () => true);
        Track(app, () => true);

        Navigation.NavigateTo("system/plugins");
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        Press(app, "Leave");

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/system/plugins"));
        app.WaitForAssertion(() => IsTracking.ShouldBeFalse());
        Asks(app).ShouldBeFalse();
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

        Navigation.NavigateTo("system/plugins");
        app.WaitForAssertion(() => Asks(app).ShouldBeTrue());
        IsTracking.ShouldBeTrue();
        Navigation.Uri.ShouldBe(Navigation.BaseUri);
    }

    [Fact]
    public void ASiteSwitchAsksAndAConfirmedOneGivesTheFormsUp()
    {
        Management.AddSite(Shop, "Shop", "shop");
        var app = Load();
        Track(app, () => true);

        app.FindAll("#site-menu [role=menuitemradio]").Single(item => item.TextContent.Contains("Shop", StringComparison.Ordinal)).Click();
        var dialog = Dialog(app, "switch-site-dialog");
        OnRenderer(() => dialog.Instance.Open).ShouldBeTrue();
        dialog.FindAll("button").Single(button => button.TextContent.Trim() == "Switch site").Click();

        app.WaitForAssertion(() => Context.Site!.Id.ShouldBe(Shop));
        Navigation.NavigateTo("system/plugins");
        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/system/plugins"));
        Asks(app).ShouldBeFalse();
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
}
