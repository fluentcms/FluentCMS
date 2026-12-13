using Bunit;
using FluentCMS.Admin.Pickers;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// What the picker answers for one file and for several, the types it is held to, and an upload inside it.
public sealed class MediaPickerTests : MediaTestContext
{
    public MediaPickerTests() => UseComponents();

    private static CancellationToken Token => Xunit.TestContext.Current.CancellationToken;

    [Fact]
    public async Task OneFileIsChosenByItsRadioButtonAndChooseAnswersIt()
    {
        Library.AddAsset("logo.png");
        var beach = Library.AddAsset("beach.jpg", mimeType: "image/jpeg");
        var (picked, host) = Open(new MediaPickerRequest());
        host.WaitForAssertion(() => host.FindAll(".fl-tile-grid__check input[type=radio]").Count.ShouldBe(2));

        await host.InvokeAsync(() => host.FindAll(".fl-tile-grid__check input")[1].Change(true));
        host.WaitForAssertion(() => host.Find(".fl-dialog__status").TextContent.ShouldBe("beach.jpg chosen"));
        picked.IsCompleted.ShouldBeFalse();
        await host.InvokeAsync(() => Button(host, "Choose").Click());

        var item = (await picked).ShouldNotBeNull().ShouldHaveSingleItem();
        (item.Id, item.FileName, item.MimeType, item.ThumbnailUrl).ShouldBe((beach, "beach.jpg", "image/jpeg", $"/media/{beach:D}/thumbnail/beach.jpg"));
        host.WaitForAssertion(() => Overlays.Shown.ShouldBeEmpty());
    }

    // Escape, the close button and the backdrop: the library reports the close, and the picker leaves the page once.
    [Fact]
    public async Task AClosedByThePageAnswersNullAndLeavesThePage()
    {
        Library.AddAsset("logo.png");
        var (picked, host) = Open(new MediaPickerRequest());
        host.WaitForAssertion(() => host.FindAll(".fl-tile-grid__action").Count.ShouldBe(1));
        var dialog = host.FindComponent<FlDialog>();

        await host.InvokeAsync(async () =>
        {
            await dialog.Instance.OpenChanged.InvokeAsync(false);
            await dialog.Instance.OnClose.InvokeAsync();
        });

        (await picked).ShouldBeNull();
        host.WaitForAssertion(() => Overlays.Shown.ShouldBeEmpty());
    }

    [Fact]
    public async Task SeveralFilesKeepTheOrderTheyWereChosenInWithThoseChosenBefore()
    {
        var first = Library.AddAsset("a.png");
        var second = Library.AddAsset("b.png");
        var third = Library.AddAsset("c.png");
        var gone = Guid.NewGuid();
        var (picked, host) = Open(new MediaPickerRequest { Multiple = true, Selected = [gone, second], Locale = "fr" });
        host.WaitForAssertion(() => host.Find(".fl-dialog__status").TextContent.ShouldBe("2 chosen"));
        host.WaitForAssertion(() => host.FindAll(".fl-tile-grid__check input[type=checkbox]").Count.ShouldBe(3));

        await host.InvokeAsync(() => host.FindAll(".fl-tile-grid__check input")[2].Change(true));
        await host.InvokeAsync(() => host.FindAll(".fl-tile-grid__check input")[0].Change(true));
        await host.InvokeAsync(() => Button(host, "Choose 4").Click());

        var items = (await picked).ShouldNotBeNull();
        items.Select(item => item.Id).ShouldBe([gone, second, third, first]);
        items[0].FileName.ShouldBeEmpty();
        Library.Requests.Where(request => request.Path == $"media/{second:D}").ShouldAllBe(request => request.Locale == "fr");
    }

