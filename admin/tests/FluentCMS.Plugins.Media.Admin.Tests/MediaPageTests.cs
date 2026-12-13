using Bunit;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// The library's page: what each permission offers, and the move of the selected files, one by one with a result each.
public sealed class MediaPageTests : MediaTestContext
{
    public MediaPageTests()
    {
        Services.AddSingleton<IFlTextProvider>(new MarkedTexts());
        UseComponents();
        Services.GetRequiredService<NavigationManager>().NavigateTo("media");
    }

    [Theory]
    [InlineData(new string[0], false, false, false, false)]
    [InlineData(new[] { MediaPermissions.Upload }, true, false, false, false)]
    [InlineData(new[] { MediaPermissions.Update }, false, true, false, false)]
    [InlineData(new[] { MediaPermissions.Delete }, false, false, true, false)]
    [InlineData(new[] { MediaPermissions.ManageFolders }, false, false, false, true)]
    public void EachActionFollowsItsPermission(string[] granted, bool upload, bool update, bool delete, bool folders)
    {
        Admin.Grant(granted);

        MediaAccess.Of(Admin).ShouldBe(new MediaAccess(upload, update, delete, folders));
    }

    // A grant limited to some folders offers its actions everywhere; the server answers for each folder.
    [Fact]
    public void AGrantInSomeFoldersOffersItsAction()
    {
        Admin.GrantInFolders(MediaPermissions.Update);

        MediaAccess.Of(Admin).Select.ShouldBeTrue();
    }

    [Fact]
    public void AUserWhoMayOnlyReadSeesTheFilesAndNoAction()
    {
        Library.AddAsset("hero.png");
        var page = Render<MediaPage>();

        page.WaitForAssertion(() => page.FindAll(".fl-tile-grid__action").Count.ShouldBe(1));
        Texts(page, "button").ShouldNotContain("Upload files");
        Texts(page, "button").ShouldNotContain("New folder");
        page.FindAll(".fl-tile-grid__check").ShouldBeEmpty();
        page.FindAll(".fl-file-drop-zone__input, [data-fl-file-paste]").ShouldBeEmpty();
        // A drop anywhere does nothing, and does not open the file in the tab.
        page.Find(".fl-app-shell__page").GetAttribute("data-fl-file-drop").ShouldBe("");
    }

    [Fact]
    public void AnEditorSeesUploadSelectionAndTheFolderActions()
    {
        Admin.Grant(MediaPermissions.Upload, MediaPermissions.Update, MediaPermissions.ManageFolders);
        Library.AddAsset("hero.png");
        var page = Render<MediaPage>();

        page.WaitForAssertion(() => page.FindAll(".fl-tile-grid__check input").Count.ShouldBe(1));
        Texts(page, "button").ShouldContain("Upload files");
        Texts(page, "button").ShouldContain("New folder");

        // Drops and pastes on the page go to the zone of "Upload files" in the header.
        var zone = page.Find(".fl-page-header__actions .fl-file-drop-zone__trigger input[type=file]");
        var surface = page.Find(".fl-app-shell__page");
        (surface.GetAttribute("data-fl-file-drop"), surface.GetAttribute("data-fl-file-paste")).ShouldBe((zone.Id, zone.Id));
        // The guard covers the window's edges while files are held; a drop on the panel or a dialog does nothing.
        surface.QuerySelector(".admin-media-drop-guard").ShouldNotBeNull();
        page.Find(".admin-media-panel").Closest("[data-fl-file-drop]")!.GetAttribute("data-fl-file-drop").ShouldBe("");
    }

    // The library's drop zone looks at 100 files of one choice; the page says how many it left out.
    [Fact]
    public void AChoiceOfMoreThanAHundredFilesUploadsAHundredAndSaysTheRestWereNotAdded()
    {
        Admin.Grant(MediaPermissions.Upload);
        var page = Render<MediaPage>();
        page.WaitForAssertion(() => Texts(page, "button").ShouldContain("Upload files"));

        page.FindComponents<InputFile>()[0].UploadFiles([.. Enumerable.Range(1, 101).Select(index => InputFileContent.CreateFromText("png", $"photo-{index}.png", contentType: "image/png"))]);

        page.WaitForAssertion(() => Library.Uploads.Count.ShouldBe(100), TimeSpan.FromSeconds(30));
        page.Find(".fl-page-header__actions .fl-file-drop-zone__more").TextContent.Trim().ShouldBe(nameof(FlText.FileOneMoreNotAdded));
    }

