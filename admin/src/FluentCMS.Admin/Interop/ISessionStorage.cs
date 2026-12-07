namespace FluentCMS.Admin.Interop;

// The tab's sessionStorage: what the sign-in keeps across the redirects of one tab and nothing beyond it (AQ3). The browser
// clears it when the tab closes, and another tab never sees it.
internal interface ISessionStorage
{
    ValueTask<string?> GetAsync(string key);

    ValueTask SetAsync(string key, string value);

    ValueTask RemoveAsync(string key);
}

// The browser refused the tab's sessionStorage, as some privacy settings do: the admin cannot sign in without it (spec 2.4).
internal class TabStorageRefusedException(Exception innerException, string message = "The browser refused the tab's sessionStorage.")
    : Exception(message, innerException);

// The tab's sessionStorage has no room left for a write, as for a large draft: the storage works, and what was written before
// stays. The write is refused all the same, so every handler of a refusal takes it, and the log names it apart.
internal sealed class TabStorageFullException(Exception innerException)
    : TabStorageRefusedException(innerException, "The tab's sessionStorage is full.");
