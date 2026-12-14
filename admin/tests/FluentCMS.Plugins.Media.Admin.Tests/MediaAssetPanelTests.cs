using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using FluentCMS.Plugins.Media.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// What each part of the panel saves, the conflict with a change made elsewhere, and what the panel offers a user who may
// only read.
public sealed class MediaAssetPanelTests : MediaTestContext
{
    public MediaAssetPanelTests() => UseComponents();

    [Fact]
    public async Task TheFormSendsOnlyWhatChanged()
    {
        var id = Library.AddAsset("hero.png", title: "Hero");
        var form = Render<MediaAssetForm>(parameters => parameters.Add(part => part.Asset, Read(id)));
        form.Settle();
        form.Instance.HasChanges.ShouldBeFalse();

        form.FindAll("input")[1].Input("Photo: Ada");
        await form.InvokeAsync(form.Instance.SaveChangesAsync);

        var patch = Library.Requests.Single(request => request.Method == HttpMethod.Patch);
        patch.Body!.ToJsonString().ShouldBe("""{"credit":"Photo: Ada"}""");
        patch.IfMatch.ShouldBe("\"1\"");
    }

    [Fact]
    public void TheAltTextIsSavedInTheLocaleItWasReadInWhenTheFieldLosesFocus()
    {
        var id = Library.AddAsset("hero.png");
        var alt = Render<MediaAltText>(parameters => parameters.Add(part => part.Asset, Read(id, "fr")));

        alt.Find("input").Change("Des collines");
        alt.Find("div").TriggerEvent("onfocusout", new Microsoft.AspNetCore.Components.Web.FocusEventArgs());

        alt.WaitForAssertion(() => Library.Text(id, "fr", "alt").ShouldBe("Des collines"));
        Library.Requests.Single(request => request.Method == HttpMethod.Patch).Locale.ShouldBe("fr");
    }

    [Fact]
    public void TheFocalPointIsSavedAMomentAfterTheSliderMoves()
    {
        var id = Library.AddAsset("hero.png");
        var focal = Render<MediaFocalPoint>(parameters => parameters.Add(part => part.Asset, Read(id)));

        focal.FindAll("input[type=range]")[0].Input("30");

        focal.WaitForAssertion(() => Library.Requests.Single(request => request.Method == HttpMethod.Patch).Body!.ToJsonString()
            .ShouldBe("""{"focalPoint":{"x":0.3,"y":0.5}}"""), TimeSpan.FromSeconds(5));
    }

    // The answer of a save that started while the user held still does not take back the point the user moved to after it.
    [Fact]
    public async Task AMoveAfterASaveStartedIsKeptAndSavedWhenThatSaveAnswers()
    {
        var id = Library.AddAsset("hero.png");
        var release = new TaskCompletionSource();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Library.BeforeAnswer = request => request.Method == HttpMethod.Patch && held.TrySetResult() ? release.Task : Task.CompletedTask;
        IRenderedComponent<MediaFocalPoint>? focal = null;
        focal = Render<MediaFocalPoint>(parameters => parameters
            .Add(part => part.Asset, Read(id))
            .Add(part => part.OnChanged, (MediaAssetInfo changed) => focal!.Render(again => again.Add(part => part.Asset, changed))));

        focal.FindAll("input[type=range]")[0].Input("30");
        await held.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        focal.FindAll("input[type=range]")[0].Input("60");
        await focal.InvokeAsync(release.SetResult);

        focal.WaitForAssertion(() => Library.Requests.Where(request => request.Method == HttpMethod.Patch).Select(request => request.Body!.ToJsonString())
            .ShouldBe(["""{"focalPoint":{"x":0.3,"y":0.5}}""", """{"focalPoint":{"x":0.6,"y":0.5}}"""]), TimeSpan.FromSeconds(5));
        focal.FindAll("input[type=range]")[0].GetAttribute("value").ShouldBe("60");
    }

    [Fact]
    public void AConflictCanTakeTheOtherChange()
    {
        Admin.Grant(MediaPermissions.Update);
        var id = Library.AddAsset("guide.pdf", mimeType: "application/pdf", title: "Hero");
        var panel = RenderPanel(id);
        panel.WaitForAssertion(() => panel.Find(".fl-card input"));
        Library.ChangeElsewhere(id, "Theirs");

        panel.Find(".fl-card input").Input("Mine");
        Click(panel, "Save");
        panel.WaitForAssertion(() => panel.Markup.ShouldContain("changed elsewhere"));
        Click(panel, "Use the other change");

        panel.WaitForAssertion(() => panel.Find(".fl-card input").GetAttribute("value").ShouldBe("Theirs"));
        panel.Markup.ShouldNotContain("changed elsewhere");
        Library.Requests.Count(request => request.Method == HttpMethod.Patch).ShouldBe(1);
    }

