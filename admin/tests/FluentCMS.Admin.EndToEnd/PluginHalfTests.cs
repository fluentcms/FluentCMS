using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// A bulk action of a plugin's admin half (#4163): the half is loaded in a real browser for its action, which is in the menu
// "More actions" of a list, asks with its own text, and runs in the dialog of Core's actions.
public sealed class PluginHalfTests(EndToEndHost host) : BrowserTest(host)
{
    [Fact]
    public async Task ABulkActionOfAHalfIsInTheMenuAsksAndRuns()
    {
        var token = TestContext.Current.CancellationToken;
        using (var api = await Host.ManagementClientAsync())
        {
            await ReviewTypeAsync(api, token);
            foreach (var name in new[] { "Ada", "Grace" })
            {
                using var created = await api.PostAsJsonAsync("api/management/v1/content/review", new { title = $"{Mark} {name}" }, token);
                created.EnsureSuccessStatusCode();
            }
        }

        var browser = await OpenBrowserAsync();
        var tab = await browser.NewTabAsync();
        var page = tab.Page;
        await SampleAdmin.ServeAsync(Host, page, token);
        await page.GotoAsync(new Uri(Host.Admin, $"content/review?filter[title][contains]={Mark}").AbsoluteUri);
        await browser.SignInOnTheHostedPageAsync(tab, await Host.CreateEditorAsync("Super Admin"));
        await Expect(page.Locator("main tbody tr")).ToHaveCountAsync(2);
        await page.Locator("main input[name='selected']").Nth(0).CheckAsync();
        await page.Locator("main input[name='selected']").Nth(1).CheckAsync();

        var more = page.Locator(".fl-toolbar--selection").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Bulk.More"), Exact = true });
        await Ui.PressAsync(more, "Enter");
        await Ui.PressAsync(page.Locator("#bulk-menu").GetByRole(AriaRole.Menuitem, new LocatorGetByRoleOptions { Name = "Approve", Exact = true }), "Enter");
        var ask = page.Locator("#confirm-bulk");
        await Expect(ask.Locator("#confirm-bulk-text")).ToHaveTextAsync("Approve 2 reviews?");
        await ask.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Approve", Exact = true }).ClickAsync();

        var run = page.Locator("#bulk-run");
        await Expect(run.Locator(".fl-alert")).ToContainTextAsync(Ui.Format(Repository.AdminText("Content.Bulk.Ended"), "2", "0"));
        await Expect(run.Locator("tbody tr")).ToHaveCountAsync(2);
        await run.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Bulk.Close"), Exact = true }).Last.ClickAsync();
        await Expect(run).ToHaveCountAsync(0);
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // The type the sample half's action is for, which stays for a second run of the case on the same host.
    private static async Task ReviewTypeAsync(HttpClient api, CancellationToken token)
    {
        var types = (await api.GetFromJsonAsync<JsonObject>("api/management/v1/types", token))!;
        if (types["items"]!.AsArray().Any(type => (string?)type!["name"] == "review"))
        {
            return;
        }

        var review = new { name = "review", fields = new[] { new { name = "title", type = "text" } } };
        using var made = await api.PostAsJsonAsync("api/management/v1/types", new { version = types["version"], definitions = new { collections = new[] { review } } }, token);
        made.EnsureSuccessStatusCode();
    }
}
