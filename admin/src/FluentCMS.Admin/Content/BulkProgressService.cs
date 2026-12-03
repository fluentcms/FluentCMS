using FluentCMS.Admin.Actions;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Admin.Content;

// The bulk progress service of the contract (spec 4.13, 5.1). One run at a time is shown, in BulkProgressDialog, which the
// overlay outlet draws: from its first request, the read of all that match, to its result. The content list hands it a
// confirmed action with RunAsync; a page of a half starts its own operation with Start. While a run reads or sends no other
// starts: RunAsync answers null and Start throws. A run that ended, its result still shown, is closed by the next.
internal sealed class BulkProgressService(
    ManagementClient client,
    BulkRunner runner,
    AdminContext context,
    IAnnouncer announcer,
    IStringLocalizer<AdminResources> localizer,
    TimeProvider time,
    ILogger<BulkProgressService> logger) : IBulkProgressService
{
    private int _dialogs;

    public event Action? Changed;

    // The run whose dialog is open, or null.
    public BulkRun? Current { get; private set; }

    public IBulkProgress Start(string title, int total)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        var run = Open(title) ?? throw new InvalidOperationException("A bulk run is going on: another starts once it has ended.");
        var progress = new BulkProgress(title, total, new Dictionary<Guid, string>(), chunked: false, announcer, localizer, time);
        run.Begin(progress);
        return progress;
    }

    // The whole run of a confirmed action: all that match are read first when the request asks, then the ids go in chunks, or
    // to the half's action. It ends when the dialog closes, by the user or the next run, with the entries to keep selected;
    // null when nothing was sent: another run goes on, the read failed, or the user cancelled it.
    public async Task<BulkRunResult?> RunAsync(BulkRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.Operation is null) == (request.Action is null) || (request.Action is null) != (request.Declared is null))
        {
            throw new ArgumentException("A bulk run is an operation of the list or the action of a half with its declaration.", nameof(request));
        }

        var title = localizer["Content.Bulk.Title", request.Label, AdminLabels.Type(request.Type, localizer)].Value;
        if (Open(title) is not { } run)
        {
            return null;
        }

        IReadOnlyList<(Guid Id, string Label)> targets;
        if (request.ReadMatching is { } read)
        {
            run.StartReading();
            try
            {
                var found = await read(run.ReadCancelled);
                targets = [.. found.Take(BulkRunner.MaxEntries).DistinctBy(row => row.Id)];
                run.ReadDone(found.Count > BulkRunner.MaxEntries);
            }
            catch (OperationCanceledException) when (run.ReadCancelled.IsCancellationRequested)
            {
                return null;
            }
#pragma warning disable CA1031 // Whatever the read throws, nothing was sent: the dialog says the read failed.
            catch (Exception)
#pragma warning restore CA1031
            {
                run.FailRead();
                await run.Closed;
                return null;
            }

            if (run.ReadCancelled.IsCancellationRequested)
            {
                return null;
            }
        }
        else
        {
            targets = [.. request.Selected.DistinctBy(row => row.Id)];
        }

        var ids = targets.Select(row => row.Id).ToList();
        var progress = new BulkProgress(title, ids.Count, targets.ToDictionary(row => row.Id, row => row.Label), chunked: request.Action is null, announcer, localizer, time);
        run.Begin(progress);
        try
        {
            if (request.Action is { } action)
            {
                // An action that ignores its cancel is ended by the progress after its grace, and the list goes on without it.
                var actionContext = new BulkActionContext { Type = request.Type, Ids = ids, ContentLocale = request.Type.Localized ? context.ContentLocale : null };
                await Task.WhenAny(RunActionAsync(request.Declared!, action, actionContext, progress), progress.Closed);
            }
            else
            {
                // The site and the locale are fixed as the run starts, so a switch meanwhile does not move its later chunks.
                var start = client.StartAction();
                await runner.RunAsync(request.Type.Name, request.Operation!.Value, ids, start.Site, start.Locale, progress);
            }
        }
        finally
        {
            progress.Dispose();
        }

        await progress.Closed;
        var left = progress.Results
            .Where(result => result.Problem is not null || result.Status is BulkStatuses.NotRun or BulkStatuses.NotConfirmed)
            .Select(result => result.Id)
            .ToHashSet();
        left.UnionWith(ids.Where(id => !progress.Results.Any(result => result.Id == id)));
        return new BulkRunResult([.. targets.Where(row => left.Contains(row.Id))]);
    }

    internal void Attach() => _dialogs++;

    internal void Detach() => _dialogs--;

    private BulkRun? Open(string title)
    {
        // A run that ended gives way, as if the user had closed its dialog; one still reading or sending does not.
        if (Current is { } shown)
        {
            if (!shown.Ended)
            {
                return null;
            }

            shown.Close();
        }

        if (_dialogs == 0)
        {
            // A run nobody draws would wait for its dialog to close forever.
            throw new InvalidOperationException("The shell draws no bulk dialog: AdminOverlayOutlet is not rendered.");
        }

        BulkRun? run = null;
        run = new BulkRun(title, () =>
        {
            if (Current == run)
            {
                Current = null;
                Changed?.Invoke();
            }
        });
        Current = run;
        Changed?.Invoke();
        return run;
    }

    private async Task RunActionAsync(PluginBulkAction declared, BulkActionBase action, BulkActionContext actionContext, BulkProgress progress)
    {
        try
        {
            await action.RunAsync(actionContext, progress, progress.Cancelled);
        }
        catch (OperationCanceledException) when (progress.Stopping)
        {
        }
#pragma warning disable CA1031 // What a half's action throws is shown in its dialog, and the list goes on.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            PluginLog.BulkActionFailed(logger, declared.Half.Name, declared.Declared.Type, exception);
            progress.Fail(exception is ApiProblemException problem && problem.Problem.Detail is { Length: > 0 } detail ? detail : localizer["Content.Bulk.PluginFailed"]);
        }
    }
}

