using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace FluentCMS.Admin.Interop;

// The allow-listed user of IJSRuntime for the preview frame (spec 4.12): the messages its window posts, handed on as the
// origin and the JSON they came with, each load of the frame, the admin's messages to it, which the browser delivers only to
// the origin named, and the form that posts the preview token into it.
internal sealed class PreviewInterop(IJSRuntime js) : IAsyncDisposable
{
    public const string ModulePath = "./_content/FluentCMS.Admin/preview.js";

    private Task<IJSObjectReference>? module;

    // Until the handle is disposed. A message from another window than that of the pane's frame is never handed on.
    public async ValueTask<IAsyncDisposable> ListenAsync(ElementReference pane, Func<string, string, Task> receive, Func<Task> loaded, Func<Task> blocked)
    {
        ArgumentNullException.ThrowIfNull(receive);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(blocked);
        var preview = await Module();
        var target = DotNetObjectReference.Create(new MessageTarget(receive, loaded, blocked));
        try
        {
            return new Listener(await preview.InvokeAsync<IJSObjectReference>("listen", pane, target), target);
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    public async ValueTask PostAsync(ElementReference pane, string origin, string message)
    {
        var preview = await Module();
        await preview.InvokeVoidAsync("post", pane, origin, message);
    }

    // False when the pane has no frame to post into.
    public async ValueTask<bool> SubmitAsync(ElementReference pane, string url, string field, string value)
    {
        var preview = await Module();
        return await preview.InvokeAsync<bool>("submit", pane, url, field, value);
    }

    public async ValueTask DisposeAsync()
    {
        if (module is { IsFaulted: false })
        {
            await (await module).DisposeAsync();
        }
    }

    // Imported again after a failure, so that Reload can post the token once the module is there.
    private Task<IJSObjectReference> Module() =>
        module is null or { IsFaulted: true } ? module = js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask() : module;

    internal sealed class MessageTarget(Func<string, string, Task> receive, Func<Task> loaded, Func<Task> blocked)
    {
        [JSInvokable]
        public Task ReceiveAsync(string origin, string message) => receive(origin, message);

        // The frame loaded a page, the admin's or one the page navigated to.
        [JSInvokable]
        public Task LoadedAsync() => loaded();

        // The page's policy did not let a form be posted, which the frame's is the only one of the admin to another origin.
        [JSInvokable]
        public Task BlockedAsync() => blocked();
    }

    private sealed class Listener(IJSObjectReference listener, DotNetObjectReference<MessageTarget> target) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await listener.InvokeVoidAsync("dispose");
                await listener.DisposeAsync();
            }
            catch (Exception exception) when (exception is JSDisconnectedException or JSException)
            {
                // The page or the module is gone, and the listener with it.
            }
            finally
            {
                target.Dispose();
            }
        }
    }
}
