using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FluentCMS.Admin.Editor;

// The error boundary of an entry panel, which also tells its tile that the panel failed.
public sealed class EntryPanelBoundary : ErrorBoundary
{
    [Parameter]
    public EventCallback OnFailed { get; set; }

    protected override async Task OnErrorAsync(Exception exception)
    {
        await base.OnErrorAsync(exception);
        await OnFailed.InvokeAsync();
    }
}
