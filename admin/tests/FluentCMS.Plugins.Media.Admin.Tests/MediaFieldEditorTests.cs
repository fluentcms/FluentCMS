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

// The media field in a form, with the media picker of the half as a stand-in. The details of an asset, its alternative text
// and focal point, come back with the media half (slice S4).
public sealed class MediaFieldEditorTests : MediaTestContext
{
    private readonly List<JsonNode?> changes = [];
    private readonly FakePicker picker = new();

    public MediaFieldEditorTests()
    {
        Services.AddFluentCmsComponents();
        Services.AddSingleton<IAdminPluginServices>(new PickerServices(picker));
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    // The actions stand beside the button that chooses an asset (admin/design/entry.html#cover-actions).
    [Fact]
    public void TheFormsPartsAreDrawnInTheFieldWithTheActionsBesideTheChooseButton()
    {
        var field = RenderField(readOnly: false).Find(".fl-field");

        field.ClassList.ShouldBe(["fl-field", "admin-span-6"]);
        field.QuerySelector(":scope > .fl-field__label > .mark").ShouldNotBeNull();
        field.QuerySelector(":scope > .fl-cluster > button + .actions").ShouldNotBeNull();
        field.QuerySelectorAll(".actions").Length.ShouldBe(1);
    }

    // Without the button, the actions follow the help, as in the core editors' frame.
    [Fact]
    public void WithoutTheChooseButtonTheActionsFollowTheHelp()
    {
        var field = RenderField(readOnly: true).Find(".fl-field");

        field.QuerySelector(":scope > .fl-field__help[id] + .actions").ShouldNotBeNull();
        field.QuerySelectorAll(".actions").Length.ShouldBe(1);
    }

    [Fact]
    public void AnAssetShowsItsThumbnailNameAndFactsReadInTheContentLocale()
    {
        var hero = Library.AddAsset("hero.png", title: "Hero");

        var cut = Edit(Field(), new JsonObject { ["id"] = hero.ToString("D"), ["type"] = "media" }, locale: "fr");

        cut.WaitForAssertion(() => Names(cut).ShouldBe(["Hero"]));
        cut.Find(".fl-avatar__text").GetAttribute("lang").ShouldBe("fr");
        cut.Find(".fl-avatar__text small").TextContent.ShouldContain("640");
        cut.Find("img.admin-thumb").GetAttribute("src").ShouldBe($"https://cms.example.com/media/{hero:D}/thumbnail/hero.png");
        Library.Requests.Single(request => request.Path == $"media/{hero:D}").Locale.ShouldBe("fr");
        HasButton(cut, "Choose an asset").ShouldBeTrue();
    }

    [Fact]
    public async Task ChoosingAnAssetInThePickerWritesItsId()
    {
        var beach = Library.AddAsset("beach.jpg", mimeType: "image/jpeg");
        var cut = Edit(Field(), null);
        cut.Find(".fl-field__help").TextContent.ShouldBe("No asset chosen.");
        picker.Answer = [Item(beach)];

        await cut.InvokeAsync(() => Button(cut, "Choose an asset").Click());

        cut.WaitForAssertion(() => changes.ShouldHaveSingleItem()!.GetValue<string>().ShouldBe(beach.ToString("D")));
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["beach.jpg"]));
    }

    [Fact]
    public async Task ThePickerIsHeldToTheTypesOfTheFieldAndStartsWithItsAssets()
    {
        var logo = Library.AddAsset("logo.png");
        var field = Field(multiple: true) with { Settings = new JsonObject { ["accept"] = new JsonArray("image/*") } };
        var cut = Edit(field, Ids(logo), locale: "de");
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["logo.png"]));

        await cut.InvokeAsync(() => Button(cut, "Choose assets").Click());

        var request = picker.Requests.ShouldHaveSingleItem();
        (request.Multiple, request.Locale).ShouldBe((true, "de"));
        request.Accept.ShouldBe(["image/*"]);
        request.Selected.ShouldBe([logo]);
    }

    [Fact]
    public async Task SeveralAssetsAreOrderedAndRemovedAndTheRemovalIsAnnounced()
    {
        var first = Library.AddAsset("a.png");
        var second = Library.AddAsset("b.png");
        var third = Library.AddAsset("c.png");
        var cut = Edit(Field(multiple: true), Ids(first, second, third));
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["a.png", "b.png", "c.png"]));

        cut.FindAll(".fl-sortable-list__item")[0].QuerySelectorAll(".fl-sortable-list__actions button")[1].Click();
        cut.WaitForAssertion(() => Written().ShouldBe([second, first, third]));

        cut.Render(parameters => parameters.Add(editor => editor.Value, Ids(second, first, third)));
        await cut.InvokeAsync(() => Labeled(cut, "Remove c.png").Click());

        cut.WaitForAssertion(() => Written().ShouldBe([second, first]));
        Announcer.Messages.ShouldContain("c.png removed.");
    }

    [Fact]
    public void ASingleAssetIsRemovedToNull()
    {
        var hero = Library.AddAsset("hero.png");
        var cut = Edit(Field(), JsonValue.Create(hero.ToString("D")));
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["hero.png"]));
        cut.FindAll(".fl-sortable-list__actions").ShouldBeEmpty();

        Labeled(cut, "Remove hero.png").Click();

        changes.ShouldHaveSingleItem().ShouldBeNull();
    }

    [Fact]
    public void AReadOnlyFieldShowsItsAssetsWithoutAButtonAndTheErrorsAndHelpOfTheField()
    {
        var hero = Library.AddAsset("hero.png");
        var field = Field() with { Display = new FieldDisplayDescription { Help = "The banner." } };
        var cut = Render<MediaFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, field)
            .Add(editor => editor.Value, JsonValue.Create(hero.ToString("D")))
            .Add(editor => editor.ReadOnly, true));
        cut.WaitForAssertion(() => Names(cut).ShouldBe(["hero.png"]));
        cut.FindAll("button").ShouldBeEmpty();
        cut.Find(".fl-field__help[id]").TextContent.ShouldBe("The banner.");

        cut.Render(parameters => parameters.Add(editor => editor.Errors, [new ApiProblemError { Path = "hero", Code = "FCMS1001", Message = "Is required." }]));

        cut.Find(".fl-field__error").TextContent.ShouldBe("Is required.");
        cut.Find(".fl-field").GetAttribute("aria-invalid").ShouldBe("true");
    }

    [Fact]
    public void GrantsLimitedToFoldersOfferThePickerAndWithoutMediaReadThereIsNone()
    {
        Admin.GrantInFolders(MediaPermissions.Read);
        HasButton(Edit(Field(), null), "Choose an asset").ShouldBeTrue();

        Admin.Limited.Clear();
        var hero = Library.AddAsset("hero.png");
        var cut = Edit(Field(), JsonValue.Create(hero.ToString("D")));

        cut.WaitForAssertion(() => Names(cut).ShouldBe(["hero.png"]));
        HasButton(cut, "Choose an asset").ShouldBeFalse();
    }

    [Fact]
    public async Task APickThatKeepsAnAssetThePickerCouldNotReadKeepsItInTheField()
    {
        var gone = Guid.NewGuid();
        var logo = Library.AddAsset("logo.png");
        var cut = Edit(Field(multiple: true), Ids(gone));
        cut.WaitForAssertion(() => Names(cut).ShouldBe([gone.ToString("D")]));
        picker.Answer = [new MediaPickerItem { Id = gone, FileName = "gone", MimeType = "image/png" }, Item(logo)];

        await cut.InvokeAsync(() => Button(cut, "Choose assets").Click());

        cut.WaitForAssertion(() => Written().ShouldBe([gone, logo]));
    }

    [Fact]
    public async Task LeavingTheFormWhileThePickerIsOpenClosesItWithoutAChange()
    {
        picker.Hold = true;
        var cut = Edit(Field(), null);
        _ = cut.InvokeAsync(() => Button(cut, "Choose an asset").Click());
        cut.WaitForAssertion(() => picker.Requests.ShouldHaveSingleItem());

        await DisposeComponentsAsync();

        picker.Canceled.ShouldBeTrue();
        changes.ShouldBeEmpty();
    }

    // The handlers of focus are the editor's own, not attributes of the markup.
    [Fact]
    public async Task FocusMovingIntoTheFieldsPickerIsNoBlurAndLeavingTheFieldIs()
    {
        var blurs = 0;
        picker.Hold = true;
        var cut = Render<MediaFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, Field())
            .Add(editor => editor.OnBlur, () => blurs++));
        cut.Find(".fl-field").HasAttribute("onfocusin").ShouldBeFalse();
        cut.Markup.ShouldNotContain("@onfocus");

        await cut.Find(".fl-field").TriggerEventAsync("onfocusin", new FocusEventArgs());
        _ = cut.InvokeAsync(() => Button(cut, "Choose an asset").Click());
        cut.WaitForAssertion(() => picker.Requests.ShouldHaveSingleItem());
        await cut.Find(".fl-field").TriggerEventAsync("onfocusout", new FocusEventArgs());
        await Task.Delay(50, Xunit.TestContext.Current.CancellationToken);
        blurs.ShouldBe(0);

        picker.Release();
        cut.WaitForAssertion(() => picker.Pending.ShouldBeFalse());
        await cut.Find(".fl-field").TriggerEventAsync("onfocusout", new FocusEventArgs());
        cut.WaitForAssertion(() => blurs.ShouldBe(1));
    }

    [Fact]
    public void AnAssetWhoseReadFailedWithoutAnAnswerIsReadAgain()
    {
        var hero = Library.AddAsset("hero.png", title: "Hero");
        var failures = 1;
        Library.BeforeAnswer = request => request.Path == $"media/{hero:D}" && failures-- > 0 ? throw new HttpRequestException("offline") : Task.CompletedTask;
        var cut = Edit(Field(), JsonValue.Create(hero.ToString("D")));
        cut.WaitForAssertion(() => Names(cut).ShouldBe([hero.ToString("D")]));

        cut.Render(parameters => parameters.Add(editor => editor.Value, JsonValue.Create(hero.ToString("D"))));

        cut.WaitForAssertion(() => Names(cut).ShouldBe(["Hero"]));
    }

    [Fact]
    public void AnAssetThatCannotBeReadShowsItsIdWithoutAThumbnail()
    {
        var gone = Guid.NewGuid();
        var cut = Edit(Field(), JsonValue.Create(gone.ToString("D")));

        cut.WaitForAssertion(() => Names(cut).ShouldBe([gone.ToString("D")]));
        cut.FindAll("img").ShouldBeEmpty();
    }

    private IRenderedComponent<MediaFieldEditor> RenderField(bool readOnly)
    {
        RenderFragment mark = builder => builder.AddMarkupContent(0, "<span class=\"mark\">Mark</span>");
        RenderFragment actions = builder => builder.AddMarkupContent(0, "<div class=\"actions\">Actions</div>");
        return Render<MediaFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, new SchemaFieldDescription
            {
                Name = "cover",
                Type = "media",
                Validation = new FieldValidationDescription(),
                Display = new FieldDisplayDescription { Help = "The image above the story." },
            })
            .Add(editor => editor.ReadOnly, readOnly)
            .AddCascadingValue(new FieldParts { Class = "admin-span-6", Mark = mark, Actions = actions }));
    }

    private IRenderedComponent<MediaFieldEditor> Edit(SchemaFieldDescription field, JsonNode? value, string locale = "en") =>
        Render<MediaFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, field)
            .Add(editor => editor.Value, value)
            .Add(editor => editor.ContentLocale, locale)
            .Add(editor => editor.ValueChanged, EventCallback.Factory.Create<JsonNode?>(this, changed => changes.Add(changed))));

    private MediaPickerItem Item(Guid id) =>
        new() { Id = id, FileName = (string)Library.Asset(id)["fileName"]!, MimeType = (string)Library.Asset(id)["mimeType"]! };

    private static SchemaFieldDescription Field(bool multiple = false) =>
        new() { Name = "hero", Type = "media", Multiple = multiple, Validation = new FieldValidationDescription() };

    private static JsonArray Ids(params Guid[] ids) => new([.. ids.Select(id => (JsonNode)JsonValue.Create(id.ToString("D")))]);

    private static IReadOnlyList<string> Names(IRenderedComponent<MediaFieldEditor> cut) =>
        [.. cut.FindAll(".fl-avatar__text > span").Select(name => name.TextContent)];

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<MediaFieldEditor> cut, string text) =>
        cut.FindAll("button").Single(button => button.TextContent.Trim() == text);

    private static bool HasButton(IRenderedComponent<MediaFieldEditor> cut, string text) =>
        cut.FindAll("button").Any(button => button.TextContent.Trim() == text);

    private static AngleSharp.Dom.IElement Labeled(IRenderedComponent<MediaFieldEditor> cut, string label) =>
        cut.Find($"button[aria-label='{label}']");

    private IReadOnlyList<Guid> Written() => changes.Count == 0 ? [] : [.. changes[^1]!.AsArray().Select(id => Guid.Parse(id!.GetValue<string>()))];

    // The media picker of the half, which answers what a test gives it, or holds its answer until released or canceled.
    private sealed class FakePicker : IMediaPicker
    {
        private TaskCompletionSource<IReadOnlyList<MediaPickerItem>?>? held;

        public List<MediaPickerRequest> Requests { get; } = [];

        public IReadOnlyList<MediaPickerItem>? Answer { get; set; }

        public bool Hold { get; set; }

        public bool Canceled { get; private set; }

        public bool Pending => held is { Task.IsCompleted: false };

        public Task<IReadOnlyList<MediaPickerItem>?> PickAsync(MediaPickerRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (!Hold)
            {
                return Task.FromResult(Answer);
            }

            held = new TaskCompletionSource<IReadOnlyList<MediaPickerItem>?>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() =>
            {
                Canceled = true;
                held.TrySetCanceled(cancellationToken);
            });
            return held.Task;
        }

        public void Release() => held?.TrySetResult(null);
    }

    private sealed class PickerServices(IMediaPicker picker) : IAdminPluginServices
    {
        public IServiceProvider ProviderOf(Type type) => throw new NotSupportedException();

        public ValueTask<TService?> FindAsync<TService>(CancellationToken cancellationToken = default)
            where TService : class => ValueTask.FromResult(picker as TService);
    }
}
