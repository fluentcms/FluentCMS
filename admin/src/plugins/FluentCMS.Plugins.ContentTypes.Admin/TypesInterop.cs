using Microsoft.JSInterop;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// The allow-listed user of IJSRuntime of the half (spec 3.1): the file of an export, the shortcut that opens the plan, the
// inputs the browser cannot read, the focus of an element by its id, which may be gone, and the way back in the history.
internal sealed class TypesInterop(IJSRuntime js) : IAsyncDisposable
{
    public const string ModulePath = "./_content/FluentCMS.Plugins.ContentTypes.Admin/types.js";

    // The library gives the focus back to the button of a dialog 25 ms after it closed; what runs after this comes later.
    public const int AfterDialog = 100;

    private static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(2);

    private Task<IJSObjectReference>? module;
    private int failures;

    // False when the module does not load, which leaves the caller to say so.
    public async Task<bool> TryDownloadAsync(string name, string text)
    {
        try
        {
            await (await ModuleAsync()).InvokeVoidAsync("download", name, text);
            return true;
        }
        catch (JSException)
        {
            return false;
        }
    }

    // Until the listener is disposed; null when the module does not load, and the button is then the only way.
    public async ValueTask<IAsyncDisposable?> OnSaveAsync(Func<Task> save)
    {
        var target = DotNetObjectReference.Create(new ShortcutTarget(save));
        try
        {
            return new ShortcutListener(await (await ModuleAsync()).InvokeAsync<IJSObjectReference>("listenForSave", target), target);
        }
        catch (JSException)
        {
            target.Dispose();
            return null;
        }
    }

    // After the dialog that is closing gave the focus back.
    public async Task FocusAfterDialogAsync(string id)
    {
        await Task.Delay(AfterDialog);
        await FocusAsync(id);
    }

    // Not once the module comes late: the user may be typing elsewhere by then.
    public async Task FocusAsync(string id)
    {
        try
        {
            await (await ModuleAsync().WaitAsync(AnswerTime)).InvokeAsync<bool>("focus", id);
        }
        catch (Exception exception) when (exception is JSException or TimeoutException)
        {
        }
    }

    public ValueTask BackAsync() => js.InvokeVoidAsync("history.back");

    // Whether the entry of the history before this one is of the address. False for a browser that does not say.
    public async Task<bool> IsAfterAsync(string address)
    {
        try
        {
            return await (await ModuleAsync().WaitAsync(AnswerTime)).InvokeAsync<bool>("isAfter", address);
        }
        catch (Exception exception) when (exception is JSException or TimeoutException)
        {
            return false;
        }
    }

    // The inputs of these ids whose text the browser cannot read. Null when the module does not load, or not in time.
    public async Task<IReadOnlyList<string>?> UnreadableAsync(string[] ids)
    {
        try
        {
            return await AskAsync().WaitAsync(AnswerTime);
        }
        catch (Exception exception) when (exception is JSException or TimeoutException)
        {
            return null;
        }

        async Task<string[]> AskAsync() => await (await ModuleAsync()).InvokeAsync<string[]?>("unreadable", [ids]) ?? [];
    }

    public async ValueTask DisposeAsync()
    {
        if (module is { IsCompletedSuccessfully: true })
        {
            await (await module).DisposeAsync();
        }
    }

    // A module that failed to load is asked for again by the next call, at another address: a browser may keep the
    // failure of the first until the page is loaded again.
    private Task<IJSObjectReference> ModuleAsync()
    {
        if (module is null or { IsFaulted: true })
        {
            var path = module is null ? ModulePath : $"{ModulePath}?again={++failures}";
            module = js.InvokeAsync<IJSObjectReference>("import", path).AsTask();
        }

        return module;
    }

    internal sealed class ShortcutTarget(Func<Task> save)
    {
        [JSInvokable]
        public Task RunAsync() => save();
    }

    private sealed class ShortcutListener(IJSObjectReference listener, DotNetObjectReference<ShortcutTarget> target) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await listener.InvokeVoidAsync("dispose");
                await listener.DisposeAsync();
            }
            catch (JSException)
            {
                // The page is gone, and its listeners with it.
            }

            target.Dispose();
        }
    }
}
