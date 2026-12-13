using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The editor of a relation field: the value it writes for one entry and for several, the order, the limits and read-only.
public sealed class RelationFieldEditorTests : RelationTesting
{
    [Fact]
    public void OneEntryIsChosenInThePickerAndWrittenAsItsId()
    {
        Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        var grace = Content.Add("author", new JsonObject { ["name"] = "Grace Hopper" });
        StartShell();
        var editor = Editor(Relation("author", "author"));
        editor.Find(".fl-field__help").TextContent.ShouldBe(Text("Content.Relation.None"));

        Button(editor.Find(".fl-field"), Text("Content.Relation.ChooseEntry")).Click();
        App.WaitForAssertion(() => Rows().ShouldBe(["Ada Lovelace", "Grace Hopper"]));
        Picker.QuerySelectorAll("input[type='radio']").Length.ShouldBe(2);
        Choose("Grace Hopper");
        App.Settle();
        Button(Footer, Text("Content.Relation.Choose")).Click();

        editor.WaitForAssertion(() => Written!.GetValue<string>().ShouldBe(grace.ToString("D")));
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["Grace Hopper"]));
        editor.FindAll(".fl-sortable-list__handle").ShouldBeEmpty();
    }

    [Fact]
    public void SeveralEntriesAreWrittenAfterThoseChosenBeforeInTheOrderTheyWereChosen()
    {
        var first = Content.Add("tag", new JsonObject { ["name"] = "first" });
        var second = Content.Add("tag", new JsonObject { ["name"] = "second" });
        var third = Content.Add("tag", new JsonObject { ["name"] = "third" });
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true, ordered: true), Ids(third));
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["third"]));

        editor.Settle();
        Button(editor.Find(".fl-field"), Text("Content.Relation.ChooseEntries")).Click();
        App.WaitForAssertion(() => Rows().Count.ShouldBe(3));
        Picker.QuerySelectorAll("input[type='checkbox']:checked").Length.ShouldBe(1);
        Choose("second");
        Choose("first");
        App.WaitForAssertion(() => Footer.QuerySelector("[role='status']")!.TextContent.ShouldBe(Text("Content.Relation.Chosen", 3)));
        App.Settle();
        Button(Footer, Text("Content.Relation.Choose")).Click();

        editor.WaitForAssertion(() => Strings(Written).ShouldBe([third.ToString("D"), second.ToString("D"), first.ToString("D")]));
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["third", "second", "first"]));
    }

    [Fact]
    public void AnOrderedRelationIsMovedByTheArrowButtonsAndAnEntryIsRemoved()
    {
        var a = Content.Add("tag", new JsonObject { ["name"] = "a" });
        var b = Content.Add("tag", new JsonObject { ["name"] = "b" });
        var c = Content.Add("tag", new JsonObject { ["name"] = "c" });
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true, ordered: true), Ids(a, b, c));
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["a", "b", "c"]));
        editor.FindAll(".fl-sortable-list__handle").Count.ShouldBe(3);

        editor.Settle();
        editor.FindAll(".fl-sortable-list__item")[0].QuerySelectorAll(".fl-sortable-list__actions button")[1].Click();
        editor.WaitForAssertion(() => Strings(Written).ShouldBe([b.ToString("D"), a.ToString("D"), c.ToString("D")]));
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["b", "a", "c"]));

        editor.Settle();
        Button(editor.Find(".fl-field"), Text("Content.Relation.Remove", "a")).Click();
        editor.WaitForAssertion(() => Strings(Written).ShouldBe([b.ToString("D"), c.ToString("D")]));
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["b", "c"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARemovedEntryLeavesTheFocusOnTheNextEntryOrOnChoose(bool ordered)
    {
        var ids = Enumerable.Range(1, 5).Select(n => Content.Add("tag", new JsonObject { ["name"] = $"t{n}" })).ToArray();
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true, ordered: ordered), Ids(ids));
        editor.WaitForAssertion(() => Labels(editor).Count.ShouldBe(5));

        editor.Settle();
        Button(editor.Find(".fl-field"), Text("Content.Relation.Remove", "t1")).Click();
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["t2", "t3", "t4", "t5"]));
        editor.WaitForAssertion(() => FocusedReference.ShouldBe(ButtonReference(editor, Text("Content.Relation.Remove", "t2"))));

        editor.Settle();
        Button(editor.Find(".fl-field"), Text("Content.Relation.Remove", "t5")).Click();
        editor.WaitForAssertion(() => FocusedReference.ShouldBe(ButtonReference(editor, Text("Content.Relation.Remove", "t4"))));

        foreach (var label in new[] { "t2", "t3", "t4" })
        {
            editor.Settle();
            Button(editor.Find(".fl-field"), Text("Content.Relation.Remove", label)).Click();
        }

        editor.WaitForAssertion(() => FocusedReference.ShouldBe(ButtonReference(editor, Text("Content.Relation.ChooseEntries"))));
    }

    // The value may hold an entry twice, which the server keeps: removing its first copy takes that copy's row, and focus goes
    // to the row of the copy that took its place.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemovingTheFirstCopyOfAnEntryHeldTwiceTakesThatRow(bool ordered)
    {
        var a = Content.Add("tag", new JsonObject { ["name"] = "a" });
        var b = Content.Add("tag", new JsonObject { ["name"] = "b" });
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true, ordered: ordered), Ids(a, a, b));
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["a", "a", "b"]));
        var copies = RemoveButtons(editor, "a");

        editor.Settle();
        editor.FindAll("button").First(button => button.GetAttribute("aria-label") == Text("Content.Relation.Remove", "a")).Click();

        editor.WaitForAssertion(() => Strings(Written).ShouldBe([a.ToString("D"), b.ToString("D")]));
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["a", "b"]));
        RemoveButtons(editor, "a").ShouldBe([copies[1]]);
        editor.WaitForAssertion(() => FocusedReference.ShouldBe(OnRenderer(() => ReferenceOf(copies[1]))));
    }

    // The labels of a localized target are read in the content locale, and again in another.
    [Fact]
    public void TheLabelsAreReadInTheContentLocaleAndAgainInAnother()
    {
        var tag = Type("tag", fields: Field("name", required: true));
        tag["localized"] = true;
        Management.SetTypes(MainSite, Type("article", fields: Field("title")), tag);
        var a = Content.Add("tag", new JsonObject { ["name"] = "news" });
        Content.Add("tag", new JsonObject { ["name"] = "nouvelles" }, id: a, locale: "fr");
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true), Ids(a));
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["news"]));

        editor.Render(parameters => parameters.Add(field => field.ContentLocale, "fr"));

        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["nouvelles"]));
        editor.Find(".fl-sortable-list__content span[lang]").GetAttribute("lang").ShouldBe("fr");
    }

    [Fact]
    public async Task AFieldWithNothingToPressTakesFocusAsAGroup()
    {
        var a = Content.Add("tag", new JsonObject { ["name"] = "a" });
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true), Ids(a), readOnly: true);

        await editor.InvokeAsync(() => editor.Instance.FocusAsync().AsTask());

        var group = editor.Find(".fl-field");
        group.GetAttribute("tabindex").ShouldBe("-1");
        Document.VerifyInvoke("focusElement").Arguments.ShouldHaveSingleItem().ShouldBe(group.Id);
    }

    [Fact]
    public void ARelationThatIsNotOrderedHasNoMoveButtons()
    {
        var a = Content.Add("tag", new JsonObject { ["name"] = "a" });
        var b = Content.Add("tag", new JsonObject { ["name"] = "b" });
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true), Ids(a, b));

        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["a", "b"]));
        editor.Find("ol.fl-sortable-list");
        editor.FindAll("[data-fl-sortable-move], .fl-sortable-list__handle").ShouldBeEmpty();
        editor.FindAll(".fl-sortable-list__actions button[aria-label]").Count.ShouldBe(2);
    }

    // As the media field has them (admin/design/entry.html#cover-actions): one cluster, the actions after the field's buttons.
    [Fact]
    public void TheFieldsActionsStandInTheClusterOfItsButtons()
    {
        StartShell();
        RenderFragment actions = builder => builder.AddMarkupContent(0, "<button class=\"actions\" type=\"button\">Actions</button>");
        var editor = Render<RelationFieldEditor>(parameters => parameters
            .Add(field => field.Field, Relation("author", "author") with { Display = new FieldDisplayDescription { Help = "Who wrote it." } })
            .AddCascadingValue(new FieldParts { Actions = actions }));

        editor.WaitForAssertion(() => editor.Find(".fl-field > .fl-cluster > button.actions"));
        var cluster = editor.Find(".fl-field > .fl-cluster").Children;
        (cluster[0].TextContent.Trim(), cluster[^1].TextContent.Trim()).ShouldBe((Text("Content.Relation.ChooseEntry"), "Actions"));
        editor.FindAll(".actions").Count.ShouldBe(1);
        editor.Find(".fl-field > .fl-cluster + .fl-field__help").TextContent.ShouldBe("Who wrote it.");
    }

    [Fact]
    public void TheLimitsOfTheSchemaAreShownAsTheFieldsError()
    {
        var a = Content.Add("tag", new JsonObject { ["name"] = "a" });
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true), Ids(a, a, a), errors: [new ApiProblemError { Path = "tags", Message = "Keep at most 2 items. This has 3." }]);

        var group = editor.Find(".fl-field[role=group]");
        var error = editor.Find(".fl-field__error");
        error.TextContent.ShouldBe("Keep at most 2 items. This has 3.");
        group.GetAttribute("aria-describedby").ShouldBe(error.Id);
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["a", "a", "a"]));
    }

    [Fact]
    public void ReadOnlyShowsTheEntriesWithNothingToChangeThem()
    {
        var a = Content.Add("tag", new JsonObject { ["name"] = "a" });
        var b = Content.Add("tag", new JsonObject { ["name"] = "b" });
        StartShell();
        var editor = Editor(Relation("tags", "tag", multiple: true, ordered: true), Ids(a, b), readOnly: true);

        // Each entry still opens in the side panel, as admin/design/entry-limited.html has it.
        editor.WaitForAssertion(() => Labels(editor).ShouldBe(["a", "b"]));
        editor.FindAll("button").Select(button => button.TextContent.Trim()).ShouldBe(["a, open in a side panel", "b, open in a side panel"]);
    }

    [Fact]
    public void ATargetTheUserMayNotReadShowsTheIdsAndNoChoice()
    {
        var id = Guid.CreateVersion7();
        StartShell();
        var editor = Editor(Relation("owner", "secret"), JsonValue.Create(id.ToString("D")));

        Labels(editor).ShouldBe([id.ToString("D")]);
        editor.FindAll("button").Select(button => button.GetAttribute("aria-label")).ShouldBe([Text("Content.Relation.Remove", id.ToString("D"))]);
    }

    // The remove buttons of the rows of an entry, in order.
    private List<FlButton> RemoveButtons(IRenderedComponent<RelationFieldEditor> editor, string label) =>
        [.. editor.FindComponents<FlButton>().Where(button => button.Find("button").GetAttribute("aria-label") == Text("Content.Relation.Remove", label)).Select(button => button.Instance)];
}
