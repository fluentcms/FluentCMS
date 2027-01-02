using FluentCMS.Content;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Jobs;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Content;

// Version is that of the definitions the job was made with, which the instance that runs it must have. From is where the job
// before it stopped, and Found whether that one, or one before it, found something.
internal sealed record FieldPurgePayload(string TypeId, string FieldId, long Version, UpkeepPosition? From = null, bool Found = false);

internal sealed record TypePurgePayload(string TypeId, long Version, UpkeepPosition? From = null, bool Found = false);

internal sealed record RestoredValuesPayload(IReadOnlyList<string> TypeIds, long Version, UpkeepPosition? From = null);

internal sealed record IndexFillPayload(string TypeId, long Version, UpkeepPosition? From = null, bool Found = false);

// A scope for the entries of types that may be retired, on the definitions in force.
internal sealed class RuntimeSchemaWork(IServiceScopeFactory scopes, RuntimeSchemaKeeper keeper, SchemaAccessor schemas)
{
    // Several times RuntimeSchemaTimes.Pass, after which a job hands the rest to another.
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromHours(1);

    public async Task<AsyncServiceScope> BeginAsync(long version, CancellationToken cancellationToken)
    {
        try
        {
            await keeper.RefreshAsync(cancellationToken);
        }
        catch (Exception) when (keeper.Refuses && !cancellationToken.IsCancellationRequested)
        {
            throw new RuntimeTypesNotTakenException();
        }

        if (keeper.Refuses)
        {
            throw new RuntimeTypesNotTakenException();
        }

        if (keeper.Version < version)
        {
            throw new InvalidOperationException($"This instance has version {keeper.Version} of the types defined at run time and the job needs version {version}; it runs again.");
        }

        var current = schemas.Current;
        var model = SchemaModelFactory.WithRetiredTypes(current);
        keeper.Derive(model, current);
        return NewScope(model);
    }

    public AsyncServiceScope NewScope(SchemaModel model)
    {
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ScopeSchema>().Use(model);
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

        var (found, stopped) = await scope.ServiceProvider.GetRequiredService<DocumentUpkeep>().RunAsync(
            walk.MayHold(owner),
            payload.From,
            (type, data) =>
            {
                var removed = false;
                walk.Visit(type, data, (holder, item, _) => removed |= holder == owner && item.Remove(payload.FieldId));
                return removed;
            },
            path => path.Split('.').Contains(payload.FieldId),
            context.CancellationToken);
        RuntimeSchemaJobLog.FieldPurged(logger, payload.FieldId, owner.Name, found);
        var any = payload.Found || found > 0;
        if (stopped is not null)
        {
            await scheduler.ScheduleAsync<FieldPurgeJob, FieldPurgePayload>(payload with { From = stopped, Found = any }, time.GetUtcNow(), cancellationToken: context.CancellationToken);
        }
        else if (any)
        {
            await scheduler.ScheduleAsync<FieldPurgeJob, FieldPurgePayload>(payload with { From = null, Found = false }, time.GetUtcNow() + times.PurgeDelay, cancellationToken: context.CancellationToken);
        }
    }
}

