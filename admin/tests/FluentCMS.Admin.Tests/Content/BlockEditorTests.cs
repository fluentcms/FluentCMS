using System.Reflection;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The editors inside blocks, as the form uses them: a relation and a plugin's field type in a block, the focus a removal and an
// error move, an editor that holds its change back, and the error of a component itself. A page has blocks (a hero with an
// author and a rating; a section of cards whose note holds its change back) and a component.
public sealed class BlockEditorTests : ContentFormTestContext
{
    public BlockEditorTests()
    {
        var author = Field("author", "relation");
        author["relation"] = new JsonObject { ["target"] = "author" };
        Management.SetTypes(MainSite,
            Type("page", fields: [Field("title"), Blocks("sections", "hero", "section"), Component("seo", "seo")]),
            Type("author", fields: [Field("name")]));
        Management.Schemas[MainSite]["components"] = new JsonArray(Type("seo", "component", fields: [Field("metaTitle")]));
        Management.Schemas[MainSite]["blocks"] = new JsonArray(
            Type("hero", "block", fields: [Field("heading"), author, Field("score", "rating")]),
            Type("section", "block", fields: [Blocks("cards", "card")]),
            Type("card", "block", fields: [Field("note", "lagging")]));
    }

    // The error opens nothing new here, but its block's plugin editor loads only after the link is followed; focus goes to that
    // editor once it has loaded.
    [Fact]
    public void FocusReachesAPluginEditorThatLoadsAfterTheLinkToItsProblem()
    {
        var gate = new TaskCompletionSource<Type>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = Page(Hero("aaaaaaaaaaaa", "A"));
        var app = Open($"content/page/{id:D}", editors => editors.AddLazy("rating", () => true, _ => gate.Task));
        Content.NextWrite = _ => FakeContent.Invalid(("sections[0].score", "Out of range."));

        Save(app);
        app.WaitForAssertion(() => Problems(app).ShouldBe(["Sections: Out of range."]));
        Follow(app, "Sections");
        app.FindComponents<RatingStub>().ShouldBeEmpty();
        gate.SetResult(typeof(RatingStub));

        app.WaitForAssertion(() => Focused().ShouldBe(OnRenderer(() => app.FindComponent<RatingStub>().Instance.Element.Id)));
    }

    [Fact]
    public void ARemovedBlockGivesFocusToTheBlockThatTookItsPlace()
    {
        var id = Page(Hero("aaaaaaaaaaaa", "A"), Hero("bbbbbbbbbbbb", "B"), Hero("cccccccccccc", "C"));
        var app = Open($"content/page/{id:D}", editors => editors.AddLazy("rating", () => true, _ => Task.FromResult(typeof(RatingStub))));
        app.WaitForAssertion(() => Items(app).Count.ShouldBe(3));

        app.Settle();
        Press(Items(app)[0], "Remove");

        app.WaitForAssertion(() => Items(app).Count.ShouldBe(2));
        app.WaitForAssertion(() => Focused().ShouldBe(OnRenderer(() => ElementOf(ActionsButton(app, 0)))));
        app.Settle();
        Press(Items(app)[1], "Remove");
        app.WaitForAssertion(() => Focused().ShouldBe(OnRenderer(() => ElementOf(ActionsButton(app, 0)))));
    }

