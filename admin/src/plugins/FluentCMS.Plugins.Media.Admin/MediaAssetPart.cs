using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Admin.Api;
using FluentCMS.Plugins.Media.Admin.Api;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.Media.Admin;

// A part of an asset's detail that saves its own metadata with PATCH /media/{id}: the alt text and the focal point, which
// the field editor of a media field reuses, and the panel's form. A save names the version it is based on as If-Match, and
// the server refuses it when the asset changed elsewhere; the part shows the conflict and lets the user take the asset as it
// is now or save theirs over it. The saves of the parts that share a MediaSaveGate, as those of the panel do, go one after
// another, each based on the ETag of the answer of the one before; changes made while a save of the part waits join it. A
// change is saved in the locale of the asset it was made on, even when the part shows another by the time it is sent.
public abstract class MediaAssetPart : ComponentBase
{
    private readonly MediaSaveGate own = new();
    private JsonObject? queued;
    private MediaAssetInfo? queuedFor;
    private MediaAssetInfo? queuedOver;
    private Task queuedSave = Task.CompletedTask;
    private int sending;
    private JsonObject? pending;
    private MediaAssetInfo? conflict;
    private bool reset;

    [Parameter, EditorRequired]
    public MediaAssetInfo Asset { get; set; } = default!;

    [Parameter]
    public bool ReadOnly { get; set; }

    // Raised with the asset as it is after a save, or as it is now when the user takes the other change.
    [Parameter]
    public EventCallback<MediaAssetInfo> OnChanged { get; set; }

    // Raised after a save only, not when the user takes the other change, so that the host can say what was saved.
    [Parameter]
    public EventCallback<MediaAssetInfo> OnSaved { get; set; }

    [CascadingParameter]
    private MediaSaveGate? Gate { get; set; }

    [Inject]
    private IManagementApi Api { get; set; } = default!;

    [Inject]
    private protected IStringLocalizer<MediaResources> L { get; set; } = default!;

    protected bool Busy => sending > 0 || queued is not null;

    protected string? Error { get; private set; }

    protected bool Conflicted => conflict is not null;

    // What a save or a conflict of one asset left is not shown with another.
    public override Task SetParametersAsync(ParameterView parameters)
    {
        var before = Asset?.Id;
        parameters.SetParameterProperties(this);
        if (before is not null && before != Asset?.Id)
        {
            (Error, conflict, pending) = (null, null, null);
        }

        return base.SetParametersAsync(ParameterView.Empty);
    }

    // Whether the user took the other change since the last call, so that the part shows the asset's values instead of its own.
    protected bool TakeReset()
    {
        var taken = reset;
        reset = false;
        return taken;
    }

    // A save over another change names the asset as the conflict showed it, so that a change made after that is a conflict too.
    protected Task SaveAsync(JsonObject changes, MediaAssetInfo? over = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (ReadOnly)
        {
            return Task.CompletedTask;
        }

        if (queued is not null && (queuedFor!.Id != Asset.Id || queuedFor.Locale != Asset.Locale))
        {
            return queuedSave = AfterAsync(queuedSave, changes, over);
        }

        if (queued is not null)
        {
            foreach (var (name, value) in changes)
            {
                queued[name] = value?.DeepClone();
            }

            queuedOver = over ?? queuedOver;
            return queuedSave;
        }

        (queued, queuedFor, queuedOver) = ((JsonObject)changes.DeepClone(), Asset, over);
        return queuedSave = SendAsync();
    }

    private async Task AfterAsync(Task before, JsonObject changes, MediaAssetInfo? over)
    {
        await before;
        await SaveAsync(changes, over);
    }

    private async Task SendAsync()
    {
        var gate = Gate ?? own;
        var leave = await gate.EnterAsync();
        var (changes, over, made) = (queued!, queuedOver, queuedFor!);
        (queued, queuedFor) = (null, null);
        sending++;
        var basis = gate.Basis(over ?? made);
        (Error, conflict, pending) = (null, null, null);
        try
        {
            var saved = await new MediaApi(Api).UpdateAsync(basis, changes, CancellationToken.None);
            gate.Latest = saved;
            await OnChanged.InvokeAsync(saved);
            await OnSaved.InvokeAsync(saved);
        }
        catch (MediaConflictException changed)
        {
            if (changed.Current.Id == Asset.Id && changed.Current.Locale == Asset.Locale)
            {
                (conflict, pending) = (changed.Current, changes);
            }
        }
        catch (ApiProblemException failure)
        {
            Error = basis.Id == Asset.Id ? MediaRefusal.Text(failure.Problem, L) : null;
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or JsonException)
        {
            Error = basis.Id == Asset.Id ? L["Media.Dialog.Failed"].Value : null;
        }
        finally
        {
            sending--;
            leave();
        }
    }

    // Takes the asset as it is now: the part shows its values and leaves the user's change.
    protected async Task TakeTheirsAsync()
    {
        if (conflict is { } current)
        {
            (conflict, pending, reset) = (null, null, true);
            await OnChanged.InvokeAsync(current);
        }
    }

    // Saves the user's change over the other, based on the asset as the conflict showed it.
    protected Task KeepMineAsync() => pending is { } changes && conflict is { } shown ? SaveAsync(changes, shown) : Task.CompletedTask;
}

// The saves of one panel, one at a time; each is based on the newest of the asset its part shows and the last answer. A
// component runs on the renderer's one thread, so a chain of tasks orders them, which keeps a semaphore out of the app. An
// asset has one version for all its locales, so an answer in another locale gives the next save its ETag.
internal sealed class MediaSaveGate
{
    private Task tail = Task.CompletedTask;

    // Waits for the saves before this one and answers what ends it.
    public async Task<Action> EnterAsync()
    {
        var before = tail;
        // The next step runs after the one that ends returns, not inside it.
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tail = done.Task;
        await before;
        return done.SetResult;
    }

    public MediaAssetInfo? Latest { get; set; }

    public MediaAssetInfo Basis(MediaAssetInfo shown) =>
        Latest is { } latest && latest.Id == shown.Id && Newer(latest, shown)
            ? latest.Locale == shown.Locale ? latest : shown with { ETag = latest.ETag, UpdatedAt = latest.UpdatedAt }
            : shown;

    // The server's ETag of an asset is its version, "7"; the time of change orders an asset without one.
    private static bool Newer(MediaAssetInfo latest, MediaAssetInfo shown) =>
        (Version(latest.ETag), Version(shown.ETag)) is ({ } later, { } earlier) ? later > earlier : latest.UpdatedAt > shown.UpdatedAt;

    // A proxy that compresses answers makes the tag weak, W/"7".
    private static long? Version(string? tag) =>
        (tag is not null && tag.StartsWith("W/", StringComparison.OrdinalIgnoreCase) ? tag[2..] : tag) is { Length: > 2 } value && value[0] == '"' && value[^1] == '"'
            && long.TryParse(value.AsSpan(1, value.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version
            : null;
}

internal static class MediaRefusal
{
    public static string Text(ApiProblem problem, IStringLocalizer<MediaResources> localizer) => problem switch
    {
        { Status: 403 } => localizer["Media.Dialog.Forbidden"],
        { Errors: [{ Message: { Length: > 0 } message }, ..] } => message,
        { Detail: { Length: > 0 } detail } => detail,
        { Title: { Length: > 0 } title } => title,
        _ => localizer["Media.Dialog.Failed"],
    };
}