    // The tree holds every folder the server lists, past the library's default of 10,000 items.
    [Fact]
    public void MoreThanTenThousandFoldersStillShowTheTree()
    {
        var archive = Library.AddFolder("Archive");
        for (var index = 0; index < 10_000; index++)
        {
            Library.AddFolder($"Folder {index}", archive);
        }

        var page = Render<MediaPage>();

        page.WaitForAssertion(() => page.Find("[role=tree]").TextContent.ShouldContain("Archive"), TimeSpan.FromSeconds(30));
    }

    // A refusal stops no other file; the files not moved stay selected, to try again.
    [Fact]
    public async Task TheMoveGoesOnPastARefusalAndKeepsTheFailedSelected()
    {
        Admin.Grant(MediaPermissions.Update);
        var target = Library.AddFolder("Archive");
        var first = Library.AddAsset("a.png");
        var refused = Library.AddAsset("b.png");
        var last = Library.AddAsset("c.png");
        Library.RefuseMoveOf = refused;
        var page = Render<MediaPage>();
        page.WaitForAssertion(() => page.Find(".fl-page-header__count").TextContent.ShouldStartWith("3"));

        for (var index = 0; index < 3; index++)
        {
            await page.InvokeAsync(() => page.FindAll(".fl-tile-grid__check input")[index].Change(true));
            page.WaitForAssertion(() => page.Find(".fl-toolbar__count").TextContent.ShouldBe($"{index + 1} selected."));
        }

        await page.InvokeAsync(() => page.FindAll(".fl-toolbar--selection button").Single(button => button.TextContent.Trim() == "Move").Click());
        await page.InvokeAsync(() => page.Find("#media-move-dialog select").Change(target.ToString("D")));
        await page.InvokeAsync(() => page.FindAll("#media-move-dialog button").Single(button => button.TextContent.Trim() == "Move").Click());

        page.WaitForAssertion(() => Progress.Runs.Single().Disposed.ShouldBeTrue());
        var run = Progress.Runs.Single();
        run.Title.ShouldBe("Move to Archive");
        run.Results.Select(result => (result.Label, result.Problem is null)).ShouldBe([("a.png", true), ("b.png", false), ("c.png", true)]);
        run.Results[1].Problem!.Detail.ShouldBe("You may not make this change.");
        (Library.FolderOf(first), Library.FolderOf(refused), Library.FolderOf(last)).ShouldBe((target, null, target));
        page.WaitForAssertion(() => page.Find(".fl-toolbar__count").TextContent.ShouldBe("1 selected."));
    }

    // Stop ends the run after the file being moved; the files not moved stay selected and where they were.
    [Fact]
    public async Task StopDuringAMoveLeavesTheRestSelectedAndUnmoved()
    {
        Admin.Grant(MediaPermissions.Update);
        var target = Library.AddFolder("Archive");
        var first = Library.AddAsset("a.png");
        var second = Library.AddAsset("b.png");
        var last = Library.AddAsset("c.png");
        Library.BeforeAnswer = request =>
        {
            if (request.Method == HttpMethod.Post && request.Path == $"media/{first:D}/move")
            {
                Progress.Runs.Single().Stop();
            }

            return Task.CompletedTask;
        };
        var page = Render<MediaPage>();
        page.WaitForAssertion(() => page.Find(".fl-page-header__count").TextContent.ShouldStartWith("3"));

        for (var index = 0; index < 3; index++)
        {
            await page.InvokeAsync(() => page.FindAll(".fl-tile-grid__check input")[index].Change(true));
            page.WaitForAssertion(() => page.Find(".fl-toolbar__count").TextContent.ShouldBe($"{index + 1} selected."));
        }

        await page.InvokeAsync(() => page.FindAll(".fl-toolbar--selection button").Single(button => button.TextContent.Trim() == "Move").Click());
        await page.InvokeAsync(() => page.Find("#media-move-dialog select").Change(target.ToString("D")));
        await page.InvokeAsync(() => page.FindAll("#media-move-dialog button").Single(button => button.TextContent.Trim() == "Move").Click());

        page.WaitForAssertion(() => Progress.Runs.Single().Disposed.ShouldBeTrue());
        Progress.Runs.Single().Results.Select(result => result.Label).ShouldBe(["a.png"]);
        (Library.FolderOf(first), Library.FolderOf(second), Library.FolderOf(last)).ShouldBe((target, null, null));
        page.WaitForAssertion(() => page.Find(".fl-toolbar__count").TextContent.ShouldBe("2 selected."));
    }

