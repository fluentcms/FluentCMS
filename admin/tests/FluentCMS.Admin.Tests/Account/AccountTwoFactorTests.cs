using System.Net;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Administration.Account;
using FluentCMS.Admin.Authentication;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Account;

// The two-factor card of the account page: each step a dialog, the recovery codes shown once, and what they leave behind.
public sealed class AccountTwoFactorTests : AccountTestContext
{
    private const string Heading = "Two-factor sign-in";
    private const string SharedKey = "JBSWY3DPEHPK3PXP";
    private const string GroupedKey = "jbsw y3dp ehpk 3pxp";
    private const string AuthenticatorUri = "otpauth://totp/FluentCMS:ada%40example.com?secret=" + SharedKey + "&issuer=FluentCMS&digits=6";
    private const string SignInRoute = "account?tab=sign-in";
    private const string ReturnRoute = "account?tab=sign-in&two-factor=enrol";
    private const string EnrolMark = TabStorageKeys.TwoFactorEnrol;
    private static readonly string[] Codes = ["A1B2C-3D4E5", "F6G7H-8J9K0"];

    [Fact]
    public void AnEnrolmentShowsTheKeyThenTheRecoveryCodesOnceThenSignsInAgain()
    {
        EnrolAnswers();
        var app = Load(SignInRoute);

        Button(Card(app, Heading), "Set up two-factor sign-in").Click();

        app.WaitForAssertion(() => app.Find("#set-up-form"));
        var setUp = Dialog(app, "set-up-dialog");
        setUp.QuerySelector("svg.qr-code").ShouldNotBeNull();
        setUp.QuerySelector("code")!.TextContent.ShouldBe(GroupedKey);
        Send(app, "set-up", "123456");

        app.WaitForAssertion(() => app.Find("#codes-dialog-codes"));
        var codes = Dialog(app, "codes-dialog");
        codes.QuerySelector("h2")!.TextContent.ShouldBe("Step 2 of 2: save your recovery codes");
        app.Find("#codes-dialog-codes").GetAttribute("value").ShouldBe(string.Join("  ", Codes));
        app.FindAll("#set-up-form").ShouldBeEmpty();
        app.Markup.ShouldNotContain(SharedKey, Case.Insensitive);
        Toasts(app).ShouldContain("Two-factor sign-in is on.");
        Management.Calls.ShouldContain(call => call.Method == HttpMethod.Post && call.Path == "me/two-factor/verify" && call.Body == """{"code":"123456"}""");
        SignIns.ShouldBeEmpty();

        app.Settle();
        Button(codes, "I have saved them").Click();

        app.WaitForAssertion(() => SignIns.ShouldBe([AccountPage.Route]));
        Toasts(app).ShouldContain("The recovery codes are no longer shown.");
        Card(app, Heading).TextContent.ShouldContain("2 left");
        AssertNoSecretShown(app);
        AssertNoSecretKept();
    }

    [Fact]
    public void AnEmptyCodeIsNotSent()
    {
        EnrolAnswers();
        var app = Load(SignInRoute);
        Button(Card(app, Heading), "Set up two-factor sign-in").Click();
        app.WaitForAssertion(() => app.Find("#set-up-form"));

        Send(app, "set-up", "");

        app.WaitForAssertion(() => Dialog(app, "set-up-dialog").TextContent.ShouldContain("Enter a code."));
        Management.Count("me/two-factor/verify").ShouldBe(0);
    }

    [Fact]
    public void AWrongCodeStaysInTheDialogAndCancellingSaysNothingAndDropsTheKey()
    {
        EnrolAnswers(wrongCode: true);
        var app = Load(SignInRoute);
        Button(Card(app, Heading), "Set up two-factor sign-in").Click();
        app.WaitForAssertion(() => app.Find("#set-up-form"));

        Send(app, "set-up", "000000");

        app.WaitForAssertion(() => Dialog(app, "set-up-dialog").TextContent.ShouldContain("The code is not right"));
        app.Find("#set-up-code").GetAttribute("aria-invalid").ShouldBe("true");

        app.Settle();
        Button(Dialog(app, "set-up-dialog"), "Cancel").Click();

        app.WaitForAssertion(() => app.FindAll("#set-up-form").ShouldBeEmpty());
        Card(app, Heading).QuerySelectorAll(".fl-alert").ShouldAllBe(alert => alert.TextContent.Contains("A setup was started and not finished."));
        Toasts(app).ShouldBeEmpty();
        AssertNoSecretShown(app);
    }

