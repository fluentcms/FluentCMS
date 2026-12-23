using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Sites;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Plugins.Workflows;

// Reads an entry as another admin user would now, with the roles the user has now: before the entry is assigned to the user
// or named to it in an email. It answers what the user may do with the entry, and changes nothing as that user.
internal sealed class WorkflowReader(IServiceScopeFactory scopes, IOperationContextAccessor operations, TimeProvider time)
{
    // What a token of the admin has.
    private static readonly KeyValuePair<string, string>[] Claims = [KeyValuePair.Create("scope", "management")];

    // Null when there is no locale in which the user may read the entry, and update it too where that is asked.
    public async Task<ReadableDraft?> AsUserAsync(DirectoryUser user, WorkflowSubject subject, SiteId site, bool update, CancellationToken cancellationToken)
    {
        // A scope of its own, since the services of one are of one caller.
        await using var scope = scopes.CreateAsyncScope();
        var locales = scope.ServiceProvider.GetRequiredService<EntryLocales>();
        if (await locales.OfAsync(subject.Type, subject.Locale, site, cancellationToken) is not [var first, ..])
        {
            return null;
        }

        var before = operations.Current;
        try
        {
            operations.Current = new OperationContext(new Principal(PrincipalKind.AdminUser, user.Id, user.DisplayName, Claims), Origin.Job, site, first, ClientId: null, before?.CorrelationId ?? Guid.CreateVersion7().ToString(), time.GetUtcNow());
            var labels = scope.ServiceProvider.GetRequiredService<WorkflowLabels>();
            var updates = scope.ServiceProvider.GetRequiredService<EntryUpdateRule>();
            foreach (var locale in await locales.OfCallerAsync(subject.Type, subject.Locale, site, update, cancellationToken))
            {
                if (await labels.ReadAsync(subject, locale, cancellationToken) is { } draft
                    && (!update || await updates.AllowsAsync(new WorkflowEntry(subject, draft.Version, locale), cancellationToken)))
                {
                    return draft;
                }
            }

            return null;
        }
        finally
        {
            operations.Current = before;
        }
    }
}
