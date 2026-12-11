using Bunit;
using FluentCMS.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Mcp.Admin.Tests;

public sealed class McpPromptsPageTests : McpTestContext
{
    [Fact]
    public void ANameAndATemplateAreRequiredAndTheSummaryLinksToThem()
    {
        var cut = Shown();

        Button(cut, "New prompt").Click();
        var drawer = Dialog(cut, "mcp-prompt-drawer");
        Button(drawer, "Create the prompt").HasAttribute("disabled").ShouldBeTrue();
        Field(drawer, "Title").Input("Summary");
        cut.Find("#mcp-prompt-form").Submit();

        drawer = Dialog(cut, "mcp-prompt-drawer");
        drawer.TextContent.ShouldContain("Enter a name.");
        drawer.TextContent.ShouldContain("Enter a template.");
        drawer.QuerySelectorAll(".fl-alert a").Select(link => link.GetAttribute("href")!.Split('#')[1]).ShouldBe(["mcp-prompt-name", "mcp-prompt-template"]);
        Server.Writes.ShouldBeEmpty();
    }

    [Fact]
    public void ANewPromptIsCreatedWithItsArguments()
    {
        var cut = Shown();

        Button(cut, "New prompt").Click();
        Field(Dialog(cut, "mcp-prompt-drawer"), "Name").Input("summarize");
        Button(Dialog(cut, "mcp-prompt-drawer"), "Add an argument").Click();
        cut.Find("#mcp-prompt-arguments-0-name").Input("text");
        Field(Dialog(cut, "mcp-prompt-drawer"), "Template").Input("Summarize {{text}}.");
        cut.Find("#mcp-prompt-form").Submit();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The prompt summarize is created."]));
        Server.Writes.ShouldBe(["POST mcp/prompts"]);
        Server.Prompts.Single()["arguments"]![0]!["name"]!.GetValue<string>().ShouldBe("text");
    }

    [Fact]
    public void TheServersRefusalsArePutOnTheMembersTheyName()
    {
        var id = Server.AddPrompt("summarize", "Summarize {{text}}.", "text");
        var cut = Shown();
        Server.Refuse = request => request.Method == HttpMethod.Put
            ? new ApiProblemException(new ApiProblem
            {
                Status = 400,
                Code = "FCMS1623",
                Errors =
                [
                    new ApiProblemError { Path = "arguments[0].name", Code = "FCMS1623", Message = "Refused." },
                    new ApiProblemError { Path = "template", Code = "FCMS1627", Message = "Refused." },
                ],
            })
            : null;

        MenuItem(cut, $"mcp-prompt-menu-{id:N}", "Change…").Click();
        cut.Find("#mcp-prompt-arguments-0-name").Input("9text");
        cut.Find("#mcp-prompt-form").Submit();

        cut.WaitForAssertion(() => Dialog(cut, "mcp-prompt-drawer").QuerySelectorAll(".fl-alert a").Select(link => link.GetAttribute("href")!.Split('#')[1])
            .ShouldBe(["mcp-prompt-arguments-0-name", "mcp-prompt-template"]));
        var drawer = Dialog(cut, "mcp-prompt-drawer");
        drawer.TextContent.ShouldContain("An argument has a name of 1 to 64 letters");
        drawer.TextContent.ShouldContain("The template names an argument that the prompt does not declare.");
        Toasts.Shown.ShouldBeEmpty();
    }

    [Fact]
    public void ANameAnotherPromptHasIsSaidAtTheName()
    {
        Server.AddPrompt("summarize", "Summarize.");
        var cut = Shown();

        Button(cut, "New prompt").Click();
        Field(Dialog(cut, "mcp-prompt-drawer"), "Name").Input("summarize");
        Field(Dialog(cut, "mcp-prompt-drawer"), "Template").Input("Again.");
        cut.Find("#mcp-prompt-form").Submit();

        cut.WaitForAssertion(() => Dialog(cut, "mcp-prompt-drawer").TextContent.ShouldContain("Another prompt of the site has this name."));
    }

    [Fact]
    public void TooManyPromptsIsSaidInAnAlert()
    {
        var cut = Shown();
        Server.Refuse = request => request.Method == HttpMethod.Post ? Problem(400, "FCMS1623", path: "") : null;

        Button(cut, "New prompt").Click();
        Field(Dialog(cut, "mcp-prompt-drawer"), "Name").Input("summarize");
        Field(Dialog(cut, "mcp-prompt-drawer"), "Template").Input("Summarize.");
        cut.Find("#mcp-prompt-form").Submit();

        cut.WaitForAssertion(() => Dialog(cut, "mcp-prompt-drawer").QuerySelector(".fl-alert")!.TextContent
            .ShouldContain("The site has as many stored prompts as it may, or the prompt has too many arguments."));
    }

