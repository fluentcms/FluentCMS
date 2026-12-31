using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace FluentCMS.Admin.Forms;

// The forms behind IUnsavedChanges and the question UnsavedChangesDialog shows for them. Each is also an unsaved form of
// the tab without a draft, for the site switch, the sign-out and the closed tab. The handler is registered only while a
// form is tracked: while there is one, Blazor takes each Back back, asks and goes again (#3395).
internal sealed class UnsavedChanges(FormDrafts drafts, LeaveQuestion question, NavigationManager navigation) : IUnsavedChanges
{
    private IReadOnlyList<Tracked> _tracked = [];
    private IDisposable? _handler;
    private TaskCompletionSource<bool>? _answer;

    // The forms the user chose to leave, until the navigation has happened: another handler may still prevent it.
    private IReadOnlyList<Tracked> _left = [];

    public event Action? AskingChanged;

    public bool Asking => _answer is not null;

    public IDisposable Track(Func<bool> isChanged)
    {
        ArgumentNullException.ThrowIfNull(isChanged);
        var tracked = new Tracked(this, isChanged, drafts.TrackUnsaved());
        _tracked = [.. _tracked, tracked];
        if (_handler is null)
        {
            _handler = navigation.RegisterLocationChangingHandler(OnLocationChanging);
            navigation.LocationChanged += OnLocationChanged;
        }

        return tracked;
    }

    public void Answer(bool leave) => _answer?.TrySetResult(leave);

    private async ValueTask OnLocationChanging(LocationChangingContext context)
    {
        _left = [];

        // A confirmed site switch or sign-out gives the tracking up, so nothing asks about the form any more.
        List<Tracked> changed = [.. _tracked.Where(form => drafts.Holds(form.Tracking) && form.IsChanged())];
        if (changed.Count == 0 || SamePage(context.TargetLocation))
        {
            return;
        }

        _answer?.TrySetResult(false);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (question.Join(answer.Task) is { } asked)
        {
            _ = asked.ContinueWith(task => answer.TrySetResult(task.Result), TaskScheduler.Default);
        }
        else
        {
            _answer = answer;
            AskingChanged?.Invoke();
        }

        bool leave;
        using (context.CancellationToken.Register(() => answer.TrySetResult(false)))
        {
            leave = await answer.Task;
        }

        question.End(answer.Task);
        if (_answer == answer)
        {
            _answer = null;
            AskingChanged?.Invoke();
        }

        ReleaseHandler();
        if (context.CancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (!leave)
        {
            context.PreventNavigation();
            return;
        }

        _left = changed;
        if (!navigation.ToAbsoluteUri(context.TargetLocation).AbsoluteUri.StartsWith(navigation.BaseUri, StringComparison.Ordinal))
        {
            // The page itself goes, which the browser would ask about again.
            GiveUpLeft();
        }
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs args) => GiveUpLeft();

    private void GiveUpLeft()
    {
        foreach (var form in _left)
        {
            form.Tracking.Dispose();
        }

        _left = [];
    }

    private void Untrack(Tracked form)
    {
        form.Tracking.Dispose();
        _tracked = [.. _tracked.Where(other => other != form)];
        ReleaseHandler();
    }

    // A question that is open keeps the handler, which its navigation waits for.
    private void ReleaseHandler()
    {
        if (_tracked.Count == 0 && _answer is null && _handler is not null)
        {
            _handler.Dispose();
            _handler = null;
            navigation.LocationChanged -= OnLocationChanged;
        }
    }

    private bool SamePage(string target) =>
        string.Equals(navigation.ToAbsoluteUri(target).GetLeftPart(UriPartial.Path), new Uri(navigation.Uri).GetLeftPart(UriPartial.Path), StringComparison.Ordinal);

    private sealed class Tracked(UnsavedChanges owner, Func<bool> isChanged, IDisposable tracking) : IDisposable
    {
        public Func<bool> IsChanged => isChanged;

        public IDisposable Tracking => tracking;

        public void Dispose() => owner.Untrack(this);
    }
}