    [Fact]
    public void AConflictCanSaveMineOverIt()
    {
        Admin.Grant(MediaPermissions.Update);
        var id = Library.AddAsset("guide.pdf", mimeType: "application/pdf", title: "Hero");
        var panel = RenderPanel(id);
        panel.WaitForAssertion(() => panel.Find(".fl-card input"));
        Library.ChangeElsewhere(id, "Theirs");

        panel.Find(".fl-card input").Input("Mine");
        Click(panel, "Save");
        panel.WaitForAssertion(() => panel.Markup.ShouldContain("changed elsewhere"));
        Click(panel, "Save mine over it");

        panel.WaitForAssertion(() => Library.Asset(id)["title"]!.GetValue<string>().ShouldBe("Mine"));
        Library.Requests.Where(request => request.Method == HttpMethod.Patch).Select(request => request.IfMatch).ShouldBe(["\"1\"", "\"2\""]);
    }

    [Fact]
    public void AUserWhoMayOnlyReadSeesNoChangeAndIsToldSo()
    {
        var id = Library.AddAsset("hero.png", title: "Hero");
        var panel = RenderPanel(id);

        panel.WaitForAssertion(() => panel.Markup.ShouldContain("You may read this file, and not change it."));
        Buttons(panel).ShouldNotContain("Move");
        Buttons(panel).ShouldNotContain("Replace the file");
        Buttons(panel).ShouldNotContain("Delete");
        Buttons(panel).ShouldNotContain("Save");
        Buttons(panel).ShouldContain("Download");
    }

    [Fact]
    public void EachChangeShowsForItsPermission()
    {
        Admin.Grant(MediaPermissions.Update);
        var id = Library.AddAsset("hero.png", title: "Hero");
        var panel = RenderPanel(id);

        panel.WaitForAssertion(() => Buttons(panel).ShouldContain("Move"));
        Buttons(panel).ShouldContain("Replace the file");
        Buttons(panel).ShouldNotContain("Delete");
        panel.Markup.ShouldNotContain("You may read this file");
    }

    [Fact]
    public void DeleteNamesTheEntriesThatUseTheFileAndForcesIt()
    {
        Admin.Grant(MediaPermissions.Delete);
        var id = Library.AddAsset("hero.png", title: "Hero");
        Library.AddUsage(id, "article", Guid.NewGuid(), "Spring release");
        var closed = false;
        var panel = RenderPanel(id, () => closed = true);
        panel.WaitForAssertion(() => panel.Markup.ShouldContain("Spring release"));

        panel.Settle();
        panel.FindAll("button").Single(button => button.TextContent.Trim() == "Delete").Click();
        panel.Markup.ShouldContain("These 1 entries use this file.");
        panel.FindAll("button").Single(button => button.TextContent.Trim() == "Delete the file").Click();

        panel.WaitForAssertion(() => closed.ShouldBeTrue());
        Library.Requests.Single(request => request.Method == HttpMethod.Delete).Path.ShouldContain("force=true");
        Library.Assets.ShouldBeEmpty();
    }

    [Fact]
    public void AnUnusedFileIsDeletedWithoutForce()
    {
        Admin.Grant(MediaPermissions.Delete);
        var id = Library.AddAsset("hero.png");
        var closed = false;
        var panel = RenderPanel(id, () => closed = true);
        panel.WaitForAssertion(() => panel.Markup.ShouldContain("No entry uses this file."));

        Click(panel, "Delete");
        panel.Markup.ShouldContain("No entry uses this file. It cannot be brought back from here.");
        Click(panel, "Delete the file");

        panel.WaitForAssertion(() => closed.ShouldBeTrue());
        Library.Requests.Single(request => request.Method == HttpMethod.Delete).Path.ShouldNotContain("force");
    }

