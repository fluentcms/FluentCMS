using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Admin.Forms;

// The forms behind IUnsavedChanges and the question UnsavedChangesDialog shows for them. Each is also an unsaved form of
// the tab without a draft, for the site switch, the sign-out and the closed tab. The handler is registered only while a
// form is tracked: while there is one, Blazor takes each Back back, asks and goes again (#3395). A form the user left is
// given up until the next page is drawn; one that is still tracked then is of a component Blazor kept, and counts again.
internal sealed class UnsavedChanges(FormDrafts drafts, LeaveQuestion question, NavigationManager navigation, DocumentInterop document, ILogger<UnsavedChanges> logger) : IUnsavedChanges
{
    private IReadOnlyList<Tracked> _tracked = [];
    private IDisposable? _handler;
    private TaskCompletionSource<bool>? _answer;

    // The forms the user chose to leave, until the navigation has happened: another handler may still prevent it.
    private IReadOnlyList<Tracked> _left = [];

    // The forms left and given up, until the next page is drawn.
    private IReadOnlyList<Tracked> _givenUp = [];
    private bool _pageReady;

    public event Action? AskingChanged;

    public bool Asking => _answer is not null;

    public IDisposable Track(Func<bool> isChanged)
    {
        ArgumentNullException.ThrowIfNull(isChanged);
        var tracked = new Tracked(this, isChanged, drafts.TrackUnsaved());
        _tracked = [.. _tracked, tracked];
        _handler ??= navigation.RegisterLocationChangingHandler(OnLocationChanging);
        return tracked;
    }

    public void Answer(bool leave) => _answer?.TrySetResult(leave);

    // The address has changed. Called before anything is drawn for it, so that a page which redirects as it starts is not
    // asked about the forms the user just left.
    public void Moved()
    {
        _pageReady = false;
        GiveUpLeft();
    }

    // The router draws the page of the address next; what is drawn before this is still the page before.
    public void PageReady() => _pageReady = true;

    public void PageDrawn()
    {
        if (!_pageReady)
        {
            return;
        }

        _pageReady = false;
        TrackKept(_givenUp);
        _givenUp = [];
    }

    // A confirmed site switch gives every form up and drops the page; what is still tracked once it has ended stayed, as a
    // form of an overlay does. Not before the end: the switch navigates itself.
    public void SiteSwitched() => TrackKept(_tracked);

    private void TrackKept(IReadOnlyList<Tracked> forms)
    {
        foreach (var form in forms.Where(form => _tracked.Contains(form) && !drafts.Holds(form.Tracking)))
        {
            form.Tracking = drafts.TrackUnsaved();
        }
    }

    private async ValueTask OnLocationChanging(LocationChangingContext context)
    {
        _left = [];

        // A confirmed site switch or sign-out gives the tracking up, so nothing asks about the form any more.
        List<Tracked> changed = [.. _tracked.Where(form => drafts.Holds(form.Tracking) && IsChanged(form))];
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

        if (LeaveQuestion.LeavesTheAdmin(navigation, context.TargetLocation))
        {
            // The browser would ask again as the page goes. A download leaves it here, so the forms stay tracked.
            await document.PassUnloadAsync();
            return;
        }

        _left = changed;
    }

    // Blazor goes on with a navigation whose handler throws, which would lose the changes of every form.
    private bool IsChanged(Tracked form)
    {
        try
        {
            return form.IsChanged();
        }
        catch (Exception exception)
        {
            ShellLog.UnsavedChangesNotRead(logger, exception);
            return true;
        }
    }

    private void GiveUpLeft()
    {
        foreach (var form in _left)
        {
            form.Tracking.Dispose();
        }

        _givenUp = [.. _givenUp, .. _left];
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
        if (_tracked.Count == 0 && _answer is null)
        {
            _handler?.Dispose();
            _handler = null;
        }
    }

    private bool SamePage(string target) =>
        string.Equals(navigation.ToAbsoluteUri(target).GetLeftPart(UriPartial.Path), new Uri(navigation.Uri).GetLeftPart(UriPartial.Path), StringComparison.Ordinal);

    private sealed class Tracked(UnsavedChanges owner, Func<bool> isChanged, IDisposable tracking) : IDisposable
    {
        public Func<bool> IsChanged => isChanged;

        public IDisposable Tracking { get; set; } = tracking;

        public void Dispose() => owner.Untrack(this);
    }
}
