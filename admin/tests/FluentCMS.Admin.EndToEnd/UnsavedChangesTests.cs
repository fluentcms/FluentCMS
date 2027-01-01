using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The question about unsaved changes (IUnsavedChanges) in a real browser, on a form in a drawer of an admin half: Escape
// leaves the drawer, a closed tab and a link ask, and the question stands over the drawer and gives focus back to it.
public sealed class UnsavedChangesTests(EndToEndHost host) : BrowserTest(host)
{
    [Fact]
    public async Task AFormInADrawerIsAskedAboutBeforeItsChangesGo()
    {
        var browser = await OpenBrowserAsync();
        var page = (await SignedInTabAsync(browser, "webhooks", await Host.CreateEditorAsync("Super Admin"))).Page;
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Text("Webhooks.Page.Heading"));
        await page.Locator("#admin-nav").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = Repository.AdminText("Shell.Sidebar.Home"), Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(Host.Admin.AbsoluteUri);
        await page.GoBackAsync();
        await page.Locator("main").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Text("Webhooks.Form.NewHeading"), Exact = true }).First.ClickAsync();
        var name = page.Locator("#webhook-form-name");
        await Ui.FocusAsync(name);
        await name.PressSequentiallyAsync("Rebuild");
        await page.Keyboard.PressAsync("Escape");
        await Expect(name).ToHaveValueAsync("Rebuild");
        await Expect(name).ToBeVisibleAsync();

        string? asked = null;
        page.Dialog += async (_, dialog) =>
        {
            asked = dialog.Type;
            await dialog.DismissAsync();
        };
        await page.CloseAsync(new PageCloseOptions { RunBeforeUnload = true });
        await Ui.UntilAsync(() => asked is not null, "closing the tab did not ask");
        asked.ShouldBe("beforeunload");

        var question = page.Locator("#unsaved-changes-dialog");
        await page.GoForwardAsync();
        await Expect(question).ToBeVisibleAsync();
        await Expect(Button(question, "Shell.UnsavedChanges.Stay")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(question).ToBeHiddenAsync();
        await Ui.FocusReturnedAsync(name);
        await Expect(name).ToHaveValueAsync("Rebuild");

        await page.GoForwardAsync();
        await Button(question, "Shell.UnsavedChanges.Leave").ClickAsync();
        await Expect(page).ToHaveURLAsync(Host.Admin.AbsoluteUri);
        await Expect(name).ToHaveCountAsync(0);
        browser.PolicyViolations.ShouldBeEmpty();
    }

    private static string Text(string key) => Repository.Text("plugins/FluentCMS.Plugins.Webhooks.Admin/WebhooksResources.resx", key);

    private static ILocator Button(ILocator dialog, string key) =>
        dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText(key), Exact = true });
}
