using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Users;

// The access of each action on a user, and a role given and taken (spec 4.15; admin/design/users-user.html,
// users-states.html).
public sealed class UserPageTests : UsersTestContext
{
    [Fact]
    public void AnotherUserOffersDeactivateTheResetTheSwitchAndTheRemovalOfEachRole()
    {
        var app = Show(Grace);

        Buttons(Card(app, "Account")).ShouldBe(["Deactivate", "Reset… two-factor sign-in"]);
        app.FindAll("#must-change").ShouldHaveSingleItem();
        Buttons(Card(app, "Roles")).ShouldBe(["Add a role", "Super AdminEvery site", "AuthorMain", "Remove the role Editor"]);
    }

    [Fact]
    public void TheCallersOwnUserIsOfferedNeitherDeactivateNorTheTwoFactorReset()
    {
        var app = Show(Ada);

        Buttons(Card(app, "Account")).ShouldBeEmpty();
        app.FindAll("#must-change").ShouldHaveSingleItem();
    }

    [Fact]
    public void AChangeOfAUserAboveTheCallersReachIsRefusedInTheAccountCard()
    {
        Management.Answer = (method, path) => path.EndsWith("/deactivate", StringComparison.Ordinal) ? Problem(HttpStatusCode.Forbidden, "FCMS3103") : null;
        var app = Show(Grace);

        Button(Card(app, "Account"), "Deactivate").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Account"))
            .ShouldBe("Not changed: the user holds a role that gives a permission you do not hold. A change of a user needs every grant of its roles."));
        UserOf(Grace)["deactivatedAt"].ShouldBeNull();
        app.Find(".fl-page-header__state").TextContent.ShouldContain("Active");
    }

    [Fact]
    public void TheLastSuperAdminIsNeitherDeactivatedNorLosesItsRoleAndEachCardSaysWhy()
    {
        Users.Add(User(new("0193a1b2-0000-7000-8000-0000000000d3"), "omar", [SuperAdmin]));
        Management.Answer = (method, path) =>
            path.EndsWith("/deactivate", StringComparison.Ordinal) || (method == HttpMethod.Delete && path.Contains("/roles/", StringComparison.Ordinal))
                ? Problem(HttpStatusCode.Conflict, "FCMS3052") : null;
        var app = Show(new("0193a1b2-0000-7000-8000-0000000000d3"));

        Button(Card(app, "Account"), "Deactivate").Click();
        app.WaitForAssertion(() => Alert(Card(app, "Account")).ShouldBe("Not changed: this is the last active Super Admin, and the instance would be left without one."));

        app.Settle();
        Button(Card(app, "Roles"), "Remove the role Super Admin").Click();
        app.WaitForAssertion(() => Alert(Card(app, "Roles")).ShouldBe("Not removed: this is the last active Super Admin, and the instance would be left without one."));
        app.FindAll(".fl-sortable-list__content").Select(item => item.TextContent).ShouldBe(["Super Admin"]);
    }

    [Fact]
    public void ARoleIsAddedFromTheMenuAndRemovedAtOnceWithAToastEach()
    {
        var app = Show(Grace);

        Offered(app, "Author").Click();

        app.WaitForAssertion(() => app.FindAll(".fl-sortable-list__content").Select(item => item.TextContent).ShouldBe(["Editor", "Author (Main)"]));
        Bodies(HttpMethod.Put, $"users/{Grace:D}/roles/{Author:D}").ShouldHaveSingleItem();
        Toasts(app).ShouldContain("The role was added.");
        Card(app, "Roles").QuerySelectorAll(".fl-menu__item").Select(item => item.TextContent).ShouldBe(["Super AdminEvery site"]);

        app.Settle();
        Button(Card(app, "Roles"), "Remove the role Editor").Click();

        app.WaitForAssertion(() => app.FindAll(".fl-sortable-list__content").Select(item => item.TextContent).ShouldBe(["Author (Main)"]));
        Bodies(HttpMethod.Delete, $"users/{Grace:D}/roles/{Editor:D}").ShouldHaveSingleItem();
        Toasts(app).ShouldContain("The role Editor was removed.");
        app.WaitForAssertion(() => Card(app, "Roles").QuerySelectorAll(".fl-menu__item").Select(item => item.TextContent).ShouldBe(["Super AdminEvery site", "EditorEvery site"]));
    }

    [Fact]
    public void ARoleAboveTheCallersReachIsRefusedInTheRolesCard()
    {
        Management.Answer = (method, path) => method == HttpMethod.Put && path.Contains("/roles/", StringComparison.Ordinal) ? Problem(HttpStatusCode.Forbidden, "FCMS3103") : null;
        var app = Show(Grace);

        Offered(app, "Super Admin").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Roles")).ShouldBe("Not changed: the role gives a permission you do not hold. Giving or taking a role needs every grant of it."));
        app.FindAll(".fl-sortable-list__content").Select(item => item.TextContent).ShouldBe(["Editor"]);
    }

    // A role change refused as changed meanwhile reads the user again with the page drawn as it stands, not as loading.
    [Fact]
    public void ThePageStaysDrawnWhileTheUserIsReadAgain()
    {
        Management.Answer = (method, path) => method == HttpMethod.Put && path.Contains("/roles/", StringComparison.Ordinal) ? Problem(HttpStatusCode.Conflict, "FCMS3050") : null;
        var app = Show(Grace);
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path == $"/api/management/v1/users/{Grace:D}" ? held.Task : null;
        var reads = Bodies(HttpMethod.Get, $"users/{Grace:D}").Length;

        Offered(app, "Author").Click();

        app.WaitForAssertion(() => Bodies(HttpMethod.Get, $"users/{Grace:D}").Length.ShouldBe(reads + 1));
        app.Settle();
        app.Find("main h1").TextContent.ShouldBe("grace");
        Alert(Card(app, "Roles")).ShouldBe("The roles of the user changed meanwhile; they are shown as they now stand.");
        app.FindAll(".fl-sortable-list__content").Select(item => item.TextContent).ShouldBe(["Editor"]);

        held.SetResult();
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("grace"));
    }

    [Fact]
    public void TheTwoFactorResetAsksFirstAndReadsTheEndedSessionsAgain()
    {
        var app = Show(Grace);

        Button(Card(app, "Account"), "Reset… two-factor sign-in").Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "reset-dialog").Instance.Open).ShouldBeTrue());
        Bodies(HttpMethod.Post, $"users/{Grace:D}/two-factor/reset").ShouldBeEmpty();
        app.Settle();
        Button(Dialog(app, "reset-dialog").Find("dialog"), "Reset two-factor sign-in").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The two-factor sign-in of the user was reset."));
        Bodies(HttpMethod.Post, $"users/{Grace:D}/two-factor/reset").ShouldHaveSingleItem();
        Buttons(Card(app, "Account")).ShouldBe(["Deactivate"]);
        app.WaitForAssertion(() => Bodies(HttpMethod.Get, $"users/{Grace:D}/sessions").Length.ShouldBe(2));
    }

    [Fact]
    public void TheSwitchAsksForAPasswordChangeAtTheNextSignIn()
    {
        var app = Show(Grace);

        app.Find("#must-change").Change(true);

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The user must change its password at its next sign-in."));
        Bodies(HttpMethod.Patch, $"users/{Grace:D}").ShouldBe(["""{"mustChangePassword":true}"""]);
        UserOf(Grace)["mustChangePassword"]!.GetValue<bool>().ShouldBeTrue();
        app.Find("#must-change").HasAttribute("checked").ShouldBeTrue();
    }

    [Fact]
    public void ASessionIsEndedAfterTheQuestion()
    {
        Sessions.Add(new JsonObject { ["id"] = Session, ["clientId"] = "fluentcms-admin", ["clientName"] = "Admin", ["createdAt"] = Created });
        var app = Show(Grace);
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").ShouldHaveSingleItem());
        Card(app, "Sessions").QuerySelector(".fl-sortable-list__item small")!.ClassList.ShouldContain("admin-wrap");

        app.Settle();
        StartingWith(Card(app, "Sessions"), "End the session of Admin").Click();
        Bodies(HttpMethod.Delete, $"users/{Grace:D}/sessions/{Session:D}").ShouldBeEmpty();
        Button(Dialog(app, "sessions-end-session-dialog").Find("dialog"), "End the session").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The session of Admin was ended."));
        Bodies(HttpMethod.Delete, $"users/{Grace:D}/sessions/{Session:D}").ShouldHaveSingleItem();
        app.WaitForAssertion(() => Card(app, "Sessions").TextContent.ShouldContain("The user is signed in nowhere."));
    }

    [Fact]
    public void AllSessionsOfAUserAreEndedAfterAQuestionThatNamesIt()
    {
        Sessions.Add(new JsonObject { ["id"] = Session, ["clientId"] = "fluentcms-admin", ["clientName"] = "Admin", ["createdAt"] = Created });
        Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "shop", ["clientName"] = "Shop", ["createdAt"] = Created });
        var app = Show(Grace);
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").Length.ShouldBe(2));

        app.Settle();
        Button(Card(app, "Sessions"), "End all sessions").Click();
        Bodies(HttpMethod.Delete, $"users/{Grace:D}/sessions").ShouldBeEmpty();
        Dialog(app, "sessions-end-all-dialog").Find("dialog").TextContent.ShouldContain("Every session of grace, in every app, ends at its next request, and every browser is signed out. grace signs in again to go on. The account and its password stay, but a password link mailed earlier no longer works.");
        Button(Dialog(app, "sessions-end-all-dialog").Find("dialog"), "End all sessions").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The sessions of grace were ended."));
        Bodies(HttpMethod.Delete, $"users/{Grace:D}/sessions").ShouldHaveSingleItem();
        app.WaitForAssertion(() => Card(app, "Sessions").TextContent.ShouldContain("The user is signed in nowhere."));
        Card(app, "Sessions").QuerySelectorAll("button").ShouldBeEmpty();
        UserOf(Grace)["deactivatedAt"].ShouldBeNull();
    }

    // Another admin took users.manage from the caller since the shell read its access.
    [Fact]
    public void ACallerWhoLostUsersManageIsOfferedNoEndOfASessionOnceItIsRefused()
    {
        Sessions.Add(new JsonObject { ["id"] = Session, ["clientId"] = "fluentcms-admin", ["clientName"] = "Admin", ["createdAt"] = Created });
        var app = Show(Grace);
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll("button").Length.ShouldBe(2));

        Management.Answer = (method, path) => method == HttpMethod.Delete && path.StartsWith($"users/{Grace:D}/sessions", StringComparison.Ordinal) ? Problem(HttpStatusCode.Forbidden, "FCMS3103") : null;
        Management.Grant(MainSite, ["schema.read", "users.manage"]);
        app.Settle();
        Button(Card(app, "Sessions"), "End all sessions").Click();
        Button(Dialog(app, "sessions-end-all-dialog").Find("dialog"), "End all sessions").Click();

        app.WaitForAssertion(() => app.FindAll("main button").Select(button => button.TextContent.Trim()).ShouldNotContain("End all sessions"));
        app.Find("main h1").TextContent.ShouldBe("No access");
    }

    // The server keeps the session the caller's request came with, so the action shows while another is listed and says so.
    [Fact]
    public void TheCallersOwnUserIsNotOfferedTheEndOfAllSessionsWithThisOneAlone()
    {
        Sessions.Add(new JsonObject { ["id"] = Session, ["clientId"] = "fluentcms-admin", ["clientName"] = "Admin", ["createdAt"] = Created });
        var app = Show(Ada);

        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").ShouldHaveSingleItem());
        Card(app, "Sessions").QuerySelectorAll("button").Select(button => button.TextContent.Trim()).ShouldNotContain("End all sessions");
    }

    [Fact]
    public void TheCallersOwnUserEndsItsOtherSessionsAndKeepsThisSignIn()
    {
        Sessions.Add(new JsonObject { ["id"] = Session, ["clientId"] = "fluentcms-admin", ["clientName"] = "Admin", ["createdAt"] = Created });
        Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "shop", ["clientName"] = "Shop", ["createdAt"] = Created });
        var app = Show(Ada);
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").Length.ShouldBe(2));

        app.Settle();
        Button(Card(app, "Sessions"), "End all sessions").Click();
        Dialog(app, "sessions-end-all-dialog").Find("dialog").TextContent.ShouldContain("Every other session of yours, in every app, ends at its next request, and every other browser is signed out. This sign-in stays.");
        Button(Dialog(app, "sessions-end-all-dialog").Find("dialog"), "End all sessions").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("Your other sessions were ended."));
        Bodies(HttpMethod.Delete, $"users/{Ada:D}/sessions").ShouldHaveSingleItem();
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").ShouldHaveSingleItem());
        Card(app, "Sessions").QuerySelectorAll("button").Select(button => button.TextContent.Trim()).ShouldNotContain("End all sessions");
    }

    [Fact]
    public void AnEndOfAllSessionsAboveTheCallersReachIsRefusedInTheSessionsCard()
    {
        Sessions.Add(new JsonObject { ["id"] = Session, ["clientId"] = "fluentcms-admin", ["clientName"] = "Admin", ["createdAt"] = Created });
        Management.Answer = (method, path) => method == HttpMethod.Delete && path == $"users/{Grace:D}/sessions" ? Problem(HttpStatusCode.Forbidden, "FCMS3103") : null;
        var app = Show(Grace);
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").ShouldHaveSingleItem());

        app.Settle();
        Button(Card(app, "Sessions"), "End all sessions").Click();
        Button(Dialog(app, "sessions-end-all-dialog").Find("dialog"), "End all sessions").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Sessions"))
            .ShouldBe("Not changed: the user holds a role that gives a permission you do not hold. A change of a user needs every grant of its roles."));
        OnRenderer(() => Dialog(app, "sessions-end-all-dialog").Instance.Open).ShouldBeFalse();
        Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").ShouldHaveSingleItem();
        Toasts(app).ShouldNotContain("The sessions of grace were ended.");
    }

    [Fact]
    public void TwoSessionsOfOneAppInOneMinuteShowTheirSecondsAndOthersDoNot()
    {
        Sessions.Add(new JsonObject { ["id"] = Session, ["clientId"] = "fluentcms-admin", ["clientName"] = "Admin", ["createdAt"] = "2026-11-02T08:00:10+00:00" });
        Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "fluentcms-admin", ["clientName"] = "Admin", ["createdAt"] = "2026-11-02T08:00:40+00:00" });
        Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "fluentcms-admin", ["clientName"] = "Admin", ["createdAt"] = "2026-11-02T09:30:00+00:00" });
        Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "shop", ["clientName"] = "Shop", ["createdAt"] = "2026-11-02T08:00:20+00:00" });
        var app = Show(Grace);
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").Length.ShouldBe(4));

        var culture = System.Globalization.CultureInfo.GetCultureInfo(PseudoCulture.LeftToRight);
        string At(int hour, int minute, int second, string format) => new DateTime(2026, 11, 2, hour, minute, second).ToString(format, culture);
        var times = Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item time").Select(time => time.TextContent).ToArray();
        times.Count(time => time.Contains(At(8, 0, 10, "T"), StringComparison.Ordinal)).ShouldBe(1);
        times.Count(time => time.Contains(At(8, 0, 40, "T"), StringComparison.Ordinal)).ShouldBe(1);
        times.Count(time => time.Contains(At(9, 30, 0, "T"), StringComparison.Ordinal)).ShouldBe(0);
        times.Count(time => time.Contains(At(9, 30, 0, "t"), StringComparison.Ordinal)).ShouldBe(1);
        times.Count(time => time.Contains(At(8, 0, 20, "T"), StringComparison.Ordinal)).ShouldBe(0);
        Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item button").Select(button => button.TextContent.Trim()).Distinct().Count().ShouldBe(4);

        app.Settle();
        Card(app, "Sessions").QuerySelectorAll("button").First(button => button.TextContent.Contains(At(8, 0, 40, "T"), StringComparison.Ordinal)).Click();
        Dialog(app, "sessions-end-session-dialog").Find("dialog").TextContent.ShouldContain(At(8, 0, 40, "T"));
    }

    [Fact]
    public void ALoginIsRemovedAfterTheQuestionAndTheSessionsAreReadAgain()
    {
        Logins.Add(new JsonObject { ["provider"] = "google", ["displayName"] = "Google" });
        var app = Show(Grace);
        app.WaitForAssertion(() => Card(app, "External logins").QuerySelectorAll(".fl-sortable-list__item").ShouldHaveSingleItem());

        app.Settle();
        Button(Card(app, "External logins"), "Remove the login through Google").Click();
        Button(Dialog(app, "logins-remove-login-dialog").Find("dialog"), "Remove the login").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The login through Google was removed."));
        Bodies(HttpMethod.Delete, $"users/{Grace:D}/logins/google").ShouldHaveSingleItem();
        app.WaitForAssertion(() => Bodies(HttpMethod.Get, $"users/{Grace:D}/sessions").Length.ShouldBe(2));
    }

    private static readonly Guid Session = new("0193a1b2-0000-7000-8000-0000000000e1");

    private static AngleSharp.Dom.IElement StartingWith(AngleSharp.Dom.IElement scope, string name) =>
        scope.QuerySelectorAll("button").Single(button => button.TextContent.Trim().StartsWith(name, StringComparison.Ordinal));

    // A role of the add menu, whose item ends with the role's site.
    private static AngleSharp.Dom.IElement Offered(IRenderedComponent<AdminApp> app, string role) =>
        Card(app, "Roles").QuerySelectorAll(".fl-menu__item").Single(item => item.TextContent.StartsWith(role, StringComparison.Ordinal));

    private IRenderedComponent<AdminApp> Show(Guid user)
    {
        var app = Load($"users/{user:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe(UserOf(user)["userName"]!.GetValue<string>()));
        app.WaitForAssertion(() => Card(app, "Roles").QuerySelectorAll(".fl-menu__item").ShouldNotBeEmpty());
        app.Settle();
        return app;
    }
}
