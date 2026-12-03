using FluentCMS.Admin.Api;
using FluentCMS.Plugins.Media.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// The save of a part of an asset and the gate that orders the saves. The alt text and the focal point that show them are
// checked again once they are rebuilt (#3743).
public sealed class MediaAssetPartTests : MediaTestContext
{
    // A change of the private flag reads the asset's URLs again; when that read fails, the save is still done and the asset
    // keeps the answer's ETag.
    [Fact]
    public async Task APrivateFlagSavedWhoseReadAfterFailsKeepsTheAnswersETag()
    {
        var id = Library.AddAsset("cat.png");
        var basis = Read(id);
        var saved = false;
        Library.BeforeAnswer = request =>
        {
            if (request.Method == HttpMethod.Patch)
            {
                saved = true;
            }
            else if (saved && request.Method == HttpMethod.Get)
            {
                throw new HttpRequestException("The network is down.");
            }

            return Task.CompletedTask;
        };

        var changed = await new MediaApi(Library).UpdateAsync(basis, new System.Text.Json.Nodes.JsonObject { ["isPrivate"] = true }, CancellationToken.None);

        (changed.IsPrivate, changed.ETag).ShouldBe((true, "\"2\""));
        Library.Asset(id)["isPrivate"]!.GetValue<bool>().ShouldBeTrue();
    }

    // A proxy that compresses answers makes the ETag weak; the gate still orders by the version it holds.
    [Fact]
    public void TheGateOrdersByTheVersionOfAWeakTag()
    {
        var id = Library.AddAsset("cat.png");
        var shown = Read(id) with { ETag = "W/\"2\"", UpdatedAt = DateTimeOffset.UnixEpoch.AddDays(2) };
        var gate = new MediaSaveGate { Latest = shown with { ETag = "W/\"3\"", UpdatedAt = DateTimeOffset.UnixEpoch.AddDays(1), Title = "Latest" } };

        gate.Basis(shown).Title.ShouldBe("Latest");
        gate.Basis(shown with { ETag = "W/\"4\"" }).Title.ShouldNotBe("Latest");
    }

    private MediaAssetInfo Read(Guid id, string locale = "en") =>
        new MediaApi(Library).GetAsync(id, locale, CancellationToken.None).GetAwaiter().GetResult();
}