    // Entries the user cannot see that use the file make the server refuse; the dialog says so and the panel stays.
    [Fact]
    public void ARefusalForEntriesTheUserCannotSeeShowsInTheDialog()
    {
        Admin.Grant(MediaPermissions.Delete);
        var id = Library.AddAsset("hero.png");
        Library.DeleteProblem = new ApiProblem { Status = 409, Code = "FCMS1594" };
        var closed = false;
        var panel = RenderPanel(id, () => closed = true);
        panel.WaitForAssertion(() => panel.Markup.ShouldContain("No entry uses this file."));

        Click(panel, "Delete");
        Click(panel, "Delete the file");

        panel.WaitForAssertion(() => panel.Find("dialog[id$='-delete'] .fl-alert").TextContent.ShouldContain("Entries you cannot see use this file, so it was not deleted."));
        panel.Find("dialog[id$='-delete'] .fl-alert").TextContent.ShouldContain("The file was not deleted");
        closed.ShouldBeFalse();
        Library.Assets.ShouldHaveSingleItem();
    }

    // Delete and Replace wait for "Used in", so the user knows which entries the change reaches; when it cannot be read,
    // they stay off and say so.
    [Fact]
    public async Task DeleteAndReplaceStayOffWhenWhereTheFileIsUsedCannotBeRead()
    {
        Admin.Grant(MediaPermissions.Update, MediaPermissions.Delete);
        var id = Library.AddAsset("hero.png");
        Library.UsageProblem = new ApiProblem { Status = 503 };
        var panel = RenderPanel(id);
        panel.WaitForAssertion(() => panel.Find(".admin-media-panel .fl-alert").TextContent.ShouldContain("Where this file is used could not be read."));

        Click(panel, "Delete");
        panel.Find("dialog[id$='-delete']").TextContent.ShouldContain("Where this file is used could not be read.");
        DialogButton(panel, "delete", "Delete the file").HasAttribute("disabled").ShouldBeTrue();
        DialogButton(panel, "delete", "Cancel").Click();

        panel.FindAll(".admin-media-panel [role=group] button").Single(button => button.TextContent.Trim() == "Replace the file").Click();
        panel.Find("dialog[id$='-replace']").TextContent.ShouldContain("Where this file is used could not be read.");
        await Choose(panel, Chosen("new.png", 10));
        DialogButton(panel, "replace", "Replace the file").HasAttribute("disabled").ShouldBeTrue();
        Library.Requests.ShouldNotContain(request => request.Method == HttpMethod.Delete || request.Path.EndsWith("/replace", StringComparison.Ordinal));
    }

    // The control of the case above: with "Used in" read, a chosen file turns Replace on.
    [Fact]
    public async Task ReplaceIsOnForAChosenFileOnceWhereTheFileIsUsedIsRead()
    {
        Admin.Grant(MediaPermissions.Update);
        var id = Library.AddAsset("hero.png");
        var panel = RenderPanel(id);
        panel.WaitForAssertion(() => panel.Markup.ShouldContain("No entry uses this file."));
        panel.Settle();
        panel.FindAll(".admin-media-panel [role=group] button").Single(button => button.TextContent.Trim() == "Replace the file").Click();
        DialogButton(panel, "replace", "Replace the file").HasAttribute("disabled").ShouldBeTrue();

        await Choose(panel, Chosen("new.png", 10));

        DialogButton(panel, "replace", "Replace the file").HasAttribute("disabled").ShouldBeFalse();
    }

    // The drop zone refuses a file over the limit of a request, and Replace takes no refused file.
    [Fact]
    public async Task ReplaceSendsNoFileOverTheLimit()
    {
        Admin.Grant(MediaPermissions.Update);
        var id = Library.AddAsset("hero.png");
        var panel = RenderPanel(id);
        panel.WaitForAssertion(() => panel.Markup.ShouldContain("No entry uses this file."));
        panel.Settle();
        panel.FindAll(".admin-media-panel [role=group] button").Single(button => button.TextContent.Trim() == "Replace the file").Click();
        var zone = panel.FindComponent<FlFileDropZone>();
        (await panel.InvokeAsync(() => zone.Instance.MaxSize)).ShouldBe(MediaUploadQueue.MaxFileBytes);

        // As the drop zone gives a file over its MaxSize: the browser's file with the Rejected status.
        var huge = Chosen("huge.png", MediaUploadQueue.MaxFileBytes + 1);
        huge.Status = FlFileStatus.Rejected;
        await Choose(panel, huge);

        DialogButton(panel, "replace", "Replace the file").HasAttribute("disabled").ShouldBeTrue();
        Library.Requests.ShouldNotContain(request => request.Path.EndsWith("/replace", StringComparison.Ordinal));
    }

