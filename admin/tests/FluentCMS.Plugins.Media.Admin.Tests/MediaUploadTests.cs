using Bunit;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// The queue of the uploads and the card that shows it: each state of a file, and the reason of one that was not uploaded.
public sealed class MediaUploadTests : MediaTestContext
{
    [Fact]
    public async Task AFileOverTheLimitOfARequestIsRefusedUnread()
    {
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));
        var file = new FakeFile("huge.mov", MediaUploadQueue.MaxFileBytes + 1);

        (await queue.AddAsync([Of(file)], null, null, () => Task.CompletedTask, Token)).ShouldBe(new MediaUploadRun(0, 1, false));

        queue.Items.Single().State.ShouldBe(MediaUploadState.Refused);
        queue.Items.Single().Code.ShouldBe("FCMS1582");
        queue.Items.Single().File.Status.ShouldBe(FlFileStatus.Rejected);
        file.Opened.ShouldBeFalse();
        Library.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task OnlyTheFileBeingSentIsReadSoTheBytesHeldAreOneFilesAtMost()
    {
        FakeFile[] files = [.. Enumerable.Range(1, 5).Select(index => new FakeFile($"video-{index}.mp4", 4096 * index))];
        List<int> openedAtEachUpload = [];
        Library.BeforeAnswer = request =>
        {
            if (request.Path == "media")
            {
                openedAtEachUpload.Add(files.Count(file => file.Opened));
                request.Content!.Bytes.Length.ShouldBeLessThan(files.Max(file => (int)file.Size) + 1024);
            }

            return Task.CompletedTask;
        };
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));

        await queue.AddAsync([.. files.Select(Of)], null, null, () => Task.CompletedTask, Token);

        // Each file is opened right before its upload, after the one before has been sent.
        openedAtEachUpload.ShouldBe([1, 2, 3, 4, 5]);
        files.ShouldAllBe(file => file.Disposed);
        Library.Uploads.Select(upload => upload.Bytes.Length).ShouldBe(files.Select(file => (int)file.Size));
        Library.Uploads.ShouldAllBe(upload => upload.Bytes.All(c => c == 'x'));
    }

    [Fact]
    public async Task ASecondBatchArrivingDuringTheFirstJoinsItsUploadsAndTheFirstReportsForBoth()
    {
        var release = new TaskCompletionSource();
        Library.BeforeAnswer = request => request.Path == "media" ? release.Task : Task.CompletedTask;
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));

        var first = queue.AddAsync([Of(new FakeFile("a.png", 10)), Of(new FakeFile("b.png", 10))], null, null, () => Task.CompletedTask, Token);
        await WaitUntilAsync(() => queue.Items.Any(item => item.State == MediaUploadState.Uploading));
        queue.Items[0].File.Status.ShouldBe(FlFileStatus.Sending);
        var second = await queue.AddAsync([Of(new FakeFile("c.png", 10))], null, null, () => Task.CompletedTask, Token);
        release.SetResult();

        second.ShouldBeNull();
        (await first).ShouldBe(new MediaUploadRun(3, 0, false));
        Library.Uploads.Select(upload => upload.FileName).ShouldBe(["a.png", "b.png", "c.png"]);
        queue.Items.ShouldAllBe(item => item.State == MediaUploadState.Done && item.File.Status == FlFileStatus.Done);
    }

    // Each refusal keeps its code, so that the card says why; one refused file stops no other.
    [Theory]
    [InlineData("setup.exe", "FCMS1583")]
    [InlineData("logo.svg", "FCMS1584")]
    [InlineData("notes.txt", "FCMS1581")]
    public async Task AFileTheServerRefusesIsRefusedWithItsCodeAndTheNextIsSent(string name, string code)
    {
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));

        await queue.AddAsync([Of(new FakeFile(name, 10)), Of(new FakeFile("photo.png", 10))], null, null, () => Task.CompletedTask, Token);

        queue.Items.Select(item => (item.State, item.Code)).ShouldBe([(MediaUploadState.Refused, code), (MediaUploadState.Done, null)]);
    }

    // The drop zone refuses a file of a type the picker does not take; the queue refuses it too, without sending it.
    [Fact]
    public async Task AFileOfATypeThePickerDoesNotTakeIsRefusedUnsent()
    {
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));
        var refusedByTheZone = Of(new FakeFile("guide.pdf", 10));
        refusedByTheZone.Status = FlFileStatus.Rejected;

        await queue.AddAsync([Of(new FakeFile("report.pdf", 10)), refusedByTheZone], null, ["image/*"], () => Task.CompletedTask, Token);

        queue.Items.ShouldAllBe(item => item.State == MediaUploadState.Refused && item.Code == MediaUploadQueue.NotAccepted);
        Library.Requests.ShouldBeEmpty();
    }

    // A file the browser could not read, a server failure and a lost connection are worth sending again, unlike a refusal.
    [Fact]
    public async Task AFileUnreadAServerFailureAndANetworkFailureEachFail()
    {
        Library.BeforeAnswer = request => request.Content is { } content && System.Text.Encoding.Latin1.GetString(content.Bytes.Span).Contains("five.png", StringComparison.Ordinal)
            ? throw new FluentCMS.Admin.Api.ApiProblemException(new FluentCMS.Admin.Api.ApiProblem { Status = 503 })
            : request.Content is { } other && System.Text.Encoding.Latin1.GetString(other.Bytes.Span).Contains("lost.png", StringComparison.Ordinal)
                ? throw new HttpRequestException("The network is down.")
                : Task.CompletedTask;
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));

        await queue.AddAsync([Of(new FakeFile("gone.png", 10) { Fails = true }), Of(new FakeFile("five.png", 10)), Of(new FakeFile("lost.png", 10))], null, null, () => Task.CompletedTask, Token);

        queue.Items.ShouldAllBe(item => item.State == MediaUploadState.Failed && item.File.Status == FlFileStatus.Failed);
        queue.Clear();
        queue.Items.ShouldBeEmpty();
    }

    // "Try again" sends a failed file once more, and the run reports it.
    [Fact]
    public async Task AFailedFileIsSentAgain()
    {
        var failures = 1;
        Library.BeforeAnswer = request => request.Path == "media" && failures-- > 0 ? throw new HttpRequestException("The network is down.") : Task.CompletedTask;
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));
        var file = Of(new FakeFile("photo.png", 10));
        (await queue.AddAsync([file], null, null, () => Task.CompletedTask, Token)).ShouldBe(new MediaUploadRun(0, 1, false));

        (await queue.RetryAsync(file, () => Task.CompletedTask, Token)).ShouldBe(new MediaUploadRun(1, 0, false));

        queue.Items.Single().State.ShouldBe(MediaUploadState.Done);
        Library.Uploads.Select(upload => upload.FileName).ShouldBe(["photo.png"]);
    }

    // A failed file sent again while the same run goes on counts by its last outcome, as uploaded.
    [Fact]
    public async Task AFileSentAgainInTheSameRunCountsByItsLastOutcome()
    {
        var release = new TaskCompletionSource();
        var failures = 1;
        Library.BeforeAnswer = request => request.Path != "media" ? Task.CompletedTask
            : failures-- > 0 ? throw new HttpRequestException("The network is down.")
            : release.Task;
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));
        FlFile[] files = [Of(new FakeFile("a.png", 10)), Of(new FakeFile("b.png", 10))];

        var run = queue.AddAsync(files, null, null, () => Task.CompletedTask, Token);
        await WaitUntilAsync(() => queue.Items[0].State == MediaUploadState.Failed && queue.Items[1].State == MediaUploadState.Uploading);
        (await queue.RetryAsync(files[0], () => Task.CompletedTask, Token)).ShouldBeNull();
        release.SetResult();

        (await run).ShouldBe(new MediaUploadRun(2, 0, false));
    }

    // A file taken out of the list while it waits is not sent; one taken out while it is sent stops, and the run says so,
    // since the server may have stored it, so that the library is read again.
    [Fact]
    public async Task AFileTakenOutOfTheListIsNotSentOrStops()
    {
        var release = new TaskCompletionSource();
        Library.BeforeAnswer = request => request.Path == "media" && request.Content is { } content
            && System.Text.Encoding.Latin1.GetString(content.Bytes.Span).Contains("a.png", StringComparison.Ordinal) ? release.Task : Task.CompletedTask;
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));
        FlFile[] files = [Of(new FakeFile("a.png", 10)), Of(new FakeFile("b.png", 10)), Of(new FakeFile("c.png", 10))];

        var run = queue.AddAsync(files, null, null, () => Task.CompletedTask, Token);
        await WaitUntilAsync(() => queue.Items.Any(item => item.State == MediaUploadState.Uploading));
        queue.Keep([files[2]]);

        (await run).ShouldBe(new MediaUploadRun(1, 0, true));
        queue.Items.ShouldHaveSingleItem().FileName.ShouldBe("c.png");
        Library.Uploads.Select(upload => upload.FileName).ShouldBe(["c.png"]);
    }

    // The only file of a run, stopped while it was sent, still has the library read again.
    [Fact]
    public async Task AStoppedSendHasTheLibraryReadAgain()
    {
        UseComponents();
        var release = new TaskCompletionSource();
        Library.BeforeAnswer = request => request.Path == "media" ? release.Task : Task.CompletedTask;
        var reads = 0;
        var cut = Render<MediaUpload>(parameters => parameters
            .Add(upload => upload.Enabled, true)
            .Add(upload => upload.OnUploaded, () => reads++));
        var file = Of(new FakeFile("a.png", 10));

        var adding = cut.InvokeAsync(() => cut.Instance.AddAsync([file]));
        await WaitUntilAsync(() => cut.InvokeAsync(() => cut.Instance.Items.Any(item => item.State == MediaUploadState.Uploading)).GetAwaiter().GetResult());
        await cut.InvokeAsync(() => cut.Instance.Keep([]));
        await adding;

        reads.ShouldBe(1);
        Library.Uploads.ShouldBeEmpty();
    }

    // The card lists each file with its state, and the reason of one that was refused or failed.
    [Fact]
    public async Task TheCardSaysWhyAFileWasRefusedOrFailed()
    {
        UseComponents();
        var cut = Render<MediaUpload>(parameters => parameters
            .Add(upload => upload.Enabled, true)
            .Add(upload => upload.ChildContent, (RenderFragment)(builder =>
            {
                builder.OpenComponent<MediaUploadList>(0);
                builder.CloseComponent();
            })));

        await cut.InvokeAsync(() => cut.Instance.AddAsync([Of(new FakeFile("photo.png", 10)), Of(new FakeFile("logo.svg", 10)), Of(new FakeFile("gone.png", 10) { Fails = true })]));

        cut.FindAll(".fl-file-drop-zone__file--done .fl-file-drop-zone__name").Select(name => name.TextContent).ShouldBe(["photo.png"]);
        cut.FindAll(".fl-file-drop-zone__error").Select(error => error.TextContent).ShouldBe(
            ["Refused: It is an SVG, which this site refuses.", "Failed: The file could not be read or uploaded. Try again."]);
        cut.FindAll(".fl-file-drop-zone__file--failed button").Select(button => button.GetAttribute("aria-label")).ShouldContain(label => label!.Contains("gone.png", StringComparison.Ordinal));
    }

    private static CancellationToken Token => Xunit.TestContext.Current.CancellationToken;

    // The library's file for a file of the browser, as the drop zone makes it.
    private static FlFile Of(IBrowserFile file) =>
        new(Guid.NewGuid().ToString("N"), file.Name, file.Size) { BrowserFile = file, ContentType = file.ContentType };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; !condition(); attempt++)
        {
            attempt.ShouldBeLessThan(500);
            await Task.Delay(10, Token);
        }
    }

    // A file of the browser whose bytes are 'x', which says whether it was opened and its stream disposed.
    private sealed class FakeFile(string name, long size) : IBrowserFile
    {
        public bool Fails { get; init; }

        public bool Opened { get; private set; }

        public bool Disposed { get; private set; }

        public string Name => name;

        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;

        public long Size => size;

        public string ContentType => "application/octet-stream";

        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default)
        {
            if (Fails)
            {
                throw new InvalidOperationException("The browser could not read the file.");
            }

            size.ShouldBeLessThanOrEqualTo(maxAllowedSize);
            Opened = true;
            return new TrackedStream(Enumerable.Repeat((byte)'x', (int)size).ToArray(), () => Disposed = true);
        }
    }

    private sealed class TrackedStream(byte[] bytes, Action disposed) : MemoryStream(bytes)
    {
        protected override void Dispose(bool disposing)
        {
            disposed();
            base.Dispose(disposing);
        }
    }
}
