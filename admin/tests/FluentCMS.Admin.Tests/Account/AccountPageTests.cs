using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Administration.Account;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Account;

// The tabs of the account page, the preferences, the password, the sessions, the external logins and the consents to MCP
// clients, with the refusals of each.
public sealed class AccountPageTests : AccountTestContext
{
    private static readonly Guid Admin = new("0193a1b2-0000-7000-8000-0000000000c1");
    private static readonly Guid Phone = new("0193a1b2-0000-7000-8000-0000000000c2");
    private static readonly Guid Desktop = new("0193a1b2-0000-7000-8000-0000000000d1");
    private const string Morning = "2026-11-16T09:30:00+00:00";

    [Theory]
    [InlineData("account", "Preferences", "Appearance")]
    [InlineData("account?tab=sign-in", "Sign-in", "Password")]
    [InlineData("account?tab=SESSIONS", "Sessions", "Sessions")]
    [InlineData("account?tab=nothing", "Preferences", "Appearance")]
    [InlineData("account?tab=mcp", "Preferences", "Appearance")]
    public void TheTabIsChosenFromTheQuery(string route, string tab, string firstCard)
    {
        var app = Load(route);

        app.Find("main .fl-tabs__tab[aria-current=page]").TextContent.ShouldStartWith(tab);
        Shown(app).QuerySelector("section.fl-card h2")!.TextContent.ShouldBe(firstCard);
        app.FindAll("main .fl-tabs__tab").Select(link => link.GetAttribute("href")).ShouldBe(["account", "account?tab=sign-in", "account?tab=sessions"]);
    }

    [Fact]
    public void TheTabsCountTheSessionsAndTheClientsAndMarkARequiredSecondFactor()
    {
        AddSession(Admin, "FluentCMS admin");
        AddSession(Phone, "Phone app");
        Management.TwoFactor = Status(enabled: false, left: 0, required: true);
        Management.Plugins[MainSite].Add(Plugin(AccountConsentsApi.Plugin, enabled: true));
        Management.Answer = (method, path) => path == "mcp/consents" ? Json(new JsonObject { ["items"] = new JsonArray(Consent(Desktop, "Desktop agent", active: true)) }) : null;

        var app = Load();

        app.WaitForAssertion(() => app.FindAll("main .fl-tabs__tab").Select(link => link.TextContent.Trim())
            .ShouldBe(["Preferences", "Sign-in", "Sessions 2", "MCP clients 1"]));
        app.FindAll("main .fl-tabs__tab")[1].GetAttribute("aria-label").ShouldBe("Sign-in, a role of yours requires two-factor sign-in");
    }

