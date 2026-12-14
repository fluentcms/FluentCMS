using FluentCMS.Admin.Api;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Lists;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Fields;

// A half may provide the editor, the cell and the filters of a core field type; the core ones stay for a site where its
// plugin is disabled, and until the half loads (decided on #3610 for #3463).
public sealed class CoreFieldTypeOfAHalfTests
{
    private static CancellationToken Token => Xunit.TestContext.Current.CancellationToken;

    [Fact]
    public async Task AHalfsEditorOfACoreTypeIsUsedWhereTheHalfMayBeAndTheCoreEditorElsewhere()
    {
        var enabled = true;
        var editors = new FieldEditorRegistry();
        editors.Add<TextFieldEditor>("text");
        editors.AddLazy("text", () => enabled, _ => Task.FromResult(typeof(HalfEditor)));

        editors.Find("text")!.Editor.ShouldBe(typeof(TextFieldEditor));
        (await editors.FindAsync("text", Token))!.Editor.ShouldBe(typeof(HalfEditor));
        editors.Find("text")!.Editor.ShouldBe(typeof(HalfEditor));

        enabled = false;
        editors.Find("text")!.Editor.ShouldBe(typeof(TextFieldEditor));
        (await editors.FindAsync("text", Token))!.Editor.ShouldBe(typeof(TextFieldEditor));
    }

    [Fact]
    public async Task AHalfsEditorThatFailsToLoadLeavesTheCoreEditor()
    {
        var editors = new FieldEditorRegistry();
        editors.Add<TextFieldEditor>("text");
        editors.AddLazy("text", () => true, _ => Task.FromException<Type>(new InvalidOperationException("The half did not load.")));

        await Should.ThrowAsync<InvalidOperationException>(async () => await editors.FindAsync("text", Token));

        editors.Find("text")!.Editor.ShouldBe(typeof(TextFieldEditor));
    }

    // The admin's rich text editor loads lazily too, so a half's editor of richText replaces a lazy entry and not one of Add.
    [Fact]
    public async Task AHalfsEditorOfALazyCoreTypeLeavesTheCoreEditorWhereTheHalfMayNotBeOrFailsToLoad()
    {
        var enabled = false;
        var fails = false;
        var editors = new FieldEditorRegistry();
        editors.AddLazy("richText", () => true, _ => Task.FromResult(typeof(CoreLazyEditor)));
        editors.AddLazy("richText", () => enabled, _ => fails ? Task.FromException<Type>(new InvalidOperationException("The half did not load.")) : Task.FromResult(typeof(HalfEditor)));

        (await editors.FindAsync("richText", Token))!.Editor.ShouldBe(typeof(CoreLazyEditor));

        enabled = true;
        fails = true;
        await Should.ThrowAsync<InvalidOperationException>(async () => await editors.FindAsync("richText", Token));
        editors.Find("richText")!.Editor.ShouldBe(typeof(CoreLazyEditor));

        fails = false;
        (await editors.FindAsync("richText", Token))!.Editor.ShouldBe(typeof(HalfEditor));
    }

    [Fact]
    public async Task AHalfsTypeOfItsOwnHasNoEditorWhereTheHalfMayNotBe()
    {
        var editors = new FieldEditorRegistry();
        editors.AddLazy("rating", () => false, _ => Task.FromResult(typeof(HalfEditor)));

        (await editors.FindAsync("rating", Token)).ShouldBeNull();
        editors.Find("rating").ShouldBeNull();
    }

    [Fact]
    public async Task AHalfsCellOfACoreTypeIsUsedWhereTheHalfMayBeAndTheCoreCellElsewhere()
    {
        var enabled = true;
        var cells = new ListCellRegistry();
        cells.Add<NumberListCell>("integer");
        cells.AddLazy("integer", () => enabled, _ => Task.FromResult(typeof(HalfCell)));

        cells.CellFor("integer").ShouldBe(typeof(NumberListCell));
        (await cells.CellForAsync("integer", Token)).ShouldBe(typeof(HalfCell));

        enabled = false;
        cells.CellFor("integer").ShouldBe(typeof(NumberListCell));
    }

    [Fact]
    public async Task AHalfsCellComesBackWithoutALoadWhenTheHalfMayBeAgain()
    {
        var enabled = true;
        var loads = 0;
        var cells = new ListCellRegistry();
        cells.Add<NumberListCell>("integer");
        cells.AddLazy("integer", () => enabled, _ =>
        {
            loads++;
            return Task.FromResult(typeof(HalfCell));
        }, populate: true);
        (await cells.CellForAsync("integer", Token)).ShouldBe(typeof(HalfCell));

        enabled = false;
        (await cells.CellForAsync("integer", Token)).ShouldBe(typeof(NumberListCell));
        cells.Populates("integer").ShouldBeFalse();

        enabled = true;
        cells.CellFor("integer").ShouldBe(typeof(HalfCell));
        cells.Populates("integer").ShouldBeTrue();
        loads.ShouldBe(1);
    }

    [Fact]
    public async Task AHalfsCellThatFailsToLoadLeavesTheCoreCellAndLoadsOnTheNextAsk()
    {
        var fails = true;
        var cells = new ListCellRegistry();
        cells.Add<NumberListCell>("integer");
        cells.AddLazy("integer", () => true, _ => fails ? Task.FromException<Type>(new InvalidOperationException("The half did not load.")) : Task.FromResult(typeof(HalfCell)));

        await Should.ThrowAsync<InvalidOperationException>(async () => await cells.CellForAsync("integer", Token));
        cells.CellFor("integer").ShouldBe(typeof(NumberListCell));

        fails = false;
        (await cells.CellForAsync("integer", Token)).ShouldBe(typeof(HalfCell));
    }

    [Fact]
    public async Task AHalfsCellOfATypeOfItsOwnThatFailsToLoadIsTheTextCell()
    {
        var cells = new ListCellRegistry();
        cells.AddLazy("rating", () => true, _ => Task.FromException<Type>(new InvalidOperationException("The half did not load.")));

        await Should.ThrowAsync<InvalidOperationException>(async () => await cells.CellForAsync("rating", Token));
        cells.CellFor("rating").ShouldBe(typeof(TextListCell));
    }

    [Fact]
    public void ACoreTypeKeepsItsFiltersWhereTheHalfThatNamesItsOwnMayNotBe()
    {
        var enabled = false;
        var filters = new ListFilterRegistry();
        filters.AddLazy("text", () => enabled, _ => Task.CompletedTask);
        filters.Add("text", FilterOperand.Text, FilterOperator.Equal);
        var field = new SchemaFieldDescription { Name = "title", Type = "text", Validation = new FieldValidationDescription() };

        filters.Find(field)!.Operators.ShouldContain(FilterOperator.StartsWith);

        enabled = true;
        filters.Find(field)!.Operators.ShouldBe([FilterOperator.Equal]);
    }

    private sealed class HalfEditor : FieldEditorBase;

    private sealed class CoreLazyEditor : FieldEditorBase;

    private sealed class HalfCell : ListCellBase;
}
