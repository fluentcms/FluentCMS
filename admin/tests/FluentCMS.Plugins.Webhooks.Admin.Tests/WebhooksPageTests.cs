using Bunit;
using FluentCMS.Components;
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
        var body = Server.Requests.Single(request => request.Method == HttpMethod.Put).Body!;
        body["enabled"]!.GetValue<bool>().ShouldBeFalse();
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
        cut.InvokeAsync(() => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#webhook-secret-card").ShouldBeEmpty());

        cut.Render(parameters => parameters.Add(page => page.Id, null));
        cut.Render(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Website rebuild"));
        cut.FindAll("#webhook-secret").ShouldBeEmpty();
    }

    [Fact]
    public void ARotationSendsANewSecretAndShowsItOnce()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Search sync"));

        Button(cut, "Rotate the secret…").Click();
        Button(cut, "Rotate the secret").Click();

        cut.WaitForAssertion(() => cut.FindAll("#webhook-secret").ShouldNotBeEmpty());
        var sent = Server.Requests.Single(request => request.Method == HttpMethod.Put).Body!["secret"]!.GetValue<string>();
        sent.ShouldStartWith("whsec_");
        Input(cut, "webhook-secret").GetAttribute("value").ShouldBe(sent);
    }

    [Fact]
    public void APingIsFollowedUntilItIsAnsweredAndAFailureIsShown()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhooksPage>(parameters => parameters.Add(page => page.Id, id));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Search sync"));

        Button(cut, "Send a ping").Click();
        cut.WaitForAssertion(() => Toasts.Shown.ShouldContain(toast => toast.Tone == FlBadgeTone.Success && toast.Title.Contains("200")));

        Server.Outcome = ("failed", 500, "Server error");
        Button(cut, "Send a ping").Click();
        cut.WaitForAssertion(() => cut.Find(".admin-card-lead .fl-alert--danger").TextContent.ShouldContain("answered 500"));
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
}
