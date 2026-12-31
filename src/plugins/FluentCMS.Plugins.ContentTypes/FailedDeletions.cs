using FluentCMS.Events;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.ContentTypes;

// Keeps that the job of a deletion failed for good. The retention of jobs removes failed and succeeded ones alike, and a field
// has left the definitions either way, so nothing else would tell a deletion that failed from one that ended.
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
