using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The list of a type across a site switch (#3773): the list is read again in the new site, without the search of the site
// before, and the switch is said.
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
        await switcher.ClickAsync();
        await page.GetByRole(AriaRole.Menuitemradio, new PageGetByRoleOptions { NameRegex = new Regex("^" + Regex.Escape(second.Name) + @"\b") }).ClickAsync();

        await Expect(switcher).ToHaveAccessibleNameAsync(new Regex("^" + Regex.Escape(Ui.Format(switchText.Split("{1}")[0], second.Name))));
        await Expect(page.Locator(".fl-toast-region__list[aria-live=polite]")).ToContainTextAsync(Ui.Format(Repository.AdminText("Shell.SiteSwitcher.Switched"), second.Name));
        await Expect(page).Not.ToHaveURLAsync(new Regex("[?&]q="));
        await Expect(page.GetByRole(AriaRole.Searchbox, new PageGetByRoleOptions { Name = Repository.AdminText("Content.Search.Label") })).ToHaveValueAsync("");
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Author");
        await Expect(rows.Filter(new LocatorFilterOptions { HasText = Mark })).ToHaveCountAsync(0);
        browser.PolicyViolations.ShouldBeEmpty();
    }
}