    [Fact]
    public async Task AnotherPageDropsTheSelection()
    {
        Admin.Grant(MediaPermissions.Update);
        for (var index = 0; index < MediaBrowseState.PageSize + 1; index++)
        {
            Library.AddAsset($"file-{index}.png");
        }

        var page = Render<MediaPage>();
        page.WaitForAssertion(() => page.FindAll(".fl-tile-grid__check input").Count.ShouldBe(MediaBrowseState.PageSize));
        page.WaitForAssertion(() => page.Find(".fl-pagination").ShouldNotBeNull());
        await page.InvokeAsync(() => page.FindAll(".fl-tile-grid__check input")[0].Change(true));
        page.WaitForAssertion(() => page.Find(".fl-toolbar__count").TextContent.ShouldBe("1 selected."));

        await page.InvokeAsync(() => Services.GetRequiredService<NavigationManager>().NavigateTo("media?page=2"));

        page.WaitForAssertion(() => page.FindAll(".fl-tile-grid__check input").Count.ShouldBe(1));
        page.FindAll(".fl-toolbar--selection").ShouldBeEmpty();
    }

    [Fact]
    public void AFolderThatIsGoneOffersNoNewFolderAndIsCalledNotFound()
    {
        Admin.Grant(MediaPermissions.ManageFolders);
        Library.AddFolder("Archive");
        Services.GetRequiredService<NavigationManager>().NavigateTo($"media?folder={Guid.NewGuid():D}");
        var page = Render<MediaPage>();

        page.WaitForAssertion(() => page.Find(".fl-card__title").TextContent.ShouldBe("The folder no longer exists."));
        Texts(page, "button").ShouldNotContain("New folder");
    }

    [Fact]
    public void AFolderTheUserMayNotSeeOffersNoNewFolder()
    {
        Admin.Grant(MediaPermissions.ManageFolders);
        Library.ListProblem = new FluentCMS.Admin.Api.ApiProblem { Status = 403 };
        var page = Render<MediaPage>();

        page.WaitForAssertion(() => page.Markup.ShouldContain("You may not see the files of this folder."));
        Texts(page, "button").ShouldNotContain("New folder");
    }

    // A folder missing from folders that could not be read may exist: it is not called "not found", and a folder can still be made.
    [Fact]
    public void WhenTheFoldersCannotBeReadTheFolderIsNotCalledNotFound()
    {
        Admin.Grant(MediaPermissions.ManageFolders);
        var folder = Library.AddFolder("Archive");
        Library.AddAsset("hero.png", folder);
        Library.BeforeAnswer = request => request.Path == "media/folders" ? throw new HttpRequestException("offline") : Task.CompletedTask;
        Services.GetRequiredService<NavigationManager>().NavigateTo($"media?folder={folder:D}");
        var page = Render<MediaPage>();

        page.WaitForAssertion(() => page.FindAll(".fl-tile-grid__action").Count.ShouldBe(1));
        page.Markup.ShouldContain("The folders could not be read.");
        page.Find(".fl-card__title").TextContent.ShouldBe("Folder");
        Texts(page, "button").ShouldContain("New folder");
    }

    private static IReadOnlyList<string> Texts(IRenderedComponent<MediaPage> page, string selector) =>
        [.. page.FindAll(selector).Select(element => element.TextContent.Trim())];

    // The note of the files left out is the library's text, so the test names it by its key and not by its English words.
    private sealed class MarkedTexts : IFlTextProvider
    {
        public string? GetText(FlText text) => text is FlText.FileOneMoreNotAdded or FlText.FileMoreNotAdded ? text.ToString() : null;
    }
}