// Deletes the entries of a type that was deleted for good, or takes a block out of every entry, and then lets go of the type.
// The entries go through the content service, as a purge by hand does. One that cannot be purged holds up no other, and fails
// the job at the end.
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

        var (found, stopped) = type.Kind == SchemaTypeKind.Block
            ? await scope.ServiceProvider.GetRequiredService<DocumentUpkeep>()
                .RunAsync(walk.WithRoomForBlocks(), payload.From, (holder, data) => walk.RemoveBlocks(holder, data, type.Name), null, cancellationToken)
            : await PurgeEntriesAsync(scope.ServiceProvider, type, payload, context);

        RuntimeSchemaJobLog.TypePurged(logger, type.Name, found);
        var any = payload.Found || found > 0;
        if (stopped is not null)
        {
            await scheduler.ScheduleAsync<TypePurgeJob, TypePurgePayload>(payload with { From = stopped, Found = any }, time.GetUtcNow(), cancellationToken: cancellationToken);
            return;
        }

        if (any)
        {
            await scheduler.ScheduleAsync<TypePurgeJob, TypePurgePayload>(payload with { From = null, Found = false }, time.GetUtcNow() + times.PurgeDelay, cancellationToken: cancellationToken);
            return;
        }

        await scope.ServiceProvider.GetRequiredService<RuntimeSchema>().ForgetTypeAsync(payload.TypeId, cancellationToken);
    }

    private async Task<(int Purged, UpkeepPosition? Stopped)> PurgeEntriesAsync(IServiceProvider services, SchemaType type, TypePurgePayload payload, JobContext context)
    {
        var last = payload.From?.Entry ?? Guid.Empty;
        var began = time.GetTimestamp();
        var database = services.GetRequiredService<CmsDbContext>();
        var model = services.GetRequiredService<SchemaModel>();
        var name = type.Name;
        var purged = 0;
        while (true)
        {
            var behind = last;
            var page = await database.Documents.IgnoreQueryFilters().AsNoTracking()
                .Where(document => document.Type == name && document.DocumentId.CompareTo(behind) > 0)
                .Select(document => new { document.DocumentId, document.SiteId, IsTrashed = document.DeletedAt != null })
                .Distinct()
                .OrderBy(entry => entry.DocumentId)
                .Take(PageSize)
                .ToListAsync(context.CancellationToken);
            if (page.Count == 0)
            {
                break;
            }

            foreach (var entry in page)
            {
                var site = entry.SiteId is { } owner ? new SiteId(owner) : context.Operation.Site;
                using (SystemOperation.Begin(accessor, time, Origin.Job, site, correlationId: context.Operation.CorrelationId))
                {
                    // A hook that runs past its time blocks every later write of its scope.
                    await using var own = work.NewScope(model);
                    var content = own.ServiceProvider.GetRequiredService<ContentService>();
                    try
                    {
                        if (!entry.IsTrashed)
                        {
                            await content.DeleteAsync(name, entry.DocumentId, context.CancellationToken);
                        }

                        await content.PurgeAsync(name, entry.DocumentId, context.CancellationToken);
                        purged++;
                    }
                    catch (EntryNotFoundException)
                    {
                        // Deleted, purged or restored by hand since it was read. What is left of it is counted below.
                    }
                    catch (Exception exception) when (exception is not RuntimeTypesNotTakenException && !context.CancellationToken.IsCancellationRequested)
                    {
                        RuntimeSchemaJobLog.EntryNotPurged(logger, exception, name, entry.DocumentId);
                    }
                }

                last = entry.DocumentId;
                if (time.GetElapsedTime(began) >= times.Pass)
                {
                    return (purged, new UpkeepPosition(type.Id!, last));
                }
            }
        }

        var left = await database.Documents.IgnoreQueryFilters().Where(document => document.Type == name).Select(document => document.DocumentId).Distinct().CountAsync(context.CancellationToken);
        var isPart = payload.From is not null;
        if (left == 0 || (isPart && (payload.Found || purged > 0)))
        {
            return (purged, null);
        }

        // The parts before this one passed over entries too, so whoever retries the failed job starts at the first entry. No
        // attempt follows by itself: it would hand its rest to new jobs again, and the deletion would never show as failed.
        if (isPart)
        {
            var job = context.JobId;
            var whole = JobJson.Serialize(payload with { From = null, Found = false });
            await database.Set<Job>().Where(row => row.Id == job).ExecuteUpdateAsync(row => row.SetProperty(column => column.Payload, whole), context.CancellationToken);
        }

        throw new JobInvocationException($"{left} entries of the type '{name}' could not be deleted, so the type stays until they are; the log names them.", final: isPart);
    }
}

// Brings what was restored back into the references and the status of the entries that hold it.
internal sealed class RestoredValuesJob(RuntimeSchemaWork work, IJobScheduler scheduler, TimeProvider time) : IJob<RestoredValuesPayload>
{
    public const string Type = "schema.values.restored";

    public async Task ExecuteAsync(RestoredValuesPayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);

