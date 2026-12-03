using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The one browser case while the admin is rebuilt (#3743): the shell after a sign-in on the hosted page, and sign-out.
public sealed class SmokeTests(EndToEndHost host) : BrowserTest(host)
{
    [Fact]
    public async Task AnEditorSignsInSeesTheShellAndSignsOut()
    {
        var editor = await Host.CreateEditorAsync();
        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, "", editor);

        await Expect(tab.Page.GetByRole(AriaRole.Main)).ToBeVisibleAsync();
        await Expect(tab.Page.Locator("main .fl-stat-tile__label").GetByText(Repository.AdminText("Home.Tile.Drafts"), new LocatorGetByTextOptions { Exact = true })).ToBeVisibleAsync();

        await tab.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = editor.Email }).ClickAsync();
        await tab.Page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = Repository.AdminText("Shell.UserMenu.SignOut"), Exact = true }).ClickAsync();

        // The hosted logout page asks first.
        var signOut = tab.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Sign out", Exact = true });
        await Expect(signOut).ToBeVisibleAsync();
        new Uri(tab.Page.Url).AbsolutePath.ShouldBe("/account/logout");
        await signOut.ClickAsync();

        await Expect(tab.LoginField).ToBeVisibleAsync();
        browser.PolicyViolations.ShouldBeEmpty();
    }
}
