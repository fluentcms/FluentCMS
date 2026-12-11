using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Pickers;
using FluentCMS.Admin.Plugins;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// The media field in a form: each asset read in the content locale, the picker, removing and ordering, read-only, the focus of
// the field, the form's parts and the details of an image (alternative text, focal point).
public sealed class MediaFieldEditorTests : MediaTestContext
{
    private readonly List<JsonNode?> changes = [];
    private readonly FakePicker picker = new();

    public MediaFieldEditorTests()
    {
        Services.AddFluentCmsComponents();
        Services.AddSingleton<IAdminPluginServices>(new Plugins(picker));
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    // The actions stand beside the button that chooses an asset, in its cluster (admin/design/entry.html#cover-actions).
    [Fact]
    public void TheFormsPartsAreDrawnInTheFieldWithTheActionsBesideTheChooseButton()
    {
        var field = RenderField(readOnly: false).Find(".fl-field");

        field.ClassList.ShouldBe(["fl-field", "admin-span-6"]);
        field.QuerySelector(":scope > .fl-field__label > .mark").ShouldNotBeNull();
        field.QuerySelector(":scope > .fl-cluster > button + .actions").ShouldNotBeNull();
        field.QuerySelectorAll(".actions").Length.ShouldBe(1);
        field.QuerySelectorAll(".fl-cluster .fl-cluster").ShouldBeEmpty();
        // The form's summary of problems links to the field's id.
        field.QuerySelector("#field-hero")!.TextContent.Trim().ShouldBe("Choose an asset");
    }

    // Without the button, the actions follow the help in a cluster, as in the core editors' frame.
    [Fact]
    public void WithoutTheChooseButtonTheActionsFollowTheHelp()
    {
        var field = RenderField(readOnly: true).Find(".fl-field");

        field.QuerySelector(":scope > .fl-field__help[id] + .fl-cluster > .actions").ShouldNotBeNull();
        field.QuerySelectorAll(".actions").Length.ShouldBe(1);
        (field.Id, field.GetAttribute("tabindex")).ShouldBe(("field-hero", "-1"));
    }

    [Fact]
    public void AnAssetShowsItsThumbnailNameAndFactsReadInTheContentLocale()
    {
        var hero = Library.AddAsset("hero.png", title: "Hero");

        var cut = Edit(Field(), JsonValue.Create(hero.ToString("D")), locale: "fr");

        cut.WaitForAssertion(() => Names(cut).ShouldBe(["Hero"]));
        cut.Find(".fl-avatar__text").GetAttribute("lang").ShouldBe("fr");
        cut.Find("img.admin-thumb").GetAttribute("src").ShouldBe($"https://cms.example.com/media/{hero:D}/thumbnail/hero.png");
        cut.Find(".fl-avatar__text small").TextContent.ShouldContain("640 × 480");
        Library.Requests.Single(request => request.Path == $"media/{hero:D}").Locale.ShouldBe("fr");
    }

    [Fact]
    public void AnAssetIsReadAgainInAnotherContentLocale()
    {
        var hero = Library.AddAsset("hero.png", title: "Hero");
        var cut = Edit(Field(), JsonValue.Create(hero.ToString("D")), locale: "en");
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["Hero"]));

        cut.Render(parameters => parameters.Add(editor => editor.ContentLocale, "fr"));

