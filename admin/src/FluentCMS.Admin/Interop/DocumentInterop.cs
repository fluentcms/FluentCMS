using FluentCMS.Components;
using Microsoft.JSInterop;

namespace FluentCMS.Admin.Interop;

// The allow-listed user of IJSRuntime for the document (spec 3.1): its lang and dir, its theme, the branding's accent as a
// custom property and its favicon, the return of focus to an opener, the close of a dialog, focus inside a dialog, focus on an element by its id, focus on a panel beside a form, focus on the page's heading, the question of a closed tab with unsaved forms,
// the keyboard shortcuts of a form, and a text put on the clipboard.
internal sealed class DocumentInterop(IJSRuntime js) : IAsyncDisposable
{
    public const string ModulePath = "./_content/FluentCMS.Admin/document.js";

    // The library returns focus 25 ms after a dialog closed (FocusOnPreviousActiveElement in its script); this runs later.
    public const int DialogFocusDelay = 100;

    private Task<IJSObjectReference>? module;

    public async ValueTask SetLanguageAsync(string lang, string dir)
    {
        var document = await Module();
        await document.InvokeVoidAsync("setLanguage", lang, dir);
    }

    // The theme of the component library, which reads it from the document element; null follows the system.
    public async ValueTask SetThemeAsync(FlTheme? theme)
    {
        var document = await Module();
        await document.InvokeVoidAsync("setTheme", theme switch
        {
            FlTheme.Light => "light",
            FlTheme.Dark => "dark",
            _ => null,
        });
    }

    // A custom property on the document element, set through the CSS object model rather than a <style> element, which a
    // strict Content-Security-Policy would block.
    public async ValueTask SetPropertyAsync(string name, string value)
    {
        var document = await Module();
        await document.InvokeVoidAsync("setProperty", name, value);
    }

    // The href of the page's icon link, the built-in one of index.html, which it replaces.
    public async ValueTask SetIconAsync(string href)
    {
        var document = await Module();
        await document.InvokeVoidAsync("setIcon", href);
    }

    // Disposing the handle returns focus to the element that had it, once. The JavaScript reference stays inside this type.
    public async ValueTask<IAsyncDisposable> RememberFocusAsync()
    {
        var document = await Module();
        return new FocusOpener(this, await document.InvokeAsync<IJSObjectReference>("rememberFocus"));
    }

    // A native dialog by its id, if it is open.
    public async ValueTask CloseDialogAsync(string id)
    {
        var document = await Module();
        await document.InvokeVoidAsync("closeDialog", id);
    }

    // An element of an open dialog, when focus is not inside it.
    public async ValueTask FocusInDialogAsync(string dialogId, string elementId)
    {
        var document = await Module();
        await document.InvokeVoidAsync("focusInDialog", dialogId, elementId);
    }

    // An element the library draws without a reference of its own, such as a field's group.
    public async ValueTask FocusAsync(string id)
    {
        var document = await Module();
        await document.InvokeVoidAsync("focusElement", id);
    }

    // The title of what the element with the id holds, or else the first element in it.
    public async ValueTask FocusPanelAsync(string id)
    {
        var document = await Module();
        await document.InvokeVoidAsync("focusPanel", id);
    }

    // On a route change, and after a drawer closed on one (spec 4.18). A dialog of the component library gives focus back to
    // its opener on a timer once it has closed, so after a dialog the heading is focused once that timer has run.
    public async ValueTask FocusHeadingAsync(bool afterDialog = false)
    {
        var document = await Module();
        await document.InvokeVoidAsync("focusHeading", afterDialog ? DialogFocusDelay : 0);
    }

    // Whether the browser took the text onto the clipboard, which it may refuse.
    public async ValueTask<bool> CopyTextAsync(string text)
    {
        var document = await Module();
        return await document.InvokeAsync<bool>("copyText", text);
    }

    // Whether the browser runs on an Apple platform, where the command key is ⌘ rather than Ctrl; false when it cannot be read.
    public async ValueTask<bool> IsApplePlatformAsync()
    {
        try
        {
            var document = await Module();
            return await document.InvokeAsync<bool>("isApplePlatform");
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException)
        {
            return false;
        }
    }

    // While on, closing or reloading the tab asks first (beforeunload); the browser words the question.
    public async ValueTask GuardUnloadAsync(bool on)
    {
        var document = await Module();
        await document.InvokeVoidAsync("guardUnload", on);
    }

    // The user has answered for the navigation that comes next, so the browser does not ask about that one.
    public async ValueTask PassUnloadAsync()
    {
        var document = await Module();
        await document.InvokeVoidAsync("passUnload");
    }

    // Ctrl or Cmd with S, or with Shift and Enter, and ? outside a text field, until the handle is disposed. The browser's own
    // action of the keys, such as saving the page, is prevented.
    public async ValueTask<IAsyncDisposable> ListenForShortcutsAsync(Func<FormShortcut, Task> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var document = await Module();
        var target = DotNetObjectReference.Create(new ShortcutTarget(run));
        try
        {
            return new DocumentListener(await document.InvokeAsync<IJSObjectReference>("listenForShortcuts", target), target);
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    // Until the handle is disposed, each time the tab is hidden, as before it closes or when the user turns to another.
    public async ValueTask<IAsyncDisposable> ListenForHiddenAsync(Func<Task> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var document = await Module();
        var target = DotNetObjectReference.Create(new HiddenTarget(run));
        try
        {
            return new DocumentListener(await document.InvokeAsync<IJSObjectReference>("listenForHidden", target), target);
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (module is not null)
        {
            await (await module).DisposeAsync();
        }
    }

    private Task<IJSObjectReference> Module() => module ??= js.InvokeAsync<IJSObjectReference>("import", ModulePath).AsTask();

    private async ValueTask ReturnFocusAsync(IJSObjectReference opener)
    {
        try
        {
            var document = await Module();
            await document.InvokeVoidAsync("returnFocus", opener);
        }
        finally
        {
            await opener.DisposeAsync();
        }
    }

    private sealed class FocusOpener(DocumentInterop document, IJSObjectReference opener) : IAsyncDisposable
    {
        private bool returned;

        public async ValueTask DisposeAsync()
        {
            if (returned)
            {
                return;
            }

            returned = true;
            await document.ReturnFocusAsync(opener);
        }
    }

    internal sealed class ShortcutTarget(Func<FormShortcut, Task> run)
    {
        [JSInvokable]
        public Task RunAsync(string command) => command switch
        {
            "save" => run(FormShortcut.Save),
            "publish" => run(FormShortcut.Publish),
            "help" => run(FormShortcut.Help),
            _ => Task.CompletedTask,
        };
    }

    internal sealed class HiddenTarget(Func<Task> run)
    {
        [JSInvokable]
        public Task RunAsync() => run();
    }

    private sealed class DocumentListener(IJSObjectReference listener, IDisposable target) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await listener.InvokeVoidAsync("dispose");
                await listener.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // The page is gone, and its listener with it.
            }
            finally
            {
                target.Dispose();
            }
        }
    }
}

internal enum FormShortcut
{
    Save,
    Publish,
    Help,
}