    [Fact]
    public void SaveIsOffUntilAPreferenceChangesAndSendsOnlyWhatChanged()
    {
        var app = Load();
        var save = Button(Card(app, "Language and formats"), "Save preferences");
        save.HasAttribute("disabled").ShouldBeTrue();

        Choose(app, "account-zone", "Europe/Berlin");

        app.WaitForAssertion(() => Button(Card(app, "Language and formats"), "Save preferences").HasAttribute("disabled").ShouldBeFalse());
        app.Settle();
        Button(Card(app, "Language and formats"), "Save preferences").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The preferences are saved."));
        Management.Calls.Single(call => call.Method == HttpMethod.Patch).Body.ShouldBe("""{"timeZone":"Europe/Berlin"}""");
        Button(Card(app, "Language and formats"), "Save preferences").HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public void AValueTheServerRefusesIsNamedOnItsFieldAndInTheCard()
    {
        Management.Answer = (method, path) => method == HttpMethod.Patch ? Problem(HttpStatusCode.BadRequest, "FCMS1001", "timeZone") : null;
        var app = Load();

        Choose(app, "account-zone", "Europe/Berlin");
        Button(Card(app, "Language and formats"), "Save preferences").Click();

        app.WaitForAssertion(() => Alert(Card(app, "Language and formats")).ShouldBe("The preferences are not saved: the server does not know a value."));
        Card(app, "Language and formats").TextContent.ShouldContain("The server does not know this value. Choose another.");
        Toasts(app).ShouldBeEmpty();
    }

    [Fact]
    public void AKeyOrAServiceAccountHasNoPreferencesTwoFactorOrLogins()
    {
        Management.Answer = (method, path) => path is "me/preferences" or "me/two-factor" or "me/logins" ? Problem(HttpStatusCode.Forbidden, "FCMS2001") : null;

        var app = Load();

        Card(app, "Language and formats").TextContent.ShouldContain("Only a user has this.");
        Card(app, "Two-factor sign-in").TextContent.ShouldContain("Only a user has this.");
        app.WaitForAssertion(() => Card(app, "External logins").TextContent.ShouldContain("Only a user has this."));
    }

    [Fact]
    public void TheThemeIsChosenInTheTabAndNotSavedWithThePreferences()
    {
        var app = Load();
        var appearance = Card(app, "Appearance");
        appearance.QuerySelector(".fl-segmented__item input:checked")!.ParentElement!.TextContent.Trim().ShouldBe("System");

        appearance.QuerySelectorAll(".fl-segmented__item").Single(item => item.TextContent.Trim() == "Dark").QuerySelector("input")!.Change("dark");

        app.WaitForAssertion(() => Services.GetRequiredService<ShellTheme>().Mode.ShouldBe(FlTheme.Dark));
        Card(app, "Appearance").QuerySelector(".fl-segmented__item input:checked")!.ParentElement!.TextContent.Trim().ShouldBe("Dark");
        Management.Calls.ShouldNotContain(call => call.Path == "me/preferences" && call.Method != HttpMethod.Get);
    }

    // Czech sorts Č after C and English with it; the list follows the interface culture of each render, not the first one's.
    [Fact]
    public void TheFormatCulturesAreInTheOrderOfTheInterfaceCulture()
    {
        var ui = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("cs-CZ");
        var app = Load();
        try
        {
            var czech = FormatCultures("cs-CZ");
            var english = FormatCultures("en-US");

            czech.ShouldBe([.. czech.Order(StringComparer.Create(CultureInfo.GetCultureInfo("cs-CZ"), ignoreCase: false))]);
            english.ShouldBe([.. english.Order(StringComparer.Create(CultureInfo.GetCultureInfo("en-US"), ignoreCase: false))]);
            czech.IndexOf("čeština (Česko)").ShouldBeGreaterThan(czech.IndexOf("Cymraeg (Y Deyrnas Unedig)"));
            english.IndexOf("čeština (Česko)").ShouldBeLessThan(english.IndexOf("Cymraeg (Y Deyrnas Unedig)"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = ui;
        }

        List<string> FormatCultures(string culture)
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            app.FindComponent<AccountPreferences>().Render();
            var dates = app.FindComponents<FlCombobox<string>>().Single(box => box.Instance.AdditionalAttributes?["id"] as string == "account-dates");
            return [.. dates.Instance.Options.Select(option => option.Label)];
        }
    }

    [Fact]
    public void ThePasswordIsChangedOnTheHostedPageThroughTheSession()
    {
        var app = Load("account?tab=sign-in");

        Button(Card(app, "Password"), "Change your password").Click();

        PasswordChanges.ShouldBe(["https://cms.example.com/account/change-password"]);
    }

    // The link keeps the browser's own action, so that a modified click opens or saves the page elsewhere; only a plain click
    // marks the tab and leaves through the session.
    [Fact]
    public void AClickWithAModifierLeavesThePasswordLinkToTheBrowser()
    {
        var app = Load("account?tab=sign-in");
        var link = Button(Card(app, "Password"), "Change your password");
        link.Attributes.Select(attribute => attribute.Name).ShouldNotContain(name => name.Contains("preventdefault", StringComparison.OrdinalIgnoreCase));

        link.Click(new MouseEventArgs { CtrlKey = true });
        link.Click(new MouseEventArgs { MetaKey = true });
        link.Click(new MouseEventArgs { ShiftKey = true });
        link.Click(new MouseEventArgs { AltKey = true });

        PasswordChanges.ShouldBeEmpty();
    }

    [Fact]
    public void ASessionIsEndedAfterTheQuestionWithAToast()
    {
        AddSession(Admin, "FluentCMS admin");
        AddSession(Phone, "Phone app");
        Management.Answer = (method, path) =>
        {
            if (method == HttpMethod.Delete && path == $"me/sessions/{Phone:D}")
            {
                Management.Sessions.RemoveAt(1);
                return NoContent();
            }

            return null;
        };
        var app = Load("account?tab=sessions");

        var buttons = Card(app, "Sessions").QuerySelectorAll("button");
        buttons[^1].Click();
        app.WaitForAssertion(() => Dialog(app, "account-end-session-dialog").TextContent.ShouldContain("Phone app"));
        Management.Calls.ShouldNotContain(call => call.Method == HttpMethod.Delete);
        app.Settle();
        Button(Dialog(app, "account-end-session-dialog"), "End the session").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The session of Phone app is ended."));
        Management.Calls.ShouldContain(call => call.Method == HttpMethod.Delete && call.Path == $"me/sessions/{Phone:D}");
        app.WaitForAssertion(() => app.Find("main .fl-tabs__tab[href='account?tab=sessions']").TextContent.Trim().ShouldBe("Sessions 1"));
    }

    [Fact]
    public void ASessionEndedMeanwhileIsSaidInTheCardAndTheListReadAgain()
    {
        AddSession(Admin, "FluentCMS admin");
        Management.Answer = (method, path) => method == HttpMethod.Delete ? Problem(HttpStatusCode.NotFound, "FCMS3047") : null;
        var app = Load("account?tab=sessions");

        EndFirstSession(app);

        app.WaitForAssertion(() => Alert(Card(app, "Sessions")).ShouldBe("That session had ended already."));
        Management.Count("me/sessions").ShouldBe(2);
        Toasts(app).ShouldBeEmpty();
    }

    [Fact]
    public void EndingTheSessionOfThisTabSaysSoInPlaceOfTheRows()
    {
        AddSession(Admin, "FluentCMS admin");
        var ended = false;
        Management.Answer = (method, path) => (method.Method, path, ended) switch
        {
            ("DELETE", _, _) => Ended(),
            ("GET", "me/sessions", true) => Problem(HttpStatusCode.Unauthorized, "FCMS3102"),
            _ => null,
        };
        var app = Load("account?tab=sessions");

        EndFirstSession(app);

        app.WaitForAssertion(() => Card(app, "Sessions").TextContent.ShouldContain("The sign-in of this tab has ended. The admin signs in again."));
        Card(app, "Sessions").QuerySelectorAll("button").ShouldBeEmpty();
        app.Find("main .fl-tabs__tab[href='account?tab=sessions']").TextContent.Trim().ShouldBe("Sessions");

        HttpResponseMessage Ended()
        {
            ended = true;
            return NoContent();
        }
    }

    // A blank name falls back as a missing one does: the library's list refuses an item without a label.
    [Fact]
    public void ASessionWithABlankClientNameIsNamedByItsClientOrAsAnApp()
    {
        Management.Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = "cli", ["clientName"] = "", ["createdAt"] = Morning, ["scopes"] = new JsonArray() });
        Management.Sessions.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["clientId"] = " ", ["clientName"] = " ", ["createdAt"] = Morning, ["scopes"] = new JsonArray() });

        var app = Load("account?tab=sessions");

        app.WaitForAssertion(() => Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item .fl-avatar__text > span")
            .Select(name => name.TextContent.Trim()).ShouldContain("cli"));
        Card(app, "Sessions").QuerySelectorAll(".fl-sortable-list__item .fl-avatar__text > span").Select(name => name.TextContent.Trim()).ShouldContain("An app");
    }

    [Fact]
    public void ALoginIsRemovedAfterTheQuestionAndTheTabSignsInAgain()
    {
        Management.Logins.Add(new JsonObject { ["provider"] = "GitHub", ["providerKey"] = "1", ["displayName"] = "GitHub" });
        Management.Answer = (method, path) => method == HttpMethod.Delete ? NoContent() : null;
        var app = Load("account?tab=sign-in");
        var reads = Management.Count("me/logins");

        Button(Card(app, "External logins"), "Remove…, the login of GitHub").Click();
        app.WaitForAssertion(() => Dialog(app, "account-remove-login-dialog").TextContent.ShouldContain("You can no longer sign in with GitHub."));
        app.Settle();
        Button(Dialog(app, "account-remove-login-dialog"), "Remove the login").Click();

        app.WaitForAssertion(() => SignIns.ShouldBe([AccountPage.Route]));
        Management.Calls.ShouldContain(call => call.Method == HttpMethod.Delete && call.Path == "me/logins/GitHub");
        Toasts(app).ShouldContain("The login of GitHub is removed.");

        // The removal revoked the token a read would use.
        Management.Count("me/logins").ShouldBe(reads);
    }

    // The sign-in after a removal fails: the card says so, and the removed login is no longer listed, the last one included.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AFailedSignInAfterARemovalIsShownWhateverIsLeft(int logins)
    {
        Management.Logins.Add(new JsonObject { ["provider"] = "GitHub", ["providerKey"] = "1", ["displayName"] = "GitHub" });
        if (logins == 2)
        {
            Management.Logins.Add(new JsonObject { ["provider"] = "Microsoft", ["providerKey"] = "2", ["displayName"] = "Microsoft" });
        }

        Management.Answer = (method, path) => method == HttpMethod.Delete ? NoContent() : null;
        var app = Load("account?tab=sign-in");
        FailSignIn();

        Button(Card(app, "External logins"), "Remove…, the login of GitHub").Click();
        Button(Dialog(app, "account-remove-login-dialog"), "Remove the login").Click();

        app.WaitForAssertion(() => Alert(Card(app, "External logins"))
            .ShouldBe("The sign-in server could not be reached to sign you in again. Reload the page to sign in."));
        var card = Card(app, "External logins");
        card.TextContent.ShouldNotContain("Remove…, the login of GitHub");
        if (logins == 2)
        {
            card.TextContent.ShouldContain("Remove…, the login of Microsoft");
        }
        else
        {
            card.TextContent.ShouldContain("No external login is linked to your account.");
        }
    }

    [Fact]
    public void TheLastWayToSignInStaysAndTheCardSaysWhy()
    {
        Management.Logins.Add(new JsonObject { ["provider"] = "GitHub", ["providerKey"] = "1", ["displayName"] = null });
        Management.Answer = (method, path) => method == HttpMethod.Delete ? Problem(HttpStatusCode.Conflict, "FCMS3090") : null;
        var app = Load("account?tab=sign-in");

        Button(Card(app, "External logins"), "Remove…, the login of GitHub").Click();
        Button(Dialog(app, "account-remove-login-dialog"), "Remove the login").Click();

        app.WaitForAssertion(() => Alert(Card(app, "External logins"))
            .ShouldBe("This login is your last way to sign in, so it stays. Link another provider or set a password first."));
        SignIns.ShouldBeEmpty();
    }

    [Fact]
    public void AConsentIsEndedAfterTheQuestionInTheSiteShown()
    {
        var consents = new JsonArray(Consent(Desktop, "Desktop agent", active: true));
        Management.Plugins[MainSite].Add(Plugin(AccountConsentsApi.Plugin, enabled: true));
        Management.Answer = (method, path) =>
        {
            if (method == HttpMethod.Delete && path == $"mcp/consents/{Desktop:D}")
            {
                consents.Clear();
                return NoContent();
            }

            return path == "mcp/consents" ? Json(new JsonObject { ["items"] = consents.DeepClone() }) : null;
        };
        var app = Load("account?tab=mcp");
        var card = Card(app, "MCP clients you allow");
        card.TextContent.ShouldContain("Holds");

        Button(card, card.QuerySelector("tbody button")!.TextContent.Trim()).Click();
        app.WaitForAssertion(() => Dialog(app, "end-consent-dialog").TextContent.ShouldContain("End your consent to Desktop agent?"));
        app.Settle();
        Button(Dialog(app, "end-consent-dialog"), "End consent").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("Your consent to Desktop agent is ended."));
        Management.Requests.ShouldContain(("mcp/consents", MainSite.ToString("D")));
        app.WaitForAssertion(() => Card(app, "MCP clients you allow").TextContent.ShouldContain("You allow no MCP client."));
    }

    [Fact]
    public void AConsentHeldBackByOtherChangesIsSaidInTheCard()
    {
        Management.Plugins[MainSite].Add(Plugin(AccountConsentsApi.Plugin, enabled: true));
        Management.Answer = (method, path) => method == HttpMethod.Delete ? Problem(HttpStatusCode.Conflict, "FCMS3106")
            : path == "mcp/consents" ? Json(new JsonObject { ["items"] = new JsonArray(Consent(Desktop, "Desktop agent", active: false)) }) : null;
        var app = Load("account?tab=mcp");
        var card = Card(app, "MCP clients you allow");

        Button(card, card.QuerySelector("tbody button")!.TextContent.Trim()).Click();
        Button(Dialog(app, "end-consent-dialog"), "End consent").Click();

        app.WaitForAssertion(() => Alert(Card(app, "MCP clients you allow")).ShouldBe("Other consents are being changed, so nothing was ended. Try again in a moment."));
        Toasts(app).ShouldBeEmpty();
    }

    private static void EndFirstSession(IRenderedComponent<AdminApp> app)
    {
        Card(app, "Sessions").QuerySelector("button")!.Click();
        app.WaitForAssertion(() => Dialog(app, "account-end-session-dialog").TextContent.ShouldContain("FluentCMS admin"));
        app.Settle();
        Button(Dialog(app, "account-end-session-dialog"), "End the session").Click();
    }

    // Picks the option of a combobox by its text, as typed and chosen from the list.
    private static void Choose(IRenderedComponent<AdminApp> app, string id, string option)
    {
        app.Find($"#{id}").Input(option);
        app.WaitForAssertion(() => app.FindAll("[role=option]").First(item => item.TextContent.Trim() == option).ShouldNotBeNull());
        app.Settle();
        app.FindAll("[role=option]").First(item => item.TextContent.Trim() == option).Click();
    }

    private void AddSession(Guid id, string client) =>
        Management.Sessions.Add(new JsonObject { ["id"] = id, ["clientId"] = client, ["clientName"] = client, ["createdAt"] = Morning, ["scopes"] = new JsonArray() });

    private static JsonObject Consent(Guid id, string name, bool active) =>
        new() { ["id"] = id, ["clientId"] = name, ["name"] = name, ["consentedAt"] = Morning, ["active"] = active };
}