        cut.WaitForAssertion(() => Library.Requests.Where(request => request.Path == $"media/{hero:D}").Select(request => request.Locale).ShouldBe(["en", "fr"]));
    }

    [Fact]
    public void ChoosingAnAssetInThePickerWritesItsIdAndThePickerIsHeldToTheField()
    {
        var logo = Library.AddAsset("logo.png");
        var beach = Library.AddAsset("beach.jpg", mimeType: "image/jpeg");
        var field = Field(multiple: true) with { Settings = new JsonObject { ["accept"] = new JsonArray("image/*") } };
        var cut = Edit(field, Ids(logo), locale: "fr");
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["logo.png"]));
        picker.Answer = [Item(beach, "beach.jpg"), Item(logo, "logo.png")];

        Button(cut, "Choose assets").Click();

        cut.WaitForAssertion(() => Written().ShouldBe([logo, beach]));
        var request = picker.Requests.ShouldHaveSingleItem();
        (request.Multiple, request.Locale).ShouldBe((true, "fr"));
        request.Selected.ShouldBe([logo]);
        request.Accept.ShouldBe(["image/*"]);
    }

    [Fact]
    public void APickerThatCannotBeOpenedSaysSo()
    {
        picker.Fails = true;
        var cut = Edit(Field(), null);

        Button(cut, "Choose an asset").Click();

        cut.WaitForAssertion(() => cut.Find("[role=alert]").TextContent.ShouldBe("The media picker could not be opened. Try again."));
        changes.ShouldBeEmpty();
    }

    [Fact]
    public void SeveralAssetsAreOrderedByTheirButtonsAndRemoved()
    {
        var first = Library.AddAsset("a.png");
        var second = Library.AddAsset("b.png");
        var third = Library.AddAsset("c.png");
        var cut = Edit(Field(multiple: true), Ids(first, second, third));
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["a.png", "b.png", "c.png"]));

        cut.FindAll(".fl-sortable-list__item")[0].QuerySelectorAll(".fl-sortable-list__actions button")[1].Click();
        cut.WaitForAssertion(() => Written().ShouldBe([second, first, third]));

        cut.Render(parameters => parameters.Add(editor => editor.Value, Ids(second, first, third)));
        Button(cut, "Remove c.png").Click();
        cut.WaitForAssertion(() => Written().ShouldBe([second, first]));
        Announcer.Messages.ShouldContain("c.png removed.");
    }

    // At 320 CSS pixels a row of several assets would leave the name a few characters beside the buttons: the buttons go under it.
    [Fact]
    public void TheRowsOfSeveralAssetsWrapTheirButtonsUnderTheName()
    {
        var cut = Edit(Field(multiple: true), Ids(Library.AddAsset("a.png"), Library.AddAsset("b.png")));

        cut.WaitForAssertion(() => cut.Find(".fl-sortable-list").ClassList.ShouldContain("fl-sortable-list--wrap"));
    }

    // The value may hold an asset twice: removing its first copy takes that copy's row, and focus goes to the copy that took its
    // place.
    [Fact]
    public void RemovingTheFirstCopyOfAnAssetHeldTwiceTakesThatRow()
    {
        var a = Library.AddAsset("a.png");
        var b = Library.AddAsset("b.png");
        var cut = Edit(Field(multiple: true), Ids(a, a, b));
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["a.png", "a.png", "b.png"]));
        var copies = RemoveButtons(cut, "a.png");

        Button(cut, "Remove a.png").Click();

        cut.WaitForAssertion(() => Written().ShouldBe([a, b]));
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["a.png", "b.png"]));
        RemoveButtons(cut, "a.png").ShouldBe([copies[1]]);
        cut.WaitForAssertion(() => Focused().ShouldBe(ReferenceOf(copies[1])));
    }

    [Fact]
    public void ASingleAssetIsRemovedToNullAndFocusGoesToTheChooseButton()
    {
        var hero = Library.AddAsset("hero.png");
        var cut = Edit(Field(), JsonValue.Create(hero.ToString("D")));
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["hero.png"]));
        cut.FindAll(".fl-sortable-list__actions button").Select(button => button.GetAttribute("aria-label")).ShouldBe(["Remove hero.png"]);

        Button(cut, "Remove hero.png").Click();

        changes.ShouldHaveSingleItem().ShouldBeNull();
        cut.WaitForAssertion(() => Focused().ShouldBe(ReferenceOf(cut.FindComponents<FlButton>().Single().Instance)));
    }

    [Fact]
    public void AReadOnlyFieldShowsItsAssetsWithoutButtonsAndTheErrorsAndHelpOfTheField()
    {
        var hero = Library.AddAsset("hero.png");
        var field = Field() with { Display = new FieldDisplayDescription { Help = "The banner." } };
        var cut = Edit(field, JsonValue.Create(hero.ToString("D")), readOnly: true);
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["hero.png"]));
        cut.FindAll("button").ShouldBeEmpty();
        cut.Find(".fl-field__help").TextContent.ShouldBe("The banner.");

        // The details of an image are still shown, read-only, even to a user who may change the file.
        Admin.Grant(MediaPermissions.Update);
        OpenDetails(cut, "hero.png");
        cut.Find(".admin-media-details input[type=text]").HasAttribute("readonly").ShouldBeTrue();
        cut.FindAll(".admin-media-details input[type=range]").ShouldAllBe(slider => slider.HasAttribute("disabled"));

        cut.Render(parameters => parameters.Add(editor => editor.Errors, [new ApiProblemError { Path = "hero", Code = "FCMS1001", Message = "Is required." }]));

        cut.Find(".fl-field__error").TextContent.ShouldBe("Is required.");
        cut.Find(".fl-field").GetAttribute("aria-invalid").ShouldBe("true");
        cut.Find(".fl-field").GetAttribute("aria-describedby")!.Split(' ').Length.ShouldBe(2);
    }

    [Fact]
    public void ACallerWithoutMediaReadIsNotOfferedThePicker()
    {
        Admin.Permissions.Clear();
        var hero = Library.AddAsset("hero.png");

        var cut = Edit(Field(), JsonValue.Create(hero.ToString("D")));

        cut.WaitForAssertion(() => Names(cut).ShouldBe(["hero.png"]));
        cut.FindAll("button").Select(button => button.GetAttribute("aria-label")).ShouldBe(["Remove hero.png"]);
    }

    [Fact]
    public void GrantsLimitedToFoldersOfferThePicker()
    {
        Admin.GrantInFolders("media.read");

        var cut = Edit(Field(), null);

        cut.FindAll("button").Select(button => button.TextContent.Trim()).ShouldContain("Choose an asset");
    }

    [Fact]
    public void APickThatKeepsAnAssetThePickerCouldNotReadKeepsItInTheField()
    {
        var gone = Guid.NewGuid();
        var logo = Library.AddAsset("logo.png");
        var cut = Edit(Field(multiple: true), Ids(gone));
        cut.WaitForAssertion(() => Names(cut).ShouldBe([gone.ToString("D")]));
        picker.Answer = [Item(gone, "gone"), Item(logo, "logo.png")];

        Button(cut, "Choose assets").Click();

        cut.WaitForAssertion(() => Written().ShouldBe([gone, logo]));
    }

    [Fact]
    public async Task LeavingTheFormWhileThePickerIsOpenCancelsItWithoutAChange()
    {
        picker.Hold = new TaskCompletionSource<IReadOnlyList<MediaPickerItem>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cut = Edit(Field(), null);
        Button(cut, "Choose an asset").Click();
        cut.WaitForAssertion(() => picker.Requests.ShouldHaveSingleItem());

        await DisposeComponentsAsync();

        picker.Canceled.ShouldBeTrue();
        changes.ShouldBeEmpty();
    }

    [Fact]
    public void AnAssetThatCannotBeReadShowsItsIdAndOneWhoseReadFailedIsReadAgain()
    {
        var gone = Guid.NewGuid();
        var hero = Library.AddAsset("hero.png", title: "Hero");
        var failures = 1;
        Library.BeforeAnswer = request => request.Path == $"media/{hero:D}" && failures-- > 0 ? throw new HttpRequestException("offline") : Task.CompletedTask;
        var cut = Edit(Field(multiple: true), Ids(gone, hero));
        cut.WaitForAssertion(() => Names(cut).ShouldBe([gone.ToString("D"), hero.ToString("D")]));
        cut.FindAll("img").ShouldBeEmpty();
        cut.WaitForAssertion(() => cut.FindAll(".fl-avatar__text small").Select(line => line.TextContent).ShouldBe(["This file could not be read."]));

        cut.Render(parameters => parameters.Add(editor => editor.Value, Ids(gone, hero)));

        cut.WaitForAssertion(() => Names(cut).ShouldBe([gone.ToString("D"), "Hero"]));
    }

    // The details are on images only, and their alt text is saved on the file in the locale the entry is edited in.
    [Fact]
    public void TheDetailsOfAnImageSaveItsAltTextOnTheFileInTheEntrysLocale()
    {
        Admin.Grant(MediaPermissions.Update);
        var hero = Library.AddAsset("hero.png");
        var guide = Library.AddAsset("guide.pdf", mimeType: "application/pdf");
        var cut = Edit(Field(multiple: true), Ids(hero, guide), locale: "fr");
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["hero.png", "guide.pdf"]));

        cut.FindComponents<FlDisclosure>().ShouldHaveSingleItem();
        OpenDetails(cut, "hero.png");

        cut.Find(".fl-sortable-list__content .admin-media-details").TextContent.ShouldContain("(FR)");
        var alt = cut.Find(".admin-media-details input[type=text]");
        alt.HasAttribute("readonly").ShouldBeFalse();
        alt.Change("Des collines");
        alt.Closest(".fl-stack")!.TriggerEvent("onfocusout", new FocusEventArgs());
        cut.WaitForAssertion(() => Library.Text(hero, "fr", "alt").ShouldBe("Des collines"));
        Library.Requests.Single(request => request.Method == HttpMethod.Patch).Locale.ShouldBe("fr");
        changes.ShouldBeEmpty();
    }

    [Fact]
    public void WithoutMediaUpdateTheDetailsAreReadOnlyAndSaySo()
    {
        var hero = Library.AddAsset("hero.png");
        var cut = Edit(Field(), JsonValue.Create(hero.ToString("D")));
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["hero.png"]));

        OpenDetails(cut, "hero.png");

        cut.Find(".admin-media-details").TextContent.ShouldContain("You may read the details of this file, and not change them.");
        cut.Find(".admin-media-details input[type=text]").HasAttribute("readonly").ShouldBeTrue();
        cut.FindAll(".admin-media-details input[type=range]").ShouldAllBe(slider => slider.HasAttribute("disabled"));
    }

    // Focus that moves between the field's buttons, or into its picker, is no blur; leaving the field is one.
    [Fact]
    public async Task LeavingTheFieldIsOneBlurAndMovingIntoItsPickerIsNone()
    {
        var blurs = 0;
        var cut = Render<MediaFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, Field())
            .Add(editor => editor.OnBlur, () => blurs++));
        var group = cut.Find(".fl-field");
        group.HasAttribute("@onfocusin").ShouldBeFalse();

        // The browser raises focusout and then focusin in one task as focus moves between two buttons of the field, before the
        // field's wait for a focusin can end; the task of a focusout ends once the field has told whether focus left it.
        await group.TriggerEventAsync("onfocusin", new FocusEventArgs());
        await cut.InvokeAsync(async () =>
        {
            var moving = cut.Find(".fl-field").TriggerEventAsync("onfocusout", new FocusEventArgs());
            await cut.Find(".fl-field").TriggerEventAsync("onfocusin", new FocusEventArgs());
            await moving;
        });
        blurs.ShouldBe(0);

        await cut.Find(".fl-field").TriggerEventAsync("onfocusout", new FocusEventArgs());
        blurs.ShouldBe(1);

        picker.Hold = new TaskCompletionSource<IReadOnlyList<MediaPickerItem>?>();
        await cut.InvokeAsync(() => Button(cut, "Choose an asset").Click());
        picker.Requests.ShouldHaveSingleItem();
        await cut.Find(".fl-field").TriggerEventAsync("onfocusout", new FocusEventArgs());
        blurs.ShouldBe(1);
        picker.Hold.SetResult(null);
    }

    private IRenderedComponent<MediaFieldEditor> RenderField(bool readOnly)
    {
        RenderFragment mark = builder => builder.AddMarkupContent(0, "<span class=\"mark\">Mark</span>");
        RenderFragment actions = builder => builder.AddMarkupContent(0, "<button class=\"actions\">Actions</button>");
        return Render<MediaFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, Field() with { Display = new FieldDisplayDescription { Help = "The image above the story." } })
            .Add(editor => editor.ReadOnly, readOnly)
            .AddCascadingValue(new FieldParts { Id = "field-hero", Class = "admin-span-6", Mark = mark, Actions = actions }));
    }

    private IRenderedComponent<MediaFieldEditor> Edit(SchemaFieldDescription field, JsonNode? value, string locale = "en", bool readOnly = false) =>
        Render<MediaFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, field)
            .Add(editor => editor.Value, value)
            .Add(editor => editor.ReadOnly, readOnly)
            .Add(editor => editor.ContentLocale, locale)
            .Add(editor => editor.ValueChanged, EventCallback.Factory.Create<JsonNode?>(this, changed => changes.Add(changed))));

    private static SchemaFieldDescription Field(bool multiple = false) =>
        new() { Name = "hero", Type = "media", Multiple = multiple, Validation = new FieldValidationDescription() };

    private static JsonArray Ids(params Guid[] ids) => new([.. ids.Select(id => (JsonNode)JsonValue.Create(id.ToString("D")))]);

    private static MediaPickerItem Item(Guid id, string fileName) => new() { Id = id, FileName = fileName, MimeType = "image/png" };

    private static IReadOnlyList<string> Names(IRenderedComponent<MediaFieldEditor> cut) =>
        [.. cut.FindAll(".fl-avatar__text > span").Select(name => name.TextContent)];

    // The browser opens the disclosure of an image, and the library reports it.
    private static void OpenDetails(IRenderedComponent<MediaFieldEditor> cut, string name)
    {
        Settle(cut);
        var details = cut.FindComponents<FlDisclosure>().Single(found => found.Find(".fl-avatar__text > span").TextContent == name);
        details.InvokeAsync(() => details.Instance.OpenChanged.InvokeAsync(true)).GetAwaiter().GetResult();
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<MediaFieldEditor> cut, string text)
    {
        Settle(cut);
        return cut.FindAll("button").First(button => button.TextContent.Trim() == text || button.GetAttribute("aria-label") == text);
    }

    // A wait of bUnit lets the test go on before the renderer has finished its work, and an event raised meanwhile is queued;
    // the field is read and acted on once the renderer is idle.
    private static void Settle(IRenderedComponent<MediaFieldEditor> cut) => cut.InvokeAsync(() => { }).GetAwaiter().GetResult();

    private static List<FlButton> RemoveButtons(IRenderedComponent<MediaFieldEditor> cut, string name) =>
        [.. cut.FindComponents<FlButton>().Where(button => button.Find("button").GetAttribute("aria-label") == $"Remove {name}").Select(button => button.Instance)];

    private IReadOnlyList<Guid> Written() => changes.Count == 0 ? [] : [.. changes[^1]!.AsArray().Select(id => Guid.Parse(id!.GetValue<string>()))];

    private string? Focused() =>
        JSInterop.Invocations.LastOrDefault(call => call.Identifier == "Blazor._internal.domWrapper.focus") is { Arguments: [ElementReference reference, ..] } ? reference.Id : null;

    // The element reference a component keeps, read from its field, since bUnit writes no reference into the markup.
    private static string? ReferenceOf(object component) => component.GetType()
        .GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
        .Where(field => field.FieldType == typeof(ElementReference))
        .Select(field => ((ElementReference)field.GetValue(component)!).Id)
        .FirstOrDefault();

    private sealed class FakePicker : IMediaPicker
    {
        public List<MediaPickerRequest> Requests { get; } = [];

        public IReadOnlyList<MediaPickerItem>? Answer { get; set; }

        public bool Fails { get; set; }

        public TaskCompletionSource<IReadOnlyList<MediaPickerItem>?>? Hold { get; set; }

        public bool Canceled { get; private set; }

        public Task<IReadOnlyList<MediaPickerItem>?> PickAsync(MediaPickerRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            cancellationToken.Register(() =>
            {
                Canceled = true;
                Hold?.TrySetCanceled(cancellationToken);
            });
            return Fails ? throw new InvalidOperationException("No outlet.") : Hold?.Task ?? Task.FromResult(Answer);
        }
    }

    private sealed class Plugins(IMediaPicker picker) : IAdminPluginServices
    {
        public IServiceProvider ProviderOf(Type type) => throw new NotSupportedException();

        public ValueTask<TService?> FindAsync<TService>(CancellationToken cancellationToken = default)
            where TService : class => ValueTask.FromResult(picker as TService);
    }
}
