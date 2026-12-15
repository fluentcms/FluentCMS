using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Plugins.Sample;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Content;

// The editors of the core field types, rendered as the form renders them: the value each writes for what the user enters,
// what it shows for a stored value, for none and for a malformed one, its own checks, the form's errors and read-only.
public sealed class FieldEditorTests : AdminTestContext
{
    public static readonly string[] CoreTypes = ["text", "longText", "integer", "decimal", "boolean", "date", "dateTime", "select", "slug", "json", "email", "url"];

    public static TheoryData<string> EditedTypes => [.. CoreTypes, "multipleSelect"];

    private FormatService Formats => Services.GetRequiredService<FormatService>();

    [Theory]
    [InlineData("title", "title")]
    [InlineData("seo.metaTitle", "seo")]
    [InlineData("sections[0].text", "sections")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void AnErrorPathIsInTheFieldOfItsFirstSegment(string? path, string? field) =>
        ContentFormLayout.FieldOf(path).ShouldBe(field);

    [Fact]
    public void TheLabelIsTheDisplayLabelOrTheNameMadeReadable()
    {
        FieldEditorBase.LabelOf(Plain("metaTitle")).ShouldBe("Meta title");
        FieldEditorBase.LabelOf(Plain("seoURL")).ShouldBe("Seo url");
        FieldEditorBase.LabelOf(Plain("title") with { Display = new FieldDisplayDescription { Label = "Headline" } }).ShouldBe("Headline");
    }

    [Fact]
    public void TheRegistryFindsTheEditorLastAddedForAFieldType()
    {
        var registry = new FieldEditorRegistry();
        registry.Add<MisinjectedEditor>("text");
        registry.Add<RatingEditor>("text");

        registry.Find("text")!.Editor.ShouldBe(typeof(RatingEditor));
        registry.Find("media").ShouldBeNull();
    }

    [Fact]
    public void EveryCoreFieldTypeHasItsEditor()
    {
        Begin();
        var editors = Services.GetRequiredService<FieldEditorRegistry>();

        foreach (var type in CoreTypes)
        {
            editors.Find(type).ShouldNotBeNull(type);
        }
    }

    [Theory]
    [MemberData(nameof(EditedTypes))]
    public void EveryEditorShowsTheFormsErrorsOnItsControl(string type)
    {
        Begin();
        var editor = RenderEditor(FieldOf(type), parameters: new() { [nameof(FieldEditorBase.Errors)] = new List<ApiProblemError> { new() { Path = "field", Message = "Too long" } } });

        // The boxes of a group are invalid, and the group around them carries the description.
        var invalid = editor.Find("[aria-invalid=true]");
        var described = (invalid.GetAttribute("aria-describedby") ?? invalid.Closest("[role=group]")!.GetAttribute("aria-describedby"))!.Split(' ').Select(id => editor.Find($"#{id}").TextContent);
        described.ShouldContain(text => text.Contains("Too long", StringComparison.Ordinal));
    }

    // The error is read before the help, on the control or, for a group, on the group.
    [Theory]
    [MemberData(nameof(EditedTypes))]
    public void EveryEditorNamesItsErrorBeforeItsHelp(string type)
    {
        Begin();
        var field = FieldOf(type) with { Display = new FieldDisplayDescription { Help = "The help of the field." } };
        var editor = RenderEditor(field, parameters: new() { [nameof(FieldEditorBase.Errors)] = new List<ApiProblemError> { new() { Path = "field", Message = "Too long" } } });

        var invalid = editor.Find("[aria-invalid=true]");
        var described = (invalid.GetAttribute("aria-describedby") ?? invalid.Closest("[role=group]")!.GetAttribute("aria-describedby"))!.Split(' ')
            .Select(id => editor.Find($"#{id}").TextContent).ToList();
        var (error, help) = (described.FindIndex(text => text.Contains("Too long", StringComparison.Ordinal)), described.FindIndex(text => text.Contains("The help of the field.", StringComparison.Ordinal)));
        error.ShouldBeGreaterThanOrEqualTo(0);
        help.ShouldBeGreaterThan(error);
    }

    // The boxes of a multiple select are each invalid; the group around them names the error once, and no box repeats it.
    [Fact]
    public void TheErrorOfAMultipleSelectIsOnEveryBoxAndNamedByTheGroup()
    {
        Begin();
        var editor = RenderEditor(Select(true, "a", "b"), parameters: new() { [nameof(FieldEditorBase.Errors)] = new List<ApiProblemError> { new() { Path = "field", Message = "Choose one" } } });

        var boxes = editor.FindAll("input[type=checkbox]");
        boxes.Count.ShouldBe(2);
        boxes.ShouldAllBe(box => box.GetAttribute("aria-invalid") == "true");
        var group = boxes[0].Closest("[role=group]")!;
        boxes.ShouldAllBe(box => box.Closest("[role=group]") == group);
        var error = editor.Find(".fl-field__error");
        group.GetAttribute("aria-describedby")!.Split(' ').ShouldContain(error.Id!);
        boxes.ShouldAllBe(box => box.GetAttribute("aria-describedby") == null || !box.GetAttribute("aria-describedby")!.Split(' ').Contains(error.Id!));
    }

    [Theory]
    [MemberData(nameof(EditedTypes))]
    public void EveryEditorIsReadOnlyWhenToldAndOffersNoAction(string type)
    {
        Begin();
        var editor = RenderEditor(FieldOf(type), StoredValue(type), readOnly: true);

        var controls = editor.FindAll("input, textarea, select");
        controls.ShouldNotBeEmpty();
        controls.ShouldAllBe(control => control.HasAttribute("readonly") || control.HasAttribute("disabled"));
        editor.FindAll("select, button").ShouldBeEmpty();
    }

    // A control the library names from its value expression would carry a local of the editor, such as "on" or "box.On".
    [Theory]
    [MemberData(nameof(EditedTypes))]
    public void EveryEditorNamesItsControlsAfterTheField(string type)
    {
        Begin();
        var field = FieldOf(type);
        var editor = RenderEditor(field, StoredValue(type));

        var names = editor.FindAll("input, textarea, select").Select(control => control.GetAttribute("name")).ToList();
        names.ShouldNotBeEmpty();
        names.ShouldAllBe(name => name == field.Name);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("longText")]
    [InlineData("integer")]
    [InlineData("date")]
    [InlineData("dateTime")]
    [InlineData("select")]
    [InlineData("slug")]
    [InlineData("json")]
    public void AnEmptyReadOnlyFieldSaysItHasNoValue(string type)
    {
        Begin();
        var editor = RenderEditor(FieldOf(type), readOnly: true);

        editor.Find("input, textarea").GetAttribute("value").ShouldBe(Text("Content.Form.NoValue"));
    }

    [Fact]
    public void TextIsInTheContentLocaleCountsAndSendsEmptyAsNoValue()
    {
        Begin();
        JsonNode? value = JsonValue.Create("x");
        var editor = RenderEditor(Field("title") with { Validation = new FieldValidationDescription { MaxLength = 120 } }, JsonValue.Create("Meetup"), changed: changed => value = changed, locale: "ar");

        var input = editor.Find("input");
        (input.GetAttribute("lang"), input.GetAttribute("dir"), input.HasAttribute("maxlength")).ShouldBe(("ar", "rtl", false));
        editor.Find(".fl-field__meta").TextContent.ShouldBe("6 / 120");
        input.GetAttribute("aria-describedby").ShouldBe(editor.Find(".fl-field__meta").Id);

        input.Input("سلام");
        value!.GetValue<string>().ShouldBe("سلام");
        editor.Find(".fl-field__meta").TextContent.ShouldBe("4 / 120");

        editor.Find("input").Input("");
        value.ShouldBeNull();
    }

    [Fact]
    public void TheFormSaysWhetherAValueIsRequired()
    {
        Begin();
        var editor = RenderEditor(Field("title"), parameters: new() { [nameof(FieldEditorBase.Required)] = true });

        editor.Find("input").HasAttribute("required").ShouldBeTrue();
        editor.Find(".fl-field__required").TextContent.ShouldBe("*");
    }

    [Fact]
    public void TheFormsPartsAreDrawnInTheFrameOfTheEditor()
    {
        Begin();
        RenderFragment mark = builder => builder.AddMarkupContent(0, "<span class=\"mark\">Mark</span>");
        RenderFragment actions = builder => builder.AddMarkupContent(0, "<div class=\"actions\">Actions</div>");
        var editor = RenderEditor(Field("title"), parts: new FieldParts { Class = "admin-span-6", Title = true, Mark = mark, Actions = actions });

        editor.Find(".fl-field").ClassList.ShouldContain("admin-span-6");
        editor.Find(".fl-input").ClassList.ShouldContain("fl-input--l");
        editor.Find("label > .fl-field__mark").ShouldNotBeNull();
        editor.Find("label > .fl-visually-hidden").TextContent.ShouldBe(" (a value per locale)");
        editor.Find(".fl-field > .fl-field__actions > .actions").ShouldNotBeNull();
    }

    // A field with a value per locale says so once, in the name of its control or of its group, in every editor.
    [Theory]
    [MemberData(nameof(EditedTypes))]
    public void EveryEditorPutsThePerLocaleMarkInTheNameOfItsField(string type)
    {
        Begin();
        RenderFragment mark = builder => builder.AddMarkupContent(0, "<span class=\"fl-visually-hidden\">(a value per locale)</span>");
        var editor = RenderEditor(FieldOf(type), parts: new FieldParts { Mark = mark });

        var said = editor.FindAll("*").Where(element => element.Children.Length == 0 && element.TextContent.Contains("a value per locale", StringComparison.Ordinal)).ToList();
        said.Count.ShouldBe(1, editor.Markup);
        var named = said[0].Closest("label, .fl-field__label")!;
        named.ShouldNotBeNull(editor.Markup);
        named.TextContent.ShouldStartWith(FieldEditorBase.LabelOf(FieldOf(type)));
        (named.Id is { Length: > 0 } labelId && editor.FindAll($"[aria-labelledby~='{labelId}']").Count == 1
            || named.GetAttribute("for") is { } control && editor.FindAll($"#{control}").Count == 1
            || named.QuerySelector("input") is not null).ShouldBeTrue(editor.Markup);
    }

    // As before the rebuild, a text over its maxLength is counted, not cut, so that a longer paste stays whole to be corrected.
    [Theory]
    [InlineData("text")]
    [InlineData("email")]
    [InlineData("url")]
    [InlineData("slug")]
    public void AOneLineTextOverItsLimitIsCountedAndNotCut(string type)
    {
        Begin();
        JsonNode? value = null;
        var editor = RenderEditor(FieldOf(type) with { Validation = new FieldValidationDescription { MaxLength = 5 } }, changed: changed => value = changed);

        editor.Find("input").HasAttribute("maxlength").ShouldBeFalse();
        editor.Find("input").Input("abcdefgh");

        value!.GetValue<string>().ShouldBe("abcdefgh");
        var meta = editor.Find(".fl-field__meta");
        (meta.FirstChild!.TextContent.Trim(), meta.ClassList.Contains("fl-field__meta--over")).ShouldBe(("8 / 5", true));
    }

    // "No value" is the interface's text: not in the face of code, and with no counter beside it.
    [Theory]
    [InlineData("text")]
    [InlineData("longText")]
    [InlineData("slug")]
    [InlineData("json")]
    public void AReadOnlyFieldWithoutAValueHasNoCounterAndNoCodeFace(string type)
    {
        Begin();
        var editor = RenderEditor(FieldOf(type) with { Validation = new FieldValidationDescription { MaxLength = 120 } }, readOnly: true);

        editor.FindAll(".fl-field__meta").ShouldBeEmpty();
        editor.FindAll(".fl-input--mono, .fl-textarea--mono").ShouldBeEmpty();
        Render<EditorHost>(host => host.Add(x => x.Editor, typeof(ReadOnlyFieldView)).Add(x => x.Field, Field("code"))).FindAll(".fl-input--mono").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("email", "name@", "ada@example.com")]
    [InlineData("url", "example.com", "https://example.com/a")]
    public void AnEmailOrUrlIsLeftToRightAndItsFormIsCheckedAsTheUserLeaves(string type, string wrong, string right)
    {
        Begin();
        var left = 0;
        JsonNode? value = null;
        var editor = RenderEditor(FieldOf(type), changed: changed => value = changed, locale: "ar", parameters: new() { [nameof(FieldEditorBase.OnBlur)] = EventCallback.Factory.Create(this, () => left++) });

        var input = editor.Find("input");
        (input.GetAttribute("type"), input.GetAttribute("dir"), input.GetAttribute("autocomplete")).ShouldBe((type, "ltr", "off"));
        input.HasAttribute("lang").ShouldBeFalse();

        input.Input(wrong);
        editor.FindAll("[aria-invalid=true]").ShouldBeEmpty();
        editor.Find("input").Blur();

        left.ShouldBe(1);
        editor.Find("input").GetAttribute("aria-invalid").ShouldBe("true");

        editor.Find("input").Input(right);

        editor.FindAll("[aria-invalid=true]").ShouldBeEmpty();
        value!.GetValue<string>().ShouldBe(right);
    }

    [Fact]
    public void ALongTextGrowsAndCountsWithoutCuttingWhatIsOverItsLimit()
    {
        Begin();
        var editor = RenderEditor(FieldOf("longText") with { Validation = new FieldValidationDescription { MaxLength = 5 } }, JsonValue.Create("abcdefg"), locale: "en");

        var area = editor.Find("textarea");
        area.ClassList.ShouldContain("fl-textarea--auto");
        (area.GetAttribute("lang"), area.HasAttribute("maxlength")).ShouldBe(("en", false));
        editor.Find(".fl-field__meta").ClassList.ShouldContain("fl-field__meta--over");
    }

    [Fact]
    public void AnIntegerStepsByOneWithinItsRangeAndIsSentAsAWholeNumber()
    {
        Begin();
        JsonNode? value = null;
        var editor = RenderEditor(FieldOf("integer") with { Validation = new FieldValidationDescription { Minimum = 1, Maximum = 120 } }, JsonValue.Create(60), changed: changed => value = changed);

        var input = editor.Find("input");
        (input.GetAttribute("value"), input.GetAttribute("min"), input.GetAttribute("max"), input.GetAttribute("step")).ShouldBe(("60", "1", "120", "1"));
        input.Change("42");

        value!.ToJsonString().ShouldBe("42");
    }

    // As before the rebuild, the form says so itself, rather than sending the fraction for the server to refuse.
    [Fact]
    public void AFractionInAnIntegerFieldIsRefusedByTheFormAndNotSent()
    {
        Begin();
        var raised = new List<JsonNode?>();
        var editor = RenderEditor(FieldOf("integer"), JsonValue.Create(60), changed: raised.Add);

        editor.Find("input").Change("1.5");

        raised.ShouldBeEmpty();
        editor.Find(".fl-field__error").TextContent.ShouldBe(Text("Content.Field.WholeNumber", "1234"));
        editor.Find("input").GetAttribute("aria-invalid").ShouldBe("true");

        editor.Find("input").Change("2");

        raised.ShouldHaveSingleItem()!.ToJsonString().ShouldBe("2");
        editor.FindAll(".fl-field__error").ShouldBeEmpty();
    }

    // Text that is not a number is no value to send: the form keeps the number it had.
    [Theory]
    [InlineData("integer")]
    [InlineData("decimal")]
    public void AnEntryThatIsNotANumberIsNotSent(string type)
    {
        Begin();
        var raised = new List<JsonNode?>();
        var editor = RenderEditor(FieldOf(type), JsonValue.Create(60), changed: raised.Add);

        editor.Find("input").Change("sixty");

        raised.ShouldBeEmpty();
    }

    [Fact]
    public void ADecimalShowsAndStepsByItsScaleAndIsSentAsAJsonNumber()
    {
        Begin();
        JsonNode? value = null;
        var price = FieldOf("decimal") with { Settings = new JsonObject { ["scale"] = 2 }, Validation = new FieldValidationDescription { Minimum = 0 } };
        var editor = RenderEditor(price, JsonValue.Create(0), changed: changed => value = changed);

        var input = editor.Find("input");
        (input.GetAttribute("value"), input.GetAttribute("step"), input.GetAttribute("min")).ShouldBe(("0.00", "0.01", "0"));
        input.Change("-12.75");

        value!.ToJsonString().ShouldBe("-12.75");
    }

    [Fact]
    public void ADecimalWithOnlyAPrecisionStepsByWholeNumbers()
    {
        Begin();
        var count = FieldOf("decimal") with { Settings = new JsonObject { ["precision"] = 4 } };
        var editor = RenderEditor(count, JsonValue.Create(12));

        var input = editor.Find("input");
        (input.GetAttribute("value"), input.GetAttribute("step")).ShouldBe(("12", "1"));
    }

    [Fact]
    public void AMalformedNumberOrDateIsShownAsNone()
    {
        Begin();

        RenderEditor(FieldOf("integer"), JsonValue.Create("sixty")).Find("input").GetAttribute("value").ShouldBeNullOrEmpty();
        RenderEditor(FieldOf("date"), JsonValue.Create("24/11/2026")).Find("input").GetAttribute("value").ShouldBeNullOrEmpty();
        RenderEditor(FieldOf("dateTime"), JsonValue.Create(5)).Find("input").GetAttribute("value").ShouldBeNullOrEmpty();
    }

    [Fact]
    public void ABooleanIsASwitchThatCarriesTheLabelAndTheHelp()
    {
        Begin();
        JsonNode? value = null;
        var field = FieldOf("boolean") with { Display = new FieldDisplayDescription { Label = "Online", Help = "The event has a stream." } };
        var editor = RenderEditor(field, changed: changed => value = changed);

        var toggle = editor.Find("input[role=switch]");
        toggle.HasAttribute("checked").ShouldBeFalse();
        editor.Find(".fl-switch__label").TextContent.ShouldBe("Online");
        editor.Find(".fl-switch__description").TextContent.ShouldBe("The event has a stream.");
        toggle.Change(true);

        value!.GetValue<bool>().ShouldBeTrue();
        toggle.GetAttribute("aria-describedby").ShouldBe(editor.Find(".fl-switch__description").Id);
    }

    [Fact]
    public void ASwitchNamesItsErrorBeforeItsHelp()
    {
        Begin();
        var field = FieldOf("boolean") with { Display = new FieldDisplayDescription { Label = "Online", Help = "The event has a stream." } };
        var editor = RenderEditor(field, parameters: new() { [nameof(FieldEditorBase.Errors)] = new List<ApiProblemError> { new() { Path = "field", Message = "Required" } } });

        var described = editor.Find("input[role=switch]").GetAttribute("aria-describedby")!.Split(' ');
        described.ShouldBe([editor.Find(".fl-field__error").Id!, editor.Find(".fl-switch__description").Id!]);
    }

    // As before the rebuild, a required switch has the required mark, and the form's mark of a value per locale follows it inside
    // its label.
    [Fact]
    public void ARequiredSwitchHasTheRequiredMarkAndTheFormsMark()
    {
        Begin();
        RenderFragment mark = builder => builder.AddMarkupContent(0, "<span class=\"mark\">Mark</span>");
        var editor = RenderEditor(FieldOf("boolean"), parts: new FieldParts { Mark = mark }, parameters: new() { [nameof(FieldEditorBase.Required)] = true });

        editor.Find(".fl-switch__label > .fl-switch__required").TextContent.ShouldBe("*");
        editor.Find(".fl-switch__label > .fl-switch__required + .fl-switch__mark + .fl-visually-hidden").TextContent.ShouldBe(" (a value per locale)");
        editor.Find("input[role=switch]").GetAttribute("aria-required").ShouldBe("true");
    }

    [Fact]
    public void ADateIsShownAndSentAsAnIsoDate()
    {
        Begin();
        JsonNode? value = null;
        var editor = RenderEditor(FieldOf("date"), JsonValue.Create("2026-11-15"), changed: changed => value = changed);

        editor.Find("input").GetAttribute("value").ShouldBe("2026-11-15");
        editor.Find("input").Change("2027-02-03");
        value!.GetValue<string>().ShouldBe("2027-02-03");

        editor.Find("input").Change("");
        value.ShouldBeNull();
    }

    [Fact]
    public void ADateTimeIsShownInTheUsersTimeZoneWhichItNamesAndSentInUtc()
    {
        Begin();
        Formats.Apply(null, null, "Asia/Tokyo");
        JsonNode? value = null;
        var editor = RenderEditor(FieldOf("dateTime"), JsonValue.Create("2026-11-15T20:00:00Z"), changed: changed => value = changed);

        var input = editor.Find("input");
        (input.GetAttribute("type"), input.GetAttribute("value")).ShouldBe(("datetime-local", "2026-11-16T05:00"));
        editor.Find(".fl-field__help").TextContent.ShouldBe(Text("Content.Field.TimeZone", "Asia/Tokyo"));

        input.Change("2026-11-16T06:30");

        value!.GetValue<string>().ShouldBe("2026-11-15T21:30:00Z");
    }

    // The user's time zone may change while the form is open, as when the account page saves another: the value is shown again
    // in the new zone, and nothing is sent.
    [Fact]
    public void ADateTimeIsShownAgainWhenTheUsersTimeZoneChanges()
    {
        Begin();
        Formats.Apply(null, null, "Asia/Tokyo");
        var raised = 0;
        var editor = RenderEditor(FieldOf("dateTime"), JsonValue.Create("2026-11-15T20:00:00Z"), changed: _ => raised++);
        editor.Find("input").GetAttribute("value").ShouldBe("2026-11-16T05:00");

        editor.InvokeAsync(() => Formats.Apply(null, null, "Europe/Berlin"));

        editor.WaitForAssertion(() => editor.Find("input").GetAttribute("value").ShouldBe("2026-11-15T21:00"));
        editor.Find(".fl-field__help").TextContent.ShouldBe(Text("Content.Field.TimeZone", "Europe/Berlin"));
        raised.ShouldBe(0);
    }

    [Fact]
    public void ADateTimeWithSecondsKeepsThemAndATimeTheClockSkipsIsRefused()
    {
        Begin();
        Formats.Apply(null, null, "Europe/Berlin");
        var raised = 0;
        var editor = RenderEditor(FieldOf("dateTime"), JsonValue.Create("2026-03-29T00:15:30Z"), changed: _ => raised++);

        (editor.Find("input").GetAttribute("value"), editor.Find("input").GetAttribute("step")).ShouldBe(("2026-03-29T01:15:30", "1"));

        editor.Find("input").Change("2026-03-29T02:30");

        raised.ShouldBe(0);
        editor.Find(".fl-field__error").TextContent.ShouldBe(Text("Content.Field.TimeSkipped"));
        editor.Find("input").GetAttribute("value").ShouldBe("2026-03-29T02:30");
    }

    [Fact]
    public void ASingleSelectIsASelectOfItsOptionsThatAnOptionalFieldCanClear()
    {
        Begin();
        JsonNode? value = JsonValue.Create("news");
        var editor = RenderEditor(Select(false, "news", "video"), value, changed: changed => value = changed);

        editor.FindAll("option").Select(option => (option.GetAttribute("value"), option.TextContent)).ShouldBe([("", Text("Content.Field.None")), ("news", "news"), ("video", "video")]);
        editor.Find("select").Change("video");
        value!.GetValue<string>().ShouldBe("video");

        editor.Find("select").Change("");
        value.ShouldBeNull();
    }

    [Fact]
    public void ARequiredSelectWithAValueCannotBeCleared()
    {
        Begin();
        var editor = RenderEditor(Select(false, "news", "video"), JsonValue.Create("news"), parameters: new() { [nameof(FieldEditorBase.Required)] = true });

        editor.FindAll("option").Select(option => option.GetAttribute("value")).ShouldBe(["news", "video"]);
    }

    [Fact]
    public void ASingleValueTheOptionsNoLongerListIsShownAsItsOptionAndReadOnlyAsText()
    {
        Begin();
        var editor = RenderEditor(Select(false, "a", "b"), JsonValue.Create("gone"));

        editor.FindAll("option").Select(option => option.TextContent).ShouldBe([Text("Content.Field.None"), "a", "b", Text("Content.Field.NotAnOption", "gone")]);
        editor.Find("select").GetAttribute("value").ShouldBe("gone");

        RenderEditor(Select(false, "a", "b"), JsonValue.Create("a"), readOnly: true).Find("input").GetAttribute("value").ShouldBe("a");
    }

    [Fact]
    public void AMultipleSelectIsAGroupOfCheckboxesThatSendsTheValuesInTheOrderOfTheOptions()
    {
        Begin();
        JsonNode? value = new JsonArray("c");
        var editor = RenderEditor(Select(true, "a", "b", "c"), value, changed: changed => value = changed);

        var group = editor.Find(".fl-field");
        (group.GetAttribute("role"), group.GetAttribute("aria-labelledby")).ShouldBe(("group", editor.Find("div.fl-field__label").Id));
        editor.FindAll(".fl-checkbox__label").Select(label => label.TextContent).ShouldBe(["a", "b", "c"]);
        (editor.FindAll("input[type=checkbox]")[0].Id + "__label").ShouldBe(editor.Find("div.fl-field__label").Id);
        editor.FindAll("input[type=checkbox]")[0].Change(true);

        value!.ToJsonString().ShouldBe("""["a","c"]""");
    }

    [Fact]
    public void AChosenValueTheOptionsNoLongerListIsShownAndCanBeTakenOff()
    {
        Begin();
        JsonNode? value = new JsonArray("a", "gone");
        var editor = RenderEditor(Select(true, "a", "b"), value, changed: changed => value = changed);

        editor.FindAll(".fl-checkbox__label").Select(label => label.TextContent).ShouldBe(["a", "b", Text("Content.Field.NotAnOption", "gone")]);
        var boxes = editor.FindAll("input[type=checkbox]");
        boxes[2].HasAttribute("checked").ShouldBeTrue();
        boxes[2].Change(false);

        value!.ToJsonString().ShouldBe("""["a"]""");
    }

    [Fact]
    public void LeavingTheCheckboxesOfAMultipleSelectIsOneBlur()
    {
        Begin();
        var left = 0;
        var editor = RenderEditor(Select(true, "a", "b"), parameters: new() { [nameof(FieldEditorBase.OnBlur)] = EventCallback.Factory.Create(this, () => left++) });

        editor.Find(".fl-cluster").FocusOut();

        editor.WaitForAssertion(() => left.ShouldBe(1));
    }

    [Fact]
    public void ANewSlugIsLockedAndFollowsItsSourceWithoutBeingTypedInto()
    {
        Begin();
        var document = new JsonObject { ["title"] = "" };
        JsonNode? value = null;
        var editor = RenderEditor(Slug(), document: document, changed: changed => value = changed);

        var lockButton = editor.Find("button.fl-input__action");
        (lockButton.GetAttribute("aria-pressed"), lockButton.GetAttribute("aria-label")).ShouldBe(("true", Text("Content.Field.SlugLock", "title")));
        editor.Find("input").HasAttribute("readonly").ShouldBeTrue();
        editor.Find(".fl-field__help").TextContent.ShouldBe(Text("Content.Field.SlugFollows", "title"));

        document["title"] = "Hello World";
        editor.Render(p => p.Add(x => x.Document, document));
        value!.GetValue<string>().ShouldBe("hello-world");

        document["title"] = "Crème brûlée, again!";
        editor.Render(p => p.Add(x => x.Value, value).Add(x => x.Document, document));
        value!.GetValue<string>().ShouldBe("creme-brulee-again");
    }

    // The texts of the lock name the source by its label, as the schema gives it, once the schema is read.
    [Fact]
    public void TheTextsOfTheLockNameTheSourceByItsLabel()
    {
        var title = Shell.FakeManagementServer.Field("title");
        title["display"] = new JsonObject { ["label"] = "Headline" };
        Management.SetTypes(Shell.FakeManagementServer.MainSite, Shell.FakeManagementServer.Type("article", fields: [title, Shell.FakeManagementServer.Field("slug", "slug", settings: new JsonObject { ["source"] = "title" })]));
        Begin();
        var editor = RenderEditor(Slug(), document: new JsonObject { ["title"] = "" });

        editor.WaitForAssertion(() => editor.Find(".fl-field__help").TextContent.ShouldBe(Text("Content.Field.SlugFollows", "headline")));
        editor.Find("button.fl-input__action").GetAttribute("aria-label").ShouldBe(Text("Content.Field.SlugLock", "headline"));
    }

    [Fact]
    public void AnUnlockedSlugIsTypedAndKeptAndLockingItFollowsTheSourceAgain()
    {
        Begin();
        var document = new JsonObject { ["title"] = "First" };
        JsonNode? value = null;
        var editor = RenderEditor(Slug(), document: document, changed: changed => value = changed);

        editor.Find("button.fl-input__action").Click();
        editor.Find("button.fl-input__action").GetAttribute("aria-pressed").ShouldBe("false");
        editor.Find(".fl-field__help").TextContent.ShouldBe(Text("Content.Field.SlugUnlocked", "title"));
        editor.Find("input").Input("my-own");
        document["title"] = "Second";
        editor.Render(p => p.Add(x => x.Value, value).Add(x => x.Document, document));
        value!.GetValue<string>().ShouldBe("my-own");

        editor.Find("button.fl-input__action").Click();

        value!.GetValue<string>().ShouldBe("second");
    }

    // A published URL does not move with a new title, whether or not the slug was made from the old one.
    [Theory]
    [InlineData("hello")]
    [InlineData("custom")]
    public void AnEntryWithASlugKeepsItUnlockedWhenItsSourceChanges(string slug)
    {
        Begin();
        var raised = false;
        var document = new JsonObject { ["title"] = "Hello" };
        var editor = RenderEditor(Slug(), JsonValue.Create(slug), document: document, changed: _ => raised = true);

        document["title"] = "Hello again";
        editor.Render(p => p.Add(x => x.Document, document));

        raised.ShouldBeFalse();
        editor.Find("button.fl-input__action").GetAttribute("aria-pressed").ShouldBe("false");
        editor.Find("input").HasAttribute("readonly").ShouldBeFalse();
    }

    [Fact]
    public void ANewEntryWhoseSourceHasADefaultIsNotChangedByItsFirstRender()
    {
        Begin();
        var raised = false;

        RenderEditor(Slug(), document: new JsonObject { ["title"] = "Default title" }, changed: _ => raised = true);

        raised.ShouldBeFalse();
    }

    [Fact]
    public void JsonThatDoesNotParseNamesItsLineAndIsNotSent()
    {
        Begin();
        var raised = 0;
        JsonNode? value = null;
        var editor = RenderEditor(FieldOf("json"), new JsonObject { ["a"] = 1 }, changed: changed => { value = changed; raised++; });

        var area = editor.Find("textarea");
        (area.GetAttribute("dir"), area.GetAttribute("spellcheck")).ShouldBe(("ltr", "false"));
        area.Input("{\n  \"a\": 1,\n  oops\n}");

        raised.ShouldBe(0);
        editor.Find("textarea").GetAttribute("aria-invalid").ShouldBe("true");
        editor.Find(".fl-field__error").TextContent.ShouldBe(Text("Content.Field.JsonInvalid", 3));

        editor.Find("textarea").Input("""{"a":[1,2]}""");

        raised.ShouldBe(1);
        value!.ToJsonString().ShouldBe("""{"a":[1,2]}""");
        editor.FindAll("[aria-invalid=true]").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"a":1,"a":2}""")]
    [InlineData("""{"x":"\udc00"}""")]
    public void JsonThatTheServerWouldRefuseIsNotSentAndDoesNotBreakTheEditor(string typed)
    {
        Begin();
        var raised = 0;
        var editor = RenderEditor(FieldOf("json"), new JsonObject { ["a"] = 1 }, changed: _ => raised++);

        editor.Find("textarea").Input(typed);
        editor.Render(p => p.Add(x => x.Value, new JsonObject { ["a"] = 1 }));

        raised.ShouldBe(0);
        editor.Find("textarea").GetAttribute("aria-invalid").ShouldBe("true");
        editor.Find(".fl-field__error").TextContent.ShouldBeOneOf(Text("Content.Field.JsonInvalid", 1), Text("Content.Field.JsonInvalidNoLine"));
    }

    [Fact]
    public void FormatWaitsForTheJsonToParse()
    {
        Begin();
        var editor = RenderEditor(FieldOf("json"), new JsonObject { ["a"] = 1 });
        Format(editor).HasAttribute("disabled").ShouldBeFalse();

        editor.Find("textarea").Input("{ \"a\": ");

        Format(editor).HasAttribute("disabled").ShouldBeTrue();
        editor.Find("textarea").Input("{ \"a\": 2 }");
        Format(editor).HasAttribute("disabled").ShouldBeFalse();

        static AngleSharp.Dom.IElement Format(IRenderedComponent<EditorHost> editor) =>
            editor.FindAll("button").Single(button => button.TextContent.StartsWith("Format", StringComparison.Ordinal));
    }

    [Fact]
    public void FormatIndentsTheJson()
    {
        Begin();
        var editor = RenderEditor(FieldOf("json"), changed: _ => { });

        editor.Find("textarea").Input("""{"a":[1,2]}""");
        editor.Find("button").Click();

        editor.Find("textarea").GetAttribute("value").ShouldBe("{\n  \"a\": [\n    1,\n    2\n  ]\n}");
    }

    [Fact]
    public void ATypeWithoutAnEditorSaysWhetherAValueIsRequired()
    {
        Begin();
        IRenderedComponent<EditorHost> View(JsonNode? value) => Render<EditorHost>(host => host
            .Add(x => x.Editor, typeof(JsonFieldView))
            .Add(x => x.Field, Field("rating", "rating"))
            .Add(x => x.Value, value)
            .Add(x => x.Parameters, new Dictionary<string, object?> { [nameof(FieldEditorBase.Required)] = true }));

        View(new JsonObject { ["a"] = 1 }).Find("textarea").GetAttribute("aria-required").ShouldBe("true");
        View(null).Find("input").GetAttribute("aria-required").ShouldBe("true");
    }

    [Fact]
    public void ATypeWithoutAnEditorShowsItsJsonReadOnlyWithItsNote()
    {
        Begin();
        var editor = Render<EditorHost>(p => p
            .Add(x => x.Editor, typeof(JsonFieldView))
            .Add(x => x.Field, Field("location", "geo"))
            .Add(x => x.Value, new JsonObject { ["lat"] = 38.7 }));

        var area = editor.Find("textarea");
        (area.HasAttribute("readonly"), area.GetAttribute("value")).ShouldBe((true, "{\n  \"lat\": 38.7\n}"));
        editor.Find(".fl-field__help").TextContent.ShouldBe(Text("Content.Form.NoEditor"));
    }

    [Fact]
    public void AFieldTheServerSetsShowsItsValueReadOnly()
    {
        Begin();
        var editor = Render<EditorHost>(p => p
            .Add(x => x.Editor, typeof(ReadOnlyFieldView))
            .Add(x => x.Field, Field("code"))
            .Add(x => x.Value, JsonValue.Create("EVT-2026-118")));

        var input = editor.Find("input");
        (input.HasAttribute("readonly"), input.GetAttribute("value")).ShouldBe((true, "EVT-2026-118"));
    }

    [Fact]
    public void LeavingAnEditorRaisesOnBlur()
    {
        Begin();
        var left = 0;
        foreach (var type in new[] { "text", "longText", "integer", "date", "dateTime", "select", "slug", "json" })
        {
            RenderEditor(FieldOf(type), parameters: new() { [nameof(FieldEditorBase.OnBlur)] = EventCallback.Factory.Create(this, () => left++) })
                .FindAll("input, textarea, select")[0].Blur();
        }

        left.ShouldBe(8);
    }

    [Theory]
    [InlineData("Hello, World!", null, "hello-world")]
    [InlineData("  Crème brûlée  ", null, "creme-brulee")]
    [InlineData("Straße & Œuvre", null, "strasse-oeuvre")]
    [InlineData("Привет мир", null, "привет-мир")]
    [InlineData("مـرحبا بالعالم", null, "مرحبا-بالعالم")]
    [InlineData("one two three", 7, "one-two")]
    [InlineData("!!!", null, "")]
    public void ASlugIsMadeAsTheServerMakesIt(string source, int? maxLength, string slug) =>
        Slugs.Slugify(source, maxLength).ShouldBe(slug);

    private void Begin()
    {
        UseNeutralResources();
        Start();
    }

    private static JsonNode? StoredValue(string type) => type switch
    {
        "integer" or "decimal" => JsonValue.Create(3),
        "boolean" => JsonValue.Create(true),
        "date" => JsonValue.Create("2026-11-24"),
        "dateTime" => JsonValue.Create("2026-11-26T17:00:00Z"),
        "select" => JsonValue.Create("news"),
        "multipleSelect" => new JsonArray("news"),
        "json" => new JsonObject { ["a"] = 1 },
        _ => JsonValue.Create("value"),
    };

    private static SchemaFieldDescription FieldOf(string type) => type switch
    {
        "select" => Select(false, "news", "video"),
        "multipleSelect" => Select(true, "news", "video"),
        "slug" => Slug(),
        _ => Field("field", type),
    };

    private static SchemaFieldDescription Plain(string name) => new() { Name = name, Type = "text", Validation = new FieldValidationDescription() };

    private static SchemaFieldDescription Field(string name, string type = "text") => new()
    {
        Name = name,
        Type = type,
        Display = new FieldDisplayDescription { Label = "Label of " + name },
        Validation = new FieldValidationDescription(),
    };

    private static SchemaFieldDescription Select(bool multiple, params string[] options) => Field("category", "select") with
    {
        Multiple = multiple,
        Settings = new JsonObject { ["options"] = new JsonArray([.. options.Select(option => (JsonNode)JsonValue.Create(option))]) },
    };

    private static SchemaFieldDescription Slug() => Field("slug", "slug") with { Settings = new JsonObject { ["source"] = "title" } };

    private IRenderedComponent<EditorHost> RenderEditor(
        SchemaFieldDescription field,
        JsonNode? value = null,
        Action<JsonNode?>? changed = null,
        bool readOnly = false,
        string? locale = null,
        JsonObject? document = null,
        FieldParts? parts = null,
        Dictionary<string, object?>? parameters = null) =>
        Render<EditorHost>(p => p
            .Add(x => x.Editor, Services.GetRequiredService<FieldEditorRegistry>().Find(field.Type)!.Editor)
            .Add(x => x.Field, field)
            .Add(x => x.Value, value)
            .Add(x => x.Changed, changed ?? (_ => { }))
            .Add(x => x.ReadOnly, readOnly)
            .Add(x => x.Locale, locale)
            .Add(x => x.Document, document)
            .Add(x => x.Parts, parts)
            .Add(x => x.Parameters, parameters ?? []));

    // Renders the registered editor of a field as the form does, so that a test sees what the form gets.
    internal sealed class EditorHost : ComponentBase
    {
        [Parameter]
        public Type Editor { get; set; } = null!;

        [Parameter]
        public SchemaFieldDescription Field { get; set; } = null!;

        [Parameter]
        public JsonNode? Value { get; set; }

        [Parameter]
        public Action<JsonNode?> Changed { get; set; } = _ => { };

        [Parameter]
        public bool ReadOnly { get; set; }

        [Parameter]
        public string? Locale { get; set; }

        [Parameter]
        public JsonObject? Document { get; set; }

        [Parameter]
        public FieldParts? Parts { get; set; }

        [Parameter]
        public Dictionary<string, object?> Parameters { get; set; } = [];

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<CascadingValue<FieldParts?>>(0);
            builder.AddComponentParameter(1, nameof(CascadingValue<FieldParts?>.Value), Parts);
            builder.AddComponentParameter(2, nameof(CascadingValue<FieldParts?>.ChildContent), (RenderFragment)(inner =>
            {
                inner.OpenComponent(0, Editor);
                inner.AddComponentParameter(1, nameof(FieldEditorBase.Field), Field);
                inner.AddComponentParameter(2, nameof(FieldEditorBase.Value), Value);
                inner.AddComponentParameter(3, nameof(FieldEditorBase.ValueChanged), EventCallback.Factory.Create<JsonNode?>(this, value =>
                {
                    Value = value;
                    Changed(value);
                }));
                inner.AddComponentParameter(4, nameof(FieldEditorBase.ReadOnly), ReadOnly);
                inner.AddComponentParameter(5, nameof(FieldEditorBase.ContentLocale), Locale);
                inner.AddComponentParameter(6, nameof(FieldEditorBase.TextDirection), Locale is null ? FieldEditorBase.LeftToRight : TextDirection.Of(Locale));
                inner.AddComponentParameter(7, nameof(FieldEditorBase.Document), Document is null ? null : new System.Collections.ObjectModel.ReadOnlyDictionary<string, JsonNode?>(Document));
                var sequence = 8;
                foreach (var (name, parameter) in Parameters)
                {
                    inner.AddComponentParameter(sequence++, name, parameter);
                }

                inner.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }
}
