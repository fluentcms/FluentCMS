using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Members;

// The changes of a member (spec 4.15; admin/design/members-member.html, members-states.html): a group given and taken at
// once, the display name in its dialog, the delete after the danger question, and each refusal where the mockup says it.
public sealed class MemberPageTests : MembersTestContext
{
    [Fact]
    public void AGroupIsAddedFromTheMenuAndTakenOutAtOnceWithAToastEach()
    {
        var app = Show(Ada);

        Offered(app, "writers").Click();

        app.WaitForAssertion(() => GroupNames(app).ShouldBe(["readers", "writers"]));
        Bodies(HttpMethod.Put, $"members/{Ada:D}/groups/{Writers:D}").ShouldHaveSingleItem();
        Toasts(app).ShouldContain("The member was put in the group writers.");
        Card(app, "Groups").QuerySelectorAll(".fl-menu__item").ShouldBeEmpty();

        app.Settle();
        Button(Card(app, "Groups"), "Take the member out of the group readers").Click();

        app.WaitForAssertion(() => GroupNames(app).ShouldBe(["writers"]));
        Bodies(HttpMethod.Delete, $"members/{Ada:D}/groups/{Readers:D}").ShouldHaveSingleItem();
        Toasts(app).ShouldContain("The member was taken out of the group readers.");
        app.WaitForAssertion(() => Card(app, "Groups").QuerySelectorAll(".fl-menu__item").Select(item => item.TextContent).ShouldBe(["readersReader"]));
    }

