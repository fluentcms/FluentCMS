using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Forms;

namespace FluentCMS.Admin.Editor;

// Keeps the unsaved changes of one form on the server while the user types (ADR 0015): two seconds after the last change, at
// least every ten seconds, and at once when asked to. One request runs at a time. Where the server has no autosave, or the
// form is open elsewhere, it stops, and the form keeps its changes as it does without one.
// Every call and the timer's work run on the form's dispatcher, so nothing here is locked.
internal sealed class EntryAutosave : IDisposable
{
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(10);

    // A save waits for the request under way, so none may hang.
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private const int MostSent = 10;

    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LastRetry = TimeSpan.FromSeconds(60);

    private readonly ManagementClient _client;
    private readonly TimeProvider _time;
    private readonly Func<(int BaseVersion, JsonObject Fields)> _capture;
    private readonly Action _changed;
    private readonly ITimer _timer;

    // What was sent since the last answer: a write whose answer was lost is found on the server as one of these.
    private readonly List<JsonObject> _sent = [];

    private FormDraftKey _key;
    private string _tag = AutosaveRead.NoTag;
    private Task _turn = Task.CompletedTask;
    private DateTimeOffset? _firstUnkept;
    private DateTimeOffset? _notBefore;
    private TimeSpan _retry = FirstRetry;
    private int _typed;
    private int _kept;
    private bool _off;
    private bool _held;
    private bool _disposed;

