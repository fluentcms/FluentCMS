using FluentCMS.Content;

namespace FluentCMS.Plugins.Workflows;

// Asks the content service whether the caller may update an entry, with its row rule and its locales, by a write based on a
// version that no entry has: the service answers the conflict only once it would have let the caller write.
internal sealed class EntryUpdateRule(IContentService content)
{
    public async Task<bool> AllowsAsync(WorkflowEntry entry, CancellationToken cancellationToken)
    {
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
