using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Administration.Common;
using FluentCMS.Admin.Administration.Users;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Users;

// The invitation of the users page (decided in slice S4, A3, A9): what it sends, and each refusal, which keeps the dialog
// open and says why where it belongs.
public sealed class InvitationTests : UsersTestContext
{
    [Fact]
    public void AnInvitationSendsTheTrimmedAddressAndTheRolesChosenAndClosesWithAToast()
    {
        var app = Open();

        Type(app, "  new@example.com ");
        Choose(app, Editor, Author);
        Send(app);

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "invite-dialog").Instance.Open).ShouldBeFalse());
        var sent = JsonNode.Parse(Bodies(HttpMethod.Post, "invitations").ShouldHaveSingleItem()!)!;
        sent["email"]!.GetValue<string>().ShouldBe("new@example.com");
        sent["roleIds"]!.AsArray().Select(role => role!.GetValue<Guid>()).ShouldBe([Editor, Author]);
        Toasts(app).ShouldContain("An invitation was sent to new@example.com.");
        app.WaitForAssertion(() => app.Find("nav .fl-tabs__tab[href='users?tab=invitations'] .fl-tabs__count").TextContent.ShouldBe("1"));
    }

    [Fact]
    public void AnInvitationWithoutARoleSendsNone()
    {
        var app = Open();

        Type(app, "new@example.com");
        Send(app);

        app.WaitForAssertion(() => Bodies(HttpMethod.Post, "invitations").ShouldHaveSingleItem());
        JsonNode.Parse(Bodies(HttpMethod.Post, "invitations")[0]!)!["roleIds"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public void AnInvitationWithoutAnAddressIsNotSent()
    {
        var app = Open();

        Type(app, "   ");
        Send(app);

        app.WaitForAssertion(() => FieldError(app).ShouldBe("Enter the email address to send the invitation to."));
        Bodies(HttpMethod.Post, "invitations").ShouldBeEmpty();
        OnRenderer(() => Dialog(app, "invite-dialog").Instance.Open).ShouldBeTrue();
    }

    [Theory]
    [InlineData("FCMS3002", "email", "This is not a valid email address.")]
    [InlineData("FCMS3003", null, "A user has this email address already.")]
    public void AnAddressTheServerRefusesIsSaidUnderTheField(string code, string? path, string text)
    {
        Management.Answer = (method, route) => method == HttpMethod.Post && route == "invitations" ? Problem(HttpStatusCode.BadRequest, code, path) : null;
        var app = Open();

        Type(app, "jonas@example.com");
        Send(app);

        app.WaitForAssertion(() => FieldError(app).ShouldBe(text));
        OnRenderer(() => Dialog(app, "invite-dialog").Instance.Open).ShouldBeTrue();
        Alert(Dialog(app, "invite-dialog").Find("dialog")).ShouldBeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "FCMS3103", "Not sent: a role of the invitation, or of a pending invitation to this address, gives a permission you do not hold. Sending an invitation needs every grant of its roles.")]
    [InlineData(HttpStatusCode.InternalServerError, "FCMS0001", "The invitation could not be sent. Try again.")]
    public void ARefusalOfTheInvitationIsTheAlertOfTheDialogAndKeepsWhatWasTyped(HttpStatusCode status, string code, string text)
    {
        Management.Answer = (method, route) => method == HttpMethod.Post && route == "invitations" ? Problem(status, code) : null;
        var app = Open();

        Type(app, "new@example.com");
        Choose(app, Editor);
        Send(app);

        app.WaitForAssertion(() => Alert(Dialog(app, "invite-dialog").Find("dialog")).ShouldBe(text));
        OnRenderer(() => Dialog(app, "invite-dialog").Instance.Open).ShouldBeTrue();
        app.Find("#invite-email").GetAttribute("value").ShouldBe("new@example.com");
        OnRenderer(() => app.FindComponent<RoleCombobox>().Instance.Value).ShouldBe([Editor]);
    }

    [Fact]
    public void ARoleThatNoLongerExistsClearsTheRolesAndReadsThemAgain()
    {
        Management.Answer = (method, route) => method == HttpMethod.Post && route == "invitations" ? Problem(HttpStatusCode.BadRequest, "FCMS3004", "roleIds") : null;
        var app = Open();
        var reads = Management.Count("roles");

        Type(app, "new@example.com");
        Choose(app, Editor);
        Send(app);

        app.WaitForAssertion(() => Alert(Dialog(app, "invite-dialog").Find("dialog")).ShouldBe("Not sent: one of the roles no longer exists. Choose the roles again."));
        app.WaitForAssertion(() => OnRenderer(() => app.FindComponent<RoleCombobox>().Instance.Value).ShouldBeEmpty());
        Management.Count("roles").ShouldBe(reads + 1);
    }

    // A role gone reads the roles again past a read that runs, and the older read ending does not let "Try again" start a
    // third beside the newer one (#3986).
    [Fact]
    public async Task ARoleGoneWhileTheRolesAreReadStartsANewReadThatTheOlderOneDoesNotEnd()
    {
        Management.Answer = (method, route) => method == HttpMethod.Post && route == "invitations" ? Problem(HttpStatusCode.BadRequest, "FCMS3004", "roleIds") : null;
        var app = Open();
        var reads = Management.Count("roles");
        Type(app, "new@example.com");
        Choose(app, Editor);
        var (older, newer) = (new TaskCompletionSource(), new TaskCompletionSource());
        var held = 0;
        Management.HoldPath = path => path == "/api/management/v1/roles" ? (Interlocked.Increment(ref held) == 1 ? older.Task : newer.Task) : null;
        var retry = OnRenderer(() => app.FindComponent<InviteDialog>().Instance.OnRetryRoles);
        var running = app.InvokeAsync(() => retry.InvokeAsync());
        app.WaitForAssertion(() => Management.Count("roles").ShouldBe(reads + 1));

        Send(app);
        app.WaitForAssertion(() => Management.Count("roles").ShouldBe(reads + 2));
        older.SetResult();
        await running;
        await app.InvokeAsync(() => { _ = retry.InvokeAsync(); });

        newer.SetResult();
        app.WaitForAssertion(() => app.FindComponent<RoleCombobox>());
        Management.Count("roles").ShouldBe(reads + 2);
    }

    [Fact]
    public void CancelDropsWhatWasTypedWithoutAQuestion()
    {
        var app = Open();
        Type(app, "new@example.com");

        Button(Dialog(app, "invite-dialog").Find("dialog"), "Cancel").Click();

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "invite-dialog").Instance.Open).ShouldBeFalse());
        app.Settle();
        Button(app.Find(".fl-page-header__actions"), "Invite a user").Click();
        app.WaitForAssertion(() => app.Find("#invite-email").GetAttribute("value").ShouldBeNullOrEmpty());
    }

    // Back, or a link, takes the open dialog away with its page, so a typed address asks first (#3610).
    [Fact]
    public async Task LeavingThePageWithATypedAddressAsksAndStayingKeepsIt()
    {
        var app = Open();
        Type(app, "new@example.com");

        await app.InvokeAsync(() => Navigation.NavigateTo("roles"));

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "invite-leave-dialog").Instance.Open).ShouldBeTrue());
        app.Settle();
        Button(Dialog(app, "invite-leave-dialog").Find("dialog"), "Keep editing").Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "invite-leave-dialog").Instance.Open).ShouldBeFalse());
        Navigation.Uri.ShouldEndWith("/users");
        app.Find("#invite-email").GetAttribute("value").ShouldBe("new@example.com");
    }

    // Once the dialog holds nothing, the guard lets go of navigation, so Back is not held by a question that no longer asks.
    [Fact]
    public async Task AfterKeepEditingAndCancelLeavingAsksNothing()
    {
        var app = Open();
        var clean = await Guards(app);
        Type(app, "new@example.com");
        await app.InvokeAsync(() => Navigation.NavigateTo("roles"));
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "invite-leave-dialog").Instance.Open).ShouldBeTrue());
        app.Settle();
        Button(Dialog(app, "invite-leave-dialog").Find("dialog"), "Keep editing").Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "invite-leave-dialog").Instance.Open).ShouldBeFalse());
        app.Settle();
        Button(Dialog(app, "invite-dialog").Find("dialog"), "Cancel").Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "invite-dialog").Instance.Open).ShouldBeFalse());
        (await Guards(app)).ShouldBe(clean);

        await app.InvokeAsync(() => Navigation.NavigateTo("roles"));

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/roles"));
    }

    [Fact]
    public async Task TryAgainOnTheRolesWhileTheyAreReadStartsNoSecondRead()
    {
        Management.Answer = (method, route) => method == HttpMethod.Get && route == "roles" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null;
        var app = Load("users");
        app.WaitForAssertion(() => app.FindAll("tbody th").Count.ShouldBe(2));
        app.Settle();
        Button(app.Find(".fl-page-header__actions"), "Invite a user").Click();
        app.WaitForAssertion(() => Management.Count("roles").ShouldBe(1));
        var dialog = app.FindComponent<InviteDialog>();
        app.WaitForAssertion(() => OnRenderer(() => dialog.Instance.RolesFailed).ShouldBeTrue());
        Management.Answer = null;
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path == "/api/management/v1/roles" ? held.Task : null;

        await app.InvokeAsync(async () =>
        {
            var retry = OnRenderer(() => dialog.Instance.OnRetryRoles);
            var first = retry.InvokeAsync();
            var second = retry.InvokeAsync();
            held.SetResult();
            await Task.WhenAll(first, second);
        });

        Management.Count("roles").ShouldBe(2);
        app.WaitForAssertion(() => app.FindComponent<RoleCombobox>());
    }

    [Fact]
    public void TheTabUsersReadsTheRolesOnlyWhenTheInvitationOpens()
    {
        var app = Load("users");
        app.WaitForAssertion(() => app.FindAll("tbody th").Count.ShouldBe(2));
        Management.Count("roles").ShouldBe(0);

        app.Settle();
        Button(app.Find(".fl-page-header__actions"), "Invite a user").Click();

        app.WaitForAssertion(() => app.FindComponent<RoleCombobox>());
        Management.Count("roles").ShouldBe(1);
    }

    private Bunit.IRenderedComponent<AdminApp> Open()
    {
        var app = Load("users");
        app.WaitForAssertion(() => app.FindAll("tbody th").Count.ShouldBe(2));
        app.Settle();
        Button(app.Find(".fl-page-header__actions"), "Invite a user").Click();
        app.WaitForAssertion(() => app.FindComponent<RoleCombobox>());
        return app;
    }

    private static void Type(Bunit.IRenderedComponent<AdminApp> app, string text) => app.Find("#invite-email").Input(text);

    // The location-changing handlers registered with the navigation, read from Blazor's private list as the content form's tests do.
    private Task<int> Guards(Bunit.IRenderedComponent<AdminApp> app)
    {
        var handlers = typeof(NavigationManager).GetField("_locationChangingHandlers", BindingFlags.Instance | BindingFlags.NonPublic)
            .ShouldNotBeNull("NavigationManager no longer has _locationChangingHandlers; count the handlers another way.");
        return app.InvokeAsync(() => handlers.GetValue(Navigation).ShouldBeAssignableTo<System.Collections.ICollection>().ShouldNotBeNull().Count);
    }

    // The combobox's own list is driven by the library's script, so the roles are chosen as it hands them to its host.
    private static void Choose(Bunit.IRenderedComponent<AdminApp> app, params Guid[] roles)
    {
        var box = app.FindComponent<RoleCombobox>();
        box.InvokeAsync(() => box.Instance.ValueChanged.InvokeAsync(roles));
    }

    private static void Send(Bunit.IRenderedComponent<AdminApp> app) => app.Find("#invite-form").Submit();

    private static string? FieldError(Bunit.IRenderedComponent<AdminApp> app) =>
        app.Find("#invite-email").Closest(".fl-field")!.QuerySelector(".fl-field__error")?.TextContent.Trim();
}
