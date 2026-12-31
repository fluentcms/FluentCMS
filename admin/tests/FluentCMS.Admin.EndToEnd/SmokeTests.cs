using System.Net;
using System.Net.Http.Headers;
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
    // A user who manages roles sees, on a new role, the lock of a permission they do not hold on a box not yet ticked, and may
    // still tick it (A19).
    [Fact]
    public async Task ARoleManagerSeesTheLockOfAPermissionTheyDoNotHoldAndMayTickIt()
    {
        var role = $"Keeper {Mark}";
        using (var api = await Host.ManagementClientAsync())
        {
            object[] grants = [new { permission = "roles.manage" }, new { permission = "schema.read" }, new { permission = "content.*.read" }];
            using var created = await api.PostAsJsonAsync("api/management/v1/roles", new { name = role, grants }, TestContext.Current.CancellationToken);
            created.EnsureSuccessStatusCode();
        }

        var keeper = await Host.CreateEditorAsync(role);
        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, "roles/new", keeper);
        var page = tab.Page;
        var every = Repository.AdministrationText("Roles", "Roles.Grid.EveryType");
        var notHeld = Repository.AdministrationText("Roles", "Roles.Grants.NotHeld");
        var create = page.GetByRole(AriaRole.Checkbox, new PageGetByRoleOptions { Name = $"{every} {Repository.AdministrationText("Roles", "Roles.Grid.Operation.create")}", Exact = true });
        var read = page.GetByRole(AriaRole.Checkbox, new PageGetByRoleOptions { Name = $"{every} {Repository.AdministrationText("Roles", "Roles.Grid.Operation.read")}", Exact = true });

        await Expect(create).Not.ToBeCheckedAsync();
        await Expect(create).ToBeEnabledAsync();
        await Expect(create).ToHaveAccessibleDescriptionAsync(notHeld);
        await Expect(read).Not.ToHaveAccessibleDescriptionAsync(notHeld);
        await Ui.PressAsync(create, "Space");
        await Expect(create).ToBeCheckedAsync();
        await Expect(create).ToHaveAccessibleDescriptionAsync(notHeld);
        browser.PolicyViolations.ShouldBeEmpty();
    }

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
        await Expect(page.Locator(".fl-page-header__meta")).ToContainTextAsync(Repository.EditorText("Content.Form.Unsaved"));
        await tab.AnswerAsync(
            () => page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Save"), Exact = true }).ClickAsync(),
            response => response.Request.Method == "PUT" && response.Url.StartsWith(tab.ManagementUrl($"content/author/{id:D}?"), StringComparison.Ordinal));
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Grace");

        await page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Publish"), Exact = true }).ClickAsync();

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
        await Expect(page.Locator(".fl-page-header__meta")).ToContainTextAsync(Repository.EditorText("Content.Form.Unsaved"));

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
            () => actions.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Save"), Exact = true }).ClickAsync(),
            response => response.Request.Method == "PUT" && response.Url.StartsWith(tab.ManagementUrl($"content/landing/{id:D}?"), StringComparison.Ordinal));
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Home");
        var version = Ui.Format(Repository.EditorText("Content.Versions.Version"), "2");
        await Expect(page.Locator(".fl-page-header__meta")).ToContainTextAsync(version);

        await actions.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Publish"), Exact = true }).ClickAsync();
        await Expect(page.Locator(".fl-page-header__state")).ToHaveTextAsync(Repository.AdminText("Content.Status.published"));

        await OpenEntryActionAsync(page, "Content.Versions.Open");
        var history = page.Locator("#versions-panel");
        await Expect(history.Locator("tbody tr").First.Locator("th")).ToHaveTextAsync(version);
        // The panel's own Close, not its close icon or those of the toasts it shows over the page.
        var close = Repository.EditorText("Content.Panel.Close");
        await history.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = close, Exact = true }).Filter(Ui.Exactly(close)).ClickAsync();
        await Expect(history).ToBeHiddenAsync();

        // A leave asks only while the server does not keep the change, so the autosave is cut off.
        await page.RouteAsync("**/autosave", route => route.AbortAsync());
        var title = main.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Title", Exact = true });
        await title.FillAsync($"{Mark} Unsaved");
        await Expect(page.Locator(".fl-page-header__meta")).ToContainTextAsync(Repository.EditorText("Content.Form.Unsaved"));
        await page.Locator(".fl-page-header__back").ClickAsync();
        var leave = page.Locator("#leave-dialog");
        await Expect(leave).ToBeVisibleAsync();
        await leave.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Leave.Cancel"), Exact = true }).ClickAsync();
        await Expect(leave).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(entryAddress);
        await Expect(title).ToHaveValueAsync($"{Mark} Unsaved");

        await OpenEntryActionAsync(page, "Content.Form.Trash");
        var trash = page.Locator("#trash-dialog");
        await trash.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Trash"), Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/content/landing$"));

        await page.GotoAsync(new Uri(Host.Admin, $"content/landing/{id:D}").AbsoluteUri);
        await Expect(page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = Repository.EditorText("Content.Form.InTrash.Title"), Exact = true })).ToBeVisibleAsync();
        await main.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.InTrash.Restore"), Exact = true }).ClickAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Home");
        await Expect(page.Locator(".fl-page-header__state")).ToHaveTextAsync(Repository.AdminText("Content.Status.published"));
        await Expect(main.GetByText($"{Mark} Ada", new LocatorGetByTextOptions { Exact = true })).ToBeVisibleAsync();
        await Expect(main.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Text", Exact = true })).ToHaveValueAsync($"{Mark} note");
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // The administration of slice S4 once through, as a Super Admin of the case's own: a user invited with a role and the
    // invitation pending, a user opened; a role of the case's own given a permission in its grid; an API key made, its secret
    // shown and put away, then revoked; a member added and put in a group; a file uploaded, its alt text and title saved in
    // its panel, then chosen in the picker of a media field; plugins, jobs with their dead letters, and diagnostics; an area
    // of settings changed and its defaults opened; a locale added to the site, disabled and removed; and the four tabs of the
    // account, with a preference saved.
    [Fact]
    public async Task AnAdministratorGoesThroughTheAdministrationPages()
    {
        var admin = await Host.CreateEditorAsync("Super Admin");
        Guid role, landing;
        using (var api = await Host.ManagementClientAsync())
        {
            using var createdRole = await api.PostAsJsonAsync("api/management/v1/roles", new { name = $"Role {Mark}", grants = Array.Empty<object>() }, TestContext.Current.CancellationToken);
            createdRole.EnsureSuccessStatusCode();
            role = (await createdRole.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["id"]!.GetValue<Guid>();
            using var group = await api.PostAsJsonAsync("api/management/v1/member-groups", new { name = Mark, roleId = "00000000-0000-7000-8000-000000000005" }, TestContext.Current.CancellationToken);
            group.EnsureSuccessStatusCode();
            using var created = await api.PostAsJsonAsync("api/management/v1/content/landing", new { title = $"{Mark} Landing" }, TestContext.Current.CancellationToken);
            created.EnsureSuccessStatusCode();
            landing = (await created.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["id"]!.GetValue<Guid>();
        }

        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, "users", admin);

        await UsersAsync(tab, admin);
        await RoleAsync(tab, role);
        await ApiKeyAsync(browser, tab);
        await MemberAsync(tab);
        await MediaAsync(tab, landing);
        await SystemPagesAsync(tab);
        await SettingsAndSitesAsync(tab);
        await AccountAsync(tab);

        browser.PolicyViolations.ShouldBeEmpty();
    }

    private static string Users(string key) => Repository.AdministrationText("Users", key);

    private async Task UsersAsync(AdminTab tab, Editor admin)
    {
        var page = tab.Page;
        await Expect(tab.Page.Locator("main h1")).ToHaveTextAsync(Repository.AdministrationHeading("Users"));
        await page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Users("Users.Invite.Heading"), Exact = true }).ClickAsync();
        var invite = page.Locator("#invite-dialog");
        await Expect(invite).ToBeVisibleAsync();
        await invite.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = Users("Users.Invite.Email"), Exact = true }).FillAsync($"{Mark}@example.com");
        await invite.Locator("#invite-roles").ClickAsync();
        await page.GetByRole(AriaRole.Option).Filter(new LocatorFilterOptions { HasTextRegex = new Regex("^Editor") }).First.ClickAsync();
        // The list of several choices stays open after a choice, over the dialog's buttons.
        await invite.Locator("#invite-roles").PressAsync("Escape");
        await Expect(page.GetByRole(AriaRole.Listbox)).ToBeHiddenAsync();
        await invite.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Users("Users.Invite.Send"), Exact = true }).ClickAsync();
        await Expect(invite).ToBeHiddenAsync();

        var tabs = page.GetByRole(AriaRole.Navigation, new PageGetByRoleOptions { Name = Users("Users.Tabs.Label"), Exact = true });
        await tabs.GetByRole(AriaRole.Link).Filter(new LocatorFilterOptions { HasText = Users("Users.Tabs.Invitations") }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("users\\?tab=invitations$"));
        await Expect(page.Locator("main tbody tr").Filter(new LocatorFilterOptions { HasText = $"{Mark}@example.com" })).ToHaveCountAsync(1);

        await tabs.GetByRole(AriaRole.Link).Filter(new LocatorFilterOptions { HasText = Users("Users.Tabs.Users") }).ClickAsync();
        // The shared host holds the users of every case, so the administrator may not be on the first page.
        await page.GetByRole(AriaRole.Searchbox, new PageGetByRoleOptions { Name = Users("Users.List.Search") }).FillAsync(admin.Email);
        await page.Locator("main tbody").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = admin.Email, Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/users/[0-9a-f-]{36}$"));
        await Expect(page.Locator("main h1")).ToHaveTextAsync(admin.Email);
    }

    private async Task RoleAsync(AdminTab tab, Guid role)
    {
        var page = tab.Page;
        await page.GotoAsync(new Uri(Host.Admin, "roles").AbsoluteUri);
        await page.Locator("main tbody").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = $"Role {Mark}", Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex($"/admin/roles/{role:D}$"));
        var read = page.GetByRole(AriaRole.Checkbox, new PageGetByRoleOptions { Name = $"Memo {Repository.AdministrationText("Roles", "Roles.Grid.Operation.read")}", Exact = true });
        await read.CheckAsync();
        await tab.AnswerAsync(
            () => page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdministrationText("Roles", "Roles.Editor.Save"), Exact = true }).ClickAsync(),
            "PUT",
            tab.ManagementUrl($"roles/{role:D}"));
        await page.ReloadAsync();
        await Expect(read).ToBeCheckedAsync();
    }

    private static string Keys(string key) => Repository.AdministrationText("ApiKeys", key);

    private async Task ApiKeyAsync(AdminBrowser browser, AdminTab tab)
    {
        var page = tab.Page;
        await page.GotoAsync(new Uri(Host.Admin, "api-keys").AbsoluteUri);
        await page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = Keys("ApiKeys.Page.New"), Exact = true }).ClickAsync();
        await page.Locator("#key-name").FillAsync($"Key {Mark}");
        await page.Locator("#key-role").SelectOptionAsync(new SelectOptionValue { Label = "Editor" });
        await page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Keys("ApiKeys.New.Create"), Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/api-keys/[0-9a-f-]{36}$"));
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"Key {Mark}");

        var card = page.Locator("#key-secret-card");
        await browser.UnrecordedAsync(async () =>
        {
            // The library's own Show value, which its script presses.
            var show = card.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Show value", Exact = true });
            await show.ClickAsync();
            await Expect(show).ToHaveAttributeAsync("aria-pressed", "true");
            var secret = card.Locator("#key-secret");
            await Expect(secret).ToBeVisibleAsync();
            browser.Mask(await secret.InputValueAsync());
            await card.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Keys("ApiKeys.Secret.Done"), Exact = true }).ClickAsync();
            await Expect(card).ToHaveCountAsync(0);
        });

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Keys("ApiKeys.Key.More"), Exact = true }).ClickAsync();
        await page.Locator("#key-menu").GetByRole(AriaRole.Menuitem, new LocatorGetByRoleOptions { Name = Keys("ApiKeys.Key.Revoke"), Exact = true }).ClickAsync();
        var revoke = page.Locator("#key-revoke-dialog");
        await revoke.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Keys("ApiKeys.Confirm.Revoke"), Exact = true }).ClickAsync();
        await Expect(revoke).ToBeHiddenAsync();
        await Expect(page.Locator("main").GetByText(Keys("ApiKeys.Key.RevokedNote"))).ToBeVisibleAsync();
    }

    private static string Members(string key) => Repository.AdministrationText("Members", key);

    private async Task MemberAsync(AdminTab tab)
    {
        var page = tab.Page;
        await page.GotoAsync(new Uri(Host.Admin, "members").AbsoluteUri);
        await page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Members("Members.Add.Heading"), Exact = true }).ClickAsync();
        var dialog = page.Locator("#add-member-dialog");
        await dialog.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = Members("Members.Add.Email"), Exact = true }).FillAsync($"{Mark}-member@example.com");
        await dialog.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = Members("Members.Add.DisplayName"), Exact = true }).FillAsync($"{Mark} Member");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Members("Members.Add.Submit"), Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/members/[0-9a-f-]{36}$"));
        await Expect(page.Locator("main h1")).ToContainTextAsync($"{Mark} Member");

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Members("Members.Groups.AddMenu"), Exact = true }).ClickAsync();
        await page.Locator("#add-group-menu").GetByRole(AriaRole.Menuitem).Filter(new LocatorFilterOptions { HasText = Mark }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Ui.Format(Members("Members.Groups.RemoveLabel"), Mark), Exact = true })).ToBeVisibleAsync();
    }

    private async Task MediaAsync(AdminTab tab, Guid landing)
    {
        var page = tab.Page;
        var file = $"{Mark}.png";
        await page.GotoAsync(new Uri(Host.Admin, "media").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Repository.MediaText("Media.Page.Heading"));
        await page.Locator("main input[type=file]").First.SetInputFilesAsync(new FilePayload { Name = file, MimeType = "image/png", Buffer = Png });
        var open = page.Locator("main").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = file, Exact = true });
        await open.ClickAsync();

        var panel = page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = file, Exact = true });
        var alt = panel.GetByLabel(Repository.MediaText("Media.Alt.Label"));
        await alt.FillAsync($"{Mark} alt");
        // The alt text is saved as it loses focus.
        await tab.AnswerAsync(() => alt.PressAsync("Tab"), response => response.Request.Method == "PATCH" && response.Url.StartsWith(tab.ManagementUrl("media/"), StringComparison.Ordinal));
        await panel.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = Repository.MediaText("Media.Form.Title"), Exact = true }).FillAsync($"{Mark} title");
        await tab.AnswerAsync(
            () => panel.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.MediaText("Media.Form.Save"), Exact = true }).ClickAsync(),
            response => response.Request.Method == "PATCH" && response.Url.StartsWith(tab.ManagementUrl("media/"), StringComparison.Ordinal));

        await page.ReloadAsync();
        await open.ClickAsync();
        await Expect(alt).ToHaveValueAsync($"{Mark} alt");
        await panel.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.MediaText("Media.Panel.Close"), Exact = true }).Last.ClickAsync();
        await Expect(panel).ToBeHiddenAsync();

        await page.GotoAsync(new Uri(Host.Admin, $"content/landing/{landing:D}").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Landing");
        await page.Locator("main").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.MediaText("Media.Field.Choose"), Exact = true }).ClickAsync();
        var picker = page.Locator(".admin-media-picker");
        await picker.GetByRole(AriaRole.Searchbox, new LocatorGetByRoleOptions { Name = Repository.MediaText("Media.Search.Label") }).FillAsync(Mark);
        await Expect(picker.GetByRole(AriaRole.Radio, new LocatorGetByRoleOptions { NameRegex = new Regex("^" + Regex.Escape(Ui.Format(Repository.MediaText("Media.Asset.Select"), ""))) })).ToHaveCountAsync(1);
        await picker.GetByRole(AriaRole.Radio, new LocatorGetByRoleOptions { Name = Ui.Format(Repository.MediaText("Media.Asset.Select"), file), Exact = true }).CheckAsync();
        await picker.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.MediaText("Media.Picker.Choose"), Exact = true }).ClickAsync();
        await Expect(picker).ToBeHiddenAsync();
        await Expect(page.Locator("main").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Ui.Format(Repository.MediaText("Media.Field.Remove"), $"{Mark} title"), Exact = true })).ToBeVisibleAsync();
    }

    private async Task SystemPagesAsync(AdminTab tab)
    {
        var page = tab.Page;
        var main = page.Locator("main");
        await page.GotoAsync(new Uri(Host.Admin, "plugins").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Repository.AdministrationHeading("Plugins"));
        await Expect(main.GetByRole(AriaRole.Heading, new LocatorGetByRoleOptions { Name = "media", Exact = true })).ToBeVisibleAsync();

        await page.GotoAsync(new Uri(Host.Admin, "jobs").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Repository.AdministrationHeading("Jobs"));
        await Expect(main.Locator("tbody tr").First.Or(main.GetByText(Repository.AdministrationText("Jobs", "Jobs.List.Empty"), new LocatorGetByTextOptions { Exact = true }))).ToBeVisibleAsync();
        await main.GetByRole(AriaRole.Navigation, new LocatorGetByRoleOptions { Name = Repository.AdministrationText("Jobs", "Jobs.Tabs.Label"), Exact = true })
            .GetByRole(AriaRole.Link).Filter(new LocatorFilterOptions { HasText = Repository.AdministrationText("Jobs", "Jobs.Tabs.DeadLetters") }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("jobs\\?tab=dead-letters$"));
        await Expect(main.GetByRole(AriaRole.Table)).ToBeVisibleAsync();

        await page.GotoAsync(new Uri(Host.Admin, "system/diagnostics").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Repository.AdministrationHeading("Diagnostics"));
        var checks = main.GetByRole(AriaRole.Table, new LocatorGetByRoleOptions { Name = Repository.AdministrationText("Diagnostics", "Diagnostics.Health.Heading"), Exact = true });
        await Expect(checks.Locator("tbody tr").Filter(new LocatorFilterOptions { HasText = "database" })).ToBeVisibleAsync();
    }

    // The Blog settings and the locales of the default site, which the admin opens, are the shared host's: whatever the case
    // leaves, its end puts back. A failure to put back is logged when the case failed, so that it does not hide the case's own.
    private async Task SettingsAndSitesAsync(AdminTab tab)
    {
        var token = TestContext.Current.CancellationToken;
        using var api = await Host.ManagementClientAsync();
        var blog = await api.GetFromJsonAsync<JsonObject>("api/management/v1/settings/blog", token);
        var sites = await api.GetFromJsonAsync<JsonObject>("api/management/v1/sites", token);
        var site = (string)sites!["items"]!.AsArray().Single(found => (bool)found!["isDefault"]!)!["id"]!;
        var locales = await api.GetFromJsonAsync<JsonObject>($"api/management/v1/sites/{site}/locales", token);
        var added = !locales!["items"]!.AsArray().Any(locale => (string?)locale!["code"] == "de");
        var failed = false;
        try
        {
            await ChangeSettingsAndSitesAsync(tab);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            try
            {
                await RestoreAsync(api, blog!, added ? site : null);
            }
            catch (Exception restore) when (failed)
            {
                TestContext.Current.TestOutputHelper?.WriteLine($"Putting back the settings and locales after the case failed failed too: {restore}");
            }
        }
    }

    private async Task ChangeSettingsAndSitesAsync(AdminTab tab)
    {
        var page = tab.Page;
        var main = page.Locator("main");
        await page.GotoAsync(new Uri(Host.Admin, "settings").AbsoluteUri);
        await main.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Blog", Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/settings/blog$"));
        var description = main.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Description", Exact = true });
        await Expect(description).ToBeVisibleAsync();
        await Expect(main.Locator("h1")).ToBeFocusedAsync();
        await description.FillAsync($"{Mark} blog");
        await tab.AnswerAsync(
            () => page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.AdministrationText("Settings", "Settings.Form.Save"), Exact = true }).ClickAsync(),
            response => response.Request.Method is "PUT" or "PATCH" && response.Url.StartsWith(tab.ManagementUrl("settings/blog"), StringComparison.Ordinal));
        await main.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = Repository.AdministrationText("Settings", "Settings.Area.Defaults"), Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/settings/blog/defaults$"));
        await Expect(main.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Description", Exact = true })).ToBeVisibleAsync();

        static string Sites(string key) => Repository.AdministrationText("Sites", key);
        await page.GotoAsync(new Uri(Host.Admin, "sites").AbsoluteUri);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Sites("Sites.Add.Heading"), Exact = true }).ClickAsync();
        var add = page.Locator("#add-dialog");
        await add.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = Sites("Sites.Add.Code"), Exact = true }).FillAsync("de");
        await add.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Sites("Sites.Add.Add"), Exact = true }).ClickAsync();
        await Expect(add).ToBeHiddenAsync();
        var enabled = main.GetByRole(AriaRole.Switch, new LocatorGetByRoleOptions { NameRegex = new Regex(@"\(de\)") });
        await Expect(enabled).ToBeCheckedAsync();
        await enabled.ClickAsync();
        await Expect(enabled).Not.ToBeCheckedAsync();
        await main.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { NameRegex = new Regex(@"^" + Regex.Escape(Ui.Format(Sites("Sites.Locales.Actions"), "")) + @".*\(de\)$") }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new PageGetByRoleOptions { Name = Sites("Sites.Locales.Remove"), Exact = true }).ClickAsync();
        var remove = page.Locator("#remove-dialog");
        await remove.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Sites("Sites.Locales.RemoveConfirm"), Exact = true }).ClickAsync();
        await Expect(remove).ToHaveCountAsync(0);
        await Expect(enabled).ToHaveCountAsync(0);
    }

    // The locale de goes from the site the case added it to, when it did not have it before.
    private static async Task RestoreAsync(HttpClient api, JsonObject blog, string? addedTo)
    {
        var token = TestContext.Current.CancellationToken;
        if (addedTo is not null)
        {
            using var removed = await api.DeleteAsync($"api/management/v1/sites/{addedTo}/locales/de", token);
            removed.StatusCode.ShouldBeOneOf(HttpStatusCode.NoContent, HttpStatusCode.NotFound);
        }

        var now = await api.GetFromJsonAsync<JsonObject>("api/management/v1/settings/blog", token);
        using var restore = new HttpRequestMessage((string?)blog["source"] == "site" ? HttpMethod.Put : HttpMethod.Delete, "api/management/v1/settings/blog");
        restore.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{now!["version"]}\""));
        restore.Content = restore.Method == HttpMethod.Put ? JsonContent.Create(blog["value"]) : null;
        using var restored = await api.SendAsync(restore, token);
        restored.EnsureSuccessStatusCode();
    }

    private async Task AccountAsync(AdminTab tab)
    {
        var page = tab.Page;
        static string Account(string key) => Repository.AdministrationText("Account", key);
        await page.GotoAsync(new Uri(Host.Admin, "account").AbsoluteUri);
        var tabs = page.GetByRole(AriaRole.Navigation, new PageGetByRoleOptions { Name = Account("Account.Tabs.Label"), Exact = true });
        foreach (var (key, query) in new[] { ("Account.Tabs.SignIn", "sign-in"), ("Account.Tabs.Sessions", "sessions"), ("Account.Tabs.Mcp", "mcp"), ("Account.Tabs.Preferences", "preferences") })
        {
            await tabs.GetByRole(AriaRole.Link).Filter(new LocatorFilterOptions { HasTextRegex = new Regex("^" + Regex.Escape(Account(key))) }).ClickAsync();
            await Expect(tabs.Locator("[aria-current=page]")).ToContainTextAsync(Account(key));
        }

        var zone = page.GetByRole(AriaRole.Combobox, new PageGetByRoleOptions { Name = Account("Account.Preferences.TimeZone"), Exact = true });
        await zone.FillAsync("UTC");
        await page.GetByRole(AriaRole.Option).Filter(new LocatorFilterOptions { HasText = "UTC" }).First.ClickAsync();
        var save = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Account("Account.Preferences.Save"), Exact = true });
        await tab.AnswerAsync(() => save.ClickAsync(), response => response.Request.Method == "PATCH" && response.Url.StartsWith(tab.ManagementUrl("me/preferences"), StringComparison.Ordinal));
        await Expect(save).ToBeDisabledAsync();
    }

    // The plugin pages of slice S5 once through, as a Super Admin of the case's own: the dashboard with the file the case
    // uploaded among the latest uploads; a webhook made, its signing secret shown once in its card and put away, and the list
    // with it; a site made, and a host name added to it; the rebuild of one type's index started; the guidelines of the site
    // written under the tabs of MCP, and its clients; the tiles of the AI usage, which no provider has been called for; the
    // review queue, with the workflow of the host in the settings; and the content types, with one the host's code defines.
    [Fact]
    public async Task AnAdministratorGoesThroughThePluginPages()
    {
        var admin = await Host.CreateEditorAsync("Super Admin");
        var file = $"{Mark}.png";
        using (var api = await Host.ManagementClientAsync())
        {
            using var body = new MultipartFormDataContent();
            var content = new ByteArrayContent(Png);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            body.Add(content, "files", file);
            using var uploaded = await api.PostAsync("api/management/v1/media", body, TestContext.Current.CancellationToken);
            uploaded.EnsureSuccessStatusCode();
        }

        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, "", admin);
        var widget = tab.Page.Locator("main .fl-card").Filter(new LocatorFilterOptions { Has = tab.Page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = Repository.MediaText("Media.Widget.Title"), Exact = true }) });
        await Expect(widget.GetByText(file, new LocatorGetByTextOptions { Exact = true })).ToBeVisibleAsync();

        await WebhookAsync(browser, tab);
        await SiteAndHostAsync(tab);
        await SearchAsync(tab);
        await McpAsync(tab);
        await AiUsageAsync(tab);
        await WorkflowsAsync(tab);
        await ContentTypesAsync(tab);

        browser.PolicyViolations.ShouldBeEmpty();
    }

    private static string Webhooks(string key) => Repository.Text("plugins/FluentCMS.Plugins.Webhooks.Admin/WebhooksResources.resx", key);

    private async Task WebhookAsync(AdminBrowser browser, AdminTab tab)
    {
        var page = tab.Page;
        var name = $"Hook {Mark}";
        await page.GotoAsync(new Uri(Host.Admin, "webhooks").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Webhooks("Webhooks.Page.Heading"));
        await page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Webhooks("Webhooks.Form.NewHeading"), Exact = true }).ClickAsync();
        var drawer = page.Locator("#webhook-drawer");
        await drawer.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = Webhooks("Webhooks.Form.Name"), Exact = true }).FillAsync(name);
        await drawer.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = Webhooks("Webhooks.Form.Url"), Exact = true }).FillAsync($"https://{Mark}.example.com/hook");
        await drawer.Locator("#webhook-form-event-content-published").CheckAsync();
        // Disabled, so that no delivery leaves the run for the address.
        var enabled = drawer.GetByRole(AriaRole.Switch, new LocatorGetByRoleOptions { Name = Webhooks("Webhooks.Form.Enabled"), Exact = true });
        await enabled.ClickAsync();
        await Expect(enabled).Not.ToBeCheckedAsync();
        await drawer.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Webhooks("Webhooks.Form.Create"), Exact = true }).ClickAsync();

        await Expect(page).ToHaveURLAsync(new Regex("/admin/webhooks/[0-9a-f-]{36}$"));
        await Expect(page.Locator("main h1")).ToHaveTextAsync(name);
        var card = page.Locator("#webhook-secret-card");
        await browser.UnrecordedAsync(async () =>
        {
            // The library's own Show value, which its script presses.
            var show = card.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Show value", Exact = true });
            await show.ClickAsync();
            await Expect(show).ToHaveAttributeAsync("aria-pressed", "true");
            var secret = card.Locator("#webhook-secret");
            await Expect(secret).ToBeVisibleAsync();
            browser.Mask(await secret.InputValueAsync());
            await card.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Webhooks("Webhooks.Secret.Done"), Exact = true }).ClickAsync();
            await Expect(card).ToHaveCountAsync(0);
        });

        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = Webhooks("Webhooks.Webhook.Back"), Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/webhooks$"));
        await Expect(page.Locator("main tbody").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = name, Exact = true })).ToBeVisibleAsync();
    }

    private static string MultiSite(string key) => Repository.Text("plugins/FluentCMS.Plugins.MultiSite.Admin/MultiSiteResources.resx", key);

    private async Task SiteAndHostAsync(AdminTab tab)
    {
        var page = tab.Page;
        var main = page.Locator("main");
        var name = $"Site {Mark}";
        await page.GotoAsync(new Uri(Host.Admin, "multi-site/sites").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(MultiSite("MultiSite.Sites.Page.Heading"));
        await Expect(main.Locator("tbody tr").First).ToBeVisibleAsync();
        await page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = MultiSite("MultiSite.Create.Heading"), Exact = true }).ClickAsync();
        var create = page.Locator("#multisite-create-dialog");
        await create.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = MultiSite("MultiSite.Create.Name"), Exact = true }).FillAsync(name);
        await create.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = MultiSite("MultiSite.Create.Slug"), Exact = true }).FillAsync(Mark);
        await create.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = MultiSite("MultiSite.Create.DefaultLocale"), Exact = true }).FillAsync("en");
        await create.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = MultiSite("MultiSite.Create.Create"), Exact = true }).ClickAsync();
        await Expect(create).ToBeHiddenAsync();

        await main.Locator("tbody").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = name, Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/multi-site/sites/[0-9a-f-]{36}/hosts$"));
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Ui.Format(MultiSite("MultiSite.Hosts.HeadingOf"), name));
        await page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = MultiSite("MultiSite.Hosts.AddHeading"), Exact = true }).ClickAsync();
        var add = page.Locator("#multisite-add-dialog");
        var host = $"{Mark}.example.com";
        await add.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = MultiSite("MultiSite.Hosts.Hostname"), Exact = true }).FillAsync(host);
        await add.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = MultiSite("MultiSite.Hosts.Add"), Exact = true }).ClickAsync();
        await Expect(add).ToBeHiddenAsync();
        var hosts = main.GetByRole(AriaRole.List, new LocatorGetByRoleOptions { Name = MultiSite("MultiSite.Hosts.Heading"), Exact = true });
        await Expect(hosts.GetByRole(AriaRole.Listitem).Filter(new LocatorFilterOptions { HasText = host })).ToContainTextAsync(MultiSite("MultiSite.Hosts.Primary"));
    }

    private static string Search(string key) => Repository.Text("plugins/FluentCMS.Plugins.Search.Admin/SearchResources.resx", key);

    private async Task SearchAsync(AdminTab tab)
    {
        var page = tab.Page;
        await page.GotoAsync(new Uri(Host.Admin, "search").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Search("Search.Page.Heading"));
        // The page names a type by the schema's display name, else by its name made readable, as the Blog sample's author is.
        var author = page.GetByRole(AriaRole.Rowheader, new PageGetByRoleOptions { NameRegex = new Regex("^author$", RegexOptions.IgnoreCase) });
        var label = (await author.InnerTextAsync()).Trim();
        await page.Locator("main tbody tr").Filter(new LocatorFilterOptions { Has = author })
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { NameRegex = new Regex("^" + Regex.Escape(Search("Search.Rebuild.Submit"))) }).ClickAsync();
        await Expect(page.GetByText(Ui.Format(Search("Search.Rebuild.Started"), label), new PageGetByTextOptions { Exact = true })).ToBeVisibleAsync();
    }

    private static string Mcp(string key) => Repository.Text("plugins/FluentCMS.Plugins.Mcp.Admin/McpResources.resx", key);

    private async Task McpAsync(AdminTab tab)
    {
        var page = tab.Page;
        await page.GotoAsync(new Uri(Host.Admin, "mcp/clients").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Mcp("Mcp.Page.Heading"));
        var tabs = page.GetByRole(AriaRole.Navigation, new PageGetByRoleOptions { Name = Mcp("Mcp.Tabs.Label"), Exact = true });
        await Expect(tabs.GetByRole(AriaRole.Link)).ToHaveCountAsync(4);
        await Expect(tabs.Locator("[aria-current=page]")).ToHaveTextAsync(Mcp("Mcp.Tabs.Clients"));
        await Expect(page.Locator("main").GetByRole(AriaRole.Table, new LocatorGetByRoleOptions { Name = Mcp("Mcp.Tabs.Clients"), Exact = true })).ToBeVisibleAsync();

        await tabs.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = Mcp("Mcp.Tabs.Instructions"), Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex("/admin/mcp/instructions$"));
        var guidelines = Mcp("Mcp.Instructions.Guidelines.Heading");
        await page.Locator("main tbody").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = $"{Mcp("Mcp.Instructions.WriteRow")} {guidelines}", Exact = true }).ClickAsync();
        var dialog = page.Locator("#mcp-instruction-dialog");
        await dialog.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = Mcp("Mcp.Instructions.Guidelines"), Exact = true }).FillAsync($"{Mark} guidelines");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Mcp("Mcp.Instructions.Save"), Exact = true }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(page.Locator("main tbody tr").Filter(new LocatorFilterOptions { HasText = guidelines })).ToContainTextAsync($"{Mark} guidelines");
    }

    private async Task AiUsageAsync(AdminTab tab)
    {
        var page = tab.Page;
        static string Ai(string key) => Repository.Text("plugins/FluentCMS.Plugins.AiAssist.Admin/AiAssistResources.resx", key);
        await page.GotoAsync(new Uri(Host.Admin, "ai/usage").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Ai("Ai.Usage.Page.Heading"));
        var tiles = page.GetByRole(AriaRole.Group, new PageGetByRoleOptions { Name = Ai("Ai.Usage.TotalsLabel"), Exact = true });
        await Expect(tiles).Not.ToHaveAttributeAsync("aria-busy", "true");
        await Expect(tiles.Locator(".fl-stat-tile__label")).ToHaveTextAsync([Ai("Ai.Usage.Calls"), Ai("Ai.Usage.PromptTokens"), Ai("Ai.Usage.CompletionTokens")]);
    }

    // The queue is read once a type of the site uses a workflow, as after WorkflowTests, and the page says that nothing is
    // reviewed before that. The tabs also show while the workflows are read, so the queue counts once it is not busy.
    private async Task WorkflowsAsync(AdminTab tab)
    {
        var page = tab.Page;
        static string Workflows(string key) => Repository.Text("plugins/FluentCMS.Plugins.Workflows.Admin/WorkflowsResources.resx", key);
        await page.GotoAsync(new Uri(Host.Admin, "workflows").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Workflows("Workflows.Page.Heading"));
        await Expect(page.GetByRole(AriaRole.Region, new PageGetByRoleOptions { Name = Workflows("Workflows.Queue.Label"), Exact = true }).And(page.Locator(":not([aria-busy])"))
            .Or(page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = Workflows("Workflows.Queue.NotUsed"), Exact = true }))).ToBeVisibleAsync();
        await Expect(page.Locator("main").GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);

        await page.GotoAsync(new Uri(Host.Admin, "settings/workflows").AbsoluteUri);
        await Expect(page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = Workflows("Workflows.Settings.Title"), Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Editorial review", Exact = true })).ToBeVisibleAsync();
    }

    private async Task ContentTypesAsync(AdminTab tab)
    {
        var page = tab.Page;
        static string Types(string key) => Repository.Text("plugins/FluentCMS.Plugins.ContentTypes.Admin/ContentTypesResources.resx", key);
        await page.GotoAsync(new Uri(Host.Admin, "types").AbsoluteUri);
        await Expect(page.Locator("main h1")).ToHaveTextAsync(Types("Types.Page.Heading"));
        await page.Locator("main table").GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Article", Exact = true }).ClickAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Article");
        await Expect(page.Locator("main")).ToContainTextAsync(Types("Types.View.Code"));
    }

    // A PNG of one pixel.
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static async Task OpenEntryActionAsync(IPage page, string resourceKey)
    {
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Repository.EditorText("Content.Form.MoreEntryActions"), Exact = true }).ClickAsync();
        await page.Locator("#entry-menu").GetByRole(AriaRole.Menuitem, new LocatorGetByRoleOptions { Name = Repository.EditorText(resourceKey), Exact = true }).ClickAsync();
    }
}
