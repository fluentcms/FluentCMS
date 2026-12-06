using Bunit;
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

        (await queue.AddAsync([file], null, null, () => Task.CompletedTask, Token)).ShouldBeTrue();

        queue.Items.Single().State.ShouldBe(MediaUploadState.Refused);
        queue.Items.Single().Code.ShouldBe("FCMS1582");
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

        await queue.AddAsync(files, null, null, () => Task.CompletedTask, Token);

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

        var first = queue.AddAsync([new FakeFile("a.png", 10), new FakeFile("b.png", 10)], null, null, () => Task.CompletedTask, Token);
        await WaitUntilAsync(() => queue.Items.Any(item => item.State == MediaUploadState.Uploading));
        queue.HasUnread.ShouldBeTrue();
        var second = await queue.AddAsync([new FakeFile("c.png", 10)], null, null, () => Task.CompletedTask, Token);
        release.SetResult();

        second.ShouldBeFalse();
        (await first).ShouldBeTrue();
        Library.Uploads.Select(upload => upload.FileName).ShouldBe(["a.png", "b.png", "c.png"]);
        queue.Items.ShouldAllBe(item => item.State == MediaUploadState.Done);
        queue.HasUnread.ShouldBeFalse();
    }

    // Each refusal keeps its code, so that the card says why; one refused file stops no other.
    [Theory]
    [InlineData("setup.exe", "FCMS1583")]
    [InlineData("logo.svg", "FCMS1584")]
    [InlineData("notes.txt", "FCMS1581")]
    public async Task AFileTheServerRefusesIsRefusedWithItsCodeAndTheNextIsSent(string name, string code)
    {
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));

        await queue.AddAsync([new FakeFile(name, 10), new FakeFile("photo.png", 10)], null, null, () => Task.CompletedTask, Token);

        queue.Items.Select(item => (item.State, item.Code)).ShouldBe([(MediaUploadState.Refused, code), (MediaUploadState.Done, null)]);
    }

    [Fact]
    public async Task AFileOfATypeThePickerDoesNotTakeIsRefusedUnsent()
    {
        var queue = new MediaUploadQueue(new Api.MediaApi(Library));

        await queue.AddAsync([new FakeFile("report.pdf", 10)], null, ["image/*"], () => Task.CompletedTask, Token);

        (queue.Items.Single().State, queue.Items.Single().Code).ShouldBe((MediaUploadState.Refused, MediaUploadQueue.NotAccepted));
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

        await queue.AddAsync([new FakeFile("gone.png", 10) { Fails = true }, new FakeFile("five.png", 10), new FakeFile("lost.png", 10)], null, null, () => Task.CompletedTask, Token);

        queue.Items.ShouldAllBe(item => item.State == MediaUploadState.Failed);
        queue.Clear();
        queue.Items.ShouldBeEmpty();
    }

    // The card lists each file with its state, and the reason of one that was refused or failed.
    [Fact]
    public async Task TheCardSaysWhyAFileWasRefusedOrFailed()
    {
        UseComponents();
        var cut = Render<MediaUpload>();

        await cut.InvokeAsync(() => cut.Instance.AddAsync([new FakeFile("photo.png", 10), new FakeFile("logo.svg", 10), new FakeFile("gone.png", 10) { Fails = true }]));

        cut.FindAll(".fl-file-drop-zone__file--done .fl-file-drop-zone__name").Select(name => name.TextContent).ShouldBe(["photo.png"]);
        cut.FindAll(".fl-file-drop-zone__error").Select(error => error.TextContent).ShouldBe(
            ["Refused: It is an SVG, which this site refuses.", "Failed: The file could not be read or uploaded. Try again."]);
    }

    private static CancellationToken Token => Xunit.TestContext.Current.CancellationToken;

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
