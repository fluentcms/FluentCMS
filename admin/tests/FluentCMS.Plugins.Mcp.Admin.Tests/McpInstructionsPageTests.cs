using Bunit;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Mcp.Admin.Tests;

public sealed class McpInstructionsPageTests : McpTestContext
{
    [Fact]
    public void UnwrittenGuidelinesAreWrittenInTheDialog()
    {
        var cut = Shown();

        cut.Find("tbody button").TextContent.ShouldContain("Guidelines of the site");
        cut.Find("tbody button").Click();
        var dialog = Dialog(cut, "mcp-instruction-dialog");
        Button(dialog, "Save").HasAttribute("disabled").ShouldBeTrue();
        Field(dialog, "Guidelines").Input("Write plainly.");
        cut.Find("#mcp-instruction-form").Submit();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The guidelines of the site are saved."]));
        Server.Writes.ShouldBe(["PUT mcp/instructions"]);
        Server.Requests.Single(request => request.Method == HttpMethod.Put).IfMatch.ShouldBe("0");
        cut.WaitForAssertion(() => cut.Find("tbody").TextContent.ShouldContain("Write plainly."));
    }

    // A save is based on the version opened, so one made elsewhere since is refused: the dialog says so and keeps what was
    // typed, and the table shows the text as it is now.
    [Fact]
    public void ASaveOfATextChangedElsewhereChangesNothingAndKeepsWhatWasTyped()
    {
        Server.AddInstruction(null, "Write plainly.", version: 3);
        var cut = Shown();

        MenuItem(cut, "mcp-instruction-menu-guidelines", "Change…").Click();
        Server.ChangeInstructionElsewhere(null, "Write for experts.");
        Field(Dialog(cut, "mcp-instruction-dialog"), "Guidelines").Input("Write for everyone.");
        cut.Find("#mcp-instruction-form").Submit();

        cut.WaitForAssertion(() => Dialog(cut, "mcp-instruction-dialog").QuerySelector(".fl-alert--warning")!.TextContent
            .ShouldContain("The text was changed elsewhere after you opened it, so your changes were not saved."));
        Server.Requests.Single(request => request.Method == HttpMethod.Put).IfMatch.ShouldBe("3");
        Field(Dialog(cut, "mcp-instruction-dialog"), "Guidelines").GetAttribute("value").ShouldBe("Write for everyone.");
        Toasts.Shown.ShouldBeEmpty();
        cut.WaitForAssertion(() => cut.Find("tbody").TextContent.ShouldContain("Write for experts."));
        Server.Instructions.Single()["text"]!.GetValue<string>().ShouldBe("Write for experts.");
    }

    [Fact]
    public void InstructionsForATypeAreWrittenForOneNotYetWritten()
    {
        Server.AddInstruction("article", "Cite a source.");
        var cut = Shown();

        Button(cut, "Write instructions").Click();
        var select = Dialog(cut, "mcp-instruction-dialog").QuerySelector("select")!;
        select.QuerySelectorAll("option").Select(option => option.TextContent.Trim()).ShouldNotContain("Article");
        select.Change("product");
        Field(Dialog(cut, "mcp-instruction-dialog"), "Instructions").Input("Give the price.");
        cut.Find("#mcp-instruction-form").Submit();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The instructions of Product are saved."]));
        Server.Writes.ShouldBe(["PUT mcp/instructions/product"]);
    }

    // The app's own text for a type reaches the page through the schema, as the sidebar names the type.
    [Fact]
    public void ATypeIsNamedByTheAppsText()
    {
        Schema.AppTexts["product"] = "Goods";
        Server.AddInstruction("product", "Give the price.");

        var cut = Shown();

        cut.Find("tbody").TextContent.ShouldContain("Goods");
        cut.Find("tbody").TextContent.ShouldNotContain("Product");
    }

    [Fact]
    public void WithEveryTypeWrittenTheDialogSaysSoForTheTypesTheCallerReads()
    {
        Server.AddInstruction("article", "Cite a source.");
        Server.AddInstruction("product", "Give the price.");
        var cut = Shown();
        // The moment is the user's, as the shell formats it.
        cut.Find("tbody").TextContent.ShouldContain("2026-11-21");

        Button(cut, "Write instructions").Click();

        Dialog(cut, "mcp-instruction-dialog").TextContent.ShouldContain("Every content type you may read has instructions.");
    }

    [Fact]
    public void AnEmptyTextOrARefusedOneIsSaidAtTheField()
    {
        Server.AddInstruction(null, "Write plainly.");
        var cut = Shown();

        MenuItem(cut, "mcp-instruction-menu-guidelines", "Change…").Click();
        Field(Dialog(cut, "mcp-instruction-dialog"), "Guidelines").Input("   ");
        cut.Find("#mcp-instruction-form").Submit();
        Dialog(cut, "mcp-instruction-dialog").TextContent.ShouldContain("Enter a text, or remove the instructions to have none.");
        Server.Writes.ShouldBeEmpty();

        Server.Refuse = request => request.Method == HttpMethod.Put ? Problem(400, "FCMS1620") : null;
        Field(Dialog(cut, "mcp-instruction-dialog"), "Guidelines").Input("Write\u0001plainly.");
        cut.Find("#mcp-instruction-form").Submit();

        cut.WaitForAssertion(() => Dialog(cut, "mcp-instruction-dialog").TextContent.ShouldContain("A text is up to 4,000 characters"));
        Toasts.Shown.ShouldBeEmpty();
    }

    [Fact]
    public void InstructionsOfATypeOutOfTheSchemaCanOnlyBeRemoved()
    {
        Server.AddInstruction("event", "Say the date.", orphaned: true);
        var cut = Shown();
        var menu = "mcp-instruction-menu-" + Convert.ToHexString("event"u8);

        cut.Find("tbody").TextContent.ShouldContain("Not in the schema");
        cut.Find($"#{menu}").QuerySelectorAll("[role=menuitem]").Select(item => item.TextContent.Trim()).ShouldBe(["Remove…"]);
        MenuItem(cut, menu, "Remove…").Click();
        Dialog(cut, "mcp-instruction-remove-dialog").TextContent.ShouldContain("Remove the instructions of event?");
        Button(Dialog(cut, "mcp-instruction-remove-dialog"), "Remove").Click();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The instructions of event are removed."]));
        Server.Writes.ShouldBe(["DELETE mcp/instructions/event"]);
    }

    [Fact]
    public void InstructionsRemovedMeanwhileCountAsRemoved()
    {
        Server.AddInstruction(null, "Write plainly.");
        var cut = Shown();
        Server.Refuse = request => request.Method == HttpMethod.Delete ? Problem(404, "FCMS1622") : null;

        MenuItem(cut, "mcp-instruction-menu-guidelines", "Remove…").Click();
        Button(Dialog(cut, "mcp-instruction-remove-dialog"), "Remove").Click();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldBe(["The guidelines of the site are removed."]));
    }

    private IRenderedComponent<McpInstructionsPage> Shown()
    {
        var cut = Render<McpInstructionsPage>();
        cut.WaitForAssertion(() => cut.FindAll("tbody tr").ShouldNotBeEmpty());
        return cut;
    }
}
