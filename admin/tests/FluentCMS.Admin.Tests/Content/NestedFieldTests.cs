using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Fields;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The editors of components and blocks (admin/design/entry-singleton.html). A page has blocks of a union (hero, quote, section,
// and a tower that nests four deep), a component and a repeatable component. A section holds cards, and a card a link
// component, so a link is at depth 3.
public sealed partial class NestedFieldTests : ContentFormTestContext
{
    public NestedFieldTests()
    {
        Management.SetTypes(MainSite, Page());
        Management.Schemas[MainSite]["components"] = new JsonArray(
            Type("seo", "component", fields: [Field("metaTitle")]),
            Type("link", "component", fields: [Field("label"), Field("url", "url")]));
        Management.Schemas[MainSite]["blocks"] = new JsonArray(
            Type("hero", "block", fields: [Width(Field("heading"), 6), Field("subtitle")]),
            Type("quote", "block", fields: [Field("text", "longText")]),
            Type("section", "block", fields: [Field("title"), Blocks("cards", "card")]),
            Type("card", "block", fields: [Field("title"), Component("link", "link")]),
            Type("tower", "block", fields: [Blocks("floors", "floor")]),
            Type("floor", "block", fields: [Blocks("rooms", "room")]),
            Type("room", "block", fields: [Component("door", "link")]));
    }

    [Fact]
    public void ABlockIsAddedByTypeWithAFreshIdAndTheBlocksReadKeepTheirIds()
    {
        var id = Page(Hero("heroAAAAAAAA", "Welcome"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Hero 1: Welcome"]));

        AddMenuItem(app, "Quote").Click();
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Hero 1: Welcome", "Quote 2"]));
        Items(app)[1].QuerySelector("textarea")!.Input("Less is more");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        var sections = Content.Writes[0].Body["sections"]!.AsArray();
        sections[0]!["id"]!.GetValue<string>().ShouldBe("heroAAAAAAAA");
        sections[0]!["heading"]!.GetValue<string>().ShouldBe("Welcome");
        sections[1]!["type"]!.GetValue<string>().ShouldBe("quote");
        sections[1]!["id"]!.GetValue<string>().ShouldMatch(IdPattern().ToString());
        sections[1]!["text"]!.GetValue<string>().ShouldBe("Less is more");
    }

    // Decision 20: a tower nests four deep and is never offered; a section nests three deep and is offered at the top only.
    [Fact]
    public void TheAddMenuOffersNoTypeThatWouldNestDeeperThanTheSchemaAllows()
    {
        var app = Load("content/page/new");
        app.WaitForAssertion(() => AddMenu(app).ShouldBe(["Hero", "Quote", "Section"]));

        AddMenuItem(app, "Section").Click();
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Section 1"]));
        var cards = Cluster(FrameOf(Items(app)[0], "Cards"));
        cards.QuerySelectorAll(".fl-menu").ShouldBeEmpty();
        cards.QuerySelectorAll("button").Single(button => button.TextContent.Trim() == "Add Card").Click();

        app.WaitForAssertion(() => Items(FrameOf(Items(app)[0], "Cards")).Count.ShouldBe(1));
        Items(FrameOf(Items(app)[0], "Cards"))[0].QuerySelector(".fl-disclosure--bordered .fl-disclosure__label")!.TextContent.Trim().ShouldBe("Link");
    }

    [Fact]
    public void BlocksAreMovedByTheArrowButtonsAndByTheMenuAndAChangeInsideOneIsWritten()
    {
        var id = Page(Hero("aaaaaaaaaaaa", "A"), Hero("bbbbbbbbbbbb", "B"), Hero("cccccccccccc", "C"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(3));

        Sections(app).QuerySelector("button[aria-label='Move Hero 1 down']")!.Click();
        app.WaitForAssertion(() => Headings(app).ShouldBe(["B", "A", "C"]));
        Press(Items(app)[2], "Move up");
        app.WaitForAssertion(() => Headings(app).ShouldBe(["B", "C", "A"]));
        Items(app)[0].QuerySelector("input")!.Input("Bee");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        var sections = Content.Writes[0].Body["sections"];
        Ids(sections).ShouldBe(["bbbbbbbbbbbb", "cccccccccccc", "aaaaaaaaaaaa"]);
        sections![0]!["heading"]!.GetValue<string>().ShouldBe("Bee");
    }

    [Fact]
    public void TheMenuOfABlockNamesItAndMovesNothingPastAnEnd()
    {
        var id = Page(Hero("aaaaaaaaaaaa", "A"), Quote("bbbbbbbbbbbb", "B"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));

        var menu = Items(app)[0].QuerySelector(".fl-disclosure__actions")!;
        menu.QuerySelector("button")!.GetAttribute("aria-label").ShouldBe("Actions for Hero 1");
        menu.QuerySelectorAll(".fl-menu__text").Select(text => text.TextContent).ShouldBe(["Duplicate Hero 1", "Move Hero 1 up", "Move Hero 1 down", "Remove Hero 1"]);
        MenuItemOf(Items(app)[0], "Move up").GetAttribute("aria-disabled").ShouldBe("true");
        MenuItemOf(Items(app)[1], "Move down").GetAttribute("aria-disabled").ShouldBe("true");
    }

    [Fact]
    public void ADuplicateAndEveryBlockItHoldsTakeFreshIds()
    {
        var section = new JsonObject
        {
            ["type"] = "section",
            ["id"] = "section00001",
            ["title"] = "Team",
            ["cards"] = new JsonArray(new JsonObject { ["type"] = "card", ["id"] = "card00000001", ["title"] = "Ada", ["link"] = new JsonObject { ["label"] = "Profile" } }),
        };
        var id = Page(section);
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Section 1: Team"]));

        Press(Items(app)[0], "Duplicate");
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Section 1: Team", "Section 2: Team"]));
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        var sections = Content.Writes[0].Body["sections"]!.AsArray();
        sections[0]!.ToJsonString().ShouldBe(section.ToJsonString());
        var copy = sections[1]!.AsObject();
        copy["id"]!.GetValue<string>().ShouldMatch(IdPattern().ToString());
        copy["id"]!.GetValue<string>().ShouldNotBe("section00001");
        var card = copy["cards"]![0]!;
        card["id"]!.GetValue<string>().ShouldMatch(IdPattern().ToString());
        card["id"]!.GetValue<string>().ShouldNotBe("card00000001");
        card["link"]!["label"]!.GetValue<string>().ShouldBe("Profile");
    }

    // A list read as null is written as null once what was added is removed again.
    [Fact]
    public void ARemovedBlockIsLeftOutAndAListReadWithoutAValueIsWrittenAsNullOnceEmptiedAgain()
    {
        var id = Content.Add("page", new JsonObject { ["title"] = "Empty" });
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Sections(app).QuerySelector(".fl-field__help")!.TextContent.ShouldBe(Text("Content.Nested.None")));

        AddMenuItem(app, "Hero").Click();
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Hero 1"]));
        Press(Items(app)[0], "Remove");
        app.WaitForAssertion(() => Sections(app).QuerySelector("ol").ShouldBeNull());
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Content.Writes[0].Body["sections"].ShouldBeNull();
    }

    [Fact]
    public void ABlockOfATypeTheSchemaDoesNotHaveShowsItsJsonAndIsSavedUnchanged()
    {
        var gone = new JsonObject { ["type"] = "gone", ["id"] = "gone00000001", ["text"] = "Kept" };
        var id = Page(gone, Hero("aaaaaaaaaaaa", "A"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).ShouldBe(["gone 1", "Hero 2: A"]));

        var json = Items(app)[0].QuerySelector("textarea")!;
        json.HasAttribute("readonly").ShouldBeTrue();
        JsonNode.Parse(json.GetAttribute("value") ?? json.TextContent)!["text"]!.GetValue<string>().ShouldBe("Kept");
        MenuItemsOf(Items(app)[0]).ShouldNotContain(text => text.StartsWith("Duplicate", StringComparison.Ordinal));
        Input(app, "title").Input("Changed");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Content.Writes[0].Body["sections"]![0]!.ToJsonString().ShouldBe(gone.ToJsonString());
    }

    // Errors name items by their position when the save was refused: they open their items, show at the field three blocks
    // down, and an error at a block itself is shown above its fields.
    [Fact]
    public void AnErrorAtDepthThreeOpensItsBlocksAndShowsAtItsField()
    {
        var section = new JsonObject
        {
            ["type"] = "section",
            ["id"] = "section00001",
            ["cards"] = new JsonArray(new JsonObject { ["type"] = "card", ["id"] = "card00000001", ["link"] = new JsonObject { ["label"] = "x" } }),
        };
        var id = Page(Hero("aaaaaaaaaaaa", "A"), section);
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));
        Cluster(Sections(app)).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == "Collapse all").Click();
        app.WaitForAssertion(() => Items(app).ShouldAllBe(item => item.QuerySelector(".admin-fields") == null));
        Content.NextWrite = _ => FakeContent.Invalid(("sections[1].cards[0].link.label", "The label is too short."), ("sections[1].id", "The block id is used twice."));

        Save(app);

        app.WaitForAssertion(() => Items(app)[1].QuerySelector(".admin-fields").ShouldNotBeNull());
        Items(app)[0].QuerySelector(".admin-fields").ShouldBeNull();
        var label = app.FindComponents<TextFieldEditor>().Single(editor => editor.Instance.Field.Name == "label");
        label.Instance.Errors.ShouldHaveSingleItem().Path.ShouldBe("label");
        label.Find(".fl-field__error").TextContent.ShouldContain("The label is too short.");
        Items(app)[1].QuerySelector(".admin-fields > .fl-field__error")!.TextContent.ShouldContain("The block id is used twice.");
    }

    [Fact]
    public async Task AComponentIsASectionThatFoldsAndARepeatableOneIsAListWhoseKeysAreNotSent()
    {
        var app = Load("content/page/new");
        app.WaitForAssertion(() => app.Find(".fl-disclosure--bordered"));
        var seo = app.Find(".fl-disclosure--bordered");
        seo.QuerySelector(".fl-disclosure__label")!.TextContent.Trim().ShouldBe("Seo");
        seo.QuerySelector("input")!.Input("Home");
        var fold = app.FindComponents<FlDisclosure>().Single(found => found.Instance.Bordered);
        await fold.InvokeAsync(() => fold.Instance.OpenChanged.InvokeAsync(false));
        app.WaitForAssertion(() => app.Find(".fl-disclosure--bordered").QuerySelector("input").ShouldBeNull());

        AddButton(Links(app), "Add Link").Click();
        app.WaitForAssertion(() => Items(Links(app)).Count.ShouldBe(1));
        Items(Links(app))[0].QuerySelector("input")!.Input("First");
        AddButton(Links(app), "Add Link").Click();
        app.WaitForAssertion(() => Items(Links(app)).Count.ShouldBe(2));
        Items(Links(app))[1].QuerySelector("input")!.Input("Second");
        MenuItemsOf(Items(Links(app))[1]).ShouldBe(["Move Link 2 up", "Move Link 2 down", "Remove Link 2"]);
        Press(Items(Links(app))[1], "Move up");
        app.WaitForAssertion(() => Items(Links(app))[0].QuerySelector(".fl-disclosure__label")!.TextContent.Trim().ShouldBe("Link 1: Second"));
        Input(app, "title").Input("Home");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        var body = Content.Writes[0].Body;
        body["seo"]!.ToJsonString().ShouldBe("""{"metaTitle":"Home"}""");
        body["links"]!.ToJsonString().ShouldBe("""[{"label":"Second"},{"label":"First"}]""");
    }

    // The parts the form gives the blocks field, its mark of a value per locale, stop at it: a field inside a block has its own,
    // its place in the grid.
    [Fact]
    public void TheFieldsOfABlockHaveTheirOwnPartsAndNotThoseOfTheField()
    {
        var page = Page();
        page["localized"] = true;
        page["fields"]![1]!["localizable"] = true;
        Management.SetTypes(MainSite, page);
        var id = Page(Hero("aaaaaaaaaaaa", "A"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(1));

        LabelOf(Sections(app))!.QuerySelector(".fl-visually-hidden")!.TextContent.ShouldBe(Text("Content.Field.PerLocale"));
        var heading = Frame(app, "heading");
        heading.ClassList.ShouldBe(["fl-field", "admin-span-6"]);
        heading.QuerySelector(".fl-field__label")!.Children.ShouldBeEmpty();
        Frame(app, "subtitle").ClassList.ShouldBe(["fl-field"]);
    }

    [Fact]
    public void ACallerWhoMayNotChangeTheEntryReadsItsBlocks()
    {
        Management.Access[MainSite]["types"]!["page"]!["update"] = false;
        var id = Page(Hero("aaaaaaaaaaaa", "A"), Quote("bbbbbbbbbbbb", "B"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));

        Sections(app).QuerySelectorAll(".fl-sortable-list__handle, .fl-sortable-list__actions, .fl-disclosure__actions button, .fl-menu").ShouldBeEmpty();
        Cluster(Sections(app)).QuerySelectorAll("button").Select(button => button.TextContent.Trim()).ShouldBe(["Collapse all", "Expand all"]);
        Items(app)[0].QuerySelector("input")!.HasAttribute("readonly").ShouldBeTrue();
        Items(app)[1].QuerySelector("textarea")!.HasAttribute("readonly").ShouldBeTrue();
    }

    [Fact]
    public void DiscardAfterAnAddAndAChangeShowsThePublishedBlocks()
    {
        var id = Content.Add(
            "page",
            new JsonObject { ["title"] = "Home", ["sections"] = new JsonArray(Hero("aaaaaaaaaaaa", "Draft")) },
            status: "modified",
            published: new JsonObject { ["title"] = "Home", ["sections"] = new JsonArray(Hero("bbbbbbbbbbbb", "Published"), Quote("cccccccccccc", "Q")) });
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(1));
        AddMenuItem(app, "Quote").Click();
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));
        Items(app)[0].QuerySelector("input")!.Input("Unsaved");

        MenuItem(app, "Discard changes").Click();
        Answer(app, "Discard the changes?", "Discard changes");

        app.WaitForAssertion(() => Titles(app).ShouldBe(["Hero 1: Published", "Quote 2: Q"]));
        Headings(app)[0].ShouldBe("Published");
        Items(app)[0].QuerySelector("input")!.Input("P2");
        Save(app);
        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        var sections = Content.Writes[1].Body["sections"]!.AsArray();
        Ids(sections).ShouldBe(["bbbbbbbbbbbb", "cccccccccccc"]);
    }

    [Fact]
    public void DiscardRightAfterAMoveShowsThePublishedBlocks()
    {
        var id = Content.Add(
            "page",
            new JsonObject { ["title"] = "Home", ["sections"] = new JsonArray(Hero("aaaaaaaaaaaa", "A"), Hero("bbbbbbbbbbbb", "B")) },
            status: "modified",
            published: new JsonObject { ["title"] = "Home", ["sections"] = new JsonArray(Hero("aaaaaaaaaaaa", "A"), Hero("bbbbbbbbbbbb", "B")) });
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));
        Press(Items(app)[1], "Move up");
        app.WaitForAssertion(() => Headings(app).ShouldBe(["B", "A"]));

        MenuItem(app, "Discard changes").Click();
        Answer(app, "Discard the changes?", "Discard changes");

        app.WaitForAssertion(() => Headings(app).ShouldBe(["A", "B"]));
        Press(Items(app)[0], "Remove");
        app.WaitForAssertion(() => Headings(app).ShouldBe(["B"]));
        Save(app);
        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        Ids(Content.Writes[1].Body["sections"]).ShouldBe(["bbbbbbbbbbbb"]);
    }

    [Fact]
    public void AnotherLocaleShowsItsOwnBlocks()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var page = Page();
        page["localized"] = true;
        foreach (var field in page["fields"]!.AsArray())
        {
            field!["localizable"] = true;
        }

        Management.SetTypes(MainSite, page);
        var id = Page(Hero("aaaaaaaaaaaa", "Hello"));
        Content.Add("page", new JsonObject { ["title"] = "Accueil", ["sections"] = new JsonArray(Quote("bbbbbbbbbbbb", "Bonjour"), Hero("cccccccccccc", "Salut")) }, id: id, locale: "fr");
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Hero 1: Hello"]));

        Navigation.NavigateTo($"content/page/{id:D}?locale=fr");

        app.WaitForAssertion(() => Titles(app).ShouldBe(["Quote 1: Bonjour", "Hero 2: Salut"]));
        Items(app)[1].QuerySelector("input")!.Input("Salut !");
        Save(app);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Ids(Content.Writes[0].Body["sections"]).ShouldBe(["bbbbbbbbbbbb", "cccccccccccc"]);
        Content.Writes[0].Locale.ShouldBe("fr");
    }

    [Fact]
    public void AnErrorStaysOnItsBlockWhenTheBlocksMoveAndGoesWhenItIsRemoved()
    {
        var id = Page(Hero("aaaaaaaaaaaa", "A"), Hero("bbbbbbbbbbbb", "B"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));
        Content.NextWrite = _ => FakeContent.Invalid(("sections[1].heading", "Too plain."));
        Save(app);
        app.WaitForAssertion(() => Items(app)[1].TextContent.ShouldContain("Too plain."));

        Press(Items(app)[1], "Move up");

        app.WaitForAssertion(() => Headings(app).ShouldBe(["B", "A"]));
        Items(app)[0].TextContent.ShouldContain("Too plain.");
        Items(app)[1].TextContent.ShouldNotContain("Too plain.");
        Press(Items(app)[0], "Remove");
        app.WaitForAssertion(() => Headings(app).ShouldBe(["A"]));
        Items(app)[0].TextContent.ShouldNotContain("Too plain.");
    }

    [Fact]
    public void TypingInABlockKeepsTheStateOfTheItemsBesideIt()
    {
        var section = new JsonObject
        {
            ["type"] = "section",
            ["id"] = "section00001",
            ["title"] = "Team",
            ["cards"] = new JsonArray(
                new JsonObject { ["type"] = "card", ["id"] = "card00000001", ["title"] = "One" },
                new JsonObject { ["type"] = "card", ["id"] = "card00000002", ["title"] = "Two" }),
        };
        var id = Page(section);
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(1));
        var cards = app.FindComponents<FlDisclosure>().Where(found => !found.Instance.Bordered).ToList();
        var first = cards.Single(found => found.Find(".fl-disclosure__label").TextContent.Trim().StartsWith("Card 1", StringComparison.Ordinal));
        first.InvokeAsync(() => first.Instance.OpenChanged.InvokeAsync(false));
        app.WaitForAssertion(() => Items(FrameOf(Items(app)[0], "Cards"))[0].QuerySelector(".fl-disclosure__content input").ShouldBeNull());
        var two = app.FindComponents<TextFieldEditor>().Single(editor => editor.Instance.Value?.GetValue<string>() == "Two").Instance;

        Items(app)[0].QuerySelector("input")!.Input("Team and friends");

        app.WaitForAssertion(() => Titles(app).ShouldBe(["Section 1: Team and friends"]));
        Items(FrameOf(Items(app)[0], "Cards"))[0].QuerySelector(".fl-disclosure__content input").ShouldBeNull();
        app.FindComponents<TextFieldEditor>().Single(editor => editor.Instance.Value?.GetValue<string>() == "Two").Instance.ShouldBeSameAs(two);
        Save(app);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Content.Writes[0].Body["sections"]![0]!["cards"]!.ToJsonString().ShouldBe(section["cards"]!.ToJsonString());
    }

    [Fact]
    public void AnInnerListChangeAfterAnOuterMoveIsWrittenToTheRightBlock()
    {
        JsonObject Section(string id, string title, params string[] cards) => new()
        {
            ["type"] = "section",
            ["id"] = id,
            ["title"] = title,
            ["cards"] = new JsonArray([.. cards.Select(card => (JsonNode)new JsonObject { ["type"] = "card", ["id"] = card, ["title"] = card })]),
        };
        var id = Page(Section("sectionAAAAA", "A", "cardA0000001", "cardA0000002"), Section("sectionBBBBB", "B", "cardB0000001"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));
        Press(Items(app)[1], "Move up");
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Section 1: B", "Section 2: A"]));
        Press(Items(FrameOf(Items(app)[1], "Cards"))[1], "Move up");
        app.WaitForAssertion(() => Items(FrameOf(Items(app)[1], "Cards"))[0].QuerySelector(".fl-disclosure__label")!.TextContent.Trim().ShouldBe("Card 1: cardA0000002"));
        Press(Items(FrameOf(Items(app)[0], "Cards"))[0], "Duplicate");
        app.WaitForAssertion(() => Items(FrameOf(Items(app)[0], "Cards")).Count.ShouldBe(2));
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        var sections = Content.Writes[0].Body["sections"]!.AsArray();
        Ids(sections).ShouldBe(["sectionBBBBB", "sectionAAAAA"]);
        Ids(sections[1]!["cards"]).ShouldBe(["cardA0000002", "cardA0000001"]);
        var b = Ids(sections[0]!["cards"]);
        b.Count.ShouldBe(2);
        b[0].ShouldBe("cardB0000001");
        b[1].ShouldNotBe("cardB0000001");
    }

    [Fact]
    public void AHiddenAndAReadOnlyFieldOfABlockAndAnUnknownBlockAreKeptThroughAMove()
    {
        Management.Schemas[MainSite]["blocks"]!.AsArray().Add(Type("secretive", "block", fields: [Field("heading"), Hidden(Field("secret")), ReadOnly(Field("kept"))]));
        var page = Page();
        page["fields"]![1]!["settings"]!["blocks"]!.AsArray().Add("secretive");
        Management.SetTypes(MainSite, page);
        var gone = JsonNode.Parse("""{"type":"gone","id":"gone00000001","n":1.50,"t":"é \"q\"","nested":{"z":1,"a":[2,1]}}""")!.AsObject();
        var secretive = new JsonObject { ["type"] = "secretive", ["id"] = "secret000001", ["heading"] = "H", ["secret"] = "S", ["kept"] = "K", ["extra"] = "X" };
        var id = Page(gone, secretive);
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));
        Items(app)[1].QuerySelectorAll("label").Select(label => label.TextContent.Trim()).ShouldNotContain("Secret");
        app.FindComponents<ReadOnlyFieldView>().ShouldNotBeEmpty();
        Press(Items(app)[1], "Move up");
        app.WaitForAssertion(() => Titles(app)[0].ShouldStartWith("Secretive 1"));
        Items(app)[0].QuerySelector("input")!.Input("H2");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        var sections = Content.Writes[0].Body["sections"]!.AsArray();
        sections[1]!.ToJsonString().ShouldBe(gone.ToJsonString());
        sections[0]!.ToJsonString().ShouldBe("""{"type":"secretive","id":"secret000001","heading":"H2","secret":"S","kept":"K","extra":"X"}""");
    }

    [Fact]
    public void TheFieldsOfAnUnknownBlockAndOfANestedComponentHaveNoPartsOfTheField()
    {
        var page = Page();
        page["localized"] = true;
        page["fields"]![1]!["localizable"] = true;
        Management.SetTypes(MainSite, page);
        var section = new JsonObject
        {
            ["type"] = "section",
            ["id"] = "section00001",
            ["cards"] = new JsonArray(new JsonObject { ["type"] = "card", ["id"] = "card00000001", ["link"] = new JsonObject { ["label"] = "x" } }),
        };
        var id = Page(new JsonObject { ["type"] = "gone", ["id"] = "gone00000001" }, section);
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));
        app.Find("main").QuerySelectorAll(".fl-visually-hidden").Count(hidden => hidden.TextContent == Text("Content.Field.PerLocale")).ShouldBe(1);
    }

    [Fact]
    public void ARestoreRightAfterAMoveShowsTheRestoredBlocks()
    {
        var id = Content.Add("page", new JsonObject { ["title"] = "Home", ["sections"] = new JsonArray(Hero("aaaaaaaaaaaa", "A"), Hero("bbbbbbbbbbbb", "B")) }, version: 2);
        Content.AddVersion(id, 1, new JsonObject { ["title"] = "Home", ["sections"] = new JsonArray(Hero("aaaaaaaaaaaa", "A"), Hero("bbbbbbbbbbbb", "B")) });
        Content.AddVersion(id, 2, new JsonObject { ["title"] = "Home", ["sections"] = new JsonArray(Hero("aaaaaaaaaaaa", "A"), Hero("bbbbbbbbbbbb", "B")) });
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(2));
        Press(Items(app)[1], "Move up");
        app.WaitForAssertion(() => Headings(app).ShouldBe(["B", "A"]));

        app.WaitForAssertion(() => MenuItem(app, "Version history"));
        MenuItem(app, "Version history").Click();
        var panel = app.FindComponents<FlDrawer>().Single(drawer => drawer.Instance.Title == "Version history");
        panel.WaitForAssertion(() => panel.FindAll("tbody tr").Count.ShouldBe(2));
        panel.FindAll("tbody tr")[1].QuerySelector("button")!.Click();
        app.WaitForAssertion(() => Dialog(app, "Restore Version 1?").Instance.Open.ShouldBeTrue());
        Answer(app, "Restore Version 1?", "Restore Version 1");

        app.WaitForAssertion(() => Headings(app).ShouldBe(["A", "B"]));
        Items(app)[1].QuerySelector("input")!.Input("B2");
        Save(app);
        app.WaitForAssertion(() => Content.Writes.Count.ShouldBe(2));
        Ids(Content.Writes[1].Body["sections"]).ShouldBe(["aaaaaaaaaaaa", "bbbbbbbbbbbb"]);
        Content.Writes[1].Body["sections"]![1]!["heading"]!.GetValue<string>().ShouldBe("B2");
    }

    [Fact]
    public void ACopyFromAnotherLocaleOverAnAddedBlockShowsTheCopiedBlocks()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var page = Page();
        page["localized"] = true;
        foreach (var field in page["fields"]!.AsArray())
        {
            field!["localizable"] = true;
        }

        Management.SetTypes(MainSite, page);
        var id = Page(Hero("aaaaaaaaaaaa", "Hello"), Quote("bbbbbbbbbbbb", "Q"));
        var app = Load($"content/page/{id:D}?locale=fr");
        app.WaitForAssertion(() => AddMenu(app).ShouldNotBeEmpty());
        AddMenuItem(app, "Hero").Click();
        app.WaitForAssertion(() => Titles(app).ShouldBe(["Hero 1"]));
        var copy = Text("Content.Form.CopyFrom", "English");
        app.Find(".fl-app-shell__page > .fl-alert--info").QuerySelectorAll("button").Single(button => button.TextContent.Trim() == copy).Click();
        var question = Text("Content.Form.Copy.Title");
        app.WaitForAssertion(() => Dialog(app, question).Instance.Open.ShouldBeTrue());
        Answer(app, question, Text("Content.Form.Copy.Confirm", "English"));

        app.WaitForAssertion(() => Titles(app).ShouldBe(["Hero 1: Hello", "Quote 2: Q"]));
        Items(app)[0].QuerySelector("input")!.Input("Bonjour");
        Save(app);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Ids(Content.Writes[0].Body["sections"]).ShouldBe(["aaaaaaaaaaaa", "bbbbbbbbbbbb"]);
    }

    // An error at a single component itself is the field's own, under its fields; its form does not show it again.
    [Fact]
    public void AnErrorOfASingleComponentItselfIsShownOnce()
    {
        var id = Page(Hero("aaaaaaaaaaaa", "A"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => app.Find(".fl-disclosure--bordered input"));
        Content.NextWrite = _ => FakeContent.Invalid(("seo", "Fill in the search texts."), ("seo.metaTitle", "Too short."));
        Input(app, "title").Input("Changed");

        Save(app);

        app.WaitForAssertion(() => app.Find(".fl-disclosure--bordered").TextContent.ShouldContain("Fill in the search texts."));
        var seo = app.Find(".fl-disclosure--bordered");
        seo.QuerySelectorAll(".fl-field__error").Count(error => error.TextContent.Contains("Fill in the search texts.", StringComparison.Ordinal)).ShouldBe(1);
        seo.QuerySelectorAll(".fl-field__error").Count(error => error.TextContent.Contains("Too short.", StringComparison.Ordinal)).ShouldBe(1);
    }

    // The error opens a closed block whose plugin editor loads only then; the link of the summary takes focus to that editor
    // once it has loaded.
    [Fact]
    public async Task FocusReachesAPluginEditorThatLoadsAsTheBlockWithTheErrorOpens()
    {
        var gate = new TaskCompletionSource<Type>(TaskCreationOptions.RunContinuationsAsynchronously);
        UseProfiles();
        var id = Page(Profile("aaaaaaaaaaaa"));
        var app = LoadWith($"content/page/{id:D}", editors => editors.AddLazy("rating", () => true, _ => gate.Task));
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(1));
        var item = app.FindComponents<FlDisclosure>().First(found => !found.Instance.Bordered);
        await item.InvokeAsync(() => item.Instance.OpenChanged.InvokeAsync(false));
        app.WaitForAssertion(() => Items(app)[0].QuerySelector(".admin-fields").ShouldBeNull());
        Content.NextWrite = _ => FakeContent.Invalid(("sections[0].score", "Out of range."));
        Input(app, "title").Input("Changed");

        Save(app);
        app.WaitForAssertion(() => Items(app)[0].QuerySelector(".admin-fields").ShouldNotBeNull());
        app.FindComponents<RatingStub>().ShouldBeEmpty();
        app.Find(".fl-app-shell__page .fl-alert--danger li a").Click();
        gate.SetResult(typeof(RatingStub));

        app.WaitForAssertion(() => Focused().ShouldBe(app.FindComponent<RatingStub>().Instance.Element.Id));
    }

    // Focus goes to the menu of the item that took the removed one's place, or to "Add a block" when none is left.
    [Fact]
    public void ARemovalMovesTheFocusToTheItemThatTookItsPlace()
    {
        var id = Page(Hero("aaaaaaaaaaaa", "A"), Quote("bbbbbbbbbbbb", "B"), Hero("cccccccccccc", "C"));
        var app = Load($"content/page/{id:D}");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(3));

        Press(Items(app)[0], "Remove");
        app.WaitForAssertion(() => Headings(app).ShouldBe([null, "C"]));
        app.WaitForAssertion(() => Focused().ShouldBe(MenuButtonOf(app, "bbbbbbbbbbbb")));

        Press(Items(app)[1], "Remove");
        app.WaitForAssertion(() => Titles(app).Count.ShouldBe(1));
        app.WaitForAssertion(() => Focused().ShouldBe(MenuButtonOf(app, "bbbbbbbbbbbb")));

        Press(Items(app)[0], "Remove");
        app.WaitForAssertion(() => Focused().ShouldBe(ElementOf((FlButton)Private(SectionsEditor(app), "addButton"))));
    }

    [Fact]
    public void ARelationAndAPluginFieldInABlockUseTheirEditors()
    {
        UseProfiles();
        var ada = Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        var profile = Profile("aaaaaaaaaaaa");
        profile["author"] = new JsonObject { ["id"] = ada.ToString("D"), ["type"] = "author" };
        profile["score"] = 2;
        var id = Page(profile);
        var app = LoadWith($"content/page/{id:D}", editors => editors.AddLazy("rating", () => true, _ => Task.FromResult(typeof(RatingStub))));

        app.WaitForAssertion(() => Items(app)[0].QuerySelector("button.fl-link span[lang]")!.TextContent.ShouldBe("Ada Lovelace"));
        Items(app)[0].QuerySelector("input.rating-stub")!.Change("5");
        Items(app)[0].QuerySelectorAll("button").Single(button => button.GetAttribute("aria-label") == Text("Content.Relation.Remove", "Ada Lovelace")).Click();
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        var saved = Content.Writes[0].Body["sections"]![0]!;
        saved["score"]!.GetValue<int>().ShouldBe(5);
        saved["author"].ShouldBeNull();
    }

    // An editor that holds its change back, as rich text does, gives it up before the save.
    [Fact]
    public void ASaveTakesTheChangesEditorsInBlocksHoldBack()
    {
        UseProfiles();
        var profile = Profile("aaaaaaaaaaaa");
        profile["note"] = "Before";
        var id = Page(profile);
        var app = LoadWith($"content/page/{id:D}", editors => editors.Add<LaggingStub>("lagging"));
        app.WaitForAssertion(() => app.Find("input.lagging-stub"));

        app.Find("input.lagging-stub").Input("After");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Content.Writes[0].Body["sections"]![0]!["note"]!.GetValue<string>().ShouldBe("After");
    }

    // A profile block holds a relation, a field of a plugin's type and one whose editor holds its change back.
    private void UseProfiles()
    {
        var relation = Field("author", "relation");
        relation["relation"] = new JsonObject { ["target"] = "author" };
        Management.SetTypes(
            MainSite,
            Type("page", fields: [Field("title"), Blocks("sections", "hero", "profile")]),
            Type("author", fields: Field("name", required: true)));
        Management.Schemas[MainSite]["blocks"]!.AsArray().Add(Type("profile", "block", fields: [Field("name"), relation, Field("score", "rating"), Field("note", "lagging")]));
    }

    private static JsonObject Profile(string id) => new() { ["type"] = "profile", ["id"] = id, ["name"] = "Ada" };

    private IRenderedComponent<AdminApp> LoadWith(string route, Action<FieldEditorRegistry> editors)
    {
        Start();
        editors(Services.GetRequiredService<FieldEditorRegistry>());
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => app.Find("main h1"));
        return app;
    }

    private static NestedFieldEditor SectionsEditor(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<NestedFieldEditor>().Single(found => found.Instance.Field.Name == "sections").Instance;

    private static string? MenuButtonOf(IRenderedComponent<AdminApp> app, string key) =>
        ElementOf(((Dictionary<string, FlButton>)Private(SectionsEditor(app), "actionButtons"))[key]);

    // The element of a button of the library, which bUnit's markup does not name once it has rendered again.
    private static string? ElementOf(FlButton button) => button.GetType()
        .GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
        .Where(field => field.FieldType == typeof(ElementReference))
        .Select(field => ((ElementReference)field.GetValue(button)!).Id)
        .FirstOrDefault();

    private static object Private(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    // An editor that raises its change only when the form flushes it.
    private sealed class LaggingStub : FieldEditorBase
    {
        private string? held;

        public override async ValueTask FlushAsync()
        {
            if (held is { } text)
            {
                held = null;
                await ChangeAsync(JsonValue.Create(text));
            }
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "input");
            builder.AddAttribute(1, "class", "lagging-stub");
            builder.AddAttribute(2, "oninput", EventCallback.Factory.Create<ChangeEventArgs>(this, e => held = (string?)e.Value));
            builder.CloseElement();
        }
    }

    // A plugin's field type, whose editor loads with its admin half.
    private sealed class RatingStub : FieldEditorBase
    {
        public ElementReference Element { get; private set; }

        public override ValueTask FocusAsync() => Element.FocusAsync();

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "input");
            builder.AddAttribute(1, "class", "rating-stub");
            builder.AddAttribute(2, "value", Value?.ToJsonString());
            builder.AddAttribute(3, "onchange", EventCallback.Factory.Create<ChangeEventArgs>(this, e => ChangeAsync(JsonValue.Create(int.Parse((string)e.Value!, System.Globalization.CultureInfo.InvariantCulture)))));
            builder.AddElementReferenceCapture(4, element => Element = element);
            builder.CloseElement();
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{12}$")]
    private static partial Regex IdPattern();

    private Guid Page(params JsonObject[] sections) =>
        Content.Add("page", new JsonObject { ["title"] = "Home", ["sections"] = new JsonArray([.. sections]) });

    private static JsonObject Hero(string id, string heading) => new() { ["type"] = "hero", ["id"] = id, ["heading"] = heading };

    private static JsonObject Quote(string id, string text) => new() { ["type"] = "quote", ["id"] = id, ["text"] = text };

    private static JsonObject Page() => Type(
        "page",
        fields: [Field("title"), Blocks("sections", "hero", "quote", "section", "tower"), Component("seo", "seo"), Component("links", "link", multiple: true)]);

    private static JsonObject Blocks(string name, params string[] types) =>
        Field(name, "blocks", settings: new JsonObject { ["blocks"] = new JsonArray([.. types.Select(type => (JsonNode)type)]) });

    private static JsonObject Component(string name, string component, bool multiple = false)
    {
        var field = Field(name, "component", settings: new JsonObject { ["component"] = component });
        field["multiple"] = multiple;
        return field;
    }

    private static JsonObject Width(JsonObject field, int width)
    {
        field["display"] = new JsonObject { ["width"] = width };
        return field;
    }

    private static IElement? LabelOf(IElement frame) => frame.Children.FirstOrDefault(child => child.ClassList.Contains("fl-field__label"));

    private static IElement FrameOf(IElement root, string label) =>
        root.QuerySelectorAll(".fl-field[role='group']").First(frame => LabelOf(frame)?.TextContent.Trim().StartsWith(label, StringComparison.Ordinal) == true);

    private static IElement Sections(IRenderedComponent<AdminApp> app) => FrameOf(app.Find("main"), "Sections");

    private static IElement Links(IRenderedComponent<AdminApp> app) => FrameOf(app.Find("main"), "Links");

    // The items of a list, without those of the lists they hold.
    private static List<IElement> Items(IElement frame) =>
        frame.QuerySelector("ol.fl-sortable-list") is { } list ? [.. list.Children.Where(child => child.ClassList.Contains("fl-sortable-list__item"))] : [];

    private static List<IElement> Items(IRenderedComponent<AdminApp> app) => Items(Sections(app));

    private static List<string> Titles(IRenderedComponent<AdminApp> app) =>
        [.. Items(app).Select(item => item.QuerySelector(".fl-disclosure__label")!.TextContent.Trim())];

    private static List<string?> Headings(IRenderedComponent<AdminApp> app) =>
        [.. Items(app).Select(item => item.QuerySelector(".fl-disclosure__content input")?.GetAttribute("value"))];

    private static IElement Cluster(IElement frame) => frame.Children.Last(child => child.ClassList.Contains("fl-cluster"));

    private static IElement AddButton(IElement frame, string text) => Cluster(frame).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == text);

    private static List<string> AddMenu(IRenderedComponent<AdminApp> app) =>
        [.. Cluster(Sections(app)).QuerySelectorAll(".fl-menu .fl-menu__text").Select(text => text.TextContent.Trim())];

    private static IElement AddMenuItem(IRenderedComponent<AdminApp> app, string type) =>
        Cluster(Sections(app)).QuerySelectorAll(".fl-menu .fl-menu__item").Single(item => item.TextContent.Trim() == type);

    // The menu of an item, whose texts end in the item's name for assistive technology: "Move up" is "Move Hero 1 up".
    private static List<string> MenuItemsOf(IElement item) =>
        [.. item.QuerySelector(".fl-disclosure__actions")!.QuerySelectorAll(".fl-menu__text").Select(text => text.TextContent)];

    private static IElement MenuItemOf(IElement item, string action) =>
        item.QuerySelector(".fl-disclosure__actions")!.QuerySelectorAll(".fl-menu__item").Single(menuItem => Visible(menuItem.QuerySelector(".fl-menu__text")!) == action);

    private static void Press(IElement item, string action) => MenuItemOf(item, action).Click();

    // The text of an element less its hidden parts.
    private static string Visible(IElement element) =>
        string.Concat(element.ChildNodes.Where(node => node is not IElement child || !child.ClassList.Contains("fl-visually-hidden")).Select(node => node.TextContent));

    private static List<string> Ids(JsonNode? sections) => [.. sections!.AsArray().Select(block => block!["id"]!.GetValue<string>())];

    private static JsonObject Hidden(JsonObject field)
    {
        field["hidden"] = true;
        return field;
    }

    private static JsonObject ReadOnly(JsonObject field)
    {
        field["readOnly"] = true;
        return field;
    }
}
