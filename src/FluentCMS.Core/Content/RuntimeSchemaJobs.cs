using FluentCMS.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Jobs;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Content;

// Version is that of the definitions the job was made with, which the instance that runs it must have.
internal sealed record FieldPurgePayload(string TypeId, string FieldId, long Version);

internal sealed record TypePurgePayload(string TypeId, long Version);

internal sealed record RestoredValuesPayload(IReadOnlyList<string> TypeIds, long Version);

// A scope for the entries of types that may be retired, on the definitions in force.
internal sealed class RuntimeSchemaWork(IServiceScopeFactory scopes, RuntimeSchemaKeeper keeper, SchemaAccessor schemas)
{
    // Long, since one pass goes over every entry. A pass that is cut off starts again and finds less to do.
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromHours(1);

    public async Task<AsyncServiceScope> BeginAsync(long version, CancellationToken cancellationToken)
    {
        await keeper.RefreshAsync(cancellationToken);
        if (keeper.Version < version)
        {
            throw new InvalidOperationException($"This instance has version {keeper.Version} of the types defined at run time and the job needs version {version}; it runs again.");
        }

        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeSchema>().Use(SchemaModelFactory.WithRetiredTypes(schemas.Current));
        return scope;
    }
}

// Removes the values of a field that was deleted for good, from the draft and the published rows. A save that read an entry
// before the job wrote it may write a value back, so the job runs again until it finds none.
internal sealed class FieldPurgeJob(RuntimeSchemaWork work, IJobScheduler scheduler, RuntimeSchemaTimes times, TimeProvider time, ILogger<FieldPurgeJob> logger) : IJob<FieldPurgePayload>
{
    public const string Type = "schema.field.purge";

    public async Task ExecuteAsync(FieldPurgePayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);

        await using var scope = await work.BeginAsync(payload.Version, context.CancellationToken);
        var walk = new DocumentWalk(scope.ServiceProvider.GetRequiredService<SchemaModel>());

        // A type that is gone took the values with it. A field that is there is not one that was deleted.
        if (walk.FindById(payload.TypeId) is not { } owner || owner.DeclaredFields.Any(field => field.Id == payload.FieldId))
        {
            return;
        }

        var found = await scope.ServiceProvider.GetRequiredService<DocumentUpkeep>().RunAsync(
            walk.HoldersOf(owner),
            (type, data) =>
            {
                var removed = false;
                walk.Visit(type, data, (holder, item, _) => removed |= holder == owner && item.Remove(payload.FieldId));
                return removed;
            },
            path => path.Split('.').Contains(payload.FieldId),
            context.CancellationToken);
        RuntimeSchemaJobLog.FieldPurged(logger, payload.FieldId, owner.Name, found);
        if (found > 0)
        {
            await scheduler.ScheduleAsync<FieldPurgeJob, FieldPurgePayload>(payload, time.GetUtcNow() + times.PurgeDelay, cancellationToken: context.CancellationToken);
        }
    }
}

// Deletes the entries of a type that was deleted for good, or takes a block out of every entry, and then lets go of the type.
// The entries go through the content service, as a purge by hand does.
internal sealed class TypePurgeJob(RuntimeSchemaWork work, IJobScheduler scheduler, RuntimeSchemaTimes times, IOperationContextAccessor accessor, TimeProvider time, ILogger<TypePurgeJob> logger) : IJob<TypePurgePayload>
{
    public const string Type = "schema.type.purge";

    private const int PageSize = 100;

    public async Task ExecuteAsync(TypePurgePayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);

        var cancellationToken = context.CancellationToken;
        await using var scope = await work.BeginAsync(payload.Version, cancellationToken);
        var walk = new DocumentWalk(scope.ServiceProvider.GetRequiredService<SchemaModel>());
        if (walk.FindById(payload.TypeId) is not { Purging: true } type)
        {
            return;
        }

        int found;
        if (type.Kind == SchemaTypeKind.Block)
        {
            found = await scope.ServiceProvider.GetRequiredService<DocumentUpkeep>()
                .RunAsync(walk.WithRoomForBlocks(), (holder, data) => walk.RemoveBlocks(holder, data, type.Name), null, cancellationToken);
        }
        else
        {
            found = await PurgeEntriesAsync(scope.ServiceProvider, type, context);
        }

        RuntimeSchemaJobLog.TypePurged(logger, type.Name, found);
        if (found > 0)
        {
            await scheduler.ScheduleAsync<TypePurgeJob, TypePurgePayload>(payload, time.GetUtcNow() + times.PurgeDelay, cancellationToken: cancellationToken);
            return;
        }

        await scope.ServiceProvider.GetRequiredService<RuntimeSchema>().ForgetTypeAsync(payload.TypeId, cancellationToken);
    }

    private async Task<int> PurgeEntriesAsync(IServiceProvider services, SchemaType type, JobContext context)
    {
        var database = services.GetRequiredService<CmsDbContext>();
        var content = services.GetRequiredService<ContentService>();
        var name = type.Name;
        var purged = 0;
        while (true)
        {
            var page = await database.Documents.IgnoreQueryFilters().AsNoTracking()
                .Where(document => document.Type == name)
                .Select(document => new { document.DocumentId, document.SiteId, IsTrashed = document.DeletedAt != null })
                .Distinct()
                .OrderBy(entry => entry.DocumentId)
                .Take(PageSize)
                .ToListAsync(context.CancellationToken);
            if (page.Count == 0)
            {
                return purged;
            }

            foreach (var entry in page)
            {
                var site = entry.SiteId is { } owner ? new SiteId(owner) : context.Operation.Site;
                using (SystemOperation.Begin(accessor, time, Origin.Job, site, correlationId: context.Operation.CorrelationId))
                {
                    if (!entry.IsTrashed)
                    {
                        await content.DeleteAsync(name, entry.DocumentId, context.CancellationToken);
                    }

                    await content.PurgeAsync(name, entry.DocumentId, context.CancellationToken);
                    purged++;
                }
            }
        }
    }
}

// Brings what was restored back into the references and the status of the entries that hold it.
internal sealed class RestoredValuesJob(RuntimeSchemaWork work) : IJob<RestoredValuesPayload>
{
    public const string Type = "schema.values.restored";

    public async Task ExecuteAsync(RestoredValuesPayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);

        await using var scope = await work.BeginAsync(payload.Version, context.CancellationToken);
        var walk = new DocumentWalk(scope.ServiceProvider.GetRequiredService<SchemaModel>());
        await scope.ServiceProvider.GetRequiredService<DocumentUpkeep>()
            .RunAsync([.. payload.TypeIds.Select(walk.FindById).OfType<SchemaType>()], null, null, context.CancellationToken);
    }
}

internal static partial class RuntimeSchemaJobLog
{
    [LoggerMessage(EventId = 9428, Level = LogLevel.Information, Message = "Removed the values of the deleted field {Field} of {Type} from {Entries} entries.")]
    public static partial void FieldPurged(ILogger logger, string field, string type, int entries);

    [LoggerMessage(EventId = 9429, Level = LogLevel.Information, Message = "Deleting the type {Type} for good: {Entries} entries done in this pass.")]
    public static partial void TypePurged(ILogger logger, string type, int entries);
}
