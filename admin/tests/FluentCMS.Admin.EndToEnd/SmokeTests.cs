using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The one browser case while the admin is rebuilt (#3743): the shell after a sign-in on the hosted page, with the home page
// and a content type in its navigation, the theme of the user menu, and sign-out.
public sealed class SmokeTests(EndToEndHost host) : BrowserTest(host)
{
    [Fact]
    public async Task AnEditorSignsInSeesTheShellChoosesAThemeAndSignsOut()
    {
        var editor = await Host.CreateEditorAsync();
        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, "", editor);
        var page = tab.Page;

        await Expect(page.GetByRole(AriaRole.Main)).ToBeVisibleAsync();
        await Expect(page.Locator("main .fl-stat-tile__label").GetByText(Repository.AdminText("Home.Tile.Drafts"), new LocatorGetByTextOptions { Exact = true })).ToBeVisibleAsync();
        var navigation = page.GetByRole(AriaRole.Navigation, new PageGetByRoleOptions { Name = Repository.AdminText("Shell.Sidebar.Label"), Exact = true });
        await Expect(navigation.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Memo", Exact = true })).ToHaveAttributeAsync("href", "content/memo");

        await page.Locator("#user-menu-button").ClickAsync();
        await page.GetByRole(AriaRole.Menuitemradio, new PageGetByRoleOptions { Name = Repository.AdminText("Shell.UserMenu.ThemeDark"), Exact = true }).ClickAsync();
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-fl-theme", "dark");

        if (!await page.Locator("#user-menu").IsVisibleAsync())
        {
            await page.Locator("#user-menu-button").ClickAsync();
        }

        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = Repository.AdminText("Shell.UserMenu.SignOut"), Exact = true }).ClickAsync();

        // The hosted logout page asks first.
        var signOut = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Sign out", Exact = true });
        await Expect(signOut).ToBeVisibleAsync();
        new Uri(page.Url).AbsolutePath.ShouldBe("/account/logout");
        await signOut.ClickAsync();

        await Expect(tab.LoginField).ToBeVisibleAsync();
        browser.PolicyViolations.ShouldBeEmpty();
    }
}
