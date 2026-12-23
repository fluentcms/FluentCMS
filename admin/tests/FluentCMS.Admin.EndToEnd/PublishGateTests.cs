using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The way past a closed publish gate, by the keyboard. The reference host gates no type by itself (WorkflowTests gives a
// type of its own a workflow), so the page closes the gate in what it reads of the entry; the publish is the server's own. The
// rest of the gate is in the component tests of the admin.
public sealed class PublishGateTests(EndToEndHost host) : BrowserTest(host)
{
    private const string Reason = "Two reviews are missing.";

    private const string CloseTheGate = """
        (path, reason) => {
          const send = window.fetch;
          window.fetch = async (input, init) => {
            const answer = await send(input, init);
            const { method, url } = new Request(input, init);
            if (method !== "GET" || new URL(url).pathname !== path || !answer.ok) {
              return answer;
            }
            const entry = await answer.json();
            entry.publishGate = { open: false, code: "RVW0001", message: reason, canBypass: true };
            return new Response(JSON.stringify(entry), { status: answer.status, headers: answer.headers });
          };
        }
        """;

    [Fact]
    public async Task AnEditorIsToldWhyADraftCannotBePublishedAndPublishesItWithoutReview()
    {
        Guid id;
        using (var api = await Host.ManagementClientAsync())
        {
            using var created = await api.PostAsJsonAsync("api/management/v1/content/author", new { name = $"{Mark} Ada", slug = $"{Mark}-ada" }, TestContext.Current.CancellationToken);
            created.EnsureSuccessStatusCode();
            id = (await created.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["id"]!.GetValue<Guid>();
        }

        var entry = new Uri(Host.Origin, $"api/management/v1/content/author/{id:D}");
        var browser = await OpenBrowserAsync();
        var tab = await browser.NewTabAsync();
        var page = tab.Page;
        await page.AddInitScriptAsync($"({CloseTheGate})({Json(entry.AbsolutePath)}, {Json(Reason)})");
        await page.GotoAsync(new Uri(Host.Admin, $"content/author/{id:D}").AbsoluteUri);
        await browser.SignInOnTheHostedPageAsync(tab, await EditorAsync());

        var publish = page.Locator(".fl-page-header__actions").GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Publish"), Exact = true });
        var notice = page.Locator("#publish-gate");
        await Expect(publish).ToBeDisabledAsync();
        await Expect(notice).ToContainTextAsync(Reason);
        await Expect(publish).ToHaveAccessibleDescriptionAsync(Reason);

        var bypass = Repository.EditorText("Content.Form.Bypass");
        await Ui.PressAsync(notice.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = bypass, Exact = true }), "Enter");
        var dialog = page.GetByRole(AriaRole.Alertdialog, new PageGetByRoleOptions { Name = Repository.EditorText("Content.Form.Bypass.Title"), Exact = true });
        await Expect(dialog).ToContainTextAsync(Reason);
        var answer = await tab.AnswerAsync(
            () => Ui.PressAsync(dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = bypass, Exact = true }), "Enter"),
            "POST",
            $"{entry.AbsoluteUri}/publish?bypassGate=true");

        answer.Status.ShouldBe(200);
        await Expect(notice).ToHaveCountAsync(0);
        await Expect(publish).ToHaveCountAsync(0);
        await Expect(page.Locator("#card-status")).ToContainTextAsync(Repository.AdminText("Content.Status.published"));
        await Expect(page.Locator("main h1")).ToBeFocusedAsync();
        browser.PolicyViolations.ShouldBeEmpty();
    }

    private static string Json(string text) => JsonSerializer.Serialize(text);
}
