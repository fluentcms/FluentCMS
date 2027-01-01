using FluentCMS.Content;

namespace FluentCMS.Plugins.Workflows;

// Whether the caller of the current operation may update an entry, with its row rule and its locales.
internal sealed class EntryUpdateRule(IContentService content, EntryLocales locales)
{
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

    public Task RequireAsync(WorkflowEntry entry, CancellationToken cancellationToken) =>
        content.RequireUpdateAsync(entry.Subject.Type, entry.Subject.Id, new LocaleOptions { Locale = entry.Asked }, cancellationToken);
}
