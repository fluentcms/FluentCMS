using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Shouldly;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FluentCMS.Admin.EndToEnd;

// A member's sessions on the member page (#3986): a member registered, verified and signed in twice through a client of the
// members pool, each sign-in a row named by the client; ending one asks first, says so, and reads the list again without it.
public sealed class MemberSessionsTests(EndToEndHost host) : BrowserTest(host)
{
    [Fact]
    public async Task EndingOneOfAMembersSessionsReadsTheListAgainWithoutIt()
    {
        var member = await Host.RegisterMemberAsync($"{Mark} Mia");
        await Host.SignInMemberAsync(member);
        await Host.SignInMemberAsync(member);
        (await SessionsAsync(member)).Count.ShouldBe(2);

        var admin = await Host.CreateEditorAsync("Super Admin");
        var browser = await OpenBrowserAsync();
        var tab = await SignedInTabAsync(browser, $"members/{member.Id:D}", admin);
        var page = tab.Page;

        var end = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions
        {
            NameRegex = new Regex("^" + Regex.Escape(Members("Members.Sessions.End") + Ui.Format(Members("Members.Sessions.EndWhich"), EndToEndHost.ShopName))),
        });
        await Expect(end).ToHaveCountAsync(2);

        var sessions = $"{Host.Origin.AbsoluteUri}api/management/v1/members/{member.Id:D}/sessions";
        await end.First.ClickAsync();
        var dialog = page.Locator("#sessions-end-session-dialog");
        await Expect(dialog.GetByRole(AriaRole.Heading)).ToHaveTextAsync(Common("Common.Sessions.EndTitle"));
        await tab.AnswerAsync(
            () => dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = Common("Common.Sessions.EndConfirm"), Exact = true }).ClickAsync(),
            response => response.Request.Method == "GET" && response.Url == sessions && response.Status == 200);

        await Expect(page.Locator(".fl-toast-region__list[aria-live=polite]")).ToContainTextAsync(Ui.Format(Members("Members.Sessions.Ended"), EndToEndHost.ShopName));
        await Expect(end).ToHaveCountAsync(1);
        await Expect(dialog.GetByRole(AriaRole.Heading)).ToBeHiddenAsync();
        (await SessionsAsync(member)).Count.ShouldBe(1);
        browser.PolicyViolations.ShouldBeEmpty();
    }

    private async Task<JsonArray> SessionsAsync(Member member)
    {
        using var api = await Host.ManagementClientAsync();
        var list = await api.GetFromJsonAsync<JsonObject>($"api/management/v1/members/{member.Id:D}/sessions", TestContext.Current.CancellationToken);
        return list!["items"]!.AsArray();
    }

    private static string Members(string key) => Repository.AdministrationText("Members", key);

    private static string Common(string key) => Repository.AdministrationText("Common", key);
}
