using Microsoft.AspNetCore.Components.Forms;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// The queue of the uploads; the component that shows it is checked again once it is rebuilt (#3743).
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
