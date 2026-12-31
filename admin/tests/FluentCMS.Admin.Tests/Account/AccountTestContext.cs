using System.Reflection;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Administration.Account;
using FluentCMS.Admin.Administration.Common;
using FluentCMS.Admin.Authentication;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace FluentCMS.Admin.Tests.Account;

// The account page (A-09; admin/design/account*.html) against the fake Management API, with the resources as they ship. It is
// a page of the administration assembly, which the shell loads on its first visit (A-41).
public abstract class AccountTestContext : AdminTestContext
{
    protected AccountTestContext() => UseNeutralResources();

    protected NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private SignedInTestSession Session => (SignedInTestSession)Services.GetRequiredService<IAdminSession>();

    // The routes the page asked the session to sign in again to come back to.
    protected List<string?> SignIns => Session.SignIns;

    // The routes the page asked the session to sign in again to on the login page, to come back to.
    protected List<string?> Reauthentications => Session.Reauthentications;

    // The addresses the page asked the session to leave for to change the password.
    protected List<string> PasswordChanges => Session.PasswordChanges;

    // The authorization server cannot be reached when the page signs in again.
    protected void FailSignIn() => Session.SignInError = new HttpRequestException("The authorization server did not answer.");

    protected static JsonObject Status(bool enabled, int left, bool required = false, bool pending = false) => new()
    {
        ["enabled"] = enabled,
        ["required"] = required,
        ["pending"] = pending,
        ["recoveryCodesLeft"] = left,
    };

    // Waits until every card of the page has read.
    private protected IRenderedComponent<AdminApp> Load(string route = AccountPage.Route)
    {
        Services.AddScoped<IAdminAssemblyLoader>(_ => new AdministrationLoader());
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() =>
        {
            app.Find("main h1").TextContent.ShouldBe("Your account");
            app.FindAll("main [role=status] .fl-icon--spin, main [aria-busy=true]").ShouldBeEmpty();
        });
        app.Settle();
        return app;
    }

    private protected static IElement Card(IRenderedComponent<AdminApp> app, string heading) =>
        app.FindAll("section.fl-card").Single(card => card.QuerySelector("h2")?.TextContent == heading);

    private protected static string? Alert(IElement scope) => scope.QuerySelector(".fl-alert")?.TextContent.Trim();

    // The buttons of a scope by their whole accessible text, the hidden part too.
    private protected static string[] Buttons(IElement scope) =>
        [.. scope.QuerySelectorAll("button, a.fl-button").Select(button => button.TextContent.Trim())];

    private protected static IElement Button(IElement scope, string name) =>
        scope.QuerySelectorAll("button, a.fl-button").Single(button => button.TextContent.Trim() == name);

    private protected static IElement Dialog(IRenderedComponent<AdminApp> app, string id) => app.Find($"dialog#{id}");

    private protected static string[] Toasts(IRenderedComponent<AdminApp> app) => [.. app.FindAll(".fl-toast__title").Select(toast => toast.TextContent.Trim())];

    // The panel of each tab, in the page's order, and whether it shows.
    private protected static IElement Shown(IRenderedComponent<AdminApp> app) =>
        app.FindAll("main .fl-app-shell__page > div.fl-stack").Single(panel => !panel.HasAttribute("hidden"));

    // The administration assembly is in the test's process already, so its load completes at once and Render returns with the
    // page drawn. After a load that yields, the thread pool draws the page, its several hundred time zones among it, while
    // the timeout of the wait for it runs.
    private sealed class AdministrationLoader : IAdminAssemblyLoader
    {
        public Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken) =>
            assemblyName == AdministrationAreas.AssemblyName ? Task.FromResult(typeof(CommonResources).Assembly)
                : throw new InvalidOperationException($"{assemblyName} is not an assembly of this test.");
    }
}
