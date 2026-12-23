using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The main path of a review, by the keyboard: an author submits a draft to an editor, who finds it on the home page and in
// the queue, sends it back and approves it once it was submitted again. The reference host gives its workflow to no type, so
// the case gives it to proposal, a type no other case writes: every other type is published without a review. The rest is in
// the component tests of the admin half.
public sealed class WorkflowTests(EndToEndHost host) : BrowserTest(host)
{
    private const string Type = "proposal";

    [Fact]
    public async Task AnAuthorSubmitsADraftAndAnEditorSendsItBackAndThenApprovesIt()
    {
        await UseWorkflowAsync();
        var title = $"{Mark} Spring release";
        var author = await Host.CreateEditorAsync("Author");
        var editor = await EditorAsync();
        var writing = await SignedInTabAsync(await OpenBrowserAsync(), $"content/{Type}/new", author);
        await writing.Page.Locator("#field-title").FillAsync(title);
        var created = await writing.AnswerAsync(
            () => Ui.PressAsync(writing.Page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Save"), Exact = true }), "Enter"),
            response => response.Request.Method == "POST" && new Uri(response.Url).AbsolutePath.EndsWith($"/content/{Type}", StringComparison.Ordinal));
        var id = await Ui.CreatedIdAsync(created, $"content/{Type}");

        await Expect(Line(writing)).ToHaveTextAsync(Text("Workflows.Line.NotSent"));
        await TakeAsync(writing, id, "Submit", "Please read it.", editor.Email);
        await Expect(Line(writing)).ToHaveTextAsync(Ui.Format(Text("Workflows.Line.WaitingFor"), editor.Email));
        await Expect(Line(writing)).ToBeFocusedAsync();

        var reviewing = await SignedInTabAsync(await OpenBrowserAsync(), "", editor);
        var link = new LocatorGetByRoleOptions { Name = title, Exact = true };
        await Expect(reviewing.Page.GetByRole(AriaRole.List, new PageGetByRoleOptions { Name = Text("Workflows.Widget.Label"), Exact = true }).GetByRole(AriaRole.Link, link)).ToBeVisibleAsync();
        await Ui.PressAsync(reviewing.Page.Locator(".fl-app-shell__main").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = Text("Workflows.Widget.Queue"), Exact = true }), "Enter");
        await Ui.PressAsync(reviewing.Page.GetByRole(AriaRole.Rowheader).GetByRole(AriaRole.Link, link), "Enter");

        await Expect(Line(reviewing)).ToHaveTextAsync(Text("Workflows.Line.Yours"));
        await Expect(reviewing.Page.Locator("#publish-gate")).ToBeVisibleAsync();
        await TakeAsync(reviewing, id, "Reject", "Name the date.");
        await Expect(Line(reviewing)).ToHaveTextAsync(Text("Workflows.Line.SentBackByYou"));

        await writing.Page.ReloadAsync();
        await Expect(Line(writing)).ToHaveTextAsync(Ui.Format(Text("Workflows.Line.SentBack"), editor.Email));
        await Expect(Panel(writing)).ToContainTextAsync("Name the date.");
        await TakeAsync(writing, id, "Submit", "");

        await reviewing.Page.ReloadAsync();
        await TakeAsync(reviewing, id, "Approve", "");
        await Expect(Line(reviewing)).ToHaveTextAsync(Ui.Format(Text("Workflows.Line.Approved"), "1"));
        await Expect(reviewing.Page.Locator("#publish-gate")).ToHaveCountAsync(0);
    }

    // For the instance, as an administrator does in the settings; a run that did it before writes it again on its version.
    private async Task UseWorkflowAsync()
    {
        var area = new Uri("api/management/v1/settings/workflows/defaults", UriKind.Relative);
        using var api = await Host.ManagementClientAsync();
        using var read = await api.GetAsync(area, TestContext.Current.CancellationToken);
        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var write = new HttpRequestMessage(HttpMethod.Put, area) { Content = JsonContent.Create(new { types = new Dictionary<string, string> { [Type] = "editorial" } }) };
        write.Headers.IfMatch.Add(read.Headers.ETag ?? new EntityTagHeaderValue("\"0\""));
        using var written = await api.SendAsync(write, TestContext.Current.CancellationToken);
        written.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static async Task TakeAsync(AdminTab tab, Guid id, string step, string comment, string? assignee = null)
    {
        await Ui.PressAsync(Panel(tab).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = $"{step}…", Exact = true }), "Enter");
        var field = tab.Page.Locator("#workflow-step-comment");
        var dialog = tab.Page.GetByRole(AriaRole.Dialog).Filter(new LocatorFilterOptions { Has = field });
        await Expect(field).ToBeFocusedAsync();
        await field.FillAsync(comment);
        if (assignee is not null)
        {
            await Ui.FocusAsync(dialog.Locator("#workflow-step-people"));
            await dialog.Locator("#workflow-step-people").FillAsync(assignee);
            await dialog.GetByRole(AriaRole.Option, new LocatorGetByRoleOptions { Name = assignee, Exact = true }).ClickAsync();
        }

        var answer = await tab.AnswerAsync(
            () => Ui.PressAsync(dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = step, Exact = true }), "Enter"),
            response => response.Request.Method == "POST" && response.Url.Contains($"/workflows/entries/{Type}/{id:D}/transitions/", StringComparison.Ordinal));
        answer.Status.ShouldBe(200);
        await Expect(dialog).ToHaveCountAsync(0);
    }

    private static ILocator Panel(AdminTab tab) => tab.Page.Locator(".admin-entry-panel");

    private static ILocator Line(AdminTab tab) => Panel(tab).Locator(".admin-text").First;

    private static string Text(string key) => Repository.Text(Path.Combine("plugins", "FluentCMS.Plugins.Workflows.Admin", "WorkflowsResources.resx"), key);
}
