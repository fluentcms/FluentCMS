using System.Diagnostics.CodeAnalysis;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Admin.Content;

// The entry form lives in FluentCMS.Admin.Editor, which the app lists as BlazorWebAssemblyLazyLoad and this assembly does not
// reference, so the first form loads it and finds the form by name (spec 2.6, 7). It is loaded once per page load; a load
// that failed is not kept, so the next form, or Try again, loads it anew.
internal sealed class EditorAssembly(IAdminAssemblyLoader loader, ILogger<EditorAssembly> logger)
{
    public const string AssemblyName = "FluentCMS.Admin.Editor";
    public const string FormName = "FluentCMS.Admin.Editor.ContentForm";

    private Task<Type?>? _loading;

    // Raised once the form is loaded, so that every form that failed draws it, not only the one whose Try again loaded it.
    public event Action? Loaded;

    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
    public Type? Form { get; private set; }

    public Task<Type?> LoadAsync()
    {
        if (Form is not null)
        {
            return Task.FromResult<Type?>(Form);
        }

        // A load that ended at once has cleared the field already, and is not kept.
        var loading = _loading ?? LoadOnceAsync();
        if (!loading.IsCompleted)
        {
            _loading = loading;
        }

        return loading;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "FluentCMS.Admin.Editor is not trimmable, so the app's partial trimming keeps the form whole.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "FluentCMS.Admin.Editor is not trimmable, so the app's partial trimming keeps the form whole.")]
    private async Task<Type?> LoadOnceAsync()
    {
        try
        {
            var form = (await loader.LoadAsync(AssemblyName, CancellationToken.None)).GetType(FormName, throwOnError: true)!;
            if (!typeof(IComponent).IsAssignableFrom(form) || !typeof(IEntryForm).IsAssignableFrom(form))
            {
                throw new InvalidOperationException($"{FormName} is not the entry form.");
            }

            Form = form;
            Loaded?.Invoke();
            return form;
        }
#pragma warning disable CA1031 // Whatever stops the assembly from loading, the form shows its error state with a retry.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ShellLog.EditorNotLoaded(logger, exception);
            return null;
        }
        finally
        {
            _loading = null;
        }
    }
}

// What the side panel of an entry asks of the form it holds.
internal interface IEntryForm
{
    bool HasUnsavedChanges { get; }

    RenderFragment PanelFoot { get; }

    Task DiscardChangesAsync();

    // Sends the last changes to the server, which keeps them as the user types, and answers whether it holds every one, so
    // that closing the form loses nothing.
    Task<bool> KeepChangesAsync();
}