    [Fact]
    public void ClosingWithChangesAsksFirst()
    {
        var cut = Shown();

        Button(cut, "New prompt").Click();
        Field(Dialog(cut, "mcp-prompt-drawer"), "Name").Input("summarize");
        Button(Dialog(cut, "mcp-prompt-drawer"), "Cancel").Click();
        Dialog(cut, "mcp-prompt-discard-dialog").TextContent.ShouldContain("The new prompt is not saved, and is lost.");
        Button(Dialog(cut, "mcp-prompt-discard-dialog"), "Discard the changes").Click();

        Button(cut, "New prompt").Click();
        Field(Dialog(cut, "mcp-prompt-drawer"), "Name").GetAttribute("value").ShouldBeNullOrEmpty();
        Server.Writes.ShouldBeEmpty();
    }

    [Fact]
    public void DeletingAsksFirstAndAPromptGoneMeanwhileIsSaid()
    {
        var kept = Server.AddPrompt("summarize", "Summarize.");
        var gone = Server.AddPrompt("translate", "Translate.");
        var cut = Shown();

        MenuItem(cut, $"mcp-prompt-menu-{kept:N}", "Delete…").Click();
        Server.Writes.ShouldBeEmpty();
        Button(Dialog(cut, "mcp-prompt-delete-dialog"), "Delete the prompt").Click();
        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The prompt summarize is deleted."]));

        Server.Prompts.Clear();
        MenuItem(cut, $"mcp-prompt-menu-{gone:N}", "Delete…").Click();
        Button(Dialog(cut, "mcp-prompt-delete-dialog"), "Delete the prompt").Click();
        cut.WaitForAssertion(() => cut.Find(".fl-app-shell__page .fl-alert").TextContent.ShouldBe("The prompt translate no longer exists. The list is read again."));
    }

    [Fact]
    public void APromptDeletedWhileItIsChangedKeepsTheValuesAsANewPrompt()
    {
        var id = Server.AddPrompt("summarize", "Summarize.");
        var cut = Shown();

        MenuItem(cut, $"mcp-prompt-menu-{id:N}", "Change…").Click();
        Field(Dialog(cut, "mcp-prompt-drawer"), "Template").Input("Summarize briefly.");
        Server.Prompts.Clear();
        cut.Find("#mcp-prompt-form").Submit();

        cut.WaitForAssertion(() => Dialog(cut, "mcp-prompt-drawer").QuerySelector(".fl-alert")!.TextContent.ShouldContain("The prompt summarize no longer exists."));
        var drawer = Dialog(cut, "mcp-prompt-drawer");
        Field(drawer, "Template").GetAttribute("value").ShouldBe("Summarize briefly.");
        Button(drawer, "Create the prompt").HasAttribute("disabled").ShouldBeFalse();
        cut.Find("#mcp-prompt-form").Submit();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The prompt summarize is created."]));
        Server.Writes.ShouldBe([$"PUT mcp/prompts/{id:D}", "POST mcp/prompts"]);
    }

    // A change is based on the version opened, so one made elsewhere since is refused: the drawer says so and keeps what was
    // typed, and the list is read again.
    [Fact]
    public void AChangeOfAPromptChangedElsewhereChangesNothingAndKeepsWhatWasTyped()
    {
        var id = Server.AddPrompt("summarize", "Summarize.");
        var cut = Shown();

        MenuItem(cut, $"mcp-prompt-menu-{id:N}", "Change…").Click();
        Server.ChangePromptElsewhere(id, "Summarize for experts.");
        Field(Dialog(cut, "mcp-prompt-drawer"), "Template").Input("Summarize briefly.");
        cut.Find("#mcp-prompt-form").Submit();

        cut.WaitForAssertion(() => Dialog(cut, "mcp-prompt-drawer").QuerySelector(".fl-alert--warning")!.TextContent
            .ShouldContain("The prompt summarize was changed elsewhere after you opened it, so your changes were not saved."));
        Server.Requests.Single(request => request.Method == HttpMethod.Put).IfMatch.ShouldBe("1");
        Field(Dialog(cut, "mcp-prompt-drawer"), "Template").GetAttribute("value").ShouldBe("Summarize briefly.");
        Toasts.Shown.ShouldBeEmpty();
        Server.Prompts.Single()["template"]!.GetValue<string>().ShouldBe("Summarize for experts.");
        Server.Requests.Count(request => request.Method == HttpMethod.Get).ShouldBe(2);
    }

    private IRenderedComponent<McpPromptsPage> Shown()
    {
        var cut = Render<McpPromptsPage>();
        cut.WaitForAssertion(() => (Server.Prompts.Count == 0 ? cut.FindAll(".fl-empty-state") : cut.FindAll("tbody tr")).ShouldNotBeEmpty());
        return cut;
    }
}
