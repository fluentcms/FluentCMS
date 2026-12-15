using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// A block inside rich text in a real host (#3922): the Blog sample's article body names the callout block, so the editor's
// block button inserts one at once and opens its form; saved and published, the Delivery API gives it as the stored node.
public sealed class RichTextTests(EndToEndHost host) : BrowserTest(host)
{
    [Fact]
    public async Task AnEditorInsertsABlockIntoRichTextAndTheDeliveryApiGivesIt()
    {
        Guid id;
        using (var api = await Host.ManagementClientAsync())
        {
            using var created = await api.PostAsJsonAsync("api/management/v1/content/article", new { title = $"{Mark} Callout", slug = $"{Mark}-callout" }, TestContext.Current.CancellationToken);
            created.EnsureSuccessStatusCode();
            id = (await created.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!["id"]!.GetValue<Guid>();
        }

        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, $"content/article/{id:D}");
        var page = tab.Page;
        var main = page.Locator("main");
        await Expect(page.Locator("main h1")).ToHaveTextAsync($"{Mark} Callout");

        await main.Locator(".admin-editor__body[contenteditable='true']").ClickAsync();
        await page.Keyboard.TypeAsync("Before the block");
        await main.Locator("[data-command='inlineBlock']").ClickAsync();
        var dialog = page.Locator("dialog[id^='rich-text-block-']");
        await Expect(dialog).ToBeVisibleAsync();
        await dialog.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Text", Exact = true }).FillAsync($"{Mark} aside");
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.RichTextText("RichText.Block.Done"), Exact = true }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        var actions = page.Locator(".fl-page-header__actions");
        await tab.AnswerAsync(
            () => actions.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Save"), Exact = true }).ClickAsync(),
            response => response.Request.Method == "PUT" && response.Url.StartsWith(tab.ManagementUrl($"content/article/{id:D}?"), StringComparison.Ordinal) && response.Ok);
        await actions.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Repository.EditorText("Content.Form.Publish"), Exact = true }).ClickAsync();
        await Expect(page.Locator(".fl-page-header__state")).ToHaveTextAsync(Repository.AdminText("Content.Status.published"));
        browser.PolicyViolations.ShouldBeEmpty();

        using var delivery = await Host.DeliveryClientAsync();
        var article = (await delivery.GetFromJsonAsync<JsonObject>($"api/delivery/v1/article/{id:D}", TestContext.Current.CancellationToken))!;
        var block = Nodes(article["body"]).Single(node => (string?)node["type"] == "inlineBlock");
        block["attrs"]!["blockType"]!.GetValue<string>().ShouldBe("callout");
        block["attrs"]!["id"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        block["attrs"]!["data"]!["text"]!.GetValue<string>().ShouldBe($"{Mark} aside");
    }

    private static IEnumerable<JsonObject> Nodes(JsonNode? node)
    {
        if (node is not JsonObject item)
        {
            yield break;
        }

        yield return item;
        foreach (var child in item["content"] as JsonArray ?? [])
        {
            foreach (var inner in Nodes(child))
            {
                yield return inner;
            }
        }
    }
}
