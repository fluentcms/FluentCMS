using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Actions;
using FluentCMS.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.AiAssist.Admin.Tests;

// The actions of the half on a field (spec 5.5): the panel the suggestion streams into under the field's text, the draft
// changed only by an acceptance, and every other end, a decline, a stop, a refusal before the stream and an error within it,
// leaving it. The panel leaves the page once it has closed.
public sealed class AiSuggestionTests : AiTestContext
{
    [Fact]
    public void TheLabelsOfTheActionsSayTheyAskFirst()
    {
        new RewriteAction(Overlays, Texts).Label.ShouldBe("Rewrite…");
        new AssetAltTextAction(Overlays, Texts).Label.ShouldBe("Suggest the image's alt text…");
        new RewriteAction(Overlays, Texts).Icon.ShouldBe("sparkles");
    }

    [Fact]
    public async Task TheSuggestionArrivesInPartsAndGoesIntoTheDraftOnlyWhenAccepted()
    {
        var (result, panel) = Run(new RewriteAction(Overlays, Texts), Context("summary", new JsonObject { ["summary"] = "Ships are big boats." }));
        panel.WaitForAssertion(() => panel.Markup.ShouldContain("Writing the suggestion…"));
        panel.Find(".fl-dialog__title").TextContent.ShouldBe("Rewrite: Summary");
        panel.Find(".admin-suggestion--now").TextContent.ShouldBe("Ships are big boats.");
        Buttons(panel).ShouldBe(["Stop", "Accept"]);
        Button(panel, "Accept").HasAttribute("disabled").ShouldBeTrue();

        Server.Delta("Ships are ");
        panel.WaitForAssertion(() => Suggested(panel).TextContent.ShouldBe("Ships are "));
        Server.Delta("large vessels.");
        panel.WaitForAssertion(() => Suggested(panel).TextContent.ShouldBe("Ships are large vessels."));
        result.IsCompleted.ShouldBeFalse();

        Server.Done("Ships are large vessels.");
        panel.WaitForAssertion(() => Buttons(panel).ShouldBe(["Decline", "Accept"]));
        await ClickAsync(panel, "Accept");

        var done = await result;
        done.Replaces.ShouldBeTrue();
        done.Value!.GetValue<string>().ShouldBe("Ships are large vessels.");
        ShouldHaveLeft(panel);

        // Announced once as it starts and once as it ends, never piece by piece.
        Announcer.Messages.ShouldBe(["Writing a suggestion.", "The suggestion is ready. Accept it to put it into the field, or decline it."]);
        var sent = Server.Requests.ShouldHaveSingleItem();
        sent.Path.ShouldBe("ai/actions/rewrite");
        JsonNode.DeepEquals(sent.Body, new JsonObject { ["type"] = "article", ["field"] = "summary", ["locale"] = "en", ["text"] = "Ships are big boats." }).ShouldBeTrue(sent.Body!.ToJsonString());
    }

    [Fact]
    public async Task ADeclinedSuggestionLeavesTheDraftAndThePage()
    {
        var (result, panel) = Run(new ShortenAction(Overlays, Texts), Context("title", new JsonObject { ["title"] = "A long title" }));
        Server.Done("A title");
        panel.WaitForAssertion(() => Buttons(panel).ShouldContain("Decline"));

        await ClickAsync(panel, "Decline");

        (await result).ShouldBeSameAs(FieldActionResult.Unchanged);
        ShouldHaveLeft(panel);
    }

    [Fact]
    public async Task AStopEndsTheStreamAndLeavesTheDraft()
    {
        var (result, panel) = Run(new ExpandAction(Overlays, Texts), Context("title", new JsonObject { ["title"] = "Ships" }));
        Server.Delta("Ships are");
        panel.WaitForAssertion(() => Suggested(panel).TextContent.ShouldBe("Ships are"));

        await ClickAsync(panel, "Stop");

        (await result).ShouldBeSameAs(FieldActionResult.Unchanged);
        panel.WaitForAssertion(() => Server.StreamCancelled.ShouldBeTrue());
        ShouldHaveLeft(panel);
    }

