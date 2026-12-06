using FluentCMS.Admin.Api;
using FluentCMS.Plugins.Media.Admin.Api;
using Microsoft.AspNetCore.Components.Forms;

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

// One file of an upload, with its state and, once refused or failed, the code and text of why.
internal sealed class MediaUploadItem(IBrowserFile file, Guid? folder)
{
    public string FileName { get; } = file.Name;

    public long Size { get; } = file.Size;

    // The folder that was open when the file was added.
    public Guid? Folder { get; } = folder;

    public MediaUploadState State { get; set; }

    public string? Code { get; set; }

    public string? Detail { get; set; }

    // The browser's file until it is read, so that its bytes are held only while it is sent.
    public IBrowserFile? File { get; set; } = file;
}

// Uploads files one request each, one after another, so that each has a state of its own and a refused file stops no
// other (spec 4.14). The state is per file and not per byte: the browser's fetch reports no progress of an upload. A file
// is read right before it is sent, so that only that one is held in memory; the file input forgets the files of a choice
// once the next one is made, so the caller takes no other choice while HasUnread is true.
internal sealed class MediaUploadQueue(MediaApi api)
{
    // The default limit of a request of the host (FluentCms:Media:MaxRequestBodySize); a larger file is refused unread.
    public const long MaxFileBytes = 256L * 1024 * 1024;

    public const string TooLarge = "FCMS1582";

    // A file of a type the picker does not take, as a PDF for an image field, refused unread by the admin, not the server.
    public const string NotAccepted = "NotAccepted";

    private readonly List<MediaUploadItem> _items = [];

    private bool _running;

    public IReadOnlyList<MediaUploadItem> Items => _items;

    public bool Running => _running;

    // Files of a choice wait to be read, which a new choice would make the browser forget.
    public bool HasUnread => _items.Any(item => item.File is not null);

    public void Clear() => _items.RemoveAll(item => item.State is MediaUploadState.Done or MediaUploadState.Refused or MediaUploadState.Failed);

    // Adds the files and uploads every waiting one, each into the folder it was added to; changed runs after each state.
    // False when the uploads that were already running take the files.
    // The browser's type of a file comes from its name; the server still finds the type from the bytes.
    public async Task<bool> AddAsync(IReadOnlyList<IBrowserFile> files, Guid? folder, IReadOnlyList<string>? accept, Func<Task> changed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(changed);
        foreach (var file in files)
        {
            var item = new MediaUploadItem(file, folder);
            if (!MediaTypes.Accepts(accept, file.ContentType))
            {
                (item.State, item.Code, item.File) = (MediaUploadState.Refused, NotAccepted, null);
            }
            else if (file.Size > MaxFileBytes)
            {
                (item.State, item.Code, item.File) = (MediaUploadState.Refused, TooLarge, null);
            }

            _items.Add(item);
        }

        await changed();
        if (_running)
        {
            return false;
        }

        _running = true;
        try
        {
            while (_items.FirstOrDefault(item => item.State == MediaUploadState.Waiting) is { } next)
            {
                next.State = MediaUploadState.Uploading;
                await changed();
                await SendAsync(next, cancellationToken);
                await changed();
            }
        }
        finally
        {
            _running = false;
        }

        return true;
    }

    private async Task SendAsync(MediaUploadItem item, CancellationToken cancellationToken)
    {
        var file = item.File!;
        item.File = null;
        MediaUploadBody body;
        try
        {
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