    // Save is on as soon as a field is typed in, before the field loses focus (#3869).
    [Fact]
    public void SaveIsOnRightAfterTyping()
    {
        Admin.Grant(MediaPermissions.Update);
        var id = Library.AddAsset("guide.pdf", mimeType: "application/pdf", title: "Hero");
        var panel = RenderPanel(id);
        panel.WaitForAssertion(() => panel.Find(".fl-card input"));
        SaveButton(panel).HasAttribute("disabled").ShouldBeTrue();

        panel.Find(".fl-card input").Input("Mine");

        SaveButton(panel).HasAttribute("disabled").ShouldBeFalse();
    }

    // Closing with a change that is not saved asks first; Keep editing keeps the panel and the change.
    [Fact]
    public void ClosingWithUnsavedChangesAsksFirst()
    {
        Admin.Grant(MediaPermissions.Update);
        var id = Library.AddAsset("guide.pdf", mimeType: "application/pdf", title: "Hero");
        var closed = false;
        var panel = RenderPanel(id, () => closed = true);
        panel.WaitForAssertion(() => panel.Find(".fl-card input"));
        panel.Find(".fl-card input").Input("Mine");

        Click(panel, "Close");

        panel.Find("dialog[id$='-leave']").TextContent.ShouldContain("Close with unsaved changes?");
        closed.ShouldBeFalse();
        DialogButton(panel, "leave", "Keep editing").Click();
        closed.ShouldBeFalse();
        panel.Find(".fl-card input").GetAttribute("value").ShouldBe("Mine");

        Click(panel, "Close");
        DialogButton(panel, "leave", "Close without saving").Click();
        closed.ShouldBeTrue();
        Library.Requests.ShouldNotContain(request => request.Method == HttpMethod.Patch);
    }

    // An image the server makes no thumbnail of, as an SVG, has no focal point, and still its alt text.
    [Fact]
    public void AnyImageIsOfferedItsAltText()
    {
        Admin.Grant(MediaPermissions.Update);
        var id = Library.AddAsset("logo.svg", mimeType: "image/svg+xml");
        Library.Asset(id)["urls"]!["thumbnail"] = null;
        var panel = RenderPanel(id);

        panel.WaitForAssertion(() => panel.Find(".admin-media-panel__image label").TextContent.ShouldStartWith("Alt text"));
        panel.FindAll(".admin-focal").ShouldBeEmpty();
    }

    private IRenderedComponent<MediaAssetPanel> RenderPanel(Guid id, Action? closed = null) => Render<MediaAssetPanel>(parameters => parameters
        .Add(panel => panel.Asset, Read(id))
        .Add(panel => panel.Open, true)
        .Add(panel => panel.OnClose, () => closed?.Invoke()));

    private static void Click(IRenderedComponent<MediaAssetPanel> panel, string text)
    {
        panel.Settle();
        panel.FindAll("button").Single(button => button.TextContent.Trim() == text).Click();
    }

    private static AngleSharp.Dom.IElement SaveButton(IRenderedComponent<MediaAssetPanel> panel)
    {
        panel.Settle();
        return panel.FindAll(".admin-media-panel button").Single(button => button.TextContent.Trim() == "Save");
    }

    private static AngleSharp.Dom.IElement DialogButton(IRenderedComponent<MediaAssetPanel> panel, string dialog, string text)
    {
        panel.Settle();
        return panel.FindAll($"dialog[id$='-{dialog}'] button").Single(button => button.TextContent.Trim() == text);
    }

    private static IReadOnlyList<string> Buttons(IRenderedComponent<MediaAssetPanel> panel) =>
        [.. panel.FindAll(".admin-media-panel button, .admin-media-panel a.fl-button").Select(button => button.TextContent.Trim())];

    private MediaAssetInfo Read(Guid id, string locale = "en") =>
        new MediaApi(Library).GetAsync(id, locale, CancellationToken.None).GetAwaiter().GetResult();

    // A file of the browser as the drop zone gives it, which no test opens.
    private static FlFile Chosen(string name, long size) =>
        new(Guid.NewGuid().ToString("N"), name, size) { BrowserFile = new UnreadFile(name, size), ContentType = "image/png" };

    private static async Task Choose(IRenderedComponent<MediaAssetPanel> panel, FlFile file)
    {
        var zone = panel.FindComponent<FlFileDropZone>();
        await panel.InvokeAsync(() => zone.Instance.ValueChanged.InvokeAsync([file]));
        panel.Settle();
    }

    private sealed class UnreadFile(string name, long size) : Microsoft.AspNetCore.Components.Forms.IBrowserFile
    {
        public string Name => name;

        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;

        public long Size => size;

        public string ContentType => "image/png";

        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The test chose the file and sent nothing.");
    }
}
