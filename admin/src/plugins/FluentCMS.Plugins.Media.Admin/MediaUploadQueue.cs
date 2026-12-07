using FluentCMS.Admin.Api;
using FluentCMS.Components;
using FluentCMS.Plugins.Media.Admin.Api;

namespace FluentCMS.Plugins.Media.Admin;

internal enum MediaUploadState
{
    Waiting,
    Uploading,
    Done,
    Refused,

    // Not read or not sent, as a file deleted since it was chosen or an upload the network lost: worth sending again.
    Failed,
}

// One file of an upload, the library's file that its list shows, with its state and, once refused or failed, the code and
// text of why.
internal sealed class MediaUploadItem(FlFile file, Guid? folder)
{
    private MediaUploadState state;

    public FlFile File { get; } = file;

    public string FileName => File.Name;

    public long Size => File.Size;

    // The folder that was open when the file was added.
    public Guid? Folder { get; } = folder;

    public MediaUploadState State
    {
        get => state;
        set
        {
            state = value;
            (File.Status, File.Progress) = (value switch
            {
                MediaUploadState.Uploading => FlFileStatus.Sending,
                MediaUploadState.Done => FlFileStatus.Done,
                MediaUploadState.Refused => FlFileStatus.Rejected,
                MediaUploadState.Failed => FlFileStatus.Failed,
                _ => FlFileStatus.Added,
            }, null);
        }
    }

    public string? Code { get; set; }

    public string? Detail { get; set; }
}

// Uploads files one request each, one after another, so that each has a state of its own and a refused file stops no
// other (spec 4.14). The state is per file and not per byte: the browser's fetch reports no progress of an upload. A file
// is read right before it is sent, so that only that one is held in memory. The library's drop zone keeps the input of
// each choice, so a file of an earlier choice can still be read, also to send it again.
internal sealed class MediaUploadQueue(MediaApi api)
{
    // The default limit of a request of the host (FluentCms:Media:MaxRequestBodySize); a larger file is refused unread.
    public const long MaxFileBytes = 256L * 1024 * 1024;

    public const string TooLarge = "FCMS1582";

    // A file of a type the picker does not take, as a PDF for an image field, refused unread by the admin, not the server.
    public const string NotAccepted = "NotAccepted";

    private readonly List<MediaUploadItem> _items = [];

    private bool _running;

    // The file being sent, and what stops it when the user takes it out of the list.
    private (MediaUploadItem Item, CancellationTokenSource Stop)? _sending;

    // The last outcome of each file of the current run, uploaded or not, which the run that reports for them hands over; and
    // whether a file was stopped while it was sent, which the server may have stored all the same.
    private readonly Dictionary<MediaUploadItem, bool> _outcomes = [];
    private bool _stopped;

    public IReadOnlyList<MediaUploadItem> Items => _items;

    public IReadOnlyList<FlFile> Files => [.. _items.Select(item => item.File)];

    public bool Running => _running;

    public void Clear() => _items.RemoveAll(item => item.State is MediaUploadState.Done or MediaUploadState.Refused or MediaUploadState.Failed);

    // Keeps the files the list still holds: one taken out waits no more, and one being sent stops.
    public void Keep(IReadOnlyList<FlFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        _items.RemoveAll(item => !files.Contains(item.File));
        if (_sending is { } sending && !_items.Contains(sending.Item))
        {
            _stopped = true;
            sending.Stop.Cancel();
        }
    }

    // Adds the files and uploads every waiting one, each into the folder it was added to; changed runs after each state.
    // What the run came to, or null when the uploads that were already running take the files and report for them.
    // A file the drop zone refused for its type is refused here too; the server still finds the type from the bytes.
    public async Task<MediaUploadRun?> AddAsync(IReadOnlyList<FlFile> files, Guid? folder, IReadOnlyList<string>? accept, Func<Task> changed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        foreach (var file in files)
        {
            var item = new MediaUploadItem(file, folder);
            if (file.Status == FlFileStatus.Rejected || !MediaTypes.Accepts(accept, file.ContentType ?? file.BrowserFile?.ContentType))
            {
                (item.State, item.Code) = (MediaUploadState.Refused, NotAccepted);
            }
            else if (file.Size > MaxFileBytes)
            {
                (item.State, item.Code) = (MediaUploadState.Refused, TooLarge);
            }
            else
            {
                item.State = MediaUploadState.Waiting;
            }

            if (item.State == MediaUploadState.Refused)
            {
                _outcomes[item] = false;
            }

            _items.Add(item);
        }

        return await RunAsync(changed, cancellationToken);
    }

    // Sends a failed file again, as the list's "Try again" asks.
    public Task<MediaUploadRun?> RetryAsync(FlFile file, Func<Task> changed, CancellationToken cancellationToken)
    {
        if (_items.FirstOrDefault(item => item.File == file) is not { State: MediaUploadState.Failed } item)
        {
            return Task.FromResult<MediaUploadRun?>(null);
        }

        (item.State, item.Code, item.Detail) = (MediaUploadState.Waiting, null, null);
        return RunAsync(changed, cancellationToken);
    }

    private async Task<MediaUploadRun?> RunAsync(Func<Task> changed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changed);
        await changed();
        if (_running)
        {
            return null;
        }

        _running = true;
        try
        {
            while (_items.FirstOrDefault(item => item.State == MediaUploadState.Waiting) is { } next)
            {
                next.State = MediaUploadState.Uploading;
                await changed();
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _sending = (next, stop);
                try
                {
                    await SendAsync(next, stop.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                }
                finally
                {
                    _sending = null;
                }

                if (_items.Contains(next))
                {
                    _outcomes[next] = next.State == MediaUploadState.Done;
                }

                await changed();
            }

            // A file taken out of the list counts no more.
            var kept = _outcomes.Where(outcome => _items.Contains(outcome.Key)).ToList();
            return new MediaUploadRun(kept.Count(outcome => outcome.Value), kept.Count(outcome => !outcome.Value), _stopped);
        }
        finally
        {
            (_running, _stopped) = (false, false);
            _outcomes.Clear();
        }
    }

    private async Task SendAsync(MediaUploadItem item, CancellationToken cancellationToken)
    {
        MediaUploadBody body;
        try
        {
            var file = item.File.BrowserFile ?? throw new InvalidOperationException("The file is not in the browser.");
            body = MediaUploadBody.Create(item.Folder, item.FileName, file.Size);
            await using var stream = file.OpenReadStream(MaxFileBytes, cancellationToken);
            await stream.ReadExactlyAsync(body.File, cancellationToken);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // The browser could not read the file, as one deleted since it was chosen; its message is not in the user's language.
            item.State = MediaUploadState.Failed;
            return;
        }

        try
        {
            await api.UploadAsync(body, cancellationToken);
            item.State = MediaUploadState.Done;
        }
        catch (ApiProblemException failure) when (failure.Problem.Status >= 500)
        {
            item.State = MediaUploadState.Failed;
        }
        catch (ApiProblemException failure)
        {
            (item.State, item.Code, item.Detail) = (MediaUploadState.Refused, failure.Problem.Code, failure.Problem.Detail ?? failure.Problem.Title);
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            item.State = MediaUploadState.Failed;
        }
    }
}

// What a run of uploads came to: the files uploaded and not, each by its last outcome, and whether a file was stopped while
// it was sent, which the server may have stored.
internal sealed record MediaUploadRun(int Done, int NotUploaded, bool Stopped);
