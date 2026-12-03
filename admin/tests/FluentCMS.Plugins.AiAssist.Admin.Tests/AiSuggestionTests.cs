using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.AiAssist.Admin.Tests;

// The actions of the half on a field (spec 5.5): where each is offered. The panel a suggestion streams into is checked again
// once it is rebuilt (#3743).
public sealed class AiSuggestionTests : AiTestContext
{
    [Fact]
    public async Task ATextActionIsNotOfferedOnAnEmptyField()
    {
        (await new RewriteAction(Overlays, Texts).AppliesToAsync(Context("title", new JsonObject { ["title"] = " " }), Token)).ShouldBeFalse();
        (await new RewriteAction(Overlays, Texts).AppliesToAsync(Context("title", []), Token)).ShouldBeFalse();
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

    // A media field as a read gives it.
    private static JsonObject Read(Guid asset) => new() { ["id"] = asset, ["type"] = "media" };
}