    // What came before the error is not a suggestion: it goes, and nothing can be accepted.
    [Fact]
    public async Task AnErrorWithinTheStreamShowsItsReasonAndLeavesTheDraft()
    {
        var (result, panel) = Run(new RewriteAction(Overlays, Texts), Context("title", new JsonObject { ["title"] = "Ships" }));
        Server.Delta("Ships are ");
        Server.Error("FCMS1689", "The AI provider failed", "The AI provider failed the call.");

        panel.WaitForAssertion(() => panel.Find(".fl-alert--danger .fl-alert__title").TextContent.ShouldBe("The AI provider failed"));
        panel.Find(".fl-alert--danger").TextContent.ShouldContain("The AI provider failed the call.");
        panel.Markup.ShouldContain("The field is unchanged.");
        panel.FindAll(".admin-suggestion").ShouldBeEmpty();
        Buttons(panel).ShouldBe(["Close"]);
        Announcer.Messages.ShouldContain("The AI provider failed");

        await ClickAsync(panel, "Close");
        (await result).ShouldBeSameAs(FieldActionResult.Unchanged);
        ShouldHaveLeft(panel);
    }

    // The daily budget is a 429 the client does not send again: a warning that points to the usage for a caller who may read
    // it. Any other refusal is an error; the action is asked once.
    [Theory]
    [InlineData(429, "FCMS1693", "AI token budget used", "The site has used its daily budget of 1000 AI tokens.", "warning", true)]
    [InlineData(403, "FCMS1683", "Field not opted in", "The AI settings of the site do not opt this field in.", "danger", false)]
    public async Task ARefusalBeforeTheStreamShowsItsReasonAndLeavesTheDraft(int status, string code, string title, string detail, string tone, bool linked)
    {
        Server.Refusal = new ApiProblem { Status = status, Code = code, Title = title, Detail = detail };

        var (result, panel) = Run(new RewriteAction(Overlays, Texts), Context("title", new JsonObject { ["title"] = "Ships" }));

        panel.WaitForAssertion(() => panel.Find($".fl-alert--{tone} .fl-alert__title").TextContent.ShouldBe(title));
        panel.Find(".fl-alert").TextContent.ShouldContain(detail);
        panel.FindAll("a[href='ai/usage']").Count.ShouldBe(linked ? 1 : 0);
        Buttons(panel).ShouldBe(["Close"]);

        await ClickAsync(panel, "Close");
        (await result).ShouldBeSameAs(FieldActionResult.Unchanged);
        Server.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public void TheBudgetDoesNotPointToTheUsageForACallerWhoMayNotReadIt()
    {
        Admin.Denied.Add("ai.usage.read");
        Server.Refusal = new ApiProblem { Status = 429, Code = "FCMS1693", Title = "AI token budget used" };

        var (_, panel) = Run(new RewriteAction(Overlays, Texts), Context("title", new JsonObject { ["title"] = "Ships" }));

        panel.WaitForAssertion(() => panel.Find(".fl-alert--warning .fl-alert__title").TextContent.ShouldBe("AI token budget used"));
        panel.FindAll("a[href='ai/usage']").ShouldBeEmpty();
    }

    [Fact]
    public async Task ATextActionIsNotOfferedOnAnEmptyField()
    {
        (await new RewriteAction(Overlays, Texts).AppliesToAsync(Context("title", new JsonObject { ["title"] = " " }), Token)).ShouldBeFalse();
        (await new RewriteAction(Overlays, Texts).AppliesToAsync(Context("title", []), Token)).ShouldBeFalse();
    }

    [Fact]
    public async Task SeoOffersItsMetaTitleAndItsMetaDescriptionForTheField()
    {
        var (result, panel) = Run(new SeoAction(Overlays, Texts), Context("summary", new JsonObject { ["summary"] = "Ships are big boats." }));
        Server.Done(new JsonObject { ["metaTitle"] = "Ships at sea", ["metaDescription"] = "Where ships sail." });

        panel.WaitForAssertion(() => Buttons(panel).ShouldBe(["Decline"]));
        Suggested(panel).TextContent.ShouldBe("Ships at sea");
        panel.FindAll(".admin-suggestion:not(.admin-suggestion--now)").Select(item => item.TextContent).ShouldBe(["Ships at sea", "Where ships sail."]);
        await ClickAsync(panel, "Use the meta description");

        (await result).Value!.GetValue<string>().ShouldBe("Where ships sail.");
        ShouldHaveLeft(panel);
    }

    // The images are those of the saved draft in the form's locale, which the server describes, in its media fields and its
    // rich text, and not one the form holds unsaved; each shows its picture, and the call names the entry. GET /ai/fields is
    // asked by the menu, and not again by the run.
    [Fact]
    public async Task AltTextIsSuggestedForAnImageOfTheEntryChosenAmongItsMediaFieldsAndRichText()
    {
        var hero = Server.AddImage("hero.png");
        var photo = Server.AddImage("photo.jpg", mimeType: "image/jpeg");
        var paper = Server.AddImage("paper.pdf", mimeType: "application/pdf");
        var inline = Server.AddImage("inline.png", isPrivate: true);
        var unsaved = Server.AddImage("unsaved.png");
        var entry = Guid.CreateVersion7();
        Server.Drafts[(entry, "en")] = new JsonObject
        {
            ["id"] = entry,
            ["hero"] = Read(hero),
            ["gallery"] = new JsonArray(Read(photo), Read(paper)),
            ["body"] = new JsonObject
            {
                ["type"] = "doc",
                ["content"] = new JsonArray(
                    new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "media", ["attrs"] = new JsonObject { ["mediaId"] = inline.ToString("D") } }) },
                    new JsonObject { ["type"] = "media", ["attrs"] = new JsonObject { ["mediaId"] = hero.ToString("D") } }),
            },
        };
        var document = new JsonObject { ["title"] = "", ["hero"] = unsaved.ToString("D"), ["gallery"] = new JsonArray(photo.ToString("D"), paper.ToString("D")) };
        var action = new AltTextAction(Overlays, Texts, Server);
        (await action.AppliesToAsync(Context("title", document, entryId: entry), Token)).ShouldBeTrue();
        var draftRead = Server.Requests.Single(request => request.Path.StartsWith("content/", StringComparison.Ordinal));
        (draftRead.Path, draftRead.Locale).ShouldBe(($"content/article/{entry:D}?fallback=none&fields=hero,gallery,body", "en"));

        var (result, panel) = Run(action, Context("title", document, entryId: entry));
        panel.WaitForAssertion(() => panel.FindAll(".fl-radio-group__label").Select(option => option.TextContent.Trim()).ShouldBe(["hero.png", "photo.jpg", "inline.png"]));
        panel.FindAll(".fl-radio-group__label img").Select(image => image.GetAttribute("src")).ShouldBe(
            [$"https://cms.example.com/media/{hero:D}/thumbnail/hero.png", $"https://cms.example.com/media/{photo:D}/thumbnail/photo.jpg"]);
        panel.Find("[role=radiogroup]").GetAttribute("aria-labelledby").ShouldBe(panel.Find(".fl-label").Id);
        Server.Requests.Count(request => request.Path == "ai/fields").ShouldBe(1);
        Button(panel, "Suggest").HasAttribute("disabled").ShouldBeTrue();
        await panel.InvokeAsync(() => panel.Find($"input[value='{photo:D}']").Change(photo.ToString("D")));
        await ClickAsync(panel, "Suggest");
        Server.Done("A ship at sea.");
        panel.WaitForAssertion(() => Buttons(panel).ShouldBe(["Decline", "Accept"]));
        await ClickAsync(panel, "Accept");

        (await result).Value!.GetValue<string>().ShouldBe("A ship at sea.");
        var sent = Server.Requests.Single(request => request.Path == "ai/actions/altText");
        JsonNode.DeepEquals(sent.Body, new JsonObject { ["type"] = "article", ["field"] = "title", ["locale"] = "en", ["documentId"] = entry, ["options"] = new JsonObject { ["mediaId"] = photo } }).ShouldBeTrue(sent.Body!.ToJsonString());
    }

    // Where the call cannot pass, the action is not offered: an entry not created yet, one not saved in the form's locale, and
    // one whose saved draft holds no image, whatever the form holds unsaved.
    [Fact]
    public async Task AltTextIsNotOfferedWhereTheSavedDraftHasNoImage()
    {
        var hero = Server.AddImage("hero.png");
        var entry = Guid.CreateVersion7();
        var bare = Guid.CreateVersion7();
        Server.Drafts[(entry, "en")] = new JsonObject { ["id"] = entry, ["hero"] = Read(hero), ["gallery"] = new JsonArray() };
        Server.Drafts[(bare, "en")] = new JsonObject { ["id"] = bare, ["hero"] = null, ["gallery"] = new JsonArray() };
        var document = new JsonObject { ["title"] = "Ships", ["hero"] = hero.ToString("D") };
        var action = new AltTextAction(Overlays, Texts, Server);

        (await action.AppliesToAsync(Context("title", document, created: false), Token)).ShouldBeFalse();
        Server.Requests.ShouldBeEmpty();
        (await action.AppliesToAsync(Context("title", document, locale: "fr", entryId: entry), Token)).ShouldBeFalse();
        (await action.AppliesToAsync(Context("title", document, entryId: bare), Token)).ShouldBeFalse();
        (await action.AppliesToAsync(Context("title", document, entryId: entry), Token)).ShouldBeTrue();
    }

    // The server asks the right to update the image, so a caller without media.update, as the built-in Author, to whom
    // GET /ai/fields answers no assets, is not offered the action, and its draft is not read.
    [Fact]
    public async Task AltTextIsNotOfferedToACallerWhoMayNotUpdateImages()
    {
        var hero = Server.AddImage("hero.png");
        var entry = Guid.CreateVersion7();
        Server.Drafts[(entry, "en")] = new JsonObject { ["id"] = entry, ["hero"] = Read(hero), ["gallery"] = new JsonArray() };
        Server.MayDescribeAssets = false;

        (await new AltTextAction(Overlays, Texts, Server).AppliesToAsync(Context("title", new JsonObject { ["title"] = "Ships", ["hero"] = hero.ToString("D") }, entryId: entry), Token)).ShouldBeFalse();

        Server.Requests.Select(request => request.Path).ShouldBe(["ai/fields"]);
    }

    // A draft the caller may not read, or one that cannot be read, offers no image.
    [Fact]
    public async Task AltTextIsNotOfferedWhereTheDraftIsRefusedOrCannotBeRead()
    {
        var entry = Guid.CreateVersion7();
        var action = new AltTextAction(Overlays, Texts, Server);
        var context = Context("title", new JsonObject { ["title"] = "Ships" }, entryId: entry);

        Server.DraftFailure = new ApiProblemException(new ApiProblem { Status = 403, Code = "FCMS1100", Title = "Forbidden" });
        (await action.AppliesToAsync(context, Token)).ShouldBeFalse();
        Server.DraftFailure = new HttpRequestException("The network is down.");
        (await action.AppliesToAsync(context, Token)).ShouldBeFalse();
        Server.DraftFailure = new TaskCanceledException("The read timed out.");
        (await action.AppliesToAsync(context, Token)).ShouldBeFalse();
    }

    // A media field as a read gives it.
    private static JsonObject Read(Guid asset) => new() { ["id"] = asset, ["type"] = "media" };

    // The asset's own alt text is the asset's, saved on it as the media field saves it; the entry's draft stays as it was.
    [Fact]
    public async Task TheAltTextOfAnAssetIsSavedOnTheAssetWhenAcceptedAndNotInTheDraft()
    {
        var hero = Server.AddImage("hero.png", alt: "Old");
        var action = new AssetAltTextAction(Overlays, Texts);
        var context = Context("hero", new JsonObject { ["hero"] = hero.ToString("D") }, locale: "fr");
        (await action.AppliesToAsync(context, Token)).ShouldBeTrue();
        (await action.AppliesToAsync(Context("hero", []), Token)).ShouldBeFalse();

        var (result, panel) = Run(action, context);
        Server.Done("A ship at sea.");
        panel.WaitForAssertion(() => Buttons(panel).ShouldBe(["Decline", "Accept"]));
        panel.Find(".fl-dialog__title").TextContent.ShouldBe("Suggest the image's alt text: hero.png");
        panel.Find(".admin-suggestion--now").TextContent.ShouldBe("Old");
        panel.Markup.ShouldContain("Accept saves the alt text on the asset, in every entry that uses it.");
        await ClickAsync(panel, "Accept");

        (await result).ShouldBeSameAs(FieldActionResult.Unchanged);
        Server.Assets[hero]["alt"]!.GetValue<string>().ShouldBe("A ship at sea.");
        var asked = Server.Requests.Single(request => request.Path == "ai/actions/altText");
        JsonNode.DeepEquals(asked.Body, new JsonObject { ["locale"] = "fr", ["options"] = new JsonObject { ["mediaId"] = hero } }).ShouldBeTrue(asked.Body!.ToJsonString());
        var saved = Server.Requests.Single(request => request.Method == HttpMethod.Patch);
        (saved.Path, saved.Locale, saved.IfMatch).ShouldBe(($"media/{hero:D}", "fr", "\"3\""));
        ShouldHaveLeft(panel);
    }

    // An asset changed since the panel read it is read again, its alt text shown, and the next accept is over that version.
    [Fact]
    public async Task AnAssetChangedSinceItWasReadIsReadAgainAndTheNextAcceptIsOverItsNewVersion()
    {
        var hero = Server.AddImage("hero.png", alt: "Old");
        var (result, panel) = Run(new AssetAltTextAction(Overlays, Texts), Context("hero", new JsonObject { ["hero"] = hero.ToString("D") }));
        Server.Done("A ship at sea.");
        panel.WaitForAssertion(() => Buttons(panel).ShouldBe(["Decline", "Accept"]));
        Server.Assets[hero]["alt"] = "Changed elsewhere";
        Server.Assets[hero]["version"] = 4;

        await ClickAsync(panel, "Accept");

        panel.WaitForAssertion(() => panel.Find(".fl-alert--warning").TextContent.ShouldContain("Its alt text is now: Changed elsewhere"));
        panel.Find(".fl-alert--warning .fl-alert__title").TextContent.ShouldBe("The alt text of hero.png was changed since it was read. Accept again to replace it.");
        panel.Find(".admin-suggestion--now").TextContent.ShouldBe("Changed elsewhere");
        result.IsCompleted.ShouldBeFalse();

        await ClickAsync(panel, "Accept");

        (await result).ShouldBeSameAs(FieldActionResult.Unchanged);
        Server.Assets[hero]["alt"]!.GetValue<string>().ShouldBe("A ship at sea.");
        Server.Requests.Where(request => request.Method == HttpMethod.Patch).Select(request => request.IfMatch).ShouldBe(["\"3\"", "\"4\""]);
    }

    // The shell takes the panel off the page with no answer, as when it goes: the dialog's dispose ends the stream and the
    // action answers nothing.
    [Fact]
    public async Task APanelTakenOffThePageEndsTheStreamAndLeavesTheDraft()
    {
        var (result, panel) = Run(new RewriteAction(Overlays, Texts), Context("title", new JsonObject { ["title"] = "Ships" }));
        Server.Delta("Ships are");
        panel.WaitForAssertion(() => Suggested(panel).TextContent.ShouldBe("Ships are"));
        panel.FindAll(".fl-dialog").ShouldNotBeEmpty();

        await panel.InvokeAsync(Overlays.Clear);

        (await result).ShouldBeSameAs(FieldActionResult.Unchanged);
        panel.WaitForAssertion(() => Server.StreamCancelled.ShouldBeTrue());
        ShouldHaveLeft(panel);
    }

    [Fact]
    public async Task CancellingTheTokenClosesThePanelWithoutAnAnswer()
    {
        using var cancel = new CancellationTokenSource();
        var answer = AiSuggestions.AskAsync(Overlays, new AiSuggestionRequest { Action = AiActionNames.Rewrite, Label = "Rewrite", Text = "Ships" }, cancel.Token);
        Overlays.Shown.ShouldHaveSingleItem();

        await cancel.CancelAsync();

        (await answer).ShouldBeNull();
        Overlays.Shown.ShouldBeEmpty();
    }
}
