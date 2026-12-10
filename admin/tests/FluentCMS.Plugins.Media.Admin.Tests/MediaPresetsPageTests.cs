using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// A preset added and changed in its dialog, the refusals of the form, and the delete.
public sealed class MediaPresetsPageTests : MediaTestContext
{
    public MediaPresetsPageTests() => UseComponents();

    [Fact]
    public void ANewPresetIsSavedWithTheValuesGivenAndListed()
    {
        var page = Render<MediaPresetsPage>();
        page.WaitForAssertion(() => page.Markup.ShouldContain("No preset yet."));

        Click(page, ".fl-page-header__actions button", "New preset");
        AddButton(page).HasAttribute("disabled").ShouldBeTrue();
        page.Find("#media-preset-form input[type=text]").Input("card");
        page.FindAll("#media-preset-form input[type=number]")[0].Change("800");
        page.FindAll("#media-preset-form select")[0].Change("cover");
        page.Find("#media-preset-form").Submit();

        page.WaitForAssertion(() => page.Find("tbody th").TextContent.Trim().ShouldBe("card"));
        var put = Library.Requests.Single(request => request.Method == HttpMethod.Put);
        put.Path.ShouldBe("media/presets/card");
        put.Body!.ToJsonString().ShouldContain("\"width\":800");
        put.Body!.ToJsonString().ShouldContain("\"fit\":\"cover\"");
        page.Markup.ShouldContain("800 wide");
    }

    [Fact]
    public void ANewPresetWithATakenNameIsRefusedAtItsFieldUnsent()
    {
        Library.Presets.Add(Preset("hero"));
        var page = Render<MediaPresetsPage>();
        page.WaitForAssertion(() => page.Find("tbody th").TextContent.Trim().ShouldBe("hero"));

        Click(page, ".fl-page-header__actions button", "New preset");
        page.Find("#media-preset-form input[type=text]").Input("hero");
        page.Find("#media-preset-form").Submit();

        page.WaitForAssertion(() => page.Find("#media-preset-form .fl-field__error").TextContent.ShouldContain("A preset named hero exists. Change it from the list."));
        Library.Requests.ShouldNotContain(request => request.Method == HttpMethod.Put);
    }

    [Fact]
    public void AValueTheServerRefusesIsShownAtItsFieldAndAnyOtherRefusalInTheDialog()
    {
        Library.Presets.Add(Preset("hero"));
        var problem = new ApiProblem { Status = 400, Errors = [new ApiProblemError { Path = "width", Message = "The width is at most 16384 pixels." }] };
        Library.BeforeAnswer = request => request.Method == HttpMethod.Put ? throw new ApiProblemException(problem) : Task.CompletedTask;
        var page = Render<MediaPresetsPage>();
        page.WaitForAssertion(() => page.Find("tbody th button").TextContent.ShouldBe("hero"));
        Settle(page);

        page.Find("tbody th button").Click();
        page.Find("#media-preset-form input[type=text]").HasAttribute("readonly").ShouldBeTrue();
        SaveButton(page).HasAttribute("disabled").ShouldBeTrue();
        page.FindAll("#media-preset-form input[type=number]")[0].Change("20000");
        page.Find("#media-preset-form").Submit();
        page.WaitForAssertion(() => page.Find("#media-preset-form .fl-field__error").TextContent.ShouldContain("The width is at most 16384 pixels."));
        Settle(page);
        page.FindAll("#media-preset-form [role=alert]").ShouldBeEmpty();

        problem = new ApiProblem { Status = 403 };
        page.Find("#media-preset-form").Submit();
        page.WaitForAssertion(() => page.Find("#media-preset-form .fl-alert").TextContent.ShouldContain("You may not make this change."));
        page.Find("#media-preset-form .fl-alert").TextContent.ShouldContain("The preset was not saved");
    }

    [Fact]
    public void ADeleteIsConfirmedAndAnswersWithAToast()
    {
        Library.Presets.Add(Preset("hero"));
        var page = Render<MediaPresetsPage>();
        page.WaitForAssertion(() => page.Find("tbody th").TextContent.Trim().ShouldBe("hero"));
        Settle(page);

        page.FindAll("button").Single(button => button.GetAttribute("aria-label") == "Delete the preset hero").Click();
        page.Markup.ShouldContain("Image addresses that name this preset stop working.");
        Click(page, "#media-preset-delete-dialog button", "Delete the preset");

        page.WaitForAssertion(() => page.Markup.ShouldContain("No preset yet."));
        Library.Requests.Single(request => request.Method == HttpMethod.Delete).Path.ShouldBe("media/presets/hero");
    }

    private static JsonObject Preset(string name) =>
        new() { ["name"] = name, ["options"] = new JsonObject { ["width"] = 2400, ["height"] = 1350, ["fit"] = "cover", ["quality"] = 82, ["format"] = "webp" } };

    private static void Click(IRenderedComponent<MediaPresetsPage> page, string selector, string text)
    {
        Settle(page);
        page.FindAll(selector).Single(button => button.TextContent.Trim() == text).Click();
    }

    private static AngleSharp.Dom.IElement AddButton(IRenderedComponent<MediaPresetsPage> page)
    {
        Settle(page);
        return page.FindAll("#media-preset-dialog .fl-dialog__footer button").Single(button => button.TextContent.Trim() == "Add the preset");
    }

    private static AngleSharp.Dom.IElement SaveButton(IRenderedComponent<MediaPresetsPage> page)
    {
        Settle(page);
        return page.FindAll("#media-preset-dialog .fl-dialog__footer button").Single(button => button.TextContent.Trim() == "Save");
    }

    // A wait of bUnit lets the test go on before the renderer has finished its work, and an event raised meanwhile is queued:
    // Click returns before the page has handled it. The page is read and acted on once the renderer is idle.
    private static void Settle(IRenderedComponent<MediaPresetsPage> page) => page.InvokeAsync(() => { }).GetAwaiter().GetResult();
}
