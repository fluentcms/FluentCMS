using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// The failure cards of the sign-in gate (#3776): the session the server ends within a minute of its sign-in, and a tab whose
// storage refuses the sign-in's key, refused or full; each takes focus to its heading.
public sealed class SignInGateTests(EndToEndHost host) : BrowserTest(host)
{
    // Revokes the refresh token the tab holds, once the admin is no longer rotating it, and reports whether it was the one held.
    private const string RevokeHeld = """
        async () => {
          const key = "fluentcms-admin/session";
          const held = JSON.parse(sessionStorage.getItem(key)).refresh_token;
          const body = new URLSearchParams({ token: held, token_type_hint: "refresh_token", client_id: "fluentcms-admin" });
          const answer = await fetch("/connect/revoke", { method: "POST", body, credentials: "omit" });
          return answer.ok && JSON.parse(sessionStorage.getItem(key)).refresh_token === held;
        }
        """;

    // A storage that throws on a write, as a browser that blocks the site's storage, or one that has no room left, does.
    private const string RefuseWrites = """
        message => {
          const write = Storage.prototype.setItem;
          Storage.prototype.setItem = function (key, value) {
            if (this === window.sessionStorage) {
              throw new DOMException(message, message.includes("quota") ? "QuotaExceededError" : "SecurityError");
            }
            return write.call(this, key, value);
          };
        }
        """;

    [Fact]
    public async Task ASessionTheServerEndsRightAfterItsSignInShowsItsCardAndTryAgainSignsIn()
    {
        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, "");
        var page = tab.Page;
        await Expect(page.Locator("#user-menu-button")).ToBeVisibleAsync();

        await Ui.UntilAsync(() => page.EvaluateAsync<bool>(RevokeHeld), "the refresh token the tab held was never revoked while the tab still held it");
        await page.ReloadAsync();

        var heading = page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = Repository.AdminText("Authentication.Gate.EndedAfterSignInHeading"), Exact = true, Level = 1 });
        await Expect(heading).ToBeFocusedAsync();
        await Expect(page.GetByText(Repository.AdminText("Authentication.Gate.EndedAfterSignInText"), new PageGetByTextOptions { Exact = true })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = Repository.AdminText("Authentication.Gate.TryAgain"), Exact = true }).ClickAsync();

        await Expect(page.Locator("#user-menu-button")).ToBeVisibleAsync();
        await Expect(heading).ToHaveCountAsync(0);
        browser.PolicyViolations.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("The operation is insecure.", "StorageRefused")]
    [InlineData("Setting the value exceeded the quota.", "StorageFull")]
    public async Task AStorageThatRefusesTheSignInsKeyShowsItsCardWithNoAction(string error, string card)
    {
        var browser = await OpenBrowserAsync();
        var tab = await browser.NewTabAsync();
        var page = tab.Page;
        await page.AddInitScriptAsync($"({RefuseWrites})({System.Text.Json.JsonSerializer.Serialize(error)})");
        await page.GotoAsync(Host.Admin.AbsoluteUri);

        var region = page.GetByRole(AriaRole.Region, new PageGetByRoleOptions { Name = Repository.AdminText($"Authentication.Gate.{card}Heading"), Exact = true });
        var heading = region.GetByRole(AriaRole.Heading, new LocatorGetByRoleOptions { Level = 1 });
        await Expect(heading).ToHaveTextAsync(Repository.AdminText($"Authentication.Gate.{card}Heading"));
        await Expect(heading).ToBeFocusedAsync();
        await Expect(region.GetByText(Repository.AdminText($"Authentication.Gate.{card}Text"), new LocatorGetByTextOptions { Exact = true })).ToBeVisibleAsync();
        await Expect(region.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
        tab.LoginPagesShown.ShouldBe(0);
        browser.PolicyViolations.ShouldBeEmpty();
    }
}
