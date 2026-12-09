using System.Text.Json.Nodes;
using Bunit;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Roles;

// The grid of content permissions on FlCheckboxGrid: the lock of a grant the caller does not hold, the boxes that tick a row or a
// column, the columns drawn, and the limits of a box cleared and ticked again.
public sealed class RoleGridTests : RolesTestContext
{
    private static readonly Guid Grid = new("0193a1b2-0000-7000-8000-0000000000c1");

    // The caller holds every operation on article and none on tag.
    public RoleGridTests() => Management.Access[MainSite]["types"]!.AsObject().Remove("tag");

    // A grant the caller does not hold keeps its lock and its reason, and stays a box like the others, so that clearing it
    // repairs a save the server refuses (A19); clearing it takes away that grant only.
    [Fact]
    public void ALockedCellSaysWhyAndClearingItTakesItsGrantOnly()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false, Grant("content.tag.read"), Grant("content.article.read")));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.tag.read"));

        Box(app, "content.tag.read").QuerySelector(".fl-checkbox-grid__lock").ShouldNotBeNull();
        Described(app, "content.tag.read").ShouldBe("Not among your permissions");
        Tick(app, "content.tag.read").HasAttribute("aria-disabled").ShouldBeFalse();
        Box(app, "content.article.read").QuerySelector(".fl-checkbox-grid__lock").ShouldBeNull();

        Tick(app, "content.tag.read").Change(false);
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]!.ToJsonString().ShouldBe("""[{"permission":"content.article.read"}]""");
    }

    // A box that ticks a row or a column adds a grant of each box that has none and keeps the lock where it is; it never reaches a
    // cell of several grants or one without a box. Clearing it takes away the grants of exactly the boxes of its row or column,
    // a locked one included, as a clear of that box does (A19).
    [Fact]
    public void SelectAllOfARowOrAColumnTicksItsBoxesOnlyAndKeepsTheLock()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false,
            Grant("content.tag.read"),
            Grant("content.article.update", new JsonObject { ["locales"] = new JsonArray("fr") }),
            Grant("content.article.update", new JsonObject { ["locales"] = new JsonArray("en") })));
        var read = RoleOf(Grid)["grants"]!.DeepClone().AsArray();
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.tag.read"));

        AllInColumn(app, "content.tag.read").Change(true);
        Tick(app, "content.tag.read").HasAttribute("checked").ShouldBeTrue();
        Box(app, "content.tag.read").QuerySelector(".fl-checkbox-grid__lock").ShouldNotBeNull();
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.tag.read", "content.article.update", "content.article.update", "content.*.read", "content.article.read"]);

        AllInRow(app, "content.article.read").Change(true);
        Box(app, "content.article.update").TextContent.ShouldContain("2 grants");
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(
            ["content.tag.read", "content.article.update", "content.article.update", "content.*.read", "content.article.read", "content.article.create", "content.article.*"]);

        AllInRow(app, "content.article.read").Change(false);
        AllInColumn(app, "content.tag.read").Change(false);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(3));
        JsonArray expected = [.. Sent(read).Where(grant => (string)grant!["permission"]! != "content.tag.read").Select(grant => grant!.DeepClone())];
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], expected)
            .ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
    }

    // The grid sends for a box what the hand-built grid sent: ticking the boxes of a row one by one and with its box sends the
    // same grants in the same order.
    [Fact]
    public void ARowTickedBoxByBoxOrAtOnceSendsTheSameGrants()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false, Grant("content.tag.read")));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        AllInRow(app, "content.article.read").Change(true);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        var atOnce = LastWrite(HttpMethod.Put)["grants"]!.DeepClone();

        AllInRow(app, "content.article.read").Change(false);
        foreach (var permission in new[] { "content.article.read", "content.article.create", "content.article.update", "content.article.*" })
        {
            Tick(app, permission).Change(true);
        }

        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], atOnce).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.tag.read", "content.article.read", "content.article.create", "content.article.update", "content.article.*"]);
    }

    // A limited box cleared and ticked again keeps its limits until the save (#3610, 7 Dec 2026); after a save a tick adds a
    // grant without limits.
    [Fact]
    public void TheLimitsOfABoxClearedAndTickedAgainAreKeptUntilTheSave()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false,
            Grant("content.article.read", new JsonObject { ["locales"] = new JsonArray("fr") }),
            Grant("schema.read", new JsonObject { ["locales"] = new JsonArray("en") })));
        var read = RoleOf(Grid)["grants"]!.DeepClone().AsArray();
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        Tick(app, "content.article.read").Change(false);
        Tick(app, "content.article.read").Change(true);
        Tick(app, "schema.read").Change(false);
        Tick(app, "schema.read").Change(true);
        Box(app, "content.article.read").TextContent.ShouldContain("Limited");
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());

        Tick(app, "content.article.read").Change(false);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        Tick(app, "content.article.read").Change(true);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(3));
        LastWrite(HttpMethod.Put)["grants"]![1]!.ToJsonString().ShouldBe("""{"permission":"content.article.read"}""");
    }

    // A column is drawn for an operation the catalogue offers for a type or a grant names; a cell the catalogue does not offer
    // has no box unless the role grants it. A box given by a limited pattern says so.
    [Fact]
    public void TheGridDrawsTheOperationsOfferedAndEveryStoredGrant()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false,
            Grant("content.tag.delete"),
            Grant("content.*.read", new JsonObject { ["locales"] = new JsonArray("fr") })));
        var read = RoleOf(Grid)["grants"]!.DeepClone().AsArray();
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.tag.delete"));

        app.FindAll("main thead th").Select(header => header.TextContent.Trim()).ShouldBe(["Content type", "Read", "Create", "Update", "Delete", "Every action"]);
        Tick(app, "content.tag.delete").HasAttribute("checked").ShouldBeTrue();
        app.FindAll("main [data-box='content.article.delete']").ShouldBeEmpty();
        app.Find("main tbody").TextContent.ShouldContain("Not offered");
        Described(app, "content.article.read").ShouldBe("Given by content.*.read (limited)");

        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
    }

    private static string[] SentNames(JsonObject sent) => [.. sent["grants"]!.AsArray().Select(grant => (string)grant!["permission"]!)];
}
