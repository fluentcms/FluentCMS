using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using FluentCMS.Plugins.Webhooks.Admin.Api;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Webhooks.Admin.Tests;

// The list of webhooks and one webhook's page: the switch, delete, a refusal, the secret of a new or rotated webhook shown
// once on its page, and the ping or redelivery followed until it is done.
public sealed class WebhooksPageTests : WebhooksTestContext
{
    [Fact]
    public void TheListShowsTheWebhooksAndTheSwitchSendsTheChange()
    {
        Server.Add("Search sync", "https://search.example.com/in", ["content.published", "content.unpublished"]);
        var cut = Render<WebhooksPage>();

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("https://search.example.com/in"));
        cut.Markup.ShouldContain("Every type");

        cut.Find("[aria-label='Enabled: Search sync']").Change(false);

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("The webhook Search sync is disabled."));
        var sent = Server.Requests.Single(request => request.Method == HttpMethod.Post);
        (sent.Path, sent.IfMatch, sent.Body).ShouldBe(($"webhooks/{Server.Webhooks.Keys.Single():D}/disable", "1", null));
        Server.Requests.ShouldNotContain(request => request.Method == HttpMethod.Put);
    }

    // The switch is based on the version the list shows, so a change made elsewhere since is refused, said, and read again.
    [Fact]
    public void TheSwitchOfAWebhookChangedElsewhereChangesNothingAndTheListShowsItAsItIs()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("https://search.example.com/in"));
        Server.ChangeElsewhere(id, "Search sync (production)");

        cut.Find("[aria-label='Enabled: Search sync']").Change(false);

        cut.WaitForAssertion(() => cut.Find(".fl-alert--warning").TextContent.ShouldContain("The webhook Search sync was changed elsewhere, so it was not turned on or off. It is shown as it is now."));
        cut.WaitForAssertion(() => cut.Find("[aria-label='Enabled: Search sync (production)']").HasAttribute("checked").ShouldBeTrue());
        Server.Webhooks[id]["enabled"]!.GetValue<bool>().ShouldBeTrue();
        Server.Requests.Single(request => request.Method == HttpMethod.Post).IfMatch.ShouldBe("1");
        Toasts.Titles.ShouldBeEmpty();
    }

    [Fact]
    public void TheSwitchOfAWebhookWhoseStoredSettingsTheServerRefusesSaysToEditIt()
    {
        Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        Server.Refuse = request => request.Method == HttpMethod.Post ? Problem(422, WebhookProblems.InvalidField, "types[0]") : null;
        var cut = Render<WebhooksPage>();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("https://search.example.com/in"));

        cut.Find("[aria-label='Enabled: Search sync']").Change(false);

        cut.WaitForAssertion(() => cut.Find(".fl-alert--danger").TextContent.ShouldContain(
            "The webhook Search sync could not be changed: the server no longer accepts what it stores, such as an event of a type that is gone. Edit the webhook to correct it."));
    }

    [Fact]
    public void TheSwitchOfTheWebhooksPageIsBasedOnItsVersionAndAChangeElsewhereIsReadAgain()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Nothing was delivered yet."));
        Server.ChangeElsewhere(id, "Search sync (production)");

        cut.Find("#webhook-enabled").Change(false);

        cut.WaitForAssertion(() => cut.Find(".fl-alert--warning").TextContent.ShouldContain("The webhook Search sync was changed elsewhere"));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Search sync (production)"));
        Server.Webhooks[id]["enabled"]!.GetValue<bool>().ShouldBeTrue();

        cut.Find("#webhook-enabled").Change(false);
        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("The webhook Search sync (production) is disabled."));
        Server.Requests.Where(request => request.Method == HttpMethod.Post).Select(request => request.IfMatch).ShouldBe(["1", "2"]);
    }

    [Fact]
    public void TheListMarksUnreadableHeadersAndWritesMomentsInTheUsersFormat()
    {
        var unreadable = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        Server.Unreadable.Add(unreadable);
        Server.Webhooks[unreadable]["previousSecretExpiresAt"] = "2026-12-03T08:40:00+00:00";
        Server.Add("Website rebuild", "https://deploy.example.com/hooks", ["content.published"]);
        var cut = Render<WebhooksPage>();

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("https://deploy.example.com/hooks"));
        var rows = cut.FindAll("tbody tr");
        rows.Single(row => row.TextContent.Contains("Search sync")).QuerySelector(".fl-badge--warning")!.TextContent.Trim().ShouldBe("Headers not read");
        rows.Single(row => row.TextContent.Contains("Website rebuild")).QuerySelector(".fl-badge--warning").ShouldBeNull();
        cut.Markup.ShouldContain("The previous secret signs too until 2026-12-03 08:40.");
    }

    [Fact]
    public void ACallerWithoutTheRightSeesALockAndNoNewButton()
    {
        Server.Refuse = _ => Problem(403, "FCMS1100");
        var cut = Render<WebhooksPage>();

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("A role that grants webhooks.manage in this site gives it."));
        cut.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "New webhook");
    }

    [Fact]
    public void AWebhookIsDeletedFromTheListAfterTheDialog()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Search sync"));

        Button(cut, "Delete…").Click();
        Button(cut, "Delete the webhook").Click();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("The webhook Search sync was deleted."));
        Server.Webhooks.ShouldNotContainKey(id);
    }

    [Fact]
    public void ANewWebhookOpensOnItsPageWithItsSecretUntilDone()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        var cut = Render<WebhooksPage>();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("No webhooks"));

        Button(cut, "New webhook").Click();
        Input(cut, "webhook-form-name").Input("Website rebuild");
        Input(cut, "webhook-form-url").Input("https://deploy.example.com/hooks");
        Box(cut, "Published").Change(true);
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => navigation.Uri.ShouldContain("/webhooks/"));
        var id = Server.Webhooks.Keys.Single();
        navigation.Uri.ShouldEndWith(WebhookRoutes.Webhook(id));
        cut.Render(parameters => parameters.Add(page => page.Id, id));

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Nothing was delivered yet."));
        Input(cut, "webhook-secret").GetAttribute("value").ShouldBe(Secret);
        Input(cut, "webhook-secret").HasAttribute("readonly").ShouldBeTrue();

        // The library's script shows the secret and copies it: its mask hides it until Show value is pressed.
        var card = cut.Find("#webhook-secret-card");
        card.QuerySelector(".fl-input__mask").ShouldNotBeNull();
        card.QuerySelectorAll("button").Single(button => button.GetAttribute("aria-label") == "Show value").GetAttribute("aria-pressed").ShouldBe("false");
        card.QuerySelectorAll("button").Single(button => button.GetAttribute("aria-label") == "Copy").HasAttribute("data-fl-copy").ShouldBeTrue();
        cut.InvokeAsync(() => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#webhook-secret-card").ShouldBeEmpty());

        cut.Render(parameters => parameters.Add(page => page.Id, null));
        cut.Render(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Website rebuild"));
        cut.FindAll("#webhook-secret").ShouldBeEmpty();
    }

    [Fact]
    public void ARotationSendsANewSecretWithTheWebhookUnchangedAndShowsItOnce()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"], new() { ["Authorization"] = "Bearer one" }, enabled: false);
        Server.Webhooks[id]["types"] = new JsonArray("article");
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Search sync"));

        Button(cut, "Rotate the secret…").Click();
        Button(cut, "Rotate the secret").Click();

        cut.WaitForAssertion(() => cut.FindAll("#webhook-secret").ShouldNotBeEmpty());
        Server.Requests.Single(request => request.Method == HttpMethod.Put).IfMatch.ShouldBe("1");
        var body = Server.Requests.Single(request => request.Method == HttpMethod.Put).Body!;
        var sent = body["secret"]!.GetValue<string>();
        sent.ShouldStartWith("whsec_");
        Input(cut, "webhook-secret").GetAttribute("value").ShouldBe(sent);
        body["name"]!.GetValue<string>().ShouldBe("Search sync");
        body["url"]!.GetValue<string>().ShouldBe("https://search.example.com/in");
        body["events"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["content.published"]);
        body["types"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["article"]);
        body["headers"]!.AsObject().Select(pair => (pair.Key, pair.Value!.GetValue<string>())).ShouldBe([("Authorization", "***")]);
        body["enabled"]!.GetValue<bool>().ShouldBeFalse();
        Server.Headers[id]["Authorization"].ShouldBe("Bearer one");

        // The script shows a secret on its own button, so a new card, with a new field, is what hides the next one.
        cut.Settle();
        var first = cut.FindComponent<WebhookSecretCard>().Instance;
        Button(cut, "Rotate the secret…").Click();
        Button(cut, "Rotate the secret").Click();
        cut.WaitForAssertion(() => Input(cut, "webhook-secret").GetAttribute("value").ShouldNotBe(sent));
        cut.Settle();
        cut.FindComponent<WebhookSecretCard>().Instance.ShouldNotBeSameAs(first);
        Server.Requests.Last(request => request.Method == HttpMethod.Put).IfMatch.ShouldBe("2");
    }

    [Fact]
    public void ARotationOfAWebhookChangedElsewhereMakesNoSecretAndReadsItAgain()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Nothing was delivered yet."));
        Server.ChangeElsewhere(id, "Search sync (production)");

        Button(cut, "Rotate the secret…").Click();
        Button(cut, "Rotate the secret").Click();

        cut.WaitForAssertion(() => cut.Find("#webhook-rotate-dialog .fl-alert--warning").TextContent.ShouldContain("The webhook was changed elsewhere, so no new secret was made."));
        cut.FindAll("#webhook-secret").ShouldBeEmpty();
        Server.Webhooks[id]["previousSecretExpiresAt"].ShouldBeNull();

        Button(cut, "Rotate the secret").Click();
        cut.WaitForAssertion(() => cut.FindAll("#webhook-secret").ShouldNotBeEmpty());
        Server.Requests.Where(request => request.Method == HttpMethod.Put).Select(request => request.IfMatch).ShouldBe(["1", "2"]);
        Server.Webhooks[id]["name"]!.GetValue<string>().ShouldBe("Search sync (production)");
    }

    [Fact]
    public void ARotationAnsweredAfterThePageWasLeftKeepsNoSecret()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Nothing was delivered yet."));
        var release = new TaskCompletionSource();
        Server.Gate = (HttpMethod.Put, release);

        Button(cut, "Rotate the secret…").Click();
        Button(cut, "Rotate the secret").Click();
        cut.Render(parameters => parameters.Add(page => page.Id, null));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("https://search.example.com/in"));
        cut.InvokeAsync(release.SetResult);
        cut.WaitForAssertion(() => Server.Webhooks[id]["previousSecretExpiresAt"].ShouldNotBeNull());

        cut.Render(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Nothing was delivered yet."));
        cut.FindAll("#webhook-secret").ShouldBeEmpty();
    }

    [Fact]
    public void WhileTheDrawerSavesItCannotBeClosedAndTheWebhookIsNotChangedOtherwise()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Nothing was delivered yet."));
        Button(cut, "Change…").Click();
        Input(cut, "webhook-form-name").Input("Search sync (production)");
        var release = new TaskCompletionSource();
        Server.Gate = (HttpMethod.Put, release);

        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => FormCancel(cut).HasAttribute("disabled").ShouldBeTrue());
        cut.Find("#webhook-enabled").HasAttribute("disabled").ShouldBeTrue();
        cut.InvokeAsync(release.SetResult);
        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("The webhook Search sync (production) was saved."));
        cut.Find("#webhook-enabled").HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public void ACreateAnsweredAfterTheListWasLeftSaysTheSecretIsLost()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        var elsewhere = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Search sync"));
        Button(cut, "New webhook").Click();
        Input(cut, "webhook-form-name").Input("Website rebuild");
        Input(cut, "webhook-form-url").Input("https://deploy.example.com/hooks");
        Box(cut, "Published").Change(true);
        var release = new TaskCompletionSource();
        Server.Gate = (HttpMethod.Post, release);

        cut.Find("#webhook-form").Submit();
        cut.Render(parameters => parameters.Add(page => page.Id, elsewhere));
        cut.InvokeAsync(release.SetResult);

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain(
            "The webhook Website rebuild was created, but its secret can no longer be shown. Rotate the secret to get a new one."));
        navigation.Uri.ShouldNotContain("/webhooks/");
        cut.FindAll("#webhook-secret").ShouldBeEmpty();
    }

    [Fact]
    public void TheSecretStaysWhenTheNewWebhookIsNotFound()
    {
        var cut = Render<WebhooksPage>();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("No webhooks"));
        Button(cut, "New webhook").Click();
        Input(cut, "webhook-form-name").Input("Website rebuild");
        Input(cut, "webhook-form-url").Input("https://deploy.example.com/hooks");
        Box(cut, "Published").Change(true);
        cut.Find("#webhook-form").Submit();
        cut.WaitForAssertion(() => Server.Webhooks.ShouldNotBeEmpty());
        var id = Server.Webhooks.Keys.Single();
        Server.Webhooks.Remove(id);

        cut.Render(parameters => parameters.Add(page => page.Id, id));

        cut.WaitForAssertion(() => cut.Find("#webhook-state").TextContent.ShouldContain("The webhook was not found"));
        Input(cut, "webhook-secret").GetAttribute("value").ShouldBe(Secret);
    }

    [Fact]
    public void ThePagesOfTheLogAreOffWhileAPingIsFollowed()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        for (var index = 0; index < 25; index++)
        {
            Server.AddDelivery(id, "content.published", "succeeded", 200);
        }

        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.FindAll("[aria-label='Pages of the deliveries']").ShouldNotBeEmpty());
        cut.FindAll("tbody time")[0].TextContent.ShouldBe("2026-11-20 09:00");
        var release = new TaskCompletionSource();
        Server.Gate = (HttpMethod.Get, release);

        Button(cut, "Send a ping").Click();

        cut.WaitForAssertion(() => cut.FindAll("p.fl-card__intro[role=status]").ShouldNotBeEmpty());
        cut.FindAll("[aria-label='Pages of the deliveries']").ShouldBeEmpty();
        Server.Gate = null;
        cut.InvokeAsync(release.SetResult);
        cut.WaitForAssertion(() => cut.FindAll("[aria-label='Pages of the deliveries']").ShouldNotBeEmpty());
    }

    private static AngleSharp.Dom.IElement FormCancel(IRenderedComponent<WebhooksPage> cut) =>
        cut.Find("#webhook-drawer").QuerySelectorAll("button").First(button => button.TextContent.Trim() == "Cancel");

    [Fact]
    public void APingIsFollowedUntilItIsAnsweredAndAFailureIsShown()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Search sync"));

        Button(cut, "Send a ping").Click();
        cut.WaitForAssertion(() => Toasts.Shown.ShouldContain(toast => toast.Tone == FlTone.Success && toast.Title.Contains("200")));

        Server.Outcome = ("failed", 500, "Server error");
        Button(cut, "Send a ping").Click();
        cut.WaitForAssertion(() => cut.Find(".fl-card__intro .fl-alert--danger").TextContent.ShouldContain("answered 500"));
    }

    [Fact]
    public void AWebhookIsDeletedFromItsPageAndTheListOpens()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Search sync"));

        Button(cut, "Delete…").Click();
        Button(cut, "Delete the webhook").Click();

        cut.WaitForAssertion(() => navigation.Uri.ShouldEndWith("/webhooks"));
        Server.Webhooks.ShouldBeEmpty();
    }

    [Fact]
    public void AWebhookThatIsMissingOrRefusedSaysSo()
    {
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, Guid.NewGuid()));
        cut.WaitForAssertion(() => cut.Find("#webhook-state").TextContent.ShouldContain("The webhook was not found"));

        Server.Refuse = _ => Problem(403, "FCMS1100");
        cut.Render(parameters => parameters.Add(page => page.Id, Guid.NewGuid()));
        cut.WaitForAssertion(() => cut.Find("#webhook-state").TextContent.ShouldContain("You may not manage the webhooks of this site."));
    }

    [Fact]
    public void HeadersTheServerCannotReadAreAWarningUntilASaveSendsThemAgain()
    {
        const string Warning = "The stored headers could not be read, so each delivery fails. Enter them again with “Change…”.";
        var readable = Server.Add("Website rebuild", "https://deploy.example.com/hooks", ["content.published"]);
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, readable));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Nothing was delivered yet."));
        cut.Markup.ShouldNotContain(Warning);
        cut.FindAll(".fl-alert--warning").ShouldBeEmpty();

        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        Server.Unreadable.Add(id);
        cut.Render(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Find(".fl-alert--warning").TextContent.ShouldContain(Warning));
        cut.Find(".fl-alert--warning").GetAttribute("role").ShouldBeNull();
        Announcer.Messages.ShouldNotContain(Warning);
        cut.Markup.ShouldContain("Could not be read");

        // The switch sends nothing but the switch, which keeps the stored headers, so the warning stays.
        cut.Find("#webhook-enabled").Change(false);
        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("The webhook Search sync is disabled."));
        cut.WaitForAssertion(() => cut.Find("#webhook-enabled").HasAttribute("disabled").ShouldBeFalse());
        Server.Requests.Last(request => request.Method == HttpMethod.Post).Body.ShouldBeNull();
        cut.Markup.ShouldContain(Warning);

        Button(cut, "Change…").Click();
        Button(cut, "Add a header").Click();
        Input(cut, "webhook-form-header-1-name").Input("Authorization");
        Input(cut, "webhook-form-header-1-value").Input("Bearer two");
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("The webhook Search sync was saved."));
        Server.Headers[id]["Authorization"].ShouldBe("Bearer two");
        cut.Markup.ShouldNotContain(Warning);
        cut.Markup.ShouldNotContain("Could not be read");
    }
}
