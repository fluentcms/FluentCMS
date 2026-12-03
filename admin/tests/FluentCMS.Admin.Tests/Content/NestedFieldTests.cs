using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Fields;
using FluentCMS.Components;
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
}
