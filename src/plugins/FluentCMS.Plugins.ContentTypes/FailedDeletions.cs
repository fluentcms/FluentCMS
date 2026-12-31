using FluentCMS.Events;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.ContentTypes;

// Keeps the error of a job of a deletion that failed for good, since the retention removes the job. Whether the deletion has
// ended is told by what is left of its values (ContentTypesService.StateOfAsync).
internal sealed class FailedDeletions(IRuntimeSchema runtime, Deletions deletions) : IOutboxEventHandler<JobDeadLetteredEvent>
{
    public const string Name = "types.failed-deletions";

    public async ValueTask HandleAsync(JobDeadLetteredEvent message, EventDelivery delivery, CancellationToken cancellationToken)
    {
        if (await deletions.ReadAsync(cancellationToken) is not { Count: > 0 } kept
            || (await runtime.ListPurgesAsync(cancellationToken)).FirstOrDefault(purge => purge.JobId == message.JobId) is not { Status: RuntimeSchemaPurgeStatus.Failed } purge
            || kept.Find(deletion => deletion.Id == (purge.FieldId ?? purge.TypeId)) is not { } failed)
        {
            return;
        }

        await deletions.NoteAsync(failed.Id, failed.JobId, deletion => deletion with { Failed = purge.Error ?? message.Error }, cancellationToken);
    }
}
