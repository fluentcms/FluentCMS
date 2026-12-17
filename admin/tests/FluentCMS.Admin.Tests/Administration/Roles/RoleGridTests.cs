using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Administration.Roles;
using FluentCMS.Admin.Testing;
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

    // An unticked box of a permission the caller does not hold shows the lock and its reason too, so the caller sees beforehand
    // that it cannot grant it; it stays tickable (A19; #3986, 14 Dec 2026). So does a pattern's box and a check list's box.
    [Fact]
    public void AnUntickedBoxTheCallerDoesNotHoldIsLockedWithItsReason()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false, Grant("schema.read")));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.tag.read"));

        Tick(app, "content.tag.read").HasAttribute("checked").ShouldBeFalse();
        Box(app, "content.tag.read").QuerySelector(".fl-checkbox-grid__lock").ShouldNotBeNull();
        Described(app, "content.tag.read").ShouldBe("Not among your permissions");
        Tick(app, "content.tag.read").HasAttribute("aria-disabled").ShouldBeFalse();
        Box(app, "content.article.read").QuerySelector(".fl-checkbox-grid__lock").ShouldBeNull();
        Described(app, "content.article.read").ShouldBeEmpty();
        Box(app, "content.tag.*").QuerySelector(".fl-checkbox-grid__lock").ShouldNotBeNull();

        Box(app, "users.manage").TextContent.ShouldContain("Not among your permissions");
        Box(app, "schema.read").TextContent.ShouldNotContain("Not among your permissions");
    }

    // A box that ticks a row or a column ticks and clears only the plain boxes the caller holds (#3610; #3986, 13 Dec 2026): no
    // pattern of the row or the column of every type or action, nothing the caller does not hold, no locked grant, no cell of
    // several grants.
    [Fact]
    public void SelectAllOfARowOrAColumnTicksAndClearsNoPatternNothingUnheldAndNoLockedGrant()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false,
            Grant("content.tag.read"),
            Grant("content.article.update", new JsonObject { ["locales"] = new JsonArray("fr") }),
            Grant("content.article.update", new JsonObject { ["locales"] = new JsonArray("en") })));
        var read = RoleOf(Grid)["grants"]!.DeepClone().AsArray();
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.tag.read"));

        AllInColumn(app, "content.tag.read").Change(true);
        Tick(app, "content.*.read").HasAttribute("checked").ShouldBeFalse();
        Box(app, "content.tag.read").QuerySelector(".fl-checkbox-grid__lock").ShouldNotBeNull();
        AllInRow(app, "content.article.read").Change(true);
        Tick(app, "content.article.*").HasAttribute("checked").ShouldBeFalse();
        Box(app, "content.article.update").TextContent.ShouldContain("2 grants");
        AllInRow(app, "content.*.read").HasAttribute("aria-disabled").ShouldBeTrue();
        AllInColumn(app, "content.article.*").HasAttribute("aria-disabled").ShouldBeTrue();
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.tag.read", "content.article.update", "content.article.update", "content.article.read", "content.article.create"]);

        AllInRow(app, "content.article.read").Change(false);
        AllInColumn(app, "content.tag.read").Change(false);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());

        AllInColumn(app, "content.tag.read").Change(true);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(3));
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.tag.read", "content.article.update", "content.article.update", "content.article.read"]);
    }

    // A locked grant in a row stays as it is when the row's select-all ticks or clears it.
    [Fact]
    public void SelectAllOfARowLeavesItsLockedCellWhetherItTicksOrClears()
    {
        Management.Access[MainSite]["types"]!["article"]!["create"] = false;
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false, Grant("content.article.create")));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.create"));
        Box(app, "content.article.create").QuerySelector(".fl-checkbox-grid__lock").ShouldNotBeNull();

        AllInRow(app, "content.article.read").Change(true);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.article.create", "content.article.read", "content.article.update"]);

        AllInRow(app, "content.article.read").Change(false);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.article.create"]);
    }

    // A tick-all leaves a locked grant as it was, with its limits, and its lock; it is cleared one by one (#3986, 13 Dec 2026).
    [Fact]
    public void ATickAllLeavesALockedGrantAsItWas()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false,
            Grant("content.tag.read", new JsonObject { ["fields"] = new JsonArray("name") }),
            Grant("content.article.read")));
        var read = RoleOf(Grid)["grants"]!.DeepClone().AsArray();
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.tag.read"));

        AllInColumn(app, "content.tag.read").Change(false);
        AllInRow(app, "content.tag.read").HasAttribute("aria-disabled").ShouldBeTrue();
        Tick(app, "content.tag.read").HasAttribute("checked").ShouldBeTrue();
        Box(app, "content.tag.read").QuerySelector(".fl-checkbox-grid__lock").ShouldNotBeNull();
        AllInColumn(app, "content.tag.read").Change(true);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());

        Tick(app, "content.tag.read").Change(false);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        LastWrite(HttpMethod.Put)["grants"]!.ToJsonString().ShouldBe("""[{"permission":"content.article.read"}]""");
    }

    // A row's box that leaves out boxes the caller does not hold says how many, whether it ticks or clears (#3986).
    [Fact]
    public void ATickAllThatLeavesBoxesOutSaysHowMany()
    {
        Permissions.Add(Permission("content.article.delete", "Delete article entries.", "content"));
        Permissions.Add(Permission("content.article.publish", "Publish article entries.", "content"));
        Management.Access[MainSite]["types"]!["article"]!["create"] = false;
        Management.Access[MainSite]["types"]!["article"]!["delete"] = false;
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false, Grant("content.article.create")));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.delete"));

        AllInRow(app, "content.article.read").Change(true);
        app.WaitForAssertion(() => ToastTitles(app).ShouldBe(["1 box was left as it was."]));
        app.Find(".fl-toast").TextContent.ShouldContain("A row or a column ticks and clears only the permissions you hold.");
        Tick(app, "content.article.delete").HasAttribute("checked").ShouldBeFalse();

        AllInRow(app, "content.article.read").Change(false);
        app.WaitForAssertion(() => ToastTitles(app).ShouldContain("1 box was left as it was."));
        Tick(app, "content.article.create").HasAttribute("checked").ShouldBeTrue();

        Tick(app, "content.article.create").Change(false);
        var shown = ToastTitles(app).Length;
        AllInRow(app, "content.article.read").Change(true);
        app.WaitForAssertion(() => ToastTitles(app).Length.ShouldBe(shown + 1));
        ToastTitles(app).ShouldContain("2 boxes were left as they were.");
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.article.read", "content.article.update", "content.article.publish"]);
    }

    // The toast comes from the grid's tick-all, so one that changes a single box of a row says what it left out too (#4166).
    [Fact]
    public void ATickAllOfARowThatChangesOneBoxSaysWhatItLeftOut()
    {
        Management.Access[MainSite]["types"]!["article"]!["create"] = false;
        Management.Access[MainSite]["types"]!["article"]!["update"] = false;
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false, Grant("content.article.create")));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        AllInRow(app, "content.article.read").Change(true);
        app.WaitForAssertion(() => ToastTitles(app).ShouldBe(["1 box was left as it was."]));
        Tick(app, "content.article.read").HasAttribute("checked").ShouldBeTrue();
        Tick(app, "content.article.update").HasAttribute("checked").ShouldBeFalse();

        AllInRow(app, "content.article.read").Change(false);
        app.WaitForAssertion(() => ToastTitles(app).Length.ShouldBe(2));
        ToastTitles(app).ShouldAllBe(title => title == "1 box was left as it was.");
        Tick(app, "content.article.read").HasAttribute("checked").ShouldBeFalse();
        Tick(app, "content.article.create").HasAttribute("checked").ShouldBeTrue();
    }

    // So does one of a column, and a click on one box shows no toast.
    [Fact]
    public void ATickAllOfAColumnThatChangesOneBoxSaysWhatItLeftOutAndOneBoxSaysNothing()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.tag.read"));

        AllInColumn(app, "content.article.read").Change(true);
        app.WaitForAssertion(() => ToastTitles(app).ShouldBe(["1 box was left as it was."]));
        Tick(app, "content.tag.read").HasAttribute("checked").ShouldBeFalse();

        Tick(app, "content.tag.read").Change(true);
        Tick(app, "content.article.update").Change(true);
        ToastTitles(app).Length.ShouldBe(1);

        AllInColumn(app, "content.article.read").Change(false);
        app.WaitForAssertion(() => ToastTitles(app).Length.ShouldBe(2));
        ToastTitles(app).ShouldAllBe(title => title == "1 box was left as it was.");
        Tick(app, "content.article.read").HasAttribute("checked").ShouldBeFalse();
        Tick(app, "content.tag.read").HasAttribute("checked").ShouldBeTrue();
    }

    // The box of a row or a column with nothing to tick says why (#4166): a type the caller holds nothing of, the row of every
    // type and the column of every action, whose boxes are patterns, and a column whose one box has several grants. A box with
    // something to tick has no reason.
    [Fact]
    public void TheBoxOfARowOrAColumnWithNothingToTickSaysWhy()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false,
            Grant("content.article.create", new JsonObject { ["locales"] = new JsonArray("fr") }),
            Grant("content.article.create", new JsonObject { ["locales"] = new JsonArray("en") })));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.tag.read"));

        HeadDescribed(app, AllInRow(app, "content.tag.read")).ShouldBe("Not among your permissions");
        AllInRow(app, "content.tag.read").HasAttribute("aria-disabled").ShouldBeTrue();
        HeadDescribed(app, AllInRow(app, "content.*.read")).ShouldBe("Each box of it is a pattern, ticked on its own");
        HeadDescribed(app, AllInColumn(app, "content.article.*")).ShouldBe("Each box of it is a pattern, ticked on its own");
        HeadDescribed(app, app.Find("main thead input[aria-label='All in Create']"))
            .ShouldBe("None of its boxes can be ticked with the others");

        HeadDescribed(app, AllInRow(app, "content.article.read")).ShouldBeEmpty();
        AllInRow(app, "content.article.read").HasAttribute("aria-disabled").ShouldBeFalse();
        HeadDescribed(app, AllInColumn(app, "content.article.read")).ShouldBeEmpty();
    }

    // A row's box that leaves nothing out shows no toast.
    [Fact]
    public void ATickAllThatLeavesNothingOutSaysNothing()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        AllInRow(app, "content.article.read").Change(true);
        AllInRow(app, "content.article.read").Change(false);
        ToastTitles(app).ShouldBeEmpty();
    }

    // A caller who holds part of a row and of a column gets by select-all what it holds of them, and the same grants as ticking
    // those boxes one by one.
    [Fact]
    public void SelectAllAsACallerWhoHoldsPartOfARowAndAColumnSendsWhatItHolds()
    {
        Management.Access[MainSite]["types"]!["article"]!["create"] = false;
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        AllInRow(app, "content.article.read").Change(true);
        AllInColumn(app, "content.tag.read").Change(true);
        AllInColumn(app, "content.article.create").HasAttribute("aria-disabled").ShouldBeTrue();
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        var atOnce = LastWrite(HttpMethod.Put)["grants"]!.DeepClone();
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.article.read", "content.article.update"]);

        Tick(app, "content.article.read").Change(false);
        Tick(app, "content.article.update").Change(false);
        Tick(app, "content.article.read").Change(true);
        Tick(app, "content.article.update").Change(true);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], atOnce).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
    }

    // A pattern and a box the caller does not hold are ticked one by one, and the box of their row leaves them out. Since a row's
    // box never proposes them, the pattern of a full row is ticked by its own box (fluentcms/FluentCMS.Components#328).
    [Fact]
    public void APatternIsTickedAloneAndNotByTheBoxOfItsRow()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        Tick(app, "content.*.read").Change(true);
        Tick(app, "content.tag.read").Change(true);
        AllInRow(app, "content.article.read").Change(true);
        AllInRow(app, "content.article.read").Change(true);
        Tick(app, "content.article.*").HasAttribute("checked").ShouldBeFalse();
        Tick(app, "content.article.*").Change(true);
        app.FindAll(".fl-toast").ShouldBeEmpty();
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.*.read", "content.tag.read", "content.article.read", "content.article.create", "content.article.update", "content.article.*"]);
    }

    // The box of a column whose one box left is its pattern of every type proposes that box alone, and adds nothing.
    [Fact]
    public void TheBoxOfAColumnWithOnlyItsPatternLeftAddsNothing()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false, Grant("content.article.read"), Grant("content.tag.read")));
        var read = RoleOf(Grid)["grants"]!.DeepClone().AsArray();
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        AllInColumn(app, "content.article.read").Change(true);
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
    }

    // A cell of several grants has no box, so the box of a row with it and only its pattern of every action left adds nothing.
    [Fact]
    public void TheBoxOfARowWithSeveralGrantsAndOnlyItsPatternLeftAddsNothing()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false,
            Grant("content.article.read"),
            Grant("content.article.create"),
            Grant("content.article.update", new JsonObject { ["locales"] = new JsonArray("fr") }),
            Grant("content.article.update", new JsonObject { ["locales"] = new JsonArray("en") })));
        var read = RoleOf(Grid)["grants"]!.DeepClone().AsArray();
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.update"));

        AllInRow(app, "content.article.read").Change(true);
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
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
        foreach (var permission in new[] { "content.article.read", "content.article.create", "content.article.update" })
        {
            Tick(app, permission).Change(true);
        }

        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], atOnce).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
        SentNames(LastWrite(HttpMethod.Put)).ShouldBe(["content.tag.read", "content.article.read", "content.article.create", "content.article.update"]);
    }

    // A limited box cleared and ticked again keeps its limits until the save (#3610, 7 Dec 2026); after a save a tick adds a
    // grant without limits.
    [Fact]
    public void TheLimitsOfABoxClearedAndTickedAgainAreKeptUntilTheSave()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false,
            Grant("content.article.read", new JsonObject { ["locales"] = new JsonArray("fr") }),
            Grant("schema.read", new JsonObject { ["sites"] = new JsonArray(MainSite.ToString("D")) })));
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

    // A grant of the permission added or removed under "All grants" ends the limits kept for its box: a later tick adds a grant
    // without limits.
    [Fact]
    public void AGrantRemovedUnderAllGrantsEndsTheLimitsKeptForItsBox()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false, Grant("content.article.read", new JsonObject { ["locales"] = new JsonArray("fr") })));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        Tick(app, "content.article.read").Change(false);
        var field = app.FindComponents<FluentCMS.Components.FlCombobox<string>>().Single();
        field.InvokeAsync(() => field.Instance.ValueChanged.InvokeAsync("content.article.read"));
        app.FindAll("main form").Single(form => form.QuerySelector("[role=combobox]") is not null).Submit();
        app.WaitForAssertion(() => GrantsShown(app).ShouldBe(["content.article.read"]));
        app.Settle();
        Button(app, "Remove the grant content.article.read").Click();
        Tick(app, "content.article.read").Change(true);
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]!.ToJsonString().ShouldBe("""[{"permission":"content.article.read"}]""");
    }

    // The page's drawer adds and removes grants of the draft without the grid (RolePage.AddGrantOf, RemoveGrant): a grant of
    // the permission seen at the next render ends the limits kept for its box, though no clear of the grid took it away.
    [Fact]
    public void AGrantAddedAndRemovedOutsideTheGridEndsTheLimitsKeptForItsBox()
    {
        Roles.Add(Role(Grid, MainSite, "Grid", builtIn: false, Grant("content.article.read", new JsonObject { ["locales"] = new JsonArray("fr") })));
        var app = Open($"roles/{Grid:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));
        Tick(app, "content.article.read").Change(false);

        var permissions = app.FindComponent<RolePermissions>();
        var added = new GrantDraft("content.article.read", null);
        permissions.InvokeAsync(() => permissions.Instance.Grants.Add(added));
        permissions.Render();
        permissions.InvokeAsync(() => permissions.Instance.Grants.Remove(added));
        permissions.Render();
        Tick(app, "content.article.read").Change(true);
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]!.ToJsonString().ShouldBe("""[{"permission":"content.article.read"}]""");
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

        app.FindAll("main thead th").Select(header => (header.QuerySelector(".fl-checkbox-grid__head > span:last-child") ?? header).TextContent.Trim()).ShouldBe(["Content type", "Read", "Create", "Update", "Delete", "Every action"]);
        Tick(app, "content.tag.delete").HasAttribute("checked").ShouldBeTrue();
        app.FindAll("main [data-box='content.article.delete']").ShouldBeEmpty();
        app.Find("main tbody").TextContent.ShouldContain("Not offered");
        Described(app, "content.article.read").ShouldBe("Given by content.*.read (limited)");

        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
    }

    private static string[] ToastTitles(IRenderedComponent<AdminApp> app) => [.. app.FindAll(".fl-toast__title").Select(toast => toast.TextContent.Trim())];

    private static string HeadDescribed(IRenderedComponent<AdminApp> app, IElement box) =>
        string.Join(" · ", (box.GetAttribute("aria-describedby") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(id => app.Find($"#{id}").TextContent.Trim()));

    private static string[] SentNames(JsonObject sent) => [.. sent["grants"]!.AsArray().Select(grant => (string)grant!["permission"]!)];
}
