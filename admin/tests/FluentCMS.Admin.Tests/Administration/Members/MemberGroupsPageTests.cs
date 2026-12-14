using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Administration.Common;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Members;

// The groups of the members (admin/design/members-groups.html): what the dialog of a group sends, a change that starts
// from the group as the server has it, the delete after the danger question, and each refusal where the mockup says it.
public sealed class MemberGroupsPageTests : MembersTestContext
{
    [Fact]
    public void ANewGroupSendsItsTrimmedNameDescriptionAndRole()
    {
        var app = Open();

        Button(app.Find(".fl-page-header__actions"), "New group").Click();
        Fill(app, " editors ", "  ", Author);
        Save(app);

        app.WaitForAssertion(() => Names(app).ShouldBe(["readers", "writers", "editors"]));
        var sent = JsonNode.Parse(Bodies(HttpMethod.Post, "member-groups").ShouldHaveSingleItem()!)!;
        sent["name"]!.GetValue<string>().ShouldBe("editors");
        sent["description"].ShouldBeNull();
        sent["roleId"]!.GetValue<string>().ShouldBe(Author.ToString("D"));
        OnRenderer(() => Dialog(app, "group-dialog").Instance.Open).ShouldBeFalse();
        Toasts(app).ShouldContain("The group editors was created.");
    }

    [Fact]
    public void AGroupWithoutANameOrARoleIsNotSent()
    {
        var app = Open();

        Button(app.Find(".fl-page-header__actions"), "New group").Click();
        app.WaitForAssertion(() => app.FindComponent<RoleSelect>().Find("select"));
        Save(app);

        app.WaitForAssertion(() => FieldError(app, "#group-dialog-name").ShouldBe("Enter the name of the group."));
        app.Find("#group-dialog-role").Closest(".fl-field")!.QuerySelector(".fl-field__error")!.TextContent.Trim().ShouldBe("Choose the role the members of the group hold.");
        Bodies(HttpMethod.Post, "member-groups").ShouldBeEmpty();
    }

    [Fact]
    public void ANameThatIsTakenIsSaidUnderTheField()
    {
        Management.Answer = (method, path) => method == HttpMethod.Post && path == "member-groups" ? Problem(HttpStatusCode.Conflict, "FCMS3170") : null;
        var app = Open();

        Button(app.Find(".fl-page-header__actions"), "New group").Click();
        Fill(app, "readers", null, Reader);
        Save(app);

        app.WaitForAssertion(() => FieldError(app, "#group-dialog-name").ShouldBe("A group has this name already."));
        OnRenderer(() => Dialog(app, "group-dialog").Instance.Open).ShouldBeTrue();
    }

    [Fact]
    public void AChangeStartsFromTheGroupAsTheServerHasItAndAboveReachIsTheDialogsAlert()
    {
        Management.Answer = (method, path) => method == HttpMethod.Put && path == $"member-groups/{Writers:D}" ? Problem(HttpStatusCode.Forbidden, "FCMS3103") : null;
        var app = Open();

        Button(app.Find("table"), "Change the group writers").Click();

        app.WaitForAssertion(() => app.Find("#group-dialog-name").GetAttribute("value").ShouldBe("writers"));
        Management.Count($"member-groups/{Writers:D}").ShouldBe(1);
        Save(app);

        app.WaitForAssertion(() => Alert(Dialog(app, "group-dialog").Find("dialog")).ShouldBe(
            "Not saved: the role gives a permission you do not hold. Making or changing a group needs every grant of its role, the one it has and the one it gets."));
        OnRenderer(() => Dialog(app, "group-dialog").Instance.Open).ShouldBeTrue();
    }

    [Fact]
    public void AGroupIsDeletedAfterTheQuestion()
    {
        var app = Open();

        Button(app.Find("table"), "Delete… the group readers").Click();
        Dialog(app, "delete-group-dialog").Find("p").TextContent.ShouldStartWith("The group readers is deleted.");
        Button(Dialog(app, "delete-group-dialog").Find("dialog"), "Delete the group").Click();

        app.WaitForAssertion(() => Names(app).ShouldBe(["writers"]));
        Bodies(HttpMethod.Delete, $"member-groups/{Readers:D}").ShouldHaveSingleItem();
        Toasts(app).ShouldContain("The group readers was deleted.");
    }

    [Fact]
    public void ADeleteAboveTheCallersReachIsTheAlertOfTheList()
    {
        Management.Answer = (method, path) => method == HttpMethod.Delete ? Problem(HttpStatusCode.Forbidden, "FCMS3103") : null;
        var app = Open();

        Button(app.Find("table"), "Delete… the group writers").Click();
        Button(Dialog(app, "delete-group-dialog").Find("dialog"), "Delete the group").Click();

        app.WaitForAssertion(() => Alert(app.Find("section.fl-card")).ShouldBe(
            "The group writers was not deleted: its role gives a permission you do not hold. Deleting a group needs every grant of its role."));
        Names(app).ShouldBe(["readers", "writers"]);
    }

