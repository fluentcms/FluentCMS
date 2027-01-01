using Microsoft.AspNetCore.Components;

namespace FluentCMS.Admin.Forms;

// The question before unsaved changes are left, asked once for a navigation that leaves more than one form, as an entry's
// page with a related entry's panel over it: the first form asks, and the others take its answer.
internal sealed class LeaveQuestion
{
    public Task<bool>? Asking { get; private set; }

    // The answer of a question already open, or null when the caller asks it with its own.
    public Task<bool>? Join(Task<bool> own)
    {
        if (Asking is { IsCompleted: false } open)
        {
            return open;
        }

        Asking = own;
        return null;
    }

    // An address the browser goes to itself: the page goes with it, or stays as it is when the address is a download.
    public static bool LeavesTheAdmin(NavigationManager navigation, string target) =>
        !navigation.ToAbsoluteUri(target).AbsoluteUri.StartsWith(navigation.BaseUri, StringComparison.Ordinal);

    public void End(Task<bool> own)
    {
        if (Asking == own)
        {
            Asking = null;
        }
    }
}
