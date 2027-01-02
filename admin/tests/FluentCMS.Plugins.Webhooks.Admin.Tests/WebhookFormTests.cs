using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using FluentCMS.Plugins.Webhooks.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Webhooks.Admin.Tests;

// The form of a webhook in its drawer: what it checks before it sends, the summary of a refusal, the stored headers sent
// redacted and asked again once the address moves, and the refusals of the server.
public sealed class WebhookFormTests : WebhooksTestContext
{
    // The app's own text for a type reaches the form through the schema, as the sidebar names the type.
    [Fact]
    public void ATypeIsNamedByTheAppsText()
    {
        Schema.AppTexts["article"] = "Story";

        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true));

        cut.WaitForAssertion(() => Box(cut, "Story").ShouldNotBeNull());
        cut.Markup.ShouldNotContain(">Article<");
    }

    [Fact]
    public void ANewWebhookIsCheckedBeforeItIsSentAndCreatedWithTheEventsChosen()
    {
        WebhookSaved? saved = null;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.OnSaved, (WebhookSaved answer) => saved = answer));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Article"));
        // A type with no display name is named as the sidebar names it.
        cut.Markup.ShouldContain("Site settings");
        // The headers group is named by its label with no header row yet.
        var headers = cut.Find("#webhook-form-headers");
        cut.Find($"#{headers.GetAttribute("aria-labelledby")}").TextContent.ShouldBe("Headers");

        cut.Find("#webhook-form").Submit();

        var summary = cut.Find(".fl-problem-summary").TextContent;
        summary.ShouldContain("The webhook was not saved. The fields say why.");
        summary.ShouldContain("Name: Enter a name.");
        summary.ShouldContain("Address: Enter the address.");
        summary.ShouldContain("Events: Choose one or more events.");
        Error(cut, "webhook-form-name").ShouldBe("Enter a name.");
        Server.Requests.ShouldBeEmpty();

        Input(cut, "webhook-form-name").Input("Website rebuild");
        Input(cut, "webhook-form-url").Input("https://deploy.example.com/hooks");
        Box(cut, "Published").Change(true);
        Box(cut, "Article").Change(true);
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => saved.ShouldNotBeNull());
        saved!.Created.ShouldBeTrue();
        saved.Secret.ShouldBe(Secret);
        var body = Server.Requests.Single(request => request.Method == HttpMethod.Post).Body!.AsObject();
        body["events"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["content.published"]);
        body["types"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["article"]);
        body.ContainsKey("secret").ShouldBeFalse();
    }

    [Fact]
    public void AChangeIsSavedOnceSomethingChangedAndAStoredHeaderIsSentRedacted()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"], new() { ["Authorization"] = "Bearer one" });
        var webhook = Read(id);
        WebhookSaved? saved = null;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, webhook).Add(form => form.OnSaved, (WebhookSaved answer) => saved = answer));

        SaveButton(cut).HasAttribute("disabled").ShouldBeTrue();
        Input(cut, "webhook-form-header-1-value").GetAttribute("placeholder").ShouldBe("Stored");
        Input(cut, "webhook-form-header-1-name").HasAttribute("readonly").ShouldBeTrue();

        Input(cut, "webhook-form-name").Input("Search sync (production)");
        SaveButton(cut).HasAttribute("disabled").ShouldBeFalse();
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => saved.ShouldNotBeNull());
        saved!.Secret.ShouldBeNull();
        Server.Requests.Single(request => request.Method == HttpMethod.Put).Body!["headers"]!["Authorization"]!.GetValue<string>().ShouldBe("***");
        Server.Headers[id]["Authorization"].ShouldBe("Bearer one");
    }

    [Fact]
    public void AnAddressThatMovesAsksForEachStoredValueAgainAndTheRefusalIsShownOnTheHeader()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"], new() { ["Authorization"] = "Bearer one" });
        WebhookSaved? saved = null;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, Read(id)).Add(form => form.OnSaved, (WebhookSaved answer) => saved = answer));

        Input(cut, "webhook-form-url").Input("https://other.example.com/in");

        cut.Markup.ShouldContain("The address now has another scheme, host or port, so each header needs its value again.");
        Input(cut, "webhook-form-header-1-value").HasAttribute("placeholder").ShouldBeFalse();
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => Error(cut, "webhook-form-header-1-value").ShouldBe(
            "Enter this header's value again: its stored value is kept only while the address keeps its scheme, host and port."));
        cut.Find(".fl-alert--danger").TextContent.ShouldContain("Value of header 1:");

        Input(cut, "webhook-form-header-1-value").Input("Bearer two");
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => saved.ShouldNotBeNull());
        Server.Headers[id]["Authorization"].ShouldBe("Bearer two");
    }

    [Fact]
    public void UnreadableHeadersAreAskedAgainWhenTheAddressMovesWithoutThem()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        Server.Unreadable.Add(id);
        WebhookSaved? saved = null;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, Read(id)).Add(form => form.OnSaved, (WebhookSaved answer) => saved = answer));

        Input(cut, "webhook-form-url").Input("https://other.example.com/in");
        cut.Find("#webhook-form").Submit();

        const string Again = "Add the headers again: the stored ones could not be read, and are kept only while the address keeps its scheme, host and port.";
        cut.WaitForAssertion(() => cut.Find(".fl-problem-summary").TextContent.ShouldContain("Headers: " + Again));
        cut.Markup.ShouldNotContain("A webhook has at most 20 headers.");

        Button(cut, "Add a header").Click();
        Input(cut, "webhook-form-header-1-name").Input("Authorization");
        Input(cut, "webhook-form-header-1-value").Input("Bearer two");
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => saved.ShouldNotBeNull());
        saved!.Webhook.HeadersUnreadable.ShouldBeFalse();
        Server.Headers[id]["Authorization"].ShouldBe("Bearer two");
    }

    [Fact]
    public void UnreadableHeadersAreSaidBeforeASaveAndKeptWhileTheAddressStays()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        Server.Unreadable.Add(id);
        WebhookSaved? saved = null;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, Read(id) with { HeadersUnreadable = true })
            .Add(form => form.OnSaved, (WebhookSaved answer) => saved = answer));

        cut.WaitForAssertion(() => cut.FindAll("#webhook-form-headers .fl-alert--warning").ShouldNotBeEmpty());
        var warning = cut.Find("#webhook-form-headers .fl-alert--warning");
        warning.TextContent.ShouldContain("The stored headers could not be read, so each delivery fails.");
        warning.GetAttribute("role").ShouldBeNull();
        Announcer.Messages.ShouldBeEmpty();

        Input(cut, "webhook-form-name").Input("Search sync (production)");
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => saved.ShouldNotBeNull());
        Server.Requests.Single(request => request.Method == HttpMethod.Put).Body!["headers"]!.AsObject().ShouldBeEmpty();
        Server.Unreadable.ShouldContain(id);
        saved!.Webhook.HeadersUnreadable.ShouldBeTrue();
    }

    // The schema lists only the types the caller may read, so a stored type it lacks is kept, not called gone.
    [Fact]
    public void AStoredTypeTheCallerCannotReadIsKeptAndAnEventOfANewerServerToo()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published", "content.archived"]);
        Server.Webhooks[id]["types"] = new JsonArray("article", "recipe");
        WebhookSaved? saved = null;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, Read(id)).Add(form => form.OnSaved, (WebhookSaved answer) => saved = answer));

        cut.WaitForAssertion(() => Box(cut, "recipe").HasAttribute("checked").ShouldBeTrue());
        cut.Find("#webhook-form-types").TextContent.ShouldContain("Not among the content types you can read.");
        cut.Find("#webhook-form-types").TextContent.ShouldNotContain("No longer in the schema");
        Input(cut, "webhook-form-name").Input("Search sync (production)");
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => saved.ShouldNotBeNull());
        var body = Server.Requests.Single(request => request.Method == HttpMethod.Put).Body!;
        body["types"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["article", "recipe"]);
        body["events"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["content.published", "content.archived"]);
    }

    [Fact]
    public void AStoredTypeTheCallerCannotReadIsShownWhenTheParametersAreSetAgainWhileTheSchemaIsRead()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        Server.Webhooks[id]["types"] = new JsonArray("article", "recipe");
        Schema.Hold = new TaskCompletionSource();
        var webhook = Read(id);
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, webhook));
        cut.Render(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, webhook));

        Schema.Hold.SetResult();

        cut.WaitForAssertion(() => Box(cut, "recipe").HasAttribute("checked").ShouldBeTrue());
        cut.Find("#webhook-form-types").TextContent.ShouldContain("Not among the content types you can read.");
    }

    [Fact]
    public void AStoredTypeTheServerRefusesIsCalledGoneAndClearingItRemovesOnlyThatType()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        Server.Webhooks[id]["types"] = new JsonArray("article", "event", "recipe");
        WebhookSaved? saved = null;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, Read(id)).Add(form => form.OnSaved, (WebhookSaved answer) => saved = answer));
        cut.WaitForAssertion(() => Box(cut, "event").HasAttribute("checked").ShouldBeTrue());
        Server.Refuse = request => request.Body?["types"]?.AsArray().Select(item => item!.GetValue<string>()).ToList() is { } sent && sent.IndexOf("event") is var index and >= 0
            ? Problem(422, WebhookProblems.InvalidField, $"types[{index}]")
            : null;

        Input(cut, "webhook-form-name").Input("Search sync (production)");
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => Box(cut, "event").ParentElement!.TextContent.ShouldContain("No longer in the schema. Clear it to save."));
        Box(cut, "recipe").ParentElement!.TextContent.ShouldContain("Not among the content types you can read.");
        Box(cut, "event").Change(false);
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => saved.ShouldNotBeNull());
        Server.Requests.Last(request => request.Method == HttpMethod.Put).Body!["types"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["article", "recipe"]);
    }

    [Fact]
    public void TheRefusalsOfTheServerAreShownAtTheirFieldsOrAsAnAlert()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var gone = false;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, Read(id)).Add(form => form.OnGone, () => gone = true));
        Input(cut, "webhook-form-url").Input("https://10.0.0.1/in");

        Server.Refuse = _ => new FluentCMS.Admin.Api.ApiProblemException(new FluentCMS.Admin.Api.ApiProblem
        {
            Status = 422,
            Errors = [new FluentCMS.Admin.Api.ApiProblemError { Path = "url", Code = WebhookProblems.PrivateAddress, Message = "Private." }],
        });
        cut.Find("#webhook-form").Submit();
        cut.WaitForAssertion(() => Error(cut, "webhook-form-url").ShouldBe("The address is not a public one, and the server does not deliver to private networks."));

        Server.Refuse = _ => Problem(409, WebhookProblems.NameTaken, "name");
        cut.Find("#webhook-form").Submit();
        cut.WaitForAssertion(() => Error(cut, "webhook-form-name").ShouldBe("The site has a webhook of this name already."));

        Server.Refuse = _ => Problem(403, "FCMS1100");
        cut.Find("#webhook-form").Submit();
        cut.WaitForAssertion(() => cut.Find(".fl-alert").TextContent.ShouldContain("You may not manage the webhooks of this site."));

        Server.Refuse = _ => Problem(404, WebhookProblems.NotFound);
        cut.Find("#webhook-form").Submit();
        cut.WaitForAssertion(() => cut.Find(".fl-alert").TextContent.ShouldContain("The webhook was deleted meanwhile."));
        gone.ShouldBeTrue();
    }

    // A save is based on the version read, so one made elsewhere since is refused: the form says so and keeps what was typed.
    [Fact]
    public void ASaveOfAWebhookChangedElsewhereChangesNothingAndKeepsWhatWasTyped()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var changed = false;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, Read(id)).Add(form => form.OnChanged, () => changed = true));
        Server.ChangeElsewhere(id, "Search sync (production)");

        Input(cut, "webhook-form-name").Input("Search sync (mine)");
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => cut.Find(".fl-alert--warning").TextContent.ShouldContain("The webhook was changed elsewhere after you opened it, so your changes were not saved."));
        changed.ShouldBeTrue();
        Announcer.Messages.ShouldContain(message => message.StartsWith("The webhook was changed elsewhere", StringComparison.Ordinal));
        Input(cut, "webhook-form-name").GetAttribute("value").ShouldBe("Search sync (mine)");
        Server.Requests.Single(request => request.Method == HttpMethod.Put).IfMatch.ShouldBe("1");
        Server.Webhooks[id]["name"]!.GetValue<string>().ShouldBe("Search sync (production)");
    }

    [Fact]
    public void ARefusalOfNoFieldTheFormShowsIsStillInTheSummary()
    {
        var id = Server.Add("Search sync", "https://search.example.com/in", ["content.published"]);
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, Read(id)));
        Input(cut, "webhook-form-name").Input("Search sync (new)");

        Server.Refuse = _ => new FluentCMS.Admin.Api.ApiProblemException(new FluentCMS.Admin.Api.ApiProblem
        {
            Status = 422,
            Errors = [new FluentCMS.Admin.Api.ApiProblemError { Path = "enabled", Code = "FCMS1100", Message = "Enabled is refused." }],
        });
        cut.Find("#webhook-form").Submit();

        cut.WaitForAssertion(() => cut.Find(".fl-problem-summary").TextContent.ShouldContain("Enabled is refused."));
        cut.Find(".fl-problem-summary").TextContent.ShouldContain("The webhook was not saved. The fields say why.");
        cut.Find(".fl-problem-summary").QuerySelectorAll("a").ShouldBeEmpty();
    }

    // The question is off before OnSaved, whose page goes to the webhook just made.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LeavingAsksWhileAChangeIsNotSaved(bool stored)
    {
        var webhook = stored ? Read(Server.Add("Search sync", "https://search.example.com/in", ["content.published"])) : null;
        bool? asked = null;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.Webhook, webhook).Add(form => form.OnSaved, (WebhookSaved _) => asked = Unsaved.Asks));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Article"));
        cut.Settle();
        Unsaved.Count.ShouldBe(0);

        Act(cut, () => Input(cut, "webhook-form-name").Input("Website rebuild"));
        Unsaved.Asks.ShouldBeTrue();

        if (!stored)
        {
            Act(cut, () => Input(cut, "webhook-form-url").Input("https://deploy.example.com/hooks"));
            Act(cut, () => Box(cut, "Published").Change(true));
        }

        Act(cut, () => cut.Find("#webhook-form").Submit());
        cut.WaitForAssertion(() => asked.ShouldBe(false));
        cut.WaitForAssertion(() => Unsaved.Count.ShouldBe(0));
    }

    [Theory]
    [InlineData("Escape")]
    [InlineData("Close button")]
    [InlineData("Cancel")]
    public void ClosingTheDrawerAsksOnlyAboutAChange(string way)
    {
        var closed = 0;
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true).Add(form => form.OnClose, () => closed++));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Article"));
        cut.Settle();
        Close();
        closed.ShouldBe(1);
        Question().Instance.Open.ShouldBeFalse();

        Act(cut, () => Input(cut, "webhook-form-name").Input("Website rebuild"));
        Close();
        closed.ShouldBe(1);
        Question().Instance.Open.ShouldBeTrue();
        Question().Instance.Description.ShouldBe("The new webhook is not saved, and is lost.");

        Act(cut, () => Answer("Cancel"));
        Question().Instance.Open.ShouldBeFalse();
        Input(cut, "webhook-form-name").GetAttribute("value").ShouldBe("Website rebuild");

        Close();
        Act(cut, () => Answer("Discard the changes"));
        closed.ShouldBe(2);
        Question().Instance.Open.ShouldBeFalse();

        // The browser closes the drawer itself on Escape and on the close button, and the drawer tells it.
        void Close()
        {
            var drawer = cut.FindComponent<FlDrawer>();
            if (way == "Cancel")
            {
                Act(cut, () => drawer.FindAll("footer button").Single(button => button.TextContent.Trim() == "Cancel").Click());
                return;
            }

            drawer.Instance.RequireAction.ShouldBeFalse();
            drawer.FindAll(".fl-drawer__close").Count.ShouldBe(1);
            cut.InvokeAsync(() => drawer.Instance.OpenChanged.InvokeAsync(false)).GetAwaiter().GetResult();
        }

        IRenderedComponent<FlDialog> Question() => cut.FindComponents<FlDialog>().Single(dialog => dialog.Instance.Title == "Discard the changes?");

        void Answer(string text) => Question().FindAll("footer button").Single(button => button.TextContent.Trim() == text).Click();
    }

    // The drawer shows again when it is refused a close, on the control with autofocus.
    [Fact]
    public void TheDrawerShowsAgainOnTheControlThatHadTheFocus()
    {
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Article"));
        cut.Settle();
        Focused().ShouldBe("webhook-form-name");

        foreach (var id in (string[])["webhook-form-url", "webhook-form-event-content-published", "webhook-form-type-article", "webhook-form-enabled"])
        {
            Act(cut, () => cut.Find($"#{id}").Focus());
            Focused().ShouldBe(id);
        }

        Act(cut, () => cut.FindAll("#webhook-form button").Single(button => button.TextContent.Trim() == "Add a header").Click());
        Act(cut, () => cut.Find("#webhook-form-header-1-value").Focus());
        Focused().ShouldBe("webhook-form-header-1-value");

        cut.Render(parameters => parameters.Add(form => form.Open, false));
        cut.Render(parameters => parameters.Add(form => form.Open, true));
        Focused().ShouldBe("webhook-form-name");

        string? Focused() => cut.FindAll("#webhook-drawer [autofocus]").ShouldHaveSingleItem().Id;
    }

    [Fact]
    public async Task AFormThatIsClosedOrGoneIsNotAskedAbout()
    {
        var cut = Render<WebhookForm>(parameters => parameters.Add(form => form.Open, true));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Article"));
        cut.Settle();
        Act(cut, () => Input(cut, "webhook-form-name").Input("Website rebuild"));
        Unsaved.Asks.ShouldBeTrue();

        cut.Render(parameters => parameters.Add(form => form.Open, false));
        Unsaved.Count.ShouldBe(0);

        cut.Render(parameters => parameters.Add(form => form.Open, true));
        Act(cut, () => Input(cut, "webhook-form-name").Input("Website rebuild"));
        Unsaved.Asks.ShouldBeTrue();
        await DisposeComponentsAsync();
        Unsaved.Count.ShouldBe(0);
    }

    private static void Act(IRenderedComponent<WebhookForm> cut, Action act) => cut.InvokeAsync(act).GetAwaiter().GetResult();

    private static AngleSharp.Dom.IElement SaveButton(IRenderedComponent<WebhookForm> cut) => Button(cut, "Save");

    private WebhookRecord Read(Guid id) =>
        System.Text.Json.JsonSerializer.Deserialize(Redacted(id), WebhooksJsonContext.Default.WebhookRecord)!;

    private JsonObject Redacted(Guid id)
    {
        var copy = Server.Webhooks[id].DeepClone().AsObject();
        copy["headers"] = new JsonObject(Server.Headers[id].Keys.Select(name => KeyValuePair.Create(name, (JsonNode?)"***")));
        return copy;
    }
}
