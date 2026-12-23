using FluentCMS.Content;

namespace FluentCMS.Plugins.Workflows;

// Whether the caller of the current operation may update an entry, with its row rule and its locales.
internal sealed class EntryUpdateRule(IContentService content, EntryLocales locales)
{
    // The entry must be one the caller was let read.
    public async Task<bool> AllowsAsync(WorkflowEntry entry, CancellationToken cancellationToken)
    {
        if (await locales.UpdatesAllAsync(entry.Subject.Type, cancellationToken))
        {
            return true;
        }

        try
        {
            await RequireAsync(entry, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is ContentAccessDeniedException or EntryNotFoundException)
        {
            return false;
        }
    }

    // Asks the content service by a write based on a version that no entry has: it answers the conflict only once it would
    // have let the caller write.
    public async Task RequireAsync(WorkflowEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            await content.RestoreVersionAsync(entry.Subject.Type, entry.Subject.Id, entry.Version, new LocaleWriteOptions { Locale = entry.Asked, ExpectedVersion = 0 }, cancellationToken);
        }
        catch (VersionConflictException)
        {
            return;
        }

        throw new InvalidOperationException("The content service wrote an entry for a version it does not have.");
    }
}