    [Fact]
    public void AGroupAboveTheCallersReachIsRefusedInTheGroupsCard()
    {
        Management.Answer = (method, path) => method == HttpMethod.Put && path.Contains("/groups/", StringComparison.Ordinal) ? Problem(HttpStatusCode.Forbidden, "FCMS3103") : null;
        var app = Show(Ada);

        Offered(app, "writers").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Groups")).ShouldBe(
            "Not changed: the group's role gives a permission you do not hold. Putting a member in a group, or taking it out, needs every grant of the group's role."));
        GroupNames(app).ShouldBe(["readers"]);
    }

    [Fact]
    public void AGroupChangedMeanwhileReadsTheMemberAgain()
    {
        Management.Answer = (method, path) => method == HttpMethod.Delete && path.Contains("/groups/", StringComparison.Ordinal) ? Problem(HttpStatusCode.Conflict, "FCMS3172") : null;
        var app = Show(Ada);
        var reads = Management.Count($"members/{Ada:D}");

        Button(Card(app, "Groups"), "Take the member out of the group readers").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Groups")).ShouldBe("The groups of the member changed meanwhile; they are shown as they now stand."));
        app.WaitForAssertion(() => Management.Count($"members/{Ada:D}").ShouldBe(reads + 1));
    }

    [Fact]
    public void TheDisplayNameIsSavedInItsDialog()
    {
        var app = Show(Ada);

        Button(Card(app, "Account"), "Change… the display name").Click();
        app.Find("#name-dialog-name").Change(" Ada Lovelace ");
        app.Find("#name-form").Submit();

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Ada Lovelace"));
        JsonNode.Parse(Bodies(HttpMethod.Patch, $"members/{Ada:D}").ShouldHaveSingleItem()!)!["displayName"]!.GetValue<string>().ShouldBe("Ada Lovelace");
        OnRenderer(() => Dialog(app, "name-dialog").Instance.Open).ShouldBeFalse();
        Toasts(app).ShouldContain("The display name was saved.");
    }

    [Fact]
    public async Task LeavingThePageWithAChangedDisplayNameAsksFirst()
    {
        var app = Show(Ada);
        Button(Card(app, "Account"), "Change… the display name").Click();
        app.Find("#name-dialog-name").Change("Ada Lovelace");

        await app.InvokeAsync(() => Navigation.NavigateTo("members"));

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "name-leave-dialog").Instance.Open).ShouldBeTrue());
        Navigation.Uri.ShouldEndWith($"/members/{Ada:D}");
    }

    [Fact]
    public void ADisplayNameTheServerRefusesIsSaidInTheDialog()
    {
        Management.Answer = (method, path) => method == HttpMethod.Patch ? Problem(HttpStatusCode.BadRequest, "FCMS3162", "displayName") : null;
        var app = Show(Ada);

        Button(Card(app, "Account"), "Change… the display name").Click();
        app.Find("#name-dialog-name").Change("Ada\u0001");
        app.Find("#name-form").Submit();

        app.WaitForAssertion(() => FieldError(app, "#name-dialog-name").ShouldBe("A display name has at most 128 characters and no control character."));
        OnRenderer(() => Dialog(app, "name-dialog").Instance.Open).ShouldBeTrue();
        MemberOf(Ada)["displayName"]!.GetValue<string>().ShouldBe("Ada");
    }

    // A name refused because the member changed meanwhile stays typed in the dialog over the member read again.
    [Fact]
    public void ARenameRefusedAsChangedMeanwhileKeepsTheTypedNameAndReadsTheMemberAgain()
    {
        Management.Answer = (method, path) => method == HttpMethod.Patch ? Problem(HttpStatusCode.Conflict, "FCMS3174") : null;
        var app = Show(Ada);
        var reads = Management.Count($"members/{Ada:D}");

        Button(Card(app, "Account"), "Change… the display name").Click();
        app.Find("#name-dialog-name").Change("Ada Lovelace");
        app.Find("#name-form").Submit();

        app.WaitForAssertion(() => Alert(Dialog(app, "name-dialog").Find("dialog")).ShouldBe("The member changed meanwhile; it is shown as it now stands."));
        app.WaitForAssertion(() => Management.Count($"members/{Ada:D}").ShouldBe(reads + 2));
        OnRenderer(() => Dialog(app, "name-dialog").Instance.Open).ShouldBeTrue();
        app.Find("#name-dialog-name").GetAttribute("value").ShouldBe("Ada Lovelace");
        Toasts(app).ShouldBeEmpty();
    }

    // A group change answered after the page moved to another member changes nothing on that page: the answer is checked
    // against the id it was asked for.
    [Fact]
    public void AGroupChangeAnsweredAfterThePageMovedToAnotherMemberIsDropped()
    {
        var app = Show(Ada);
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path == $"/api/management/v1/members/{Ada:D}/groups/{Writers:D}" ? held.Task : null;
        Offered(app, "writers").Click();
        app.WaitForAssertion(() => Bodies(HttpMethod.Put, $"members/{Ada:D}/groups/{Writers:D}").ShouldHaveSingleItem());
        Navigation.NavigateTo($"members/{Grace:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldContain("grace@example.com"));
        app.WaitForAssertion(() => Card(app, "Groups").QuerySelectorAll(".fl-menu__item").ShouldNotBeEmpty());

        held.SetResult();

        app.WaitForAssertion(() => MemberOf(Ada)["groups"]!.AsArray().Count.ShouldBe(2));
        app.Settle();
        app.Find("main h1").TextContent.ShouldContain("grace@example.com");
        GroupNames(app).ShouldBeEmpty();
        Toasts(app).ShouldNotContain("The member was put in the group writers.");
    }

    [Fact]
    public void TheMemberIsDeletedAfterTheQuestionAndTheListShows()
    {
        var app = Show(Ada);

        Button(app.Find(".fl-page-header__actions"), "Delete…").Click();
        Button(Dialog(app, "delete-dialog").Find("dialog"), "Delete the member").Click();

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/members"));
        Bodies(HttpMethod.Delete, $"members/{Ada:D}").ShouldHaveSingleItem();
        Members.Select(member => (Guid)member!["id"]!).ShouldBe([Grace]);
        Toasts(app).ShouldContain("The member Ada (ada@example.com) was deleted.");
    }

    [Fact]
    public async Task ADeleteThatEndsAfterThePageMovedToAnotherMemberStaysOnIt()
    {
        var app = Show(Ada);
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path == $"/api/management/v1/members/{Ada:D}" ? held.Task : null;
        Button(app.Find(".fl-page-header__actions"), "Delete…").Click();
        Button(Dialog(app, "delete-dialog").Find("dialog"), "Delete the member").Click();
        Navigation.NavigateTo($"members/{Grace:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldContain("grace@example.com"));

        held.SetResult();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The member Ada (ada@example.com) was deleted."));
        app.Settle();
        Navigation.Uri.ShouldEndWith($"/members/{Grace:D}");
    }

    [Fact]
    public void AFailedDeleteIsTheAlertOnTopOfThePage()
    {
        Management.Answer = (method, path) => method == HttpMethod.Delete && path == $"members/{Ada:D}" ? Problem(HttpStatusCode.InternalServerError, "FCMS0001") : null;
        var app = Show(Ada);

        Button(app.Find(".fl-page-header__actions"), "Delete…").Click();
        Button(Dialog(app, "delete-dialog").Find("dialog"), "Delete the member").Click();

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page > .fl-alert--danger").TextContent.Trim().ShouldBe("The member could not be deleted. Try again."));
        OnRenderer(() => Dialog(app, "delete-dialog").Instance.Open).ShouldBeFalse();
    }

    [Fact]
    public void AllSessionsOfAMemberAreEndedAfterAQuestionThatNamesIt()
    {
        Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "shop", ["clientName"] = "Shop", ["createdAt"] = Created });
        Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "app", ["clientName"] = "App", ["createdAt"] = Created });
        var app = Show(Ada);
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").Length.ShouldBe(2));

        app.Settle();
        Button(Card(app, "Sessions"), "End all sessions").Click();
        Bodies(HttpMethod.Delete, $"members/{Ada:D}/sessions").ShouldBeEmpty();
        Dialog(app, "sessions-end-all-dialog").Find("dialog").TextContent.ShouldContain("Every session of Ada (ada@example.com), in every app, ends at its next request, and every browser is signed out. Ada (ada@example.com) signs in again to go on.");
        Button(Dialog(app, "sessions-end-all-dialog").Find("dialog"), "End all sessions").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The sessions of Ada (ada@example.com) were ended."));
        Bodies(HttpMethod.Delete, $"members/{Ada:D}/sessions").ShouldHaveSingleItem();
        app.WaitForAssertion(() => Card(app, "Sessions").TextContent.ShouldContain("The member is signed in nowhere."));
        Card(app, "Sessions").QuerySelectorAll("button").ShouldBeEmpty();
    }

    [Fact]
    public void ACallerWhoLostMembersManageIsOfferedNoEndOfASessionOnceItIsRefused()
    {
        Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "shop", ["clientName"] = "Shop", ["createdAt"] = Created });
        var app = Show(Ada);
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll("button").Length.ShouldBe(2));

        Management.Answer = (method, path) => method == HttpMethod.Delete && path.StartsWith($"members/{Ada:D}/sessions", StringComparison.Ordinal) ? Problem(HttpStatusCode.Forbidden, "FCMS3103") : null;
        Management.Grant(MainSite, ["schema.read", "members.manage"]);
        app.Settle();
        Button(Card(app, "Sessions"), "End all sessions").Click();
        Button(Dialog(app, "sessions-end-all-dialog").Find("dialog"), "End all sessions").Click();

        app.WaitForAssertion(() => app.FindAll("main button").Select(button => button.TextContent.Trim()).ShouldNotContain("End all sessions"));
        app.Find("main h1").TextContent.ShouldBe("No access");
    }

    [Fact]
    public void AFailedEndOfAllSessionsIsTheAlertOfTheSessionsCard()
    {
        Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "shop", ["clientName"] = "Shop", ["createdAt"] = Created });
        Management.Answer = (method, path) => method == HttpMethod.Delete && path == $"members/{Ada:D}/sessions" ? Problem(HttpStatusCode.InternalServerError, "FCMS0001") : null;
        var app = Show(Ada);
        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").ShouldHaveSingleItem());

        app.Settle();
        Button(Card(app, "Sessions"), "End all sessions").Click();
        Button(Dialog(app, "sessions-end-all-dialog").Find("dialog"), "End all sessions").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Sessions")).ShouldBe("The sessions could not be ended. Try again."));
        Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item").ShouldHaveSingleItem();
    }

    private static string[] GroupNames(IRenderedComponent<AdminApp> app) =>
        [.. Card(app, "Groups").QuerySelectorAll(".fl-sortable-list__content .fl-avatar__text > span").Select(item => item.TextContent)];

    // A group of the add menu, whose item ends with the group's role.
    private static AngleSharp.Dom.IElement Offered(IRenderedComponent<AdminApp> app, string group) =>
        Card(app, "Groups").QuerySelectorAll(".fl-menu__item").Single(item => item.TextContent.StartsWith(group, StringComparison.Ordinal));

    private IRenderedComponent<AdminApp> Show(Guid member)
    {
        var app = Load($"members/{member:D}");
        app.WaitForAssertion(() => app.FindAll(".fl-page-header__back").ShouldNotBeEmpty());
        app.WaitForAssertion(() => Card(app, "Groups").QuerySelectorAll(".fl-menu__item").ShouldNotBeEmpty());
        app.Settle();
        return app;
    }
}