    public EntryAutosave(ManagementClient client, TimeProvider time, FormDraftKey key, Func<(int BaseVersion, JsonObject Fields)> capture, Func<Func<Task>, Task> dispatch, Action changed)
    {
        (_client, _time, _key, _capture, _changed) = (client, time, key, capture, changed);
        _timer = time.CreateTimer(_ => _ = dispatch(() => _disposed ? Task.CompletedTask : InTurnAsync(SendAsync)), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    // Whether it writes at all: not while the user has a question to answer first.
    public bool Active => !_off && !Elsewhere && !Waiting;

    // The user has the form open in another tab or on another device, whose changes the server keeps now.
    public bool Elsewhere { get; private set; }

    // What the server holds is not the form's, and the user was asked which to go on with.
    public bool Waiting { get; private set; }

    public bool Failing { get; private set; }

    public DateTimeOffset? KeptAt { get; private set; }

    // The entry has a newer version than the one the changes were made on, as the last answer said it.
    public bool Outdated { get; private set; }

    public bool AllKept => Active && _typed == _kept;

    public FormDraftKey Key => _key;

    // What the server keeps for the form. With none, or a server that does not answer it, there is nothing to restore; the
    // latter also stops the autosave of this form, since a write could not tell what it replaces.
    public async Task<AutosaveRead?> ReadAsync()
    {
        try
        {
            using var limit = new CancellationTokenSource(RequestTimeout, _time);
            var read = await _client.GetAutosaveAsync(_key, limit.Token);
            _tag = read?.EntityTag ?? AutosaveRead.NoTag;
            return read;
        }
        catch (Exception exception) when (IsFailure(exception))
        {
            _off = true;
            return null;
        }
    }

    // The form shows these changes, which are those the server keeps.
    public void Took(AutosaveRead read)
    {
        (Waiting, KeptAt, _kept) = (false, read.Answer.UpdatedAt, _typed);
        Outdated = read.Answer.CurrentVersion > read.Answer.BaseVersion;
    }

    public void Wait() => Waiting = true;

    // The user chose the form's own changes, which replace the ones the server keeps.
    public void Replace()
    {
        Waiting = false;
        Changed();
    }

    public void Changed()
    {
        _typed++;
        _firstUnkept ??= _time.GetUtcNow();
        Schedule();
    }

    // Sends what is not kept yet, and answers whether every change is kept.
    public async Task<bool> FlushAsync()
    {
        while (Active && !_held && !_disposed && _typed != _kept)
        {
            if (!await InTurnAsync(SendAsync))
            {
                return false;
            }
        }

        return AllKept;
    }

    // Before a save: the request under way ends, and none starts until the save is done. The wait has a limit, since what
    // follows the save takes its turn after the request in any case.
    public async Task HoldAsync()
    {
        _held = true;
        Stop();
        await Task.WhenAny(_turn, Task.Delay(RequestTimeout, _time));
    }

    // The save was not done, and the changes are as they were.
    public void Release()
    {
        _held = false;
        Schedule();
    }

    // The save was not done and the form is left, so these are the last the server can keep of its changes.
    public async Task KeepLastAsync((int BaseVersion, JsonObject Fields) changes)
    {
        if (changes.Fields.Count > 0)
        {
            await InTurnAsync(() => SendAsync(changes));
        }
    }

    // The save is done. What the server kept is removed, or replaced when the user typed while the save ran, which is then
    // based on the new version and, after a create, belongs to the new entry.
    public async Task SavedAsync(FormDraftKey key, bool typedMeanwhile)
    {
        _held = false;
        if (!typedMeanwhile)
        {
            _kept = _typed;
        }

        if (key == _key && (Waiting || Elsewhere))
        {
            return;
        }

        var (old, asked) = (_key, Waiting || Elsewhere);
        if (key != old)
        {
            await InTurnAsync(async () =>
            {
                if (!asked)
                {
                    await RemoveAsync(old);
                }

                (_key, _tag, Waiting, Elsewhere) = (key, AutosaveRead.NoTag, false, false);
                _sent.Clear();
                return true;
            });
        }
        else if (!typedMeanwhile)
        {
            await InTurnAsync(() => RemoveAsync(old));
        }

        // A change typed while the removal ran counts as one too.
        if (typedMeanwhile || _typed != _kept)
        {
            Changed();
        }
    }

    // The user gave the changes up. Answers false when the server could not be told, and still keeps them.
    public Task<bool> DiscardAsync()
    {
        _kept = _typed;
        Stop();
        return Waiting || Elsewhere ? Task.FromResult(true) : InTurnAsync(() => RemoveAsync(_key));
    }

    // The text the user was offered and does not want.
    public async Task<bool> DiscardOfferedAsync()
    {
        if (!await InTurnAsync(() => RemoveAsync(_key)))
        {
            return false;
        }

        Waiting = false;
        if (_typed != _kept)
        {
            Schedule();
        }

        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }

    private void Schedule()
    {
        if (!Active || _held || _disposed || _typed == _kept)
        {
            return;
        }

        var now = _time.GetUtcNow();
        var due = now + Pause;
        if (_firstUnkept is { } first && first + Longest < due)
        {
            due = first + Longest;
        }

        if (_notBefore is { } later && later > due)
        {
            due = later;
        }

        _timer.Change(due > now ? due - now : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    private void Stop()
    {
        if (!_disposed)
        {
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private Task<bool> SendAsync() => SendAsync(null);

    private async Task<bool> InTurnAsync(Func<Task<bool>> work)
    {
        var before = _turn;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _turn = done.Task;
        await before;
        try
        {
            return await work();
        }
        finally
        {
            done.SetResult();
        }
    }

    // A turn may come after the form moved to another entry, whose values are not this autosave's; it sends only what it was
    // given then.
    private async Task<bool> SendAsync((int BaseVersion, JsonObject Fields)? last)
    {
        if (!Active || (last is null && (_held || _disposed || _typed == _kept)))
        {
            return AllKept;
        }

        Stop();
        var sending = _typed;
        var (baseVersion, fields) = last ?? _capture();
        _firstUnkept = null;
        try
        {
            if (await PutAsync(baseVersion, fields) is not { } kept)
            {
                Elsewhere = true;
                return false;
            }

            (_tag, KeptAt, _kept) = (kept.EntityTag, kept.Answer.UpdatedAt, sending);
            (Failing, _notBefore, _retry) = (false, null, FirstRetry);
            Outdated = kept.Answer.CurrentVersion > baseVersion;
            _sent.Clear();
            return true;
        }
        catch (Exception exception) when (IsFailure(exception))
        {
            var status = (exception as ApiProblemException)?.Problem.Status;
            _off = status is (int)HttpStatusCode.NotFound or (int)HttpStatusCode.Forbidden or (int)HttpStatusCode.MethodNotAllowed;
            Failing = !_off;
            _notBefore = _time.GetUtcNow() + _retry;
            _retry = _retry * 2 < LastRetry ? _retry * 2 : LastRetry;

            // What the server refused as it is, such as a text over its limit, waits for the next change.
            if (status is null or >= 500 or (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.TooManyRequests)
            {
                Schedule();
            }

            return false;
        }
        finally
        {
            // Typed while the request ran.
            if (_typed != sending)
            {
                _firstUnkept ??= _time.GetUtcNow();
                Schedule();
            }

            if (!_disposed)
            {
                _changed();
            }
        }
    }

    // A 412 says that the tag is not the one the server has: it lost the text to a removal or the retention, it took a write
    // of this form whose answer was lost, or another tab wrote. Only the last one ends the autosave, as a null.
    private async Task<AutosaveRead?> PutAsync(int baseVersion, JsonObject fields)
    {
        if (_sent.Count == 0 || !JsonNode.DeepEquals(_sent[^1], fields))
        {
            _sent.Add(fields);
        }

        if (_sent.Count > MostSent)
        {
            _sent.RemoveAt(0);
        }

        try
        {
            return await WriteAsync(baseVersion, fields);
        }
        catch (ApiProblemException exception) when (exception.Problem.Status == (int)HttpStatusCode.PreconditionFailed)
        {
        }

        using var limit = new CancellationTokenSource(RequestTimeout, _time);
        var held = await _client.GetAutosaveAsync(_key, limit.Token);
        if (held is not null && !_sent.Exists(sent => Holds(sent, held.Answer.Fields)))
        {
            return null;
        }

        _tag = held?.EntityTag ?? AutosaveRead.NoTag;
        try
        {
            return await WriteAsync(baseVersion, fields);
        }
        catch (ApiProblemException exception) when (exception.Problem.Status == (int)HttpStatusCode.PreconditionFailed)
        {
            return null;
        }
    }

    private async Task<AutosaveRead> WriteAsync(int baseVersion, JsonObject fields)
    {
        using var limit = new CancellationTokenSource(RequestTimeout, _time);
        return await _client.KeepAutosaveAsync(_key, baseVersion, fields, _tag, limit.Token);
    }

    // The server leaves out what the user may not write or read, so what it keeps may be less than what was sent.
    private static bool Holds(JsonObject sent, JsonObject? kept) =>
        kept is null || kept.All(field => sent.TryGetPropertyValue(field.Key, out var value) && JsonNode.DeepEquals(value, field.Value));

    private async Task<bool> RemoveAsync(FormDraftKey key)
    {
        if (!_off && (_tag != AutosaveRead.NoTag || _sent.Count > 0))
        {
            try
            {
                using var limit = new CancellationTokenSource(RequestTimeout, _time);
                try
                {
                    await _client.RemoveAutosaveAsync(key, _tag, limit.Token);
                }
                catch (ApiProblemException exception) when (exception.Problem.Status == (int)HttpStatusCode.PreconditionFailed && _sent.Count > 0)
                {
                    // It may be a write of this form whose answer was lost.
                    if (await _client.GetAutosaveAsync(key, limit.Token) is { } held && _sent.Exists(sent => Holds(sent, held.Answer.Fields)))
                    {
                        await _client.RemoveAutosaveAsync(key, held.EntityTag, limit.Token);
                    }
                }
            }
            catch (ApiProblemException exception) when (exception.Problem.Status is (int)HttpStatusCode.PreconditionFailed or (int)HttpStatusCode.NotFound)
            {
                // Another tab wrote since, whose text stays, or the entry is gone with it.
            }
            catch (Exception exception) when (IsFailure(exception))
            {
                return false;
            }
        }

        _tag = AutosaveRead.NoTag;
        _sent.Clear();
        (KeptAt, Failing, Outdated, _notBefore, _retry) = (null, false, false, null, FirstRetry);
        return true;
    }

    private static bool IsFailure(Exception exception) =>
        exception is ApiProblemException or HttpRequestException or OperationCanceledException or JsonException;
}
