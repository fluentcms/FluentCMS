using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Localization;
using FluentCMS.Sites;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Plugins.Workflows;

// Reads an entry as another admin user would now, with the roles the user has now: before the entry is assigned to the user
// or named to it in an email. It answers whether the user may read it, and nothing else is done as that user.
internal sealed class WorkflowReader(IServiceScopeFactory scopes, IOperationContextAccessor operations, TimeProvider time)
{
    // What a token of the admin has.
    private static readonly KeyValuePair<string, string>[] Claims = [KeyValuePair.Create("scope", "management")];

    public async Task<ReadableDraft?> AsUserAsync(DirectoryUser user, WorkflowSubject subject, SiteId site, CancellationToken cancellationToken)
    {
        // A scope of its own, since the services of one are of one caller.
        await using var scope = scopes.CreateAsyncScope();
        var labels = scope.ServiceProvider.GetRequiredService<WorkflowLabels>();
        var before = operations.Current;
        try
        {
            var locale = await labels.ContentLocaleAsync(subject.Locale, site, cancellationToken);
            operations.Current = new OperationContext(new Principal(PrincipalKind.AdminUser, user.Id, user.DisplayName, Claims), Origin.Job, site, locale, ClientId: null, before?.CorrelationId ?? Guid.CreateVersion7().ToString(), time.GetUtcNow());
            return (await labels.ReadAsync(subject.Type, subject.Locale, site, [subject.Id], cancellationToken)).GetValueOrDefault(subject.Id);
        }
        catch (ValidationException)
        {
            return null;
        }
        finally
        {
            operations.Current = before;
        }
    }
}