    // A group deleted while its dialog was open: the dialog says so and becomes a new group, whose save makes one.
    [Fact]
    public void AGroupGoneWhileItsDialogWasOpenIsMadeAnewOnTheNextSave()
    {
        var app = Open();
        Button(app.Find("table"), "Change the group writers").Click();
        app.WaitForAssertion(() => app.Find("#group-dialog-name").GetAttribute("value").ShouldBe("writers"));
        Groups.Remove(Groups.Single(group => (Guid)group!["id"]! == Writers));

        Save(app);

        app.WaitForAssertion(() => Alert(Dialog(app, "group-dialog").Find("dialog")).ShouldBe("The group writers no longer exists. Save makes a new group of these values."));
        app.WaitForAssertion(() => Names(app).ShouldBe(["readers"]));
        OnRenderer(() => Dialog(app, "group-dialog").Instance.Title).ShouldBe("New group");
        app.Find("#group-dialog-name").GetAttribute("value").ShouldBe("writers");

        Save(app);

        app.WaitForAssertion(() => Names(app).ShouldBe(["readers", "writers"]));
        Bodies(HttpMethod.Post, "member-groups").ShouldHaveSingleItem();
        Toasts(app).ShouldContain("The group writers was created.");
        OnRenderer(() => Dialog(app, "group-dialog").Instance.Open).ShouldBeFalse();
    }

    // A refusal shown in the dialog is gone when the dialog opens again.
    [Fact]
    public async Task TheDialogOpensWithoutTheErrorsOfItsLastOpening()
    {
        Management.Answer = (method, path) => method == HttpMethod.Post && path == "member-groups" ? Problem(HttpStatusCode.Conflict, "FCMS3170") : null;
        var app = Open();
        Button(app.Find(".fl-page-header__actions"), "New group").Click();
        Fill(app, "readers", null, Reader);
        Save(app);
        app.WaitForAssertion(() => FieldError(app, "#group-dialog-name").ShouldBe("A group has this name already."));
        var dialog = Dialog(app, "group-dialog");
        await dialog.InvokeAsync(() => dialog.Instance.OpenChanged.InvokeAsync(false));
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "group-dialog").Instance.Open).ShouldBeFalse());

        Button(app.Find(".fl-page-header__actions"), "New group").Click();

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "group-dialog").Instance.Open).ShouldBeTrue());
        FieldError(app, "#group-dialog-name").ShouldBeNull();
        app.Find("#group-dialog-name").GetAttribute("value").ShouldBeNullOrEmpty();
    }

    [Theory]
    [InlineData(1, "The group readers is deleted. Its one member leaves it and loses what its role gives. This cannot be undone.")]
    [InlineData(3, "The group readers is deleted. Its 3 members leave it and lose what its role gives them. This cannot be undone.")]
    public void TheDeleteQuestionCountsTheMembersOfTheGroup(int members, string text)
    {
        Groups.Single(group => (Guid)group!["id"]! == Readers)!["members"] = members;
        var app = Open();

        Button(app.Find("table"), "Delete… the group readers").Click();

        app.WaitForAssertion(() => Dialog(app, "delete-group-dialog").Find("p").TextContent.ShouldBe(text));
    }

    private static string[] Names(IRenderedComponent<AdminApp> app) => [.. app.FindAll("tbody th code").Select(name => name.TextContent)];

    private static void Fill(IRenderedComponent<AdminApp> app, string name, string? description, Guid role)
    {
        app.Find("#group-dialog-name").Change(name);
        if (description is not null)
        {
            app.Find("#group-dialog-description").Change(description);
        }

        app.WaitForAssertion(() => app.FindComponent<RoleSelect>().Find("select"));
        app.Find("#group-dialog-role").Change(role.ToString("D"));
    }

    private static void Save(IRenderedComponent<AdminApp> app) => app.Find("#group-form").Submit();

    [Fact]
    public async Task LeavingThePageWithAGroupTypedAsksFirst()
    {
        var app = Open();
        Button(app.Find(".fl-page-header__actions"), "New group").Click();
        Fill(app, "editors", "", Author);

        await app.InvokeAsync(() => Navigation.NavigateTo("members"));

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "group-leave-dialog").Instance.Open).ShouldBeTrue());
        Navigation.Uri.ShouldEndWith("/members/groups");
    }

    private IRenderedComponent<AdminApp> Open()
    {
        var app = Load("members/groups");
        app.WaitForAssertion(() => Names(app).ShouldBe(["readers", "writers"]));
        app.Settle();
        return app;
    }
}