    [Fact]
    public void ARelationAndAPluginFieldInABlockUseTheirEditors()
    {
        var ada = Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        var hero = Hero("aaaaaaaaaaaa", "A");
        hero["author"] = new JsonObject { ["id"] = ada.ToString("D"), ["type"] = "author" };
        hero["score"] = 2;
        var id = Page(hero);
        var app = Open($"content/page/{id:D}", editors => editors.AddLazy("rating", () => true, _ => Task.FromResult(typeof(RatingStub))));

        app.WaitForAssertion(() => app.FindComponent<RelationFieldEditor>().Find(".fl-sortable-list__content").TextContent.ShouldContain("Ada Lovelace"));
        app.Find("input.rating-stub").Change("5");
        app.Settle();
        app.FindComponent<RelationFieldEditor>().FindAll("button").Single(button => button.GetAttribute("aria-label") == Text("Content.Relation.Remove", "Ada Lovelace")).Click();
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        var saved = Content.Writes[0].Body["sections"]![0]!;
        saved["score"]!.GetValue<int>().ShouldBe(5);
        saved["author"].ShouldBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHalfsEditorOfACoreTypeDrawsTheFieldInABlockWhereTheHalfMayBe(bool enabled)
    {
        var id = Page(Hero("aaaaaaaaaaaa", "A"));
        var app = Open($"content/page/{id:D}", editors => editors.AddLazy("text", () => enabled, _ => Task.FromResult(typeof(LaggingStub))));
        app.WaitForAssertion(() => Items(app).Count.ShouldBe(1));
        var sections = OnRenderer(() => app.FindComponents<NestedFieldEditor>().Single(editor => editor.Instance.Field.Name == "sections"));

        OnRenderer(() => sections.FindComponents<LaggingStub>().Count).ShouldBe(enabled ? 1 : 0);
        OnRenderer(() => sections.FindComponents<TextFieldEditor>().Count).ShouldBe(enabled ? 0 : 1);
    }

    // An editor that holds its change back, as rich text does, gives it up before the save at any depth.
    [Fact]
    public void ASaveTakesTheChangesEditorsInBlocksHoldBack()
    {
        var section = new JsonObject
        {
            ["type"] = "section",
            ["id"] = "section00001",
            ["cards"] = new JsonArray(new JsonObject { ["type"] = "card", ["id"] = "card00000001", ["note"] = "Before" }),
        };
        var id = Page(section);
        var app = Open($"content/page/{id:D}", editors => editors.Add<LaggingStub>("lagging"));
        app.WaitForAssertion(() => app.Find("input.lagging-stub"));

        app.Find("input.lagging-stub").Input("After");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Content.Writes[0].Body["sections"]![0]!["cards"]![0]!["note"]!.GetValue<string>().ShouldBe("After");
    }

    // The error of a single component itself is the field's, and not also one at the top of its form.
    [Fact]
    public void TheErrorOfASingleComponentItselfIsShownOnce()
    {
        var id = Page();
        var app = Open($"content/page/{id:D}", _ => { });
        Content.NextWrite = _ => FakeContent.Invalid(("seo", "Fill in the SEO."));

        Save(app);

        app.WaitForAssertion(() => Problems(app).ShouldBe(["Seo: Fill in the SEO."]));
        var seo = app.Find(".fl-disclosure--bordered");
        seo.QuerySelectorAll(".fl-field__error").Select(error => error.TextContent).ShouldBe(["Fill in the SEO."]);
    }

    private IRenderedComponent<AdminApp> Open(string route, Action<FieldEditorRegistry> editors)
    {
        Start();
        editors(Services.GetRequiredService<FieldEditorRegistry>());
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => app.Find("main h1"));
        app.Settle();
        return app;
    }

    private Guid Page(params JsonObject[] sections) =>
        Content.Add("page", new JsonObject { ["title"] = "Home", ["sections"] = new JsonArray([.. sections]) });

    private static JsonObject Hero(string id, string heading) => new() { ["type"] = "hero", ["id"] = id, ["heading"] = heading };

    private static JsonObject Blocks(string name, params string[] types) =>
        Field(name, "blocks", settings: new JsonObject { ["blocks"] = new JsonArray([.. types.Select(type => (JsonNode)type)]) });

    private static JsonObject Component(string name, string component) =>
        Field(name, "component", settings: new JsonObject { ["component"] = component });

    // The items of the page's blocks, without those of the blocks they hold.
    private static List<IElement> Items(IRenderedComponent<AdminApp> app) =>
        app.InvokeAsync(() => app.FindComponents<NestedFieldEditor>().Single(editor => editor.Instance.Field.Name == "sections")).GetAwaiter().GetResult()
            .Find("ol.fl-sortable-list") is { } list
            ? [.. list.Children.Where(child => child.ClassList.Contains("fl-sortable-list__item"))]
            : [];

    private static void Press(IElement item, string action) =>
        item.QuerySelector(".fl-disclosure__actions")!.QuerySelectorAll(".fl-menu__item")
            .Single(menuItem => menuItem.QuerySelector(".fl-menu__text")!.TextContent.StartsWith(action, StringComparison.Ordinal)).Click();

    // The button of the menu of the block at a place, by the name it gives that block.
    private static FlButton ActionsButton(IRenderedComponent<AdminApp> app, int position)
    {
        var label = Items(app)[position].QuerySelector(".fl-disclosure__actions button")!.GetAttribute("aria-label");
        return app.FindComponents<FlButton>().Single(button => button.FindAll("button") is [var element, ..] && element.GetAttribute("aria-label") == label).Instance;
    }

    // The element reference a component keeps, read from its field, since bUnit writes no reference into the markup.
    private static string? ElementOf(object component) => component.GetType()
        .GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
        .Where(field => field.FieldType == typeof(ElementReference))
        .Select(field => ((ElementReference)field.GetValue(component)!).Id)
        .FirstOrDefault();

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
}
