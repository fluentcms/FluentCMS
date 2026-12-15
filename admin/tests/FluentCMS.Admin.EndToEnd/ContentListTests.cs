using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The list of a type across a site switch (#3773): the list is read again in the new site, without the search of the site
// before, the switch is said, and focus stays in the switcher; and a bulk run over an entry deleted elsewhere (#3986).
public sealed class ContentListTests(EndToEndHost host) : BrowserTest(host)
{
    [Fact]
    public async Task ASiteSwitchReadsTheListAgainInTheNewSiteWithoutTheSearch()
    {
        using (var api = await Host.ManagementClientAsync())
        {
            using var created = await api.PostAsJsonAsync("api/management/v1/content/author", new { name = $"{Mark} Ada", slug = $"{Mark}-ada" }, TestContext.Current.CancellationToken);
            created.EnsureSuccessStatusCode();
        }

        var second = Host.Sites.Single(site => !site.IsDefault);
        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, $"content/author?q={Mark}");
        var page = tab.Page;
        var rows = page.Locator("main tbody tr");
        await Expect(rows.Filter(new LocatorFilterOptions { HasText = Mark })).ToHaveCountAsync(1);

        var switchText = Repository.AdminText("Shell.SiteSwitcher.Switch");
        var switcher = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { NameRegex = new Regex(Regex.Escape(switchText.Split(". ")[^1]) + "$") });
        await Ui.PressAsync(switcher, "Enter");
        var chosen = page.GetByRole(AriaRole.Menuitemradio, new PageGetByRoleOptions { NameRegex = new Regex("^" + Regex.Escape(second.Name) + @"\b") });
        await Ui.PressAsync(chosen, "Enter");

        await Expect(switcher).ToHaveAccessibleNameAsync(new Regex("^" + Regex.Escape(Ui.Format(switchText.Split("{1}")[0], second.Name))));
        await Expect(page.Locator(".fl-toast-region__list[aria-live=polite]")).ToContainTextAsync(Ui.Format(Repository.AdminText("Shell.SiteSwitcher.Switched"), second.Name));
        await Expect(page).Not.ToHaveURLAsync(new Regex("[?&]q="));
        await Expect(page.GetByRole(AriaRole.Searchbox, new PageGetByRoleOptions { Name = Repository.AdminText("Content.Search.Label") })).ToHaveValueAsync("");
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Author");
        await Expect(rows.Filter(new LocatorFilterOptions { HasText = Mark })).ToHaveCountAsync(0);

        // The menu of sites is a choice, which stays open after a pick, and the switcher is kept through the switch, so focus
        // stays on the site chosen; Escape gives it back to the switcher's button.
        await Expect(chosen).ToBeFocusedAsync();
        await Expect(chosen).ToBeCheckedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Ui.FocusReturnedAsync(switcher);
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // An entry selected in the list and deleted elsewhere before the run is shown "Not found", is not counted as failed, and
    // leaves the selection; the result is read out once, from the shell's polite region.
    [Fact]
    public async Task AnEntryDeletedElsewhereBeforeARunShowsAsNotFoundAndLeavesTheSelection()
    {
        Guid gone;
        using (var api = await Host.ManagementClientAsync())
        {
            using var kept = await api.PostAsJsonAsync("api/management/v1/content/author", new { name = $"{Mark} Ada", slug = $"{Mark}-ada" }, TestContext.Current.CancellationToken);
            kept.EnsureSuccessStatusCode();
            using var created = await api.PostAsJsonAsync("api/management/v1/content/author", new { name = $"{Mark} Grace", slug = $"{Mark}-grace" }, TestContext.Current.CancellationToken);
            created.EnsureSuccessStatusCode();
            gone = (await created.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["id"]!.GetValue<Guid>();
        }

        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, $"content/author?filter[name][contains]={Mark}");
        var page = tab.Page;
        await Expect(page.Locator("main tbody tr")).ToHaveCountAsync(2);
        await page.Locator("main input[name='selected']").Nth(0).CheckAsync();
        await page.Locator("main input[name='selected']").Nth(1).CheckAsync();
        await Expect(page.Locator(".fl-toolbar__count")).ToHaveTextAsync(Ui.Format(Repository.AdminText("Content.List.Selected"), "2"));

        using (var api = await Host.ManagementClientAsync())
        {
            using var deleted = await api.DeleteAsync($"api/management/v1/content/author/{gone:D}", TestContext.Current.CancellationToken);
            deleted.EnsureSuccessStatusCode();
        }

        var publish = Repository.AdminText("Content.Bulk.Publish");
        await page.Locator(".fl-toolbar--selection").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = publish, Exact = true }).ClickAsync();
        await page.Locator("#confirm-bulk").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = publish, Exact = true }).ClickAsync();

        var run = page.Locator("#bulk-run");
        var outcome = Ui.Format(Repository.AdminText("Content.Bulk.Ended"), "1", "0");
        await Expect(run.Locator(".fl-alert")).ToContainTextAsync(outcome);
        await Expect(run.Locator(".fl-alert")).ToContainTextAsync(Repository.AdminText("Content.Bulk.GoneOne"));
        await Expect(run.Locator("tbody tr").Filter(new LocatorFilterOptions { HasText = $"{Mark} Grace" })).ToContainTextAsync(Repository.AdminText("Content.Bulk.Status.gone"));
        var live = page.Locator(":is([aria-live], [role=status], [role=alert], [role=log])").Filter(new LocatorFilterOptions { HasText = outcome });
        await Expect(live).ToHaveCountAsync(1);
        await Expect(live).ToHaveAttributeAsync("aria-live", "polite");
        await run.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Bulk.Close"), Exact = true }).Last.ClickAsync();

        await Expect(run).ToHaveCountAsync(0);
        await Expect(page.Locator(".fl-toolbar--selection")).ToHaveCountAsync(0);
        await Expect(page.Locator("main tbody tr")).ToHaveCountAsync(1);
        browser.PolicyViolations.ShouldBeEmpty();
    }
}