        await using var scope = await work.BeginAsync(payload.Version, context.CancellationToken);
        var walk = new DocumentWalk(scope.ServiceProvider.GetRequiredService<SchemaModel>());
        var (_, stopped) = await scope.ServiceProvider.GetRequiredService<DocumentUpkeep>()
            .RunAsync(payload.TypeIds.Select(walk.FindById).OfType<SchemaType>(), payload.From, null, null, context.CancellationToken);
        if (stopped is not null)
        {
            await scheduler.ScheduleAsync<RestoredValuesJob, RestoredValuesPayload>(payload with { From = stopped }, time.GetUtcNow(), cancellationToken: context.CancellationToken);
        }
    }
}

// Fills the index and unique rows of a type after a change of what its fields ask for, and removes those of a field that asks
// for none any more. Queries read data until a pass finds every row as it should be, since a save that began on the model
// before the change may still leave an entry without its rows behind the job.
internal sealed class IndexFillJob(RuntimeSchemaWork work, EntryIndexes indexes, IJobScheduler scheduler, RuntimeSchemaTimes times, TimeProvider time, ILogger<IndexFillJob> logger) : IJob<IndexFillPayload>
{
    public const string Type = "schema.index.fill";

    public async Task ExecuteAsync(IndexFillPayload payload, JobContext context)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);

        await using var scope = await work.BeginAsync(payload.Version, context.CancellationToken);
        var schema = scope.ServiceProvider.GetRequiredService<SchemaModel>();

        // A later change of the fields has a job of its own, which does all of this one.
        if (new DocumentWalk(schema).FindById(payload.TypeId) is not { Purging: false } type || indexes.Current.SinceOf(payload.TypeId) > payload.Version)
        {
            return;
        }

        var (found, stopped) = await scope.ServiceProvider.GetRequiredService<DocumentUpkeep>().FillAsync(type, payload.From, context.CancellationToken);
        RuntimeSchemaJobLog.IndexFilled(logger, type.Name, found);
        var any = payload.Found || found > 0;
        if (stopped is not null)
        {
            await scheduler.ScheduleAsync<IndexFillJob, IndexFillPayload>(payload with { From = stopped, Found = any }, time.GetUtcNow(), cancellationToken: context.CancellationToken);
        }
        else if (any)
        {
            await scheduler.ScheduleAsync<IndexFillJob, IndexFillPayload>(payload with { From = null, Found = false }, time.GetUtcNow() + times.PurgeDelay, cancellationToken: context.CancellationToken);
        }
        else
        {
            await scope.ServiceProvider.GetRequiredService<RuntimeSchema>().IndexFilledAsync(payload.TypeId, payload.Version, IndexedFields.FormsOf(schema, type), context.CancellationToken);
        }
    }
}

internal static partial class RuntimeSchemaJobLog
{
    [LoggerMessage(EventId = 9428, Level = LogLevel.Information, Message = "Removed the values of the deleted field {Field} of {Type} from {Entries} entries.")]
    public static partial void FieldPurged(ILogger logger, string field, string type, int entries);

    [LoggerMessage(EventId = 9429, Level = LogLevel.Information, Message = "Deleting the type {Type} for good: {Entries} entries done in this pass.")]
    public static partial void TypePurged(ILogger logger, string type, int entries);

    [LoggerMessage(EventId = 9430, Level = LogLevel.Warning, Message = "Could not delete {Type} {Id} for good with its type; the others go on.")]
    public static partial void EntryNotPurged(ILogger logger, Exception exception, string type, Guid id);

    [LoggerMessage(EventId = 9431, Level = LogLevel.Information, Message = "Brought the index of {Type} in line with its entries: {Entries} entries changed in this pass.")]
    public static partial void IndexFilled(ILogger logger, string type, int entries);

    [LoggerMessage(EventId = 9432, Level = LogLevel.Warning, Message = "{Type} {Id} has a value of the unique field {Field} that another entry has too; change one of them.")]
    public static partial void ValueShared(ILogger logger, string type, Guid id, string field);
}
