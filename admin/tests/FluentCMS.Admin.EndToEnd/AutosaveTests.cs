using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The changes the server keeps while an editor types (ADR 0015): they survive a closed tab, and never replace the work of
// another editor. The rest of autosave is in the component tests of the admin.
public sealed class AutosaveTests(EndToEndHost host) : BrowserTest(host)
{
    private static readonly string KeptAt = Repository.EditorText("Content.Form.UnsavedKept").Split("{0}")[0];
    private static readonly string Back = Repository.EditorText("Content.Form.Autosave.Restored.Title");

    [Fact]
    public async Task WhatAnEditorTypesSurvivesAClosedTab()
    {
        var id = await CreateAsync();
        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, $"content/author/{id:D}");
        await Name(tab.Page).FillAsync($"{Mark} Grace");
        await Expect(State(tab.Page)).ToContainTextAsync(KeptAt);

        await tab.Page.CloseAsync();
        var again = await browser.NewTabAsync();
        var page = again.Page;
        await page.GotoAsync(new Uri(Host.Admin, $"content/author/{id:D}").AbsoluteUri);

        await Expect(Name(page)).ToHaveValueAsync($"{Mark} Grace");
        await Expect(page.GetByText(Back, new PageGetByTextOptions { Exact = true })).ToBeVisibleAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Ada");
        (await NameOnTheServerAsync(id)).ShouldBe($"{Mark} Ada");

        await again.AnswerAsync(() => Save(page).ClickAsync(), "DELETE", again.ManagementUrl($"content/author/{id:D}/autosave"));
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Grace");
        await page.ReloadAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Grace");
        await Expect(page.GetByText(Back, new PageGetByTextOptions { Exact = true })).ToHaveCountAsync(0);
        browser.PolicyViolations.ShouldBeEmpty();
    }

    // Each sees their own changes only. The one who saves second is told of the first one's save while typing, and asked which
    // values to keep before anything is replaced.
    [Fact]
    public async Task TwoEditorsOfOneEntryKeepTheirOwnChanges()
    {
        var id = await CreateAsync();
        var first = await OpenBrowserAsync();
        var one = (await SignedInTabAsync(first, $"content/author/{id:D}")).Page;
        await Name(one).FillAsync($"{Mark} Grace");
        await Expect(State(one)).ToContainTextAsync(KeptAt);

        var second = await OpenBrowserAsync();
        var two = (await SignedInTabAsync(second, $"content/author/{id:D}", await Host.CreateEditorAsync())).Page;
        await Expect(Name(two)).ToHaveValueAsync($"{Mark} Ada");
        await Expect(two.GetByText(Back, new PageGetByTextOptions { Exact = true })).ToHaveCountAsync(0);
        await Name(two).FillAsync($"{Mark} Joan");
        await Save(two).ClickAsync();
        await Expect(two.Locator("main h1")).ToHaveTextAsync($"{Mark} Joan");

        await Name(one).FillAsync($"{Mark} Grace H");
        await Expect(one.GetByText(Repository.EditorText("Content.Form.ChangedElsewhere"), new PageGetByTextOptions { Exact = true })).ToBeVisibleAsync();
        (await NameOnTheServerAsync(id)).ShouldBe($"{Mark} Joan");
        await Save(one).ClickAsync();

        await Expect(one.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = Repository.EditorText("Content.Form.Conflict.Title"), Exact = true })).ToBeVisibleAsync();
        (await NameOnTheServerAsync(id)).ShouldBe($"{Mark} Joan");
        first.PolicyViolations.ShouldBeEmpty();
        second.PolicyViolations.ShouldBeEmpty();
    }

    private static ILocator Name(IPage page) => page.Locator("main").GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true });

    private static ILocator State(IPage page) => page.Locator(".fl-page-header__meta");

    private static ILocator Save(IPage page) =>
        page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Save"), Exact = true });

    private async Task<Guid> CreateAsync()
    {
        using var api = await Host.ManagementClientAsync();
        using var created = await api.PostAsJsonAsync("api/management/v1/content/author", new { name = $"{Mark} Ada", slug = $"{Mark}-ada" }, TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        return (await created.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["id"]!.GetValue<Guid>();
    }

    private async Task<string> NameOnTheServerAsync(Guid id)
    {
        using var api = await Host.ManagementClientAsync();
        return (await api.GetFromJsonAsync<JsonObject>(new Uri($"api/management/v1/content/author/{id:D}", UriKind.Relative), TestContext.Current.CancellationToken))!["name"]!.GetValue<string>();
    }
}
