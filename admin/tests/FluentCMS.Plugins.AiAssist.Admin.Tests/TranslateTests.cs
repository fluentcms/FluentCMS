using System.Text.Json.Nodes;
using FluentCMS.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.AiAssist.Admin.Tests;

// Translate (spec 5.5, #3513): offered where the user may change the field in another enabled locale of the site. Its panel
// is checked again once it is rebuilt (#3743).
public sealed class TranslateTests : AiTestContext
{
    public TranslateTests() => Admin.Site = Admin.Site! with
    {
        Locales =
        [
            new MySiteLocale { Code = "en", Position = 0, Enabled = true },
            new MySiteLocale { Code = "es", Position = 2, Enabled = true },
            new MySiteLocale { Code = "fr", Position = 1, Enabled = true },
            new MySiteLocale { Code = "de", Position = 3, Enabled = false },
        ],
    };

    private TranslateAction Action => new(Overlays, Texts, Admin, Server);

    // A type that is not localized, an entry not created yet, an empty field and a site where the caller may change the field
    // in no other locale offer no translation.
    [Fact]
    public async Task TranslateIsNotOfferedWhereThereIsNoOtherLocaleToWriteIn()
    {
        (await Action.AppliesToAsync(Context("title", new JsonObject { ["title"] = "Ships" }, locale: null), Token)).ShouldBeFalse();
        (await Action.AppliesToAsync(Context("title", new JsonObject { ["title"] = "Ships" }, created: false), Token)).ShouldBeFalse();
        (await Action.AppliesToAsync(Context("title", new JsonObject { ["title"] = " " }), Token)).ShouldBeFalse();
        Server.Requests.ShouldBeEmpty();

        Server.ReadOnlyIn.UnionWith(["fr", "es"]);
        (await Action.AppliesToAsync(Context("title", new JsonObject { ["title"] = "Ships" }), Token)).ShouldBeFalse();
    }
}
