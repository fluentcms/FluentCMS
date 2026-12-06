using System.Net;
using Bunit;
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

    // A role of the add menu, whose item ends with the role's site.
    private static AngleSharp.Dom.IElement Offered(IRenderedComponent<AdminApp> app, string role) =>
        Card(app, "Roles").QuerySelectorAll(".fl-menu__item").Single(item => item.TextContent.StartsWith(role, StringComparison.Ordinal));

    private IRenderedComponent<AdminApp> Show(Guid user)
    {
        var app = Load($"users/{user:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe(UserOf(user)["userName"]!.GetValue<string>()));
        app.WaitForAssertion(() => Card(app, "Roles").QuerySelectorAll(".fl-menu__item").ShouldNotBeEmpty());
        return app;
    }
}
