using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace FluentCMS.Plugins.Workflows.Admin;

// The allow-listed user of IJSRuntime of the half (spec 3.1): the window that comes back into view, and the
// focus of an element that may be gone.
internal sealed class WindowInterop(IJSRuntime js) : IAsyncDisposable
{
    public const string ModulePath = "./_content/FluentCMS.Plugins.Workflows.Admin/window.js";

    // The library gives the focus back to the button of a dialog 25 ms after it closed; what runs after this comes later.
    public const int AfterDialog = 100;

    private Task<IJSObjectReference>? module;

    // Until the listener is disposed; null when the module does not load, and the page is then read again when it is opened.
    public async ValueTask<IAsyncDisposable?> OnReturnAsync(Func<Task> returned)
    {
        var target = DotNetObjectReference.Create(new ReturnTarget(returned));
        try
        {
            var window = await (module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask());
            return new ReturnListener(await window.InvokeAsync<IJSObjectReference>("listen", target), target);
        }
        catch (JSException)
        {
            target.Dispose();
            return null;
        }
    }

    // Without the scroll for an element that is in view and may be longer than the window, as a list.
    public static async ValueTask TryFocusAsync(ElementReference element, bool preventScroll = false)
    {
        try
        {
            await element.FocusAsync(preventScroll);
        }
        catch (Exception exception) when (exception is JSException or InvalidOperationException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (module is { IsCompletedSuccessfully: true })
        {
            await (await module).DisposeAsync();
        }
    }

    internal sealed class ReturnTarget(Func<Task> returned)
    {
        [JSInvokable]
        public Task ReturnedAsync() => returned();
    }

    private sealed class ReturnListener(IJSObjectReference listener, DotNetObjectReference<ReturnTarget> target) : IAsyncDisposable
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
