using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// The widget of the latest uploads against the library in memory: one read of five, the newest first as the server lists them.
public sealed class LatestUploadsWidgetTests : MediaTestContext
{
    public LatestUploadsWidgetTests() => UseComponents();

    [Fact]
    public void ItListsTheAssetsWithAPictureOrAnIconAndTheirTypeAndSizeAfterOneReadOfFive()
    {
        var image = Library.AddAsset("harbour.jpg", mimeType: "image/jpeg", title: "The harbour");
        Library.AddAsset("notes.pdf", mimeType: "application/pdf", title: " ");
        var hidden = Library.AddAsset("contract.png", mimeType: "image/png");
        Library.Asset(hidden)["isPrivate"] = true;

        var widget = Render<LatestUploadsWidget>();

        widget.WaitForAssertion(() => widget.FindAll("li").Count.ShouldBe(3));
        widget.FindAll("li .fl-truncate[dir=auto]").Select(item => item.TextContent).ShouldBe(["The harbour", "notes.pdf", "contract.png"]);
        widget.FindAll("li .fl-table__meta").Select(item => item.TextContent).ShouldBe(["JPEG · 2 KB", "PDF · 2 KB", "PNG · 2 KB · Private"]);
        widget.FindAll("li img").Select(item => item.GetAttribute("src")).ShouldBe([$"https://cms.example.com/media/{image:D}/thumbnail/harbour.jpg"]);
        widget.Find("h2").TextContent.ShouldBe("Latest uploads");
        widget.Find("a[href='media']").TextContent.ShouldBe("Open the media library");
        widget.FindAll("button").ShouldBeEmpty();
        Library.Requests.Select(request => (request.Method, request.Path)).ShouldBe([(HttpMethod.Get, "media?pageSize=5")]);
    }

    [Fact]
    public void WithNoAssetItSaysNothingHasBeenUploadedAndOffersNoUpload()
    {
        Admin.Grant(MediaPermissions.Upload);

        var widget = Render<LatestUploadsWidget>();

        widget.WaitForAssertion(() => widget.Find(".fl-empty-state__title").TextContent.ShouldBe("Nothing has been uploaded yet."));
        widget.FindAll("li").ShouldBeEmpty();
        widget.FindAll("button").ShouldBeEmpty();
    }

    [Fact]
    public void WhileItReadsItSaysSoAndAFailedReadIsAnAlertWithTryAgain()
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Library.BeforeAnswer = _ => hold.Task;
        Library.ListProblem = new ApiProblem { Status = 403, Title = "Forbidden" };

        var widget = Render<LatestUploadsWidget>();
        widget.Find("[role=status]").TextContent.ShouldBe("Loading the latest uploads…");
        widget.FindAll("a[href='media']").ShouldBeEmpty();
        hold.SetResult();

        widget.WaitForAssertion(() => widget.Find("[role=alert] .fl-empty-state__title").TextContent.ShouldBe("The latest uploads could not be read."));
        Library.AddAsset("harbour.jpg");
        widget.Settle();
        widget.Find("[role=alert] button").Click();

        widget.WaitForAssertion(() => widget.FindAll("li").Count.ShouldBe(1));
        widget.FindAll("[role=alert]").ShouldBeEmpty();
    }
}