    [Fact]
    public void WhileTheCodesAreShownTheTabCannotBeLeft()
    {
        EnrolAnswers();
        var app = Load(SignInRoute);
        Button(Card(app, Heading), "Set up two-factor sign-in").Click();
        app.WaitForAssertion(() => app.Find("#set-up-form"));
        Send(app, "set-up", "123456");
        app.WaitForAssertion(() => app.Find("#codes-dialog-codes"));

        Navigation.NavigateTo("account?tab=sessions");

        Navigation.Uri.ShouldBe("http://localhost/" + SignInRoute);
        app.Find("#codes-dialog-codes").GetAttribute("value").ShouldBe(string.Join("  ", Codes));
        Shown(app).QuerySelector("#codes-dialog-codes").ShouldNotBeNull();
    }

    [Fact]
    public void AnotherTabInTheQueryLeavesAnOpenStepShown()
    {
        EnrolAnswers();
        var app = Load(SignInRoute);
        Button(Card(app, Heading), "Set up two-factor sign-in").Click();
        app.WaitForAssertion(() => app.Find("#set-up-form"));

        Navigation.NavigateTo("account?tab=sessions");

        app.WaitForAssertion(() => Shown(app).QuerySelector("#set-up-form").ShouldNotBeNull());
        Dialog(app, "set-up-dialog").QuerySelector("code")!.TextContent.ShouldBe(GroupedKey);
    }

    [Fact]
    public void AFailedTurnOnIsSaidInTheDialog()
    {
        EnrolAnswers();
        var enrol = Management.Answer!;
        Management.Answer = (method, path) => path == "me/two-factor/verify" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : enrol(method, path);
        var app = Load(SignInRoute);
        Button(Card(app, Heading), "Set up two-factor sign-in").Click();
        app.WaitForAssertion(() => app.Find("#set-up-form"));

        Send(app, "set-up", "123456");

        app.WaitForAssertion(() => Alert(Dialog(app, "set-up-dialog")).ShouldBe("That did not work. The server did not answer, or answered with an error."));
        Toasts(app).ShouldBeEmpty();
    }

    [Fact]
    public void ATurnOnRefusedForAChangedStateClosesTheStepAndReadsTheStatus()
    {
        EnrolAnswers();
        var enrol = Management.Answer!;
        Management.Answer = (method, path) => path == "me/two-factor/verify" ? Problem(HttpStatusCode.Conflict, "FCMS3060", "twoFactor") : enrol(method, path);
        var app = Load(SignInRoute);
        Button(Card(app, Heading), "Set up two-factor sign-in").Click();
        app.WaitForAssertion(() => app.Find("#set-up-form"));
        var reads = Management.Count("me/two-factor");

        Send(app, "set-up", "123456");

        app.WaitForAssertion(() => Alert(Card(app, Heading)).ShouldBe("Two-factor sign-in was changed meanwhile, so nothing was done. Its status is shown again."));
        app.FindAll("#set-up-form").ShouldBeEmpty();
        Management.Count("me/two-factor").ShouldBe(reads + 1);
        AssertNoSecretShown(app);
    }

    [Fact]
    public void AnEnrolmentWithASignInTooOldSaysToSignInAgainAndComesBackToTheSetup()
    {
        Management.Answer = (method, path) => path == "me/two-factor/enrol" ? Problem(HttpStatusCode.Forbidden, "FCMS3065") : null;
        var app = Load(SignInRoute);

        Button(Card(app, Heading), "Set up two-factor sign-in").Click();

        app.WaitForAssertion(() => Alert(Card(app, Heading))!.ShouldStartWith("Setting up two-factor sign-in needs a recent sign-in"));
        app.Settle();
        Button(Card(app, Heading), "Sign in again").Click();

        Reauthentications.ShouldBe([ReturnRoute]);
        SignIns.ShouldBeEmpty();
        Storage[EnrolMark].ShouldNotBeNull();
    }

    // A sign-in again that does not leave takes the mark back, so that a later link with the query starts nothing.
    [Fact]
    public void ASignInAgainThatFailsLeavesNoMark()
    {
        Management.Answer = (method, path) => path == "me/two-factor/enrol" ? Problem(HttpStatusCode.Forbidden, "FCMS3065") : null;
        var app = Load(SignInRoute);
        FailSignIn();
        Button(Card(app, Heading), "Set up two-factor sign-in").Click();
        app.WaitForAssertion(() => Alert(Card(app, Heading))!.ShouldStartWith("Setting up two-factor sign-in needs a recent sign-in"));

        app.Settle();
        Button(Card(app, Heading), "Sign in again").Click();

        app.WaitForAssertion(() => Alert(Card(app, Heading))!.ShouldStartWith("The sign-in server could not be reached, so you are still signed in as before."));
        Storage[EnrolMark].ShouldBeNull();
    }

