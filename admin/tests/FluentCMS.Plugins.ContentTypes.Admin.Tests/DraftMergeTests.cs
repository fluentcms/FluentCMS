using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.ContentTypes.Admin.Tests;

// What the user has not saved, put on a version someone else saved: what cannot be put together is named and never dropped.
public sealed class DraftMergeTests
{
    private readonly TypeDraft _before = TypeDraft.Read(Definitions(), "collection");

    [Fact]
    public void AFieldTheOtherSideRetiredIsLostByName()
    {
        var mine = _before.Clone();
        mine.Field("f-city")!.Label = "Town";
        var theirs = Definitions();
        Fields(theirs)[2]!["retired"] = true;

        var merge = DraftMerge.Merge(_before, mine, TypeDraft.Read(theirs, "collection"));

        merge.Lost.ShouldHaveSingleItem().Label.ShouldBe("Town");
        merge.Clashes.ShouldBeEmpty();
        merge.Merged.Fields.Select(field => field.Key).ShouldBe(["f-title", "f-price"]);
    }

    [Theory]
    [InlineData(false, "town", "trip")]
    [InlineData(true, "place", "happening")]
    public void ANameBothSidesChangedIsAsked(bool takeTheirs, string field, string type)
    {
        var mine = _before.Clone();
        (mine.Name, mine.Field("f-city")!.Name) = ("trip", "town");
        var theirs = _before.Clone();
        (theirs.Name, theirs.Field("f-city")!.Name) = ("happening", "place");

        DraftMerge.Merge(_before, mine, theirs).Clashes.Select(clash => clash.Key).ShouldBe(["name", "f-city"]);
        var merged = DraftMerge.Merge(_before, mine, theirs, takeTheirs ? new HashSet<string> { "name", "f-city" } : null).Merged;

        (merged.Field("f-city")!.Name, merged.Name).ShouldBe((field, type));
    }

    [Theory]
    [InlineData(false, "f-city f-title f-price")]
    [InlineData(true, "f-price f-title f-city")]
    public void AnOrderBothSidesChangedIsAsked(bool takeTheirs, string order)
    {
        var mine = _before.Clone();
        FormParts.Move(mine.Fields, mine.Field("f-city")!, null, null, null);
        var theirs = _before.Clone();
        FormParts.Move(theirs.Fields, theirs.Field("f-price")!, null, null, null);

        DraftMerge.Merge(_before, mine, theirs).Clashes.ShouldHaveSingleItem().Key.ShouldBe(MergeClash.Order);
        var merged = DraftMerge.Merge(_before, mine, theirs, takeTheirs ? new HashSet<string> { MergeClash.Order } : null).Merged;

        merged.Fields.Select(field => field.Key).ShouldBe(order.Split(' '));
    }

    [Fact]
    public void AnOrderOneSideChangedOrBothInTheSameWayIsTaken()
    {
        var moved = _before.Clone();
        FormParts.Move(moved.Fields, moved.Field("f-city")!, null, null, null);

        foreach (var (mine, theirs) in new[] { (moved, _before), (_before, moved), (moved, moved.Clone()) })
        {
            var merge = DraftMerge.Merge(_before, mine, theirs);
            merge.Clashes.ShouldBeEmpty();
            merge.Merged.Fields.Select(field => field.Key).ShouldBe(["f-city", "f-title", "f-price"]);
        }
    }

    private static JsonArray Fields(JsonObject definitions) => definitions["collections"]![0]!["fields"]!.AsArray();

    private static JsonObject Definitions() => new()
    {
        ["collections"] = new JsonArray(new JsonObject { ["name"] = "event", ["id"] = "type-event", ["fields"] = new JsonArray(FakeTypes.Field("title"), FakeTypes.Field("price", "decimal"), FakeTypes.Field("city")) }),
    };
}
