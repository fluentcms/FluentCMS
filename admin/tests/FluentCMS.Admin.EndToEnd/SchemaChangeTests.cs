using System.Text.Json.Nodes;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// A session that stays open while the host comes to serve another schema (ADR 0017): the navigation shows the type added and
// loses the one retired, with no reload and no new sign-in. The reference host changes no schema while it runs, so it is
// started again with another; the change on a running host is in ShellTests of the API tests.
[Trait("Host", "Publish")]
public sealed class SchemaChangeTests(EndToEndHost host) : BrowserTest(host)
{
    [Fact]
    public async Task ATypeAddedWhileASessionIsOpenIsEditedAndLeavesOnceItIsRetired()
    {
        var browser = await OpenBrowserAsync();
        var page = (await SignedInTabAsync(browser, "content/author")).Page;
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Author");
        await Expect(Link(page, "Event")).ToHaveCountAsync(0);
        await page.EvaluateAsync("() => { window.sameDocument = true; }");
        try
        {
            await Host.ServeAlsoAsync(new JsonObject
            {
                ["name"] = "event",
                ["fields"] = new JsonArray(new JsonObject { ["name"] = "title", ["type"] = "text" }),
            });
            await Link(page, "Article").ClickAsync();
            await Link(page, "Event").ClickAsync();
            await Expect(page.Locator("main h1")).ToHaveTextAsync("Event");

            await page.Locator("main").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.List.New"), Exact = true }).First.ClickAsync();
            await Title(page).FillAsync($"{Mark} Launch");
            await Save(page).ClickAsync();
            await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Launch");
            await Title(page).FillAsync($"{Mark} Party");
            await Save(page).ClickAsync();
            await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Party");
        }
        finally
        {
            await Host.ServeAlsoAsync();
        }

        await Link(page, "Author").ClickAsync();
        await Expect(Link(page, "Event")).ToHaveCountAsync(0);
        await Expect(Link(page, "Article")).ToBeVisibleAsync();
        (await page.EvaluateAsync<bool>("() => window.sameDocument === true")).ShouldBeTrue();
        browser.PolicyViolations.ShouldBeEmpty();
    }

    private static ILocator Link(IPage page, string text) =>
        page.Locator("#admin-nav").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = text, Exact = true });

    private static ILocator Title(IPage page) => page.Locator("main").GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Title", Exact = true });

    private static ILocator Save(IPage page) =>
        page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Save"), Exact = true });
}
