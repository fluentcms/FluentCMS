using FluentCMS.Components;
using FluentCMS.Admin.Interop;

namespace FluentCMS.Admin.Shell;

// The theme the user chose, which AdminApp sets on the document for the component library when it changes. Without a choice
// it is null and the library follows the system; the choice is kept in the browser.
internal sealed class ShellTheme(IThemeStorage storage)
{
    private bool _chosen;

    public FlTheme? Mode { get; private set; }

    public event Action? Changed;

    // At start; a choice made before the stored one is read wins.
    public async Task RestoreAsync()
    {
        var stored = await storage.ReadAsync();
        if (!_chosen)
        {
            Apply(stored);
        }
    }

    public async Task ChooseAsync(FlTheme? mode)
    {
        _chosen = true;
        Apply(mode);
        await storage.WriteAsync(mode);
    }

    private void Apply(FlTheme? mode)
    {
        if (Mode == mode)
        {
            return;
        }

        Mode = mode;
        Changed?.Invoke();
    }
}