    [Fact]
    public async Task APickerOfImagesReadsOnlyImagesAndItsUploadRefusesAnotherTypeInItsRow()
    {
        Admin.Grant(MediaPermissions.Upload);
        Library.AddAsset("logo.png");
        Library.AddAsset("guide.pdf", mimeType: "application/pdf");
        var (picked, host) = Open(new MediaPickerRequest { Accept = ["image/*"] });
        host.WaitForAssertion(() => host.FindAll(".fl-tile-grid__action").Select(name => name.TextContent).ShouldBe(["logo.png"]));
        Library.Requests.Last(request => request.Path.StartsWith("media?", StringComparison.Ordinal)).Path.ShouldContain("type=image%2F%2A");
        host.Find(".fl-dialog__title").TextContent.ShouldBe("Choose an image");
        host.Markup.ShouldContain("This field takes one image.");
        var zone = host.Find(".fl-toolbar .fl-file-drop-zone__input");
        zone.GetAttribute("accept").ShouldBe("image/*");
        host.Find("[data-fl-file-paste]").GetAttribute("data-fl-file-drop").ShouldBe(zone.Id);

        host.FindComponent<InputFile>().UploadFiles(
            InputFileContent.CreateFromText("%PDF", "manual.pdf", contentType: "application/pdf"),
            InputFileContent.CreateFromText("png", "photo.png", contentType: "image/png"));

        host.WaitForAssertion(() => host.FindAll(".fl-file-drop-zone__file--done").Count.ShouldBe(1));
        host.Find(".fl-file-drop-zone__file--failed .fl-file-drop-zone__error").TextContent.ShouldContain("This field does not take this type.");
        Library.Uploads.Select(upload => upload.FileName).ShouldBe(["photo.png"]);
        host.WaitForAssertion(() => host.FindAll(".fl-tile-grid__action").Count.ShouldBe(2));

        // A closed picker leaves the page, so nothing of it takes a drop or a paste any more.
        await host.InvokeAsync(() => Button(host, "Cancel").Click());
        (await picked).ShouldBeNull();
        host.WaitForAssertion(() => Overlays.Shown.ShouldBeEmpty());
    }

    // A name chooses its file and opens no panel.
    [Fact]
    public void ANameOpensNoDialog()
    {
        Library.AddAsset("logo.png");
        var (_, host) = Open(new MediaPickerRequest());

        host.WaitForAssertion(() => host.FindAll(".fl-tile-grid__action").Count.ShouldBe(1));
        host.Find(".fl-tile-grid__action").HasAttribute("aria-haspopup").ShouldBeFalse();
    }

    [Fact]
    public void AnEmptyFolderOfAPickerOfImagesSaysItHasNoImage()
    {
        Admin.Grant(MediaPermissions.Upload);
        var (_, host) = Open(new MediaPickerRequest { Accept = ["image/*"] });

        host.WaitForAssertion(() => host.Find(".fl-empty-state__title").TextContent.ShouldBe("This folder has no image."));
        host.Find(".fl-empty-state__text").TextContent.ShouldBe("Upload one here, or open another folder.");
    }

    [Fact]
    public void TheUploadShowsOnlyForACallerWhoMayUpload()
    {
        Library.AddAsset("logo.png");
        var (_, host) = Open(new MediaPickerRequest());
        host.WaitForAssertion(() => host.FindAll(".fl-tile-grid__action").Count.ShouldBe(1));
        host.FindComponents<FlFileDropZone>().ShouldBeEmpty();
        host.FindAll("[data-fl-file-paste]").ShouldBeEmpty();
        host.Find("[data-fl-file-drop]").GetAttribute("data-fl-file-drop").ShouldBe("");
        host.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "Upload files");
    }

    [Fact]
    public async Task AChoiceThatCannotBeReadInTheRequestsLocaleKeepsThePickerOpen()
    {
        var logo = Library.AddAsset("logo.png");
        var (picked, host) = Open(new MediaPickerRequest { Locale = "fr" });
        host.WaitForAssertion(() => host.FindAll(".fl-tile-grid__check input").Count.ShouldBe(1));
        await host.InvokeAsync(() => host.Find(".fl-tile-grid__check input").Change(true));
        Library.BeforeAnswer = request => request.Path == $"media/{logo:D}" ? throw new HttpRequestException("offline") : Task.CompletedTask;

        await host.InvokeAsync(() => Button(host, "Choose").Click());

        host.WaitForAssertion(() => host.Find("[role=alert]").TextContent.ShouldContain("The chosen assets could not be read. Try again."));
        (await host.InvokeAsync(() => host.FindComponent<FlDialog>().Instance.Open)).ShouldBeTrue();
        picked.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task CancellingTheTokenClosesThePickerWithoutAChoice()
    {
        using var cancel = new CancellationTokenSource();
        var picked = new MediaPicker(Overlays).PickAsync(new MediaPickerRequest(), cancel.Token);
        Overlays.Shown.ShouldHaveSingleItem();

        await cancel.CancelAsync();

        (await picked).ShouldBeNull();
        Overlays.Shown.ShouldBeEmpty();
    }

    private (Task<IReadOnlyList<MediaPickerItem>?> Picked, IRenderedComponent<IComponent> Host) Open(MediaPickerRequest request)
    {
        var picked = new MediaPicker(Overlays).PickAsync(request, Token);
        return (picked, Render(Overlays.Host));
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<IComponent> host, string text) =>
        host.FindAll(".fl-dialog__footer button, .fl-toolbar button").First(button => button.TextContent.Trim() == text);
}