    [Fact]
    public async Task TheReturnFromTheSignInSetsUpAgainAndForgetsTheStep()
    {
        EnrolAnswers();
        var clock = new MovableTime();
        Services.AddSingleton<TimeProvider>(clock);
        await Storage.SetAsync(EnrolMark, clock.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture));

        var app = Load(ReturnRoute);

        app.WaitForAssertion(() => Dialog(app, "set-up-dialog").QuerySelector("code")!.TextContent.ShouldBe(GroupedKey));
        Management.Count("me/two-factor/enrol").ShouldBe(1);
        Navigation.Uri.ShouldBe("http://localhost/" + SignInRoute);
        ((Bunit.TestDoubles.BunitNavigationManager)Navigation).History.First().Options.ReplaceHistoryEntry.ShouldBeTrue();
        Storage[EnrolMark].ShouldBeNull();
    }

    // A mark older than a sign-in may take was left by one that did not come back, and a later link starts nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMarkOlderThanASignInOrWithoutItsTimeStartsNoSetup(bool old)
    {
        EnrolAnswers();
        var clock = new MovableTime();
        Services.AddSingleton<TimeProvider>(clock);
        var at = clock.Now - AdminSession.SignInLifetime - TimeSpan.FromTicks(1);
        await Storage.SetAsync(EnrolMark, old ? at.ToString("O", System.Globalization.CultureInfo.InvariantCulture) : "1");

        var app = Load(ReturnRoute);

        app.WaitForAssertion(() => Card(app, Heading).TextContent.ShouldContain("Set up two-factor sign-in"));
        Navigation.Uri.ShouldBe("http://localhost/" + SignInRoute);
        Management.Count("me/two-factor/enrol").ShouldBe(0);
        Storage[EnrolMark].ShouldBeNull();
    }

    [Fact]
    public void ALinkWithTheQueryAloneStartsNoSetup()
    {
        EnrolAnswers();

        var app = Load(ReturnRoute);

        app.WaitForAssertion(() => Card(app, Heading).TextContent.ShouldContain("Set up two-factor sign-in"));
        Navigation.Uri.ShouldBe("http://localhost/" + SignInRoute);
        Management.Count("me/two-factor/enrol").ShouldBe(0);
        app.FindAll("#set-up-form").ShouldBeEmpty();
    }

    [Fact]
    public void NewRecoveryCodesSayWhatIsLostAreShownOnceAndKeepTheSession()
    {
        Management.TwoFactor = Status(enabled: true, left: 1);
        Management.Answer = (method, path) => path == "me/two-factor/recovery-codes" ? CodesAnswer() : null;
        var app = Load(SignInRoute);

        Button(Card(app, Heading), "New recovery codes…").Click();
        app.WaitForAssertion(() => app.Find("#new-codes-form"));
        Dialog(app, "new-codes-dialog").QuerySelector("#new-codes-dialog-text")!.TextContent.ShouldContain("1");
        Send(app, "new-codes", "123456");

        app.WaitForAssertion(() => app.Find("#codes-dialog-codes").GetAttribute("value").ShouldBe(string.Join("  ", Codes)));
        Dialog(app, "codes-dialog").QuerySelector("h2")!.TextContent.ShouldBe("Save your recovery codes");
        app.Settle();
        Button(Dialog(app, "codes-dialog"), "I have saved them").Click();

        app.WaitForAssertion(() => AssertNoSecretShown(app));
        Card(app, Heading).TextContent.ShouldContain("2 left");
        SignIns.ShouldBeEmpty();
        AssertNoSecretKept();
    }

    [Fact]
    public void TheCodesAreHiddenUntilShownAndCopiedFromTheirField()
    {
        Management.TwoFactor = Status(enabled: true, left: 1);
        Management.Answer = (method, path) => path == "me/two-factor/recovery-codes" ? CodesAnswer() : null;
        var app = Load(SignInRoute);
        Button(Card(app, Heading), "New recovery codes…").Click();
        app.WaitForAssertion(() => app.Find("#new-codes-form"));
        Send(app, "new-codes", "123456");
        app.WaitForAssertion(() => app.Find("#codes-dialog-codes"));

        // The library's script shows and copies the codes; a copy it is refused selects them to copy by hand.
        Dialog(app, "codes-dialog").QuerySelector("#codes-dialog-text")!.TextContent.ShouldContain("Show them or copy them");
        var box = Dialog(app, "codes-dialog").QuerySelector(".fl-textarea-box")!;
        box.QuerySelector(".fl-textarea-box__mask").ShouldNotBeNull();
        box.QuerySelector("button[aria-label='Show value']")!.GetAttribute("aria-pressed").ShouldBe("false");
        box.QuerySelector("button[aria-label='Copy']")!.HasAttribute("data-fl-copy").ShouldBeTrue();
        Dialog(app, "codes-dialog").QuerySelectorAll("button").Select(button => button.TextContent.Trim()).Where(text => text.Length > 0).ShouldBe(["I have saved them"]);
    }

    [Fact]
    public void TwoFactorIsTurnedOffWithARecoveryCodeAndTheTabSignsInAgain()
    {
        Management.TwoFactor = Status(enabled: true, left: 3, required: true);
        Management.Answer = (method, path) => path == "me/two-factor/disable" ? NoContent() : null;
        var app = Load(SignInRoute);

        Button(Card(app, Heading), "Turn off…").Click();
        app.WaitForAssertion(() => app.Find("#turn-off-form"));
        Dialog(app, "turn-off-dialog").TextContent.ShouldContain("A role of yours requires two-factor sign-in");
        app.Find("#turn-off-code").HasAttribute("inputmode").ShouldBeFalse();
        Send(app, "turn-off", Codes[0]);

        app.WaitForAssertion(() => SignIns.ShouldBe([AccountPage.Route]));
        Toasts(app).ShouldContain("Two-factor sign-in is off.");
        Card(app, Heading).TextContent.ShouldContain("Two-factor sign-in is off. With it on");
        Management.Calls.ShouldContain(call => call.Path == "me/two-factor/disable" && call.Body == $$"""{"code":"{{Codes[0]}}"}""");
        AssertNoSecretKept();
    }

    private static void Send(IRenderedComponent<AdminApp> app, string stem, string code)
    {
        app.Find($"#{stem}-code").Change(code);
        app.Find($"#{stem}-form").Submit();
    }

    private static void AssertNoSecretShown(IRenderedComponent<AdminApp> app)
    {
        app.Markup.ShouldNotContain(SharedKey, Case.Insensitive);
        app.Markup.ShouldNotContain(GroupedKey);
        app.FindAll("svg.qr-code").ShouldBeEmpty();
        foreach (var code in Codes)
        {
            app.Markup.ShouldNotContain(code);
        }
    }

    private static IEnumerable<string> Texts(object? argument) => argument switch
    {
        null => [],
        string text => [text],
        System.Collections.IEnumerable items => items.Cast<object?>().SelectMany(Texts),
        _ => [argument.ToString() ?? ""],
    };

    private static bool HoldsASecret(string value) =>
        value.Contains(SharedKey, StringComparison.OrdinalIgnoreCase)
        || value.Contains(GroupedKey, StringComparison.OrdinalIgnoreCase)
        || Codes.Any(code => value.Contains(code, StringComparison.OrdinalIgnoreCase));

    // Nothing of the enrolment reached the URL, the tab's storage or a call to the browser but the copy the user asked for.
    private void AssertNoSecretKept()
    {
        HoldsASecret(Navigation.Uri).ShouldBeFalse();
        Storage.Items.Values.Where(HoldsASecret).ShouldBeEmpty();
        OnRenderer(() => JSInterop.Invocations.Where(invocation => invocation.Identifier != "copyText").SelectMany(invocation => invocation.Arguments).ToList())
            .SelectMany(Texts).Where(HoldsASecret).ShouldBeEmpty();
    }

    private static HttpResponseMessage CodesAnswer() =>
        Json(new JsonObject { ["recoveryCodes"] = new JsonArray([.. Codes.Select(code => (JsonNode)code)]) });

    private void EnrolAnswers(bool wrongCode = false) => Management.Answer = (method, path) =>
    {
        switch (path)
        {
            case "me/two-factor/enrol":
                Management.TwoFactor = Status(enabled: false, left: 0, pending: true);
                return Json(new JsonObject { ["sharedKey"] = SharedKey, ["authenticatorUri"] = AuthenticatorUri });
            case "me/two-factor/verify" when wrongCode:
                return Problem(HttpStatusCode.UnprocessableEntity, "FCMS3063", "code");
            case "me/two-factor/verify":
                Management.TwoFactor = Status(enabled: true, left: 10);
                return CodesAnswer();
            default:
                return null;
        }
    };
}
