using Bunit;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Mcp.Admin.Tests;

public sealed class McpClientsPageTests : McpTestContext
{
    [Fact]
    public void ApprovingNeedsARoleAndSendsTheOneChosen()
    {
        var id = Server.AddClient("Desk agent", "pending");
        var cut = Shown();
        cut.Find(".fl-alert").TextContent.ShouldContain("1 client waits for approval.");

        Button(cut, "Approve… the client Desk agent").Click();
        var dialog = Dialog(cut, "mcp-role-dialog");
        Button(dialog, "Approve").HasAttribute("disabled").ShouldBeTrue();
        dialog.QuerySelector("select")!.Change(Editor.ToString("D"));
        Button(Dialog(cut, "mcp-role-dialog"), "Approve").Click();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The client Desk agent is approved with the role Editor."]));
        Server.Writes.ShouldBe([$"POST mcp/clients/{id:D}/approve"]);
        Server.Client(id)["roleId"]!.GetValue<Guid>().ShouldBe(Editor);
        cut.WaitForAssertion(() => cut.Find(".mcp-clients tbody").TextContent.ShouldContain("Approved"));
    }

    [Fact]
    public void ChangingTheRoleIsOffUntilAnotherRoleIsChosen()
    {
        var id = Server.AddClient("Desk agent", "approved", Editor);
        var cut = Shown();

        MenuItem(cut, $"mcp-client-menu-{id:N}", "Change the role…").Click();
        Button(Dialog(cut, "mcp-role-dialog"), "Change the role").HasAttribute("disabled").ShouldBeTrue();
        Dialog(cut, "mcp-role-dialog").QuerySelector("select")!.Change(Reader.ToString("D"));
        Button(Dialog(cut, "mcp-role-dialog"), "Change the role").Click();

        cut.WaitForAssertion(() => Server.Writes.ShouldBe([$"PUT mcp/clients/{id:D}/role"]));
        Server.Client(id)["roleId"]!.GetValue<Guid>().ShouldBe(Reader);
    }

    [Theory]
    [InlineData("pending", "Reject…", "Reject", "POST mcp/clients/{0}/reject", "The client Desk agent is rejected.")]
    [InlineData("approved", "Revoke…", "Revoke", "DELETE mcp/clients/{0}", "The client Desk agent is revoked.")]
    [InlineData("rejected", "Remove…", "Remove", "DELETE mcp/clients/{0}", "The client Desk agent is removed.")]
    public void EachDangerousActionAsksFirstAndThenCallsTheServer(string status, string item, string confirm, string call, string done)
    {
        var id = Server.AddClient("Desk agent", status, status == "approved" ? Editor : null);
        var cut = Shown();

        MenuItem(cut, $"mcp-client-menu-{id:N}", item).Click();
        Server.Writes.ShouldBeEmpty();
        Button(Dialog(cut, "mcp-confirm-dialog"), confirm).Click();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe([done]));
        Server.Writes.ShouldBe([string.Format(System.Globalization.CultureInfo.InvariantCulture, call, id.ToString("D"))]);
    }

    [Fact]
    public void AClientThatIsGoneIsSaidInTheCardAndTheListIsReadAgain()
    {
        var id = Server.AddClient("Desk agent", "approved", Editor);
        var cut = Shown();
        Server.Refuse = request => request.Method == HttpMethod.Delete ? Problem(404, "FCMS1603") : null;

        MenuItem(cut, $"mcp-client-menu-{id:N}", "Revoke…").Click();
        Button(Dialog(cut, "mcp-confirm-dialog"), "Revoke").Click();

        cut.WaitForAssertion(() => cut.Find(".fl-app-shell__page .fl-alert").TextContent.ShouldContain("The client Desk agent no longer exists"));
        Server.Requests.Count(request => request.Method == HttpMethod.Get && request.Path.StartsWith("mcp/clients", StringComparison.Ordinal)).ShouldBe(2);
        Toasts.Shown.ShouldBeEmpty();
    }

    [Fact]
    public void RegisteringChecksTheFormAndShowsTheClientIdOnce()
    {
        var cut = Shown();

        Button(cut, "Register a client").Click();
        var dialog = Dialog(cut, "mcp-register-dialog");
        Button(dialog, "Register the client").HasAttribute("disabled").ShouldBeTrue();
        Field(dialog, "Name").Input("Desk agent");
        cut.Find("#mcp-register-form").Submit();
        dialog = Dialog(cut, "mcp-register-dialog");
        dialog.TextContent.ShouldContain("Enter at least one redirect URI.");
        dialog.TextContent.ShouldContain("Choose a role.");
        Server.Writes.ShouldBeEmpty();

        Field(dialog, "Redirect URIs").Input("http://127.0.0.1:33418/callback\n");
        Dialog(cut, "mcp-register-dialog").QuerySelector("select")!.Change(Editor.ToString("D"));
        cut.Find("#mcp-register-form").Submit();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The client Desk agent is registered and approved."]));
        var registered = Server.Clients.Single();
        Dialog(cut, "mcp-registered-dialog").QuerySelector("input")!.GetAttribute("value").ShouldBe((string)registered["clientId"]!);
        Button(Dialog(cut, "mcp-registered-dialog"), "Copy").HasAttribute("data-fl-copy").ShouldBeTrue();
        Server.Writes.ShouldBe(["POST mcp/clients"]);
    }

    [Fact]
    public void ARefusedRegistrationSaysWhyInTheDialog()
    {
        Server.Refuse = request => request.Method == HttpMethod.Post ? Problem(400, "FCMS1608") : null;
        var cut = Shown();

        Button(cut, "Register a client").Click();
        Field(Dialog(cut, "mcp-register-dialog"), "Redirect URIs").Input("http://example.com/callback");
        Dialog(cut, "mcp-register-dialog").QuerySelector("select")!.Change(Editor.ToString("D"));
        cut.Find("#mcp-register-form").Submit();

        cut.WaitForAssertion(() => Dialog(cut, "mcp-register-dialog").QuerySelector(".fl-alert")!.TextContent.ShouldContain("The server refused the name or a redirect URI."));
        Toasts.Shown.ShouldBeEmpty();
    }

    private IRenderedComponent<McpClientsPage> Shown()
    {
        var cut = Render<McpClientsPage>();
        cut.WaitForAssertion(() => cut.Find("#mcp-register-dialog").ShouldNotBeNull());
        cut.WaitForAssertion(() => (Server.Clients.Count == 0 ? cut.FindAll(".fl-empty-state") : cut.FindAll(".mcp-clients tbody tr")).ShouldNotBeEmpty());
        cut.WaitForAssertion(() => Server.Requests.Any(request => request.Path == "roles").ShouldBeTrue());
        return cut;
    }
}
