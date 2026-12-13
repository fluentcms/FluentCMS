using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Members;

// "Add a member" (admin/design/members-list.html#add-*): what it sends, the new member's page it opens, and each refusal,
// which keeps the dialog open and says why where the mockup says it.
public sealed class AddMemberTests : MembersTestContext
{
    [Fact]
    public void AMemberIsAddedWithTheTrimmedAddressAndNameAndItsPageOpens()
    {
        var app = Open();

        Type(app, "  kofi@example.org ", " Kofi Mensah ");
        Add(app);

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Kofi Mensah"));
        var sent = JsonNode.Parse(Bodies(HttpMethod.Post, "members").ShouldHaveSingleItem()!)!;
        sent["email"]!.GetValue<string>().ShouldBe("kofi@example.org");
        sent["displayName"]!.GetValue<string>().ShouldBe("Kofi Mensah");
        Navigation.Uri.ShouldEndWith($"members/{(Guid)Members[^1]!["id"]!:D}");
        Toasts(app).ShouldContain("The member kofi@example.org was added and sent a link to choose its password.");
    }

    [Fact]
    public void AMemberWithoutANameSendsNone()
    {
        var app = Open();

        Type(app, "kofi@example.org", "   ");
        Add(app);

        app.WaitForAssertion(() => Bodies(HttpMethod.Post, "members").ShouldHaveSingleItem());
        JsonNode.Parse(Bodies(HttpMethod.Post, "members")[0]!)!["displayName"].ShouldBeNull();
    }

    [Fact]
    public void AMemberWithoutAnAddressIsNotSent()
    {
        var app = Open();

        Type(app, "  ", "Kofi");
        Add(app);

        app.WaitForAssertion(() => FieldError(app, "#add-member-email").ShouldBe("Enter the email address of the member."));
        Bodies(HttpMethod.Post, "members").ShouldBeEmpty();
        OnRenderer(() => Dialog(app, "add-member-dialog").Instance.Open).ShouldBeTrue();
    }

    [Theory]
    [InlineData("FCMS3164", "email", "#add-member-email", "This is not a valid email address.")]
    [InlineData("FCMS3163", null, "#add-member-email", "A member has this email address already.")]
    [InlineData("FCMS3162", "displayName", "#add-member-name", "A display name has at most 128 characters and no control character.")]
    public void AFieldTheServerRefusesIsSaidUnderIt(string code, string? path, string input, string text)
    {
        Management.Answer = (method, route) => method == HttpMethod.Post && route == "members" ? Problem(HttpStatusCode.BadRequest, code, path) : null;
        var app = Open();

        Type(app, "kofi@example.org", "Kofi");
        Add(app);

        app.WaitForAssertion(() => FieldError(app, input).ShouldBe(text));
        OnRenderer(() => Dialog(app, "add-member-dialog").Instance.Open).ShouldBeTrue();
        Alert(Dialog(app, "add-member-dialog").Find("dialog")).ShouldBeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "FCMS3173", "Not added: the link that lets a new member choose its password has nowhere to go. Set FluentCms:PublicOrigin, or the reset-password link of the members' options, on the server.")]
    [InlineData(HttpStatusCode.InternalServerError, "FCMS0001", "The member could not be added. Try again.")]
    public void ARefusalOfTheMemberIsTheAlertOfTheDialogAndKeepsWhatWasTyped(HttpStatusCode status, string code, string text)
    {
        Management.Answer = (method, route) => method == HttpMethod.Post && route == "members" ? Problem(status, code) : null;
        var app = Open();

        Type(app, "kofi@example.org", "Kofi");
        Add(app);

        app.WaitForAssertion(() => Alert(Dialog(app, "add-member-dialog").Find("dialog")).ShouldBe(text));
        app.Find("#add-member-email").GetAttribute("value").ShouldBe("kofi@example.org");
        Navigation.Uri.ShouldEndWith("/members");
    }

    [Fact]
    public async Task LeavingThePageWithTypedInputAsksFirst()
    {
        var app = Open();
        Type(app, "kofi@example.org", "");

        await app.InvokeAsync(() => Navigation.NavigateTo("members/groups"));

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "add-member-leave-dialog").Instance.Open).ShouldBeTrue());
        Navigation.Uri.ShouldEndWith("/members");
    }

    private Bunit.IRenderedComponent<AdminApp> Open()
    {
        var app = Load("members");
        app.WaitForAssertion(() => app.FindAll("tbody th").Count.ShouldBe(2));
        app.Settle();
        Button(app.Find(".fl-page-header__actions"), "Add a member").Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "add-member-dialog").Instance.Open).ShouldBeTrue());
        return app;
    }

    private static void Type(Bunit.IRenderedComponent<AdminApp> app, string email, string name)
    {
        app.Find("#add-member-email").Change(email);
        app.Find("#add-member-name").Change(name);
    }

    private static void Add(Bunit.IRenderedComponent<AdminApp> app) => app.Find("#add-member-form").Submit();
}
