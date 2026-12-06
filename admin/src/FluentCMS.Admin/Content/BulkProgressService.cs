using FluentCMS.Admin.Actions;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Admin.Content;

// The bulk progress service of the contract (spec 4.13, 5.1). One run at a time is shown, in BulkProgressDialog, which the
// overlay outlet draws: from its first request to its result. The content list hands it a confirmed action with RunAsync and
// exactly the entries its confirmation named, all that match having been read before it; a page of a half starts its own
// operation with Start. While a run sends no other starts: RunAsync answers null and Start throws. A run that ended, its
// result still shown, is closed by the next.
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

    // The whole run of a confirmed action: the ids go in chunks, or to the half's action. It ends when the dialog closes, by the
    // user or the next run, with the entries to keep selected; null when nothing was sent, as another run goes on.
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

        IReadOnlyList<(Guid Id, string Label)> targets = [.. request.Selected.DistinctBy(row => row.Id)];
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
        // An entry answered 404 is gone, so it leaves the selection with those that succeeded.
        var left = progress.Results
            .Where(result => result.Problem is { Status: not 404 } || result.Status is BulkStatuses.NotRun or BulkStatuses.NotConfirmed)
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
// entries the confirmation named, with their labels.
internal sealed record BulkRunRequest
{
    public required SchemaTypeDescription Type { get; init; }

    // The name of the action, as its button shows it.
    public required string Label { get; init; }

    public BulkOperation? Operation { get; init; }

    public BulkActionBase? Action { get; init; }

    public PluginBulkAction? Declared { get; init; }

    public IReadOnlyList<(Guid Id, string Label)> Selected { get; init; } = [];
}

// The end of a run: the entries to keep selected, those that failed, did not run or are not confirmed.
internal sealed record BulkRunResult(IReadOnlyList<(Guid Id, string Label)> Left);

// One run as its dialog shows it.
internal sealed class BulkRun
{
    private readonly Action _removed;

    public BulkRun(string title, Action removed) => (Title, _removed) = (title, removed);

    public event Action? Changed;

    public string Title { get; }

    public BulkProgress? Progress { get; private set; }

    public bool Ended => Progress?.Ended == true;

    // The user closed the dialog after the end.
    public void Close()
    {
        if (Ended)
        {
            Progress!.Close();
        }
    }

    internal void Begin(BulkProgress progress)
    {
        Progress = progress;
        progress.Changed += () => Changed?.Invoke();
        progress.Show(new Removal(this));
        Changed?.Invoke();
    }

    private sealed class Removal(BulkRun run) : IDisposable
    {
        public void Dispose() => run._removed();
    }
}
