using System.Net.Http.Json;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// A bulk action of a plugin's admin half (#4163): the half is loaded in a real browser for its action, which is in the menu
// "More actions" of a list for a user with its permission, asks with its own text, and runs in the dialog of Core's actions.
public sealed class PluginHalfTests(EndToEndHost host) : BrowserTest(host)
{
    [Fact]
    public async Task ABulkActionOfAHalfIsInTheMenuOfWhoMayRunItAsksAndRuns()
    {
        var token = TestContext.Current.CancellationToken;
        using var api = await Host.ManagementClientAsync();
        await RuntimeTypes.MakeAsync(api, "review", token);
        try
        {
            foreach (var name in new[] { "Ada", "Grace" })
            {
                using var created = await api.PostAsJsonAsync("api/management/v1/content/review", new { title = $"{Mark} {name}" }, token);
                created.EnsureSuccessStatusCode();
            }

            // Two users of the same rights but for the permission the action asks for.
            var (without, withIt) = (await OpenBrowserAsync(), await OpenBrowserAsync());
            var (withoutTab, tab) = (await without.NewTabAsync(), await withIt.NewTabAsync());
            await SampleAdmin.ServeAsync(Host, [withoutTab.Page, tab.Page], token);
            await SelectBothAsync(without, withoutTab, await EditorAsync());
            await SelectBothAsync(withIt, tab, await Host.CreateEditorAsync(await Host.CreateEditorRoleAsync($"Approver {Mark}", SampleAdmin.Permission)));

            await Expect(Bar(withoutTab.Page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Bulk.Publish"), Exact = true })).ToBeVisibleAsync();
            await Expect(More(withoutTab.Page)).ToHaveCountAsync(0);

            var page = tab.Page;
            await Ui.PressAsync(More(page), "Enter");
            await Ui.PressAsync(page.Locator("#bulk-menu").GetByRole(AriaRole.Menuitem, new LocatorGetByRoleOptions { Name = "Approve", Exact = true }), "Enter");
            var ask = page.Locator("#confirm-bulk");
            await Expect(ask.Locator("#confirm-bulk-text")).ToHaveTextAsync("Approve 2 reviews?");
            await ask.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Approve", Exact = true }).ClickAsync();

            var run = page.Locator("#bulk-run");
            await Expect(run.Locator(".fl-alert")).ToContainTextAsync(Ui.Format(Repository.AdminText("Content.Bulk.Ended"), "2", "0"));
            await Expect(run.Locator("tbody tr")).ToHaveCountAsync(2);
            await run.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Bulk.Close"), Exact = true }).Last.ClickAsync();
            await Expect(run).ToHaveCountAsync(0);
            without.PolicyViolations.ShouldBeEmpty();
            withIt.PolicyViolations.ShouldBeEmpty();
        }
        finally
        {
            await RuntimeTypes.DeleteAsync(api, "review", CancellationToken.None);
        }
    }

    private async Task SelectBothAsync(AdminBrowser browser, AdminTab tab, Editor user)
    {
        await tab.Page.GotoAsync(new Uri(Host.Admin, $"content/review?filter[title][contains]={Mark}").AbsoluteUri);
        await browser.SignInOnTheHostedPageAsync(tab, user);
        await Expect(tab.Page.Locator("main tbody tr")).ToHaveCountAsync(2);
        await tab.Page.Locator("main input[name='selected']").Nth(0).CheckAsync();
        await tab.Page.Locator("main input[name='selected']").Nth(1).CheckAsync();
    }

    private static ILocator Bar(IPage page) => page.Locator(".fl-toolbar--selection");

    private static ILocator More(IPage page) =>
        Bar(page).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Bulk.More"), Exact = true });
}
