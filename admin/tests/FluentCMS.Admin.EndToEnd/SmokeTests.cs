using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The browser cases while the admin is rebuilt (#3743): the shell after a sign-in on the hosted page, with the home page and a
// content type in its navigation, the theme of the user menu, and sign-out; the list of a type, and a bulk publish from it;
// the page of an entry, saved and published; and the entry editor once through, from the list to the trash and back.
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

    // The list of the Blog sample's authors: a search, a filter added and cleared, a column hidden and two rows selected, each
    // written to the address.
    [Fact]
    public async Task AnEditorSearchesFiltersChoosesColumnsAndSelectsInAList()
    {
        using (var api = await Host.ManagementClientAsync())
        {
            foreach (var name in new[] { "Ada", "Grace" })
            {
                using var created = await api.PostAsJsonAsync("api/management/v1/content/author", new { name = $"{Mark} {name}", slug = $"{Mark}-{name}".ToLowerInvariant() }, TestContext.Current.CancellationToken);
                created.EnsureSuccessStatusCode();
            }
        }

        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, "content/author");
        var page = tab.Page;
        await Expect(page.Locator("main h1")).ToBeVisibleAsync();

        var search = page.GetByRole(AriaRole.Searchbox, new PageGetByRoleOptions { Name = Repository.AdminText("Content.Search.Label") });
        await search.FillAsync(Mark);
        await search.PressAsync("Enter");
        await Expect(page).ToHaveURLAsync(new Regex($"[?&]q={Mark}"));
        await search.FillAsync("");
        await search.PressAsync("Enter");
        await Expect(page).Not.ToHaveURLAsync(new Regex("[?&]q="));

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Repository.AdminText("Content.Filter.Add"), Exact = true }).ClickAsync();
        var dialog = page.Locator("#filter-dialog");
        await dialog.GetByLabel(Repository.AdminText("Content.Filter.Operator")).SelectOptionAsync("contains");
        await dialog.GetByLabel(Repository.AdminText("Content.Filter.Value"), new LocatorGetByLabelOptions { Exact = true }).FillAsync(Mark);
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Filter.Apply"), Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex($"filter\\[name\\]\\[contains\\]={Mark}"));
        await Expect(page.Locator("main tbody tr")).ToHaveCountAsync(2);

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Repository.AdminText("Content.List.Columns"), Exact = true }).ClickAsync();
        await page.Locator("#columns-menu").GetByText(Repository.AdminText("Content.List.Column.UpdatedAt"), new LocatorGetByTextOptions { Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("[?&]columns=status(&|$)"));
        await page.Keyboard.PressAsync("Escape");

        await page.Locator("main input[name='selected']").Nth(0).CheckAsync();
        await page.Locator("main input[name='selected']").Nth(1).CheckAsync();
        await Expect(page.Locator(".fl-toolbar--selection .fl-toolbar__count")).ToContainTextAsync("2");

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Repository.AdminText("Content.Filter.Clear"), Exact = true }).ClickAsync();
        await Expect(page).Not.ToHaveURLAsync(new Regex("filter\\["));
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // Two draft authors selected in the list, published after the confirmation in the run's dialog; once it is closed, the
    // list is read again with both published and nothing left selected.
    [Fact]
    public async Task AnEditorPublishesTwoSelectedEntriesFromAList()
    {
        using (var api = await Host.ManagementClientAsync())
        {
            foreach (var name in new[] { "Ada", "Grace" })
            {
                using var created = await api.PostAsJsonAsync("api/management/v1/content/author", new { name = $"{Mark} {name}", slug = $"{Mark}-{name}".ToLowerInvariant() }, TestContext.Current.CancellationToken);
                created.EnsureSuccessStatusCode();
            }
        }

        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, $"content/author?filter[name][contains]={Mark}");
        var page = tab.Page;
        var rows = page.Locator("main tbody tr");
        await Expect(rows).ToHaveCountAsync(2);

        await page.Locator("main input[name='selected']").Nth(0).CheckAsync();
        await page.Locator("main input[name='selected']").Nth(1).CheckAsync();
        var publish = Repository.AdminText("Content.Bulk.Publish");
        await page.Locator(".fl-toolbar--selection").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = publish, Exact = true }).ClickAsync();
        var confirmation = page.Locator("#confirm-bulk");
        await Expect(confirmation).ToBeVisibleAsync();
        await confirmation.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = publish, Exact = true }).ClickAsync();

        var run = page.Locator("#bulk-run");
        await Expect(run.Locator(".fl-alert--success")).ToContainTextAsync(Repository.AdminText("Content.Bulk.Ended").Replace("{0}", "2", StringComparison.Ordinal).Replace("{1}", "0", StringComparison.Ordinal));
        await Expect(run.Locator("tbody tr")).ToHaveCountAsync(2);
        await run.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Bulk.Close"), Exact = true }).Last.ClickAsync();

        await Expect(run).ToHaveCountAsync(0);
        await Expect(page.Locator(".fl-toolbar--selection")).ToHaveCountAsync(0);
        await Expect(rows.GetByText(Repository.AdminText("Content.Status.published"), new LocatorGetByTextOptions { Exact = true })).ToHaveCountAsync(2);
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // An author changed on its page, saved, then published, with the status of its locale in the header.
    [Fact]
    public async Task AnEditorChangesSavesAndPublishesAnEntry()
    {
        Guid id;
        using (var api = await Host.ManagementClientAsync())
        {
            using var created = await api.PostAsJsonAsync("api/management/v1/content/author", new { name = $"{Mark} Ada", slug = $"{Mark}-ada" }, TestContext.Current.CancellationToken);
            created.EnsureSuccessStatusCode();
            id = (await created.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["id"]!.GetValue<Guid>();
        }

        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, $"content/author/{id:D}");
        var page = tab.Page;
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Ada");

        await page.Locator("main").GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true }).FillAsync($"{Mark} Grace");
        await Expect(page.Locator(".fl-page-header__meta")).ToContainTextAsync(Repository.AdminText("Content.Form.Unsaved"));
        await tab.AnswerAsync(
            () => page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Form.Save"), Exact = true }).ClickAsync(),
            "PUT",
            tab.ManagementUrl($"content/author/{id:D}"));
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Grace");

        await page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Form.Publish"), Exact = true }).ClickAsync();

        await Expect(page.Locator(".fl-page-header__state")).ToHaveTextAsync(Repository.AdminText("Content.Status.published"));
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // A landing page opened from its list by the link in its first cell: its title changed, an author chosen in the picker and
    // a note added, saved, then published; the version history shows the save's version; a leave with a change not saved is
    // taken back; and the entry, moved to the trash, is opened by its address and restored as it was, published.
    [Fact]
    public async Task AnEditorEditsAnEntryThenTrashesAndRestoresIt()
    {
        Guid id;
        using (var api = await Host.ManagementClientAsync())
        {
            using var author = await api.PostAsJsonAsync("api/management/v1/content/author", new { name = $"{Mark} Ada", slug = $"{Mark}-ada" }, TestContext.Current.CancellationToken);
            author.EnsureSuccessStatusCode();
            using var created = await api.PostAsJsonAsync("api/management/v1/content/landing", new { title = $"{Mark} Landing" }, TestContext.Current.CancellationToken);
            created.EnsureSuccessStatusCode();
            id = (await created.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["id"]!.GetValue<Guid>();
        }

        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, $"content/landing?filter[title][contains]={Mark}");
        var page = tab.Page;
        var main = page.Locator("main");
        var actions = page.Locator(".fl-page-header__actions");
        var entryAddress = new Regex($"/admin/content/landing/{id:D}$");

        await main.Locator("tbody tr").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = $"{Mark} Landing", Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(entryAddress);
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Landing");

        await main.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Title", Exact = true }).FillAsync($"{Mark} Home");
        await Expect(page.Locator(".fl-page-header__meta")).ToContainTextAsync(Repository.AdminText("Content.Form.Unsaved"));

        await main.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Relation.ChooseEntry"), Exact = true }).ClickAsync();
        var picker = page.Locator("#relation-picker");
        var search = picker.GetByRole(AriaRole.Searchbox, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Search.Label") });
        var choice = picker.GetByRole(AriaRole.Radio, new LocatorGetByRoleOptions { Name = Ui.Format(Repository.AdminText("Content.Relation.ChooseRow"), $"{Mark} Ada"), Exact = true });
        var loading = picker.GetByText(Repository.AdminText("Content.Relation.Loading"), new LocatorGetByTextOptions { Exact = true });
        var authors = tab.ManagementUrl("content/author") + "?";
        await Expect(picker.Locator("tbody tr").First).ToBeVisibleAsync();
        await search.FillAsync(Mark);

        // The search index takes the new author a moment after its write, so a search that missed it is sent again, each
        // once the last has been answered and drawn: another Enter would cancel its read.
        await Ui.UntilAsync(
            async () =>
            {
                await tab.AnswerAsync(() => search.PressAsync("Enter"), response => response.Request.Method == "GET" && response.Url.StartsWith(authors, StringComparison.Ordinal));
                await Expect(loading).ToHaveCountAsync(0);
                return await choice.CountAsync() == 1;
            },
            "the picker never found the author made for the case");
        await choice.CheckAsync();
        await picker.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Relation.Choose"), Exact = true }).ClickAsync();
        await Expect(picker).ToBeHiddenAsync();
        await Expect(main.GetByText($"{Mark} Ada", new LocatorGetByTextOptions { Exact = true })).ToBeVisibleAsync();

        await main.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Nested.AddBlock"), Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = "Note", Exact = true }).ClickAsync();
        await main.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Text", Exact = true }).FillAsync($"{Mark} note");

        await tab.AnswerAsync(
            () => actions.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Form.Save"), Exact = true }).ClickAsync(),
            "PUT",
            tab.ManagementUrl($"content/landing/{id:D}"));
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Home");
        var version = Ui.Format(Repository.AdminText("Content.Versions.Version"), "2");
        await Expect(page.Locator(".fl-page-header__meta")).ToContainTextAsync(version);

        await actions.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Form.Publish"), Exact = true }).ClickAsync();
        await Expect(page.Locator(".fl-page-header__state")).ToHaveTextAsync(Repository.AdminText("Content.Status.published"));

        await OpenEntryActionAsync(page, "Content.Versions.Open");
        var history = page.Locator("#versions-panel");
        await Expect(history.Locator("tbody tr").First.Locator("th")).ToHaveTextAsync(version);
        // The panel's own Close, not its close icon or those of the toasts it shows over the page.
        var close = Repository.AdminText("Content.Panel.Close");
        await history.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = close, Exact = true }).Filter(Ui.Exactly(close)).ClickAsync();
        await Expect(history).ToBeHiddenAsync();

        var title = main.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Title", Exact = true });
        await title.FillAsync($"{Mark} Unsaved");
        await Expect(page.Locator(".fl-page-header__meta")).ToContainTextAsync(Repository.AdminText("Content.Form.Unsaved"));
        await page.Locator(".fl-page-header__back").ClickAsync();
        var leave = page.Locator("#leave-dialog");
        await Expect(leave).ToBeVisibleAsync();
        await leave.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Form.Leave.Cancel"), Exact = true }).ClickAsync();
        await Expect(leave).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(entryAddress);
        await Expect(title).ToHaveValueAsync($"{Mark} Unsaved");

        await OpenEntryActionAsync(page, "Content.Form.Trash");
        var trash = page.Locator("#trash-dialog");
        await trash.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Form.Trash"), Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/content/landing$"));

        await page.GotoAsync(new Uri(Host.Admin, $"content/landing/{id:D}").AbsoluteUri);
        await Expect(tab.Heading("Content.Form.InTrash.Title")).ToBeVisibleAsync();
        await main.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdminText("Content.Form.InTrash.Restore"), Exact = true }).ClickAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Home");
        await Expect(page.Locator(".fl-page-header__state")).ToHaveTextAsync(Repository.AdminText("Content.Status.published"));
        await Expect(main.GetByText($"{Mark} Ada", new LocatorGetByTextOptions { Exact = true })).ToBeVisibleAsync();
        await Expect(main.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Text", Exact = true })).ToHaveValueAsync($"{Mark} note");
        browser.PolicyViolations.ShouldBeEmpty();
    }

    private static async Task OpenEntryActionAsync(IPage page, string resourceKey)
    {
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Repository.AdminText("Content.Form.MoreEntryActions"), Exact = true }).ClickAsync();
        await page.Locator("#entry-menu").GetByRole(AriaRole.Menuitem, new LocatorGetByRoleOptions { Name = Repository.AdminText(resourceKey), Exact = true }).ClickAsync();
    }
}