// A confirmed action of a content list. Operation names the list's own, or Action and Declared a half's. The targets are the
// selected rows, or, with ReadMatching, all that match, read as ids with their labels in the list's order when the run starts.
internal sealed record BulkRunRequest
{
    public required SchemaTypeDescription Type { get; init; }

    // The name of the action, as its button shows it.
    public required string Label { get; init; }

    public BulkOperation? Operation { get; init; }

    public BulkActionBase? Action { get; init; }

    public PluginBulkAction? Declared { get; init; }

    public IReadOnlyList<(Guid Id, string Label)> Selected { get; init; } = [];

    // At most BulkRunner.MaxEntries are acted on; one more tells the user that the limit cut the set.
    public Func<CancellationToken, Task<IReadOnlyList<(Guid Id, string Label)>>>? ReadMatching { get; init; }
}

// The end of a run: the entries to keep selected, those that failed, did not run or are not confirmed.
internal sealed record BulkRunResult(IReadOnlyList<(Guid Id, string Label)> Left);

// One run as its dialog shows it: the read of all that match, then the progress.
internal sealed class BulkRun : IDisposable
{
    private readonly CancellationTokenSource _reading = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _title;
    private readonly Action _removed;

    public BulkRun(string title, Action removed)
    {
        (_title, _removed) = (title, removed);
        ReadCancelled = _reading.Token;
    }

    public event Action? Changed;

    public string Title => _title;

    public bool Reading { get; private set; }

    public bool ReadFailed { get; private set; }

    // More entries match than a run takes.
    public bool More { get; private set; }

    public BulkProgress? Progress { get; private set; }

    public bool Ended => ReadFailed || Progress?.Ended == true;

    public CancellationToken ReadCancelled { get; }

    public Task Closed => _closed.Task;

    // Nothing was sent yet: the read stops and the dialog goes.
    public void CancelRead()
    {
        if (Reading)
        {
            _reading.Cancel();
            Remove();
        }
    }

    // The user closed the dialog after the end.
    public void Close()
    {
        if (!Ended)
        {
            return;
        }

        if (Progress is { } progress)
        {
            progress.Close();
        }
        else
        {
            Remove();
        }
    }

    internal void StartReading()
    {
        Reading = true;
        Changed?.Invoke();
    }

    internal void ReadDone(bool more) => (Reading, More) = (false, more);

    internal void FailRead()
    {
        (Reading, ReadFailed) = (false, true);
        Changed?.Invoke();
    }

    internal void Begin(BulkProgress progress)
    {
        Progress = progress;
        progress.Changed += () => Changed?.Invoke();
        progress.Show(new Removal(this));
        Changed?.Invoke();
    }

    public void Dispose() => _reading.Dispose();

    private void Remove()
    {
        Reading = false;
        _removed();
        Dispose();
        _closed.TrySetResult();
    }

    private sealed class Removal(BulkRun run) : IDisposable
    {
        public void Dispose() => run.Remove();
    }
}
