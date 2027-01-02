using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Events;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Events;
using FluentCMS.Providers;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Content;

// The changes of the types defined at run time (decision record 0017, sections 7 and 8). It works in a scope of its own, so
// that what the caller has tracked is never saved with a change, and moves the scope of the caller to the new model.
internal sealed class RuntimeSchema(
    IServiceScopeFactory scopes,
    ScopeSchema scope,
    SchemaAccessor schemas,
    RuntimeSchemaKeeper keeper,
    RuntimeModelChecks checks,
    RuntimeSchemaTimes times,
    IDistributedLock locks,
    IDataProvider provider,
    ContentWriteOptions options,
    JobFactory jobs,
    IOperationContextAccessor operation,
    TimeProvider time,
    ILogger<RuntimeSchema> logger) : IRuntimeSchema
{
    public async Task<RuntimeSchemaState> ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var own = scopes.CreateAsyncScope();
        var row = await ReadRowAsync(own, cancellationToken);
        return StateOf(row, IndexesOf(await ReadRowAsync(own, cancellationToken, RuntimeSchemaKeeper.IndexSource)));
    }

    public async Task<RuntimeSchemaPlan> PlanAsync(string definitions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        await using var own = scopes.CreateAsyncScope();
        var row = await ReadRowAsync(own, cancellationToken);
        var evaluated = await EvaluateAsync(own, ModelOf(row), definitions, forPlan: true, cancellationToken);
        return new RuntimeSchemaPlan(row?.Version ?? 0, evaluated.Changes, evaluated.Problems);
    }

    public async Task<RuntimeSchemaResult> ApplyAsync(string definitions, long expectedVersion, Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>>? raise = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        return await ChangeAsync(
            expectedVersion,
            async (own, row, before) =>
            {
                var evaluated = await EvaluateAsync(own, before, definitions, forPlan: false, cancellationToken);
                if (evaluated.Problems.Count > 0)
                {
                    throw new RuntimeSchemaException(evaluated.Problems);
                }

                return new Change(evaluated.Model!, evaluated.Changes, RestoreJobs(evaluated.Changes, evaluated.Model!)) { WithoutEntries = evaluated.WithoutEntries };
            },
            raise,
            cancellationToken);
    }

    public async Task<long> CountEntriesAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);

        await using var own = scopes.CreateAsyncScope();
        var model = ModelOf(await ReadRowAsync(own, cancellationToken));
        var counts = CountsOf(own, model);
        if (RuntimeTypesOf(model).FirstOrDefault(type => type.Id == id) is { } type)
        {
            return await counts.CountAsync(new CountRequest(type.Kind == SchemaTypeKind.Block ? EntryCount.WithBlock : EntryCount.OfType, type), cancellationToken);
        }

        if (await DeletedFromAsync(own, model, id, cancellationToken) is { } deletedFrom)
        {
            return await counts.LeftAsync(deletedFrom, id, cancellationToken);
        }

        var (owner, field) = FindField(model, id);
        return await counts.CountAsync(new CountRequest(EntryCount.WithValue, owner, field), cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, long>> CountEntriesByTypeAsync(CancellationToken cancellationToken = default)
    {
        await using var own = scopes.CreateAsyncScope();
        var types = RuntimeTypesOf(ModelOf(await ReadRowAsync(own, cancellationToken)))
            .Where(type => type.Kind is SchemaTypeKind.Collection or SchemaTypeKind.Singleton)
            .ToDictionary(type => type.Name, type => type.Id!, StringComparer.Ordinal);
        List<string> names = [.. types.Keys];
        var counts = await own.ServiceProvider.GetRequiredService<CmsDbContext>().Documents.IgnoreQueryFilters()
            .Where(document => names.Contains(document.Type))
            .Select(document => new { document.Type, document.DocumentId })
            .Distinct()
            .GroupBy(entry => entry.Type)
            .Select(entries => new { Type = entries.Key, Count = entries.LongCount() })
            .ToDictionaryAsync(entries => entries.Type, entries => entries.Count, cancellationToken);
        return types.ToDictionary(type => type.Value, type => counts.GetValueOrDefault(type.Key), StringComparer.Ordinal);
    }

    public async Task<RuntimeSchemaPurgeResult> PurgeFieldAsync(string fieldId, long expectedVersion, Func<RuntimeSchemaPurgeResult, IReadOnlyList<CmsEvent>>? raise = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fieldId);

        Guid? jobId = null;
        var result = await ChangeAsync(
            expectedVersion,
            async (own, _, before) =>
            {
                Func<long, IReadOnlyList<Job>> Purge(string typeId) => version =>
                {
                    var job = jobs.Create<FieldPurgeJob, FieldPurgePayload>(new FieldPurgePayload(typeId, fieldId, version), time.GetUtcNow() + times.PurgeDelay, null);
                    jobId = job.Id = Guid.CreateVersion7();
                    return [job];
                };

                if (await DeletedFromAsync(own, before, fieldId, cancellationToken) is { } deletedFrom)
                {
                    jobId = await UnderWayAsync(own, deletedFrom.Id!, fieldId, cancellationToken);
                    return new Change(before, [], jobId is null ? Purge(deletedFrom.Id!) : _ => []);
                }

                var (owner, field) = FindField(before, fieldId);
                ThrowIfPurging(owner);
                if (!field.Retired)
                {
                    throw Refused(SchemaErrorCodes.NotRetired, $"the field '{field.Name}' of {RuntimeSchemaMerge.Describe(owner)} is not retired; retire it before it is deleted for good", owner.Name, field.Name);
                }

                var drafts = DraftsOf(before);
                drafts.Single(draft => draft.Id == owner.Id).Fields.RemoveAll(draft => draft.Id == fieldId);
                return new Change(Build(before, drafts), [], Purge(owner.Id!));
            },
            raise is null ? null : done => raise(new RuntimeSchemaPurgeResult(done.State, jobId)),
            cancellationToken);
        return new RuntimeSchemaPurgeResult(result.State, jobId);
    }

    public async Task<RuntimeSchemaPurgeResult> PurgeTypeAsync(string typeId, long expectedVersion, Func<RuntimeSchemaPurgeResult, IReadOnlyList<CmsEvent>>? raise = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(typeId);

        Guid? jobId = null;
        var result = await ChangeAsync(
            expectedVersion,
            async (own, _, before) =>
            {
                IReadOnlyList<Job> Purge(long version)
                {
                    var job = jobs.Create<TypePurgeJob, TypePurgePayload>(new TypePurgePayload(typeId, version), time.GetUtcNow() + times.PurgeDelay, null);
                    jobId = job.Id = Guid.CreateVersion7();
                    return [job];
                }

                var type = RuntimeTypesOf(before).FirstOrDefault(type => type.Id == typeId) ?? throw Unknown(typeId);
                if (type.Purging)
                {
                    jobId = await UnderWayAsync(own, typeId, null, cancellationToken);
                    return new Change(before, [], jobId is null ? Purge : _ => []);
                }

                if (!type.Retired)
                {
                    throw Refused(SchemaErrorCodes.NotRetired, $"{RuntimeSchemaMerge.Describe(type)} is not retired; retire it before it is deleted for good", type.Name);
                }

                if (NamedBy(before, type) is { } holder)
                {
                    throw Refused(SchemaErrorCodes.StillNamed, $"{RuntimeSchemaMerge.Describe(type)} is still named by the field '{holder.Field.Name}' of {RuntimeSchemaMerge.Describe(holder.Owner)}; delete that field for good first", type.Name);
                }

                // No entry holds a value of a component that no field names, so there is nothing to wait for.
                var drafts = DraftsOf(before);
                if (type.Kind == SchemaTypeKind.Component)
                {
                    drafts.RemoveAll(draft => draft.Id == typeId);
                    return new Change(Build(before, drafts), [], _ => []);
                }

                drafts.Single(draft => draft.Id == typeId).Purging = true;
                return new Change(Build(before, drafts), [], Purge);
            },
            raise is null ? null : done => raise(new RuntimeSchemaPurgeResult(done.State, jobId)),
            cancellationToken);
        return new RuntimeSchemaPurgeResult(result.State, jobId);
    }

    public async Task<IReadOnlyList<RuntimeSchemaPurge>> ListPurgesAsync(CancellationToken cancellationToken = default)
    {
        await using var own = scopes.CreateAsyncScope();
        HashSet<string> types = [.. RuntimeTypesOf(ModelOf(await ReadRowAsync(own, cancellationToken))).Select(type => type.Id!)];

        // A type that is gone took its entries and the values of its fields with it, whatever became of a job.
        return [.. (await PurgesAsync(own, cancellationToken)).Select(purge => types.Contains(purge.TypeId) ? purge : purge with { Status = RuntimeSchemaPurgeStatus.Done, Error = null })];
    }

    // The end of the job that deletes the entries of a type: the type leaves the definitions and its name is free.
    public Task ForgetTypeAsync(string typeId, CancellationToken cancellationToken) => ChangeAsync(
        null,
        (_, _, before) =>
        {
            var drafts = DraftsOf(before);
            drafts.RemoveAll(draft => draft.Id == typeId && draft.Purging);
            return Task.FromResult(new Change(Build(before, drafts), [], _ => []));
        },
        null,
        cancellationToken);

    // The end of the job that fills the index rows of a type. Unlike a change of the types it raises no version of theirs.
    public async Task IndexFilledAsync(string typeId, long version, IReadOnlyList<string> forms, CancellationToken cancellationToken)
    {
        await using (await locks.TryAcquireAsync(MigrationRunner.SchemaSyncLock, times.LockWait, cancellationToken) ?? throw Busy())
        {
            await using var own = scopes.CreateAsyncScope();
            var row = await ReadRowAsync(own, cancellationToken, RuntimeSchemaKeeper.IndexSource);
            if (IndexesOf(row).WithFilled(typeId, version, forms) is not { } filled)
            {
                return;
            }

            var context = own.ServiceProvider.GetRequiredService<CmsDbContext>();
            if (!await WriteIndexesAsync(context, row, RowOf(filled, row), cancellationToken))
            {
                throw Busy();
            }

            await context.SaveChangesAsync(cancellationToken);
        }

        await keeper.RefreshAsync(cancellationToken);
    }

    // One change at a time over all instances, against the definitions as they are under the lock. The definitions, the row of
    // the history, the version, the jobs and the outbox rows of the events commit together or not at all, and only then is the
    // new model put in force. The in-process handlers come after that, and after the lock, so that one may change the types.
    private async Task<RuntimeSchemaResult> ChangeAsync(
        long? expected,
        Func<AsyncServiceScope, SchemaSourceRow?, SchemaModel, Task<Change>> change,
        Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>>? raise,
        CancellationToken cancellationToken)
    {
        try
        {
            schemas.ThrowIfNotReplaceable();
        }
        catch (InvalidOperationException exception)
        {
            throw Refused(SchemaErrorCodes.DefinitionsNotTaken, exception.Message);
        }

        await using var own = scopes.CreateAsyncScope();
        var result = await ChangeLockedAsync(own, expected, change, raise, cancellationToken);
        var events = own.ServiceProvider.GetRequiredService<EventBuffer>();
        try
        {
            await events.DispatchAsync(events.Take());
        }
        catch (Exception exception)
        {
            ContentLog.EventsFailed(logger, exception);
        }

        return result;
    }

    private async Task<RuntimeSchemaResult> ChangeLockedAsync(
        AsyncServiceScope own,
        long? expected,
        Func<AsyncServiceScope, SchemaSourceRow?, SchemaModel, Task<Change>> change,
        Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>>? raise,
        CancellationToken cancellationToken)
    {
        await using var held = await locks.TryAcquireAsync(MigrationRunner.SchemaSyncLock, times.LockWait, cancellationToken)
            ?? throw Busy();
        using var guarded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, held.Lost);

        try
        {
            return await ChangeHeldAsync(own, expected, change, raise, guarded.Token);
        }
        catch (Exception exception) when (provider.IsLockTimeout(exception) || (exception is OperationCanceledException && held.Lost.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
        {
            throw Busy();
        }
    }

    private async Task<RuntimeSchemaResult> ChangeHeldAsync(
        AsyncServiceScope own,
        long? expected,
        Func<AsyncServiceScope, SchemaSourceRow?, SchemaModel, Task<Change>> change,
        Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>>? raise,
        CancellationToken cancellationToken)
    {
        var row = await ReadRowAsync(own, cancellationToken);
        var version = row?.Version ?? 0;
        var indexRow = await ReadRowAsync(own, cancellationToken, RuntimeSchemaKeeper.IndexSource);
        var indexes = IndexesOf(indexRow);
        if (expected is { } made && made != version)
        {
            throw Moved(made, row, indexes);
        }

        var before = ModelOf(row);
        var changed = await change(own, row, before);
        var definitions = SchemaJsonWriter.WriteStored(changed.Model);
        if (definitions == SchemaJsonWriter.WriteStored(before))
        {
            // A deletion whose job was lost gets another one, and so does an index whose job failed for good.
            var deletions = changed.Jobs(version);
            List<Job> again = [.. deletions, .. FillsOf(await WithoutJobAsync(own, indexes, cancellationToken), version)];
            var unchanged = new RuntimeSchemaResult(StateOf(row, indexes), changed.Changes);
            if (again.Count > 0)
            {
                var context = own.ServiceProvider.GetRequiredService<CmsDbContext>();

                // Of the two only the deletion is something that was asked for, and so raises events.
                await using var transaction = raise is null || deletions.Count == 0 ? null : await provider.BeginWriteAsync(context, options.LockTimeout, cancellationToken);
                context.AddRange(again);
                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await StageAsync(own, raise, unchanged, cancellationToken);
                    await transaction.CommitAsync(CancellationToken.None);
                }
            }

            return unchanged;
        }

        var stored = new SchemaSourceRow
        {
            Name = RuntimeSchemaKeeper.Source,
            Definitions = definitions,
            Version = version + 1,
            UpdatedAt = StorageConventions.ToMicroseconds(time.GetUtcNow()),
            UpdatedBy = operation.Current?.AuditPrincipal.Id is { } author && author != Guid.Empty ? author : null,
        };
        var (next, unfilled) = indexes.Under(changed.Model, stored.Version, await StartingEmptyAsync(own, before, changed.Model, cancellationToken));
        var nextRow = RowOf(next, indexRow);
        var fills = FillsOf(unfilled.Union(await WithoutJobAsync(own, next, cancellationToken)), stored.Version);
        if (nextRow.Definitions == (indexRow?.Definitions ?? IndexState.None.Write()))
        {
            nextRow = null;
        }

        var result = new RuntimeSchemaResult(StateOf(stored, next), changed.Changes);
        if (!await StoreAsync(own, before, stored, changed, indexRow, nextRow, fills, () => StageAsync(own, raise, result, cancellationToken), cancellationToken))
        {
            throw Moved(version, await ReadRowAsync(own, cancellationToken), indexes);
        }

        await keeper.PutInForceAsync(changed.Model, stored.Version, nextRow);
        scope.Use(changed.Model);
        return result;
    }

    // Inside the transaction, after everything the change itself writes.
    private async Task StageAsync(AsyncServiceScope own, Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>>? raise, RuntimeSchemaResult result, CancellationToken cancellationToken)
    {
        if (raise is null)
        {
            return;
        }

        var events = own.ServiceProvider.GetRequiredService<EventBuffer>();
        foreach (var message in raise(result))
        {
            message.AttributeTo(operation, time);
            events.Add(message);
        }

        await events.StageAsync(own.ServiceProvider.GetRequiredService<CmsDbContext>(), cancellationToken);
    }

    // False when the version moved although the lock was held, which a lease that ran out allows. What is allowed only without
    // entries is held to that once more, since entries may have come while the change was worked out.
    private async Task<bool> StoreAsync(AsyncServiceScope own, SchemaModel model, SchemaSourceRow stored, Change changed, SchemaSourceRow? indexesBefore, SchemaSourceRow? indexes, List<Job> fills, Func<Task> stage, CancellationToken cancellationToken)
    {
        var context = own.ServiceProvider.GetRequiredService<CmsDbContext>();
        await using var transaction = await provider.BeginWriteAsync(context, options.LockTimeout, cancellationToken);
        var before = stored.Version - 1;
        if (before == 0)
        {
            if (await context.Set<SchemaSourceRow>().AnyAsync(row => row.Name == RuntimeSchemaKeeper.Source, cancellationToken))
            {
                return false;
            }

            context.Add(stored);
        }
        else if (await context.Set<SchemaSourceRow>()
            .Where(row => row.Name == RuntimeSchemaKeeper.Source && row.Version == before)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.Definitions, stored.Definitions)
                    .SetProperty(row => row.Version, stored.Version)
                    .SetProperty(row => row.UpdatedAt, stored.UpdatedAt)
                    .SetProperty(row => row.UpdatedBy, stored.UpdatedBy),
                cancellationToken) != 1)
        {
            return false;
        }

        if (indexes is not null && !await WriteIndexesAsync(context, indexesBefore, indexes, cancellationToken))
        {
            return false;
        }

        var counts = CountsOf(own, model);
        foreach (var (change, owner) in changed.WithoutEntries.DistinctBy(item => item.Owner))
        {
            if (await counts.EntriesOfAsync(owner, cancellationToken) is > 0 and var entries)
            {
                throw new RuntimeSchemaException([FixedByEntries(change, owner, entries)]);
            }
        }

        context.Add(new SchemaHistoryRow
        {
            Hash = SchemaSnapshot.HashOf(stored.Definitions),
            Snapshot = stored.Definitions,
            AppliedAt = stored.UpdatedAt,
            FluentcmsVersion = SchemaHistory.Version,
            Source = RuntimeSchemaKeeper.Source,
        });
        context.AddRange(changed.Jobs(stored.Version));
        context.AddRange(fills);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (provider.IsUniqueViolation(exception))
        {
            return false;
        }

        await stage();
        await transaction.CommitAsync(CancellationToken.None);
        return true;
    }

    private static async Task<bool> WriteIndexesAsync(CmsDbContext context, SchemaSourceRow? before, SchemaSourceRow after, CancellationToken cancellationToken)
    {
        if (before is null)
        {
            context.Add(after);
            return true;
        }

        return await context.Set<SchemaSourceRow>()
            .Where(row => row.Name == RuntimeSchemaKeeper.IndexSource && row.Version == before.Version)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.Definitions, after.Definitions)
                    .SetProperty(row => row.Version, after.Version)
                    .SetProperty(row => row.UpdatedAt, after.UpdatedAt),
                cancellationToken) == 1;
    }

    private SchemaSourceRow RowOf(IndexState state, SchemaSourceRow? before) => new()
    {
        Name = RuntimeSchemaKeeper.IndexSource,
        Definitions = state.Write(),
        Version = (before?.Version ?? 0) + 1,
        UpdatedAt = StorageConventions.ToMicroseconds(time.GetUtcNow()),
    };

    private static IndexState IndexesOf(SchemaSourceRow? row) => IndexState.Parse(row?.Definitions);

    // The new types that no entry can have been written of. One that is there already may get an entry from an instance that has
    // not followed yet.
    private async Task<HashSet<string>> StartingEmptyAsync(AsyncServiceScope own, SchemaModel before, SchemaModel after, CancellationToken cancellationToken)
    {
        HashSet<string> had = [.. RuntimeTypesOf(before).Select(type => type.Id!)];
        HashSet<string> empty = [];
        var counts = CountsOf(own, before);
        foreach (var type in after.ContentTypes.Where(type => type.Storage == SchemaStorage.Document && !had.Contains(type.Id!) && IndexedFields.Of(after, type).Count > 0))
        {
            if (await counts.UnderNameAsync(type.Name, cancellationToken) == 0)
            {
                empty.Add(type.Id!);
            }
        }

        return empty;
    }

    private List<Job> FillsOf(IEnumerable<string> typeIds, long version) =>
        [.. typeIds.Select(typeId => jobs.Create<IndexFillJob, IndexFillPayload>(new IndexFillPayload(typeId, version), time.GetUtcNow() + times.PurgeDelay, null))];

    // A job that failed for good leaves rows that nothing fills, so the next change makes another, also one that changes nothing.
    private static async Task<List<string>> WithoutJobAsync(AsyncServiceScope own, IndexState indexes, CancellationToken cancellationToken)
    {
        List<string> unfilled = [.. indexes.Unfilled()];
        if (unfilled.Count == 0)
        {
            return [];
        }

        var payloads = await WaitingAsync(own, IndexFillJob.Type, cancellationToken);
        return [.. unfilled.Where(id => !payloads.Exists(payload => payload.Contains($"\"{id}\"", StringComparison.Ordinal)))];
    }

    private async Task<Evaluated> EvaluateAsync(AsyncServiceScope own, SchemaModel before, string definitions, bool forPlan, CancellationToken cancellationToken)
    {
        var reader = new SchemaBuilder(before.FieldTypes).AddRuntimeDefinitions(definitions);
        if (reader.Errors.Count > 0)
        {
            return new Evaluated(null, [], [.. reader.Errors.Select(ProblemOf)], []);
        }

        var merge = RuntimeSchemaMerge.Of(RuntimeTypesOf(before), reader.Drafts);
        List<RuntimeSchemaProblem> problems = [.. merge.Problems];
        problems.AddRange(await DeletedIdsAsync(own, [.. merge.BroughtIds], cancellationToken));

        // Only a plan counts all of it: an apply holds the lock, and a count may read every entry of a type.
        var counts = CountsOf(own, before);
        Dictionary<SchemaType, long> entriesOf = [];
        List<RuntimeSchemaChange> changes = [];
        List<(RuntimeSchemaChange Change, SchemaType Owner)> withoutEntries = [];
        foreach (var item in RuntimeSchemaComparison.Compare(merge.Types))
        {
            var change = item.Change;
            if (item.Count is { } request && (forPlan || item.RefusedWhenCounted))
            {
                change = change with { Entries = await counts.CountAsync(request, cancellationToken) };
            }

            if (item.PastRetention is { } trashed && forPlan)
            {
                change = change with { TrashedPastRetention = await counts.CountAsync(trashed, cancellationToken) };
            }

            changes.Add(change);
            if (item.RefusedWhenCounted && change.Entries > 0)
            {
                problems.Add(new RuntimeSchemaProblem(SchemaErrorCodes.UniqueBroken, $"the field '{change.Field}' of '{change.Type}' cannot be unique: {change.Entries} entries share a value with another, those in the trash included") { Type = change.Type, Field = change.Field, Entries = change.Entries });
            }

            if (change is { Kind: RuntimeSchemaChangeKind.TypeAdded or RuntimeSchemaChangeKind.TypeRenamed, TypeKind: SchemaTypeKind.Collection or SchemaTypeKind.Singleton }
                && await counts.UnderNameAsync(change.Type, cancellationToken) is > 0 and var strangers
                && !await WasNamedAsync(own, change, cancellationToken))
            {
                problems.Add(new RuntimeSchemaProblem(SchemaErrorCodes.NameHasEntries, $"the name '{change.Type}' has {Entries(strangers)} stored under it that belong to no type in force; use another name, or, if a type defined at run time was renamed from it, give that type the name back") { Type = change.Type, Entries = strangers });
            }

            if (item is { RefusedWithEntries: true, Before: { } owner })
            {
                if (!entriesOf.TryGetValue(owner, out var entries))
                {
                    entriesOf[owner] = entries = await counts.EntriesOfAsync(owner, cancellationToken);
                }

                if (entries > 0)
                {
                    problems.Add(FixedByEntries(change, owner, entries));
                    continue;
                }

                // An instance that has not followed yet may still store an entry, whose value of the field is of the form
                // before. Under a new id that value is no value of the field.
                withoutEntries.Add((change, owner));
                item.Field?.Id = null;
                item.Field?.HeldLongText = false;
            }
        }

        AssignIds(merge);
        if (!forPlan)
        {
            // A plan shows no id for what is new, since the change that follows it gives another.
            changes = [.. RuntimeSchemaComparison.Compare(merge.Types).Zip(changes, (item, counted) => item.Change with { Entries = counted.Entries })];
        }

        SchemaModel? model = null;
        try
        {
            model = Build(before, [.. merge.Types.Select(type => type.After)]);
        }
        catch (RuntimeSchemaException refused)
        {
            problems.AddRange(refused.Problems);
        }

        return new Evaluated(model, changes, problems, withoutEntries);
    }

    private static string Entries(long count) => count == 1 ? "1 entry" : $"{count} entries";

    private static RuntimeSchemaProblem FixedByEntries(RuntimeSchemaChange change, SchemaType owner, long entries)
    {
        var what = (change.Kind, change.Property) switch
        {
            (RuntimeSchemaChangeKind.TypeRenamed, _) => $"the name of {RuntimeSchemaMerge.Describe(owner)}",
            (_, { } property) when change.Field is { } field => $"'{property}' of the field '{field}' of {RuntimeSchemaMerge.Describe(owner)}",
            _ => $"'{change.Property}' of {RuntimeSchemaMerge.Describe(owner)}",
        };
        return new RuntimeSchemaProblem(SchemaErrorCodes.FixedByEntries, $"{what} is fixed: it has {Entries(entries)}, those in the trash included") { Type = change.Type, Field = change.Field, Entries = entries };
    }

    // The host's types and these, checked whole: the rules of the schema, and what core builds from a model.
    private SchemaModel Build(SchemaModel host, IReadOnlyList<TypeDraft> drafts)
    {
        try
        {
            var model = new SchemaBuilder(host.FieldTypes).AddHostTypes(host).AddDrafts(drafts).Build();
            checks.ThrowIfRefused(model);
            return model;
        }
        catch (SchemaValidationException invalid)
        {
            throw new RuntimeSchemaException([.. invalid.Errors.Select(ProblemOf)]);
        }
        catch (FluentCmsConfigurationException refused)
        {
            throw Refused(refused.Code, refused.Detail);
        }
    }

    // An id that went out of use is never used again: entries may still hold values under it.
    private static async Task<List<RuntimeSchemaProblem>> DeletedIdsAsync(AsyncServiceScope own, List<string> brought, CancellationToken cancellationToken)
    {
        if (brought.Count == 0)
        {
            return [];
        }

        HashSet<string> known = new(StringComparer.Ordinal);
        await foreach (var snapshot in SnapshotsAsync(own, cancellationToken))
        {
            known.UnionWith(brought.Where(id => HoldsId(snapshot, id)));
        }

        return [.. known.Select(id => new RuntimeSchemaProblem(SchemaErrorCodes.InvalidId, $"the id '{id}' is not in use any more: its type or field was deleted for good, or its field was given a new id when its stored form changed; read the definitions in force, or leave the id out"))];
    }

    // The definitions of every change so far, as SchemaJsonWriter.WriteStored gave them.
    private static async IAsyncEnumerable<string> SnapshotsAsync(AsyncServiceScope own, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var snapshot in own.ServiceProvider.GetRequiredService<CmsDbContext>().Set<SchemaHistoryRow>().AsNoTracking()
            .Where(row => row.Source == RuntimeSchemaKeeper.Source)
            .OrderBy(row => row.Id)
            .Select(row => row.Snapshot)
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken))
        {
            yield return snapshot;
        }
    }

    private static bool HoldsId(string snapshot, string id) => snapshot.Contains($"\"id\": \"{id}\"", StringComparison.Ordinal);

    private static IEnumerable<(string Group, JsonObject Type)> TypesIn(string snapshot) =>
        JsonNode.Parse(snapshot)!.AsObject().SelectMany(group => group.Value!.AsArray().Select(type => (group.Key, type!.AsObject())));

    // A type that takes back a name it had takes back the entries that were stored under it since.
    private static async Task<bool> WasNamedAsync(AsyncServiceScope own, RuntimeSchemaChange change, CancellationToken cancellationToken)
    {
        if (change.TypeId is not { } id)
        {
            return false;
        }

        string? last = null;
        await foreach (var snapshot in SnapshotsAsync(own, cancellationToken))
        {
            last = (string?)TypesIn(snapshot).FirstOrDefault(item => item.Group is "collections" or "singletons" && (string?)item.Type["name"] == change.Type).Type?["id"] ?? last;
        }

        return last == id;
    }

    // The type that had the field, when the field was deleted for good and the type is still there.
    private static async Task<SchemaType?> DeletedFromAsync(AsyncServiceScope own, SchemaModel model, string fieldId, CancellationToken cancellationToken)
    {
        var types = RuntimeTypesOf(model);
        if (!SchemaIds.IsValid(fieldId) || types.Exists(type => type.DeclaredFields.Any(field => field.Id == fieldId)))
        {
            return null;
        }

        await foreach (var snapshot in SnapshotsAsync(own, cancellationToken))
        {
            if (HoldsId(snapshot, fieldId)
                && TypesIn(snapshot).FirstOrDefault(item => item.Type["fields"]!.AsArray().Any(field => (string?)field!["id"] == fieldId)).Type is { } had)
            {
                return types.Find(type => type.Id == (string?)had["id"] && !type.Purging);
            }
        }

        return null;
    }

    private static async Task<Guid?> UnderWayAsync(AsyncServiceScope own, string typeId, string? fieldId, CancellationToken cancellationToken) =>
        (await PurgesAsync(own, cancellationToken))
            .Find(purge => purge.TypeId == typeId && purge.FieldId == fieldId && purge.Status is RuntimeSchemaPurgeStatus.Waiting or RuntimeSchemaPurgeStatus.Running)?.JobId;

    // The jobs of one deletion follow each other. One that runs or waits is the one that counts, else the one that ended last,
    // which one that failed and was retried is after a newer one.
    private static async Task<List<RuntimeSchemaPurge>> PurgesAsync(AsyncServiceScope own, CancellationToken cancellationToken)
    {
        // The payload is no text on every provider, so it is read here.
        var rows = await own.ServiceProvider.GetRequiredService<CmsDbContext>().Set<Job>().AsNoTracking()
            .Where(row => row.Type == FieldPurgeJob.Type || row.Type == TypePurgeJob.Type)
            .Select(row => new { row.Id, row.Type, row.Payload, row.Status, row.LastError, row.CreatedAt, row.CompletedAt })
            .ToListAsync(cancellationToken);
        return
        [
            .. rows
                .Select(row =>
                {
                    var status = row.Status switch
                    {
                        JobStatus.Running => RuntimeSchemaPurgeStatus.Running,
                        JobStatus.Pending => RuntimeSchemaPurgeStatus.Waiting,
                        JobStatus.DeadLettered => RuntimeSchemaPurgeStatus.Failed,
                        _ => RuntimeSchemaPurgeStatus.Done,
                    };
                    var payload = JobJson.Deserialize<PurgePayload>(row.Payload) as PurgePayload;
                    return (EndedAt: row.CompletedAt ?? row.CreatedAt, Purge: new RuntimeSchemaPurge(payload!.TypeId, payload.FieldId, row.Id, status) { Error = status is RuntimeSchemaPurgeStatus.Waiting or RuntimeSchemaPurgeStatus.Failed ? row.LastError : null });
                })
                .GroupBy(item => (item.Purge.TypeId, item.Purge.FieldId))
                .Select(jobs => jobs
                    .OrderByDescending(item => item.Purge.Status == RuntimeSchemaPurgeStatus.Running)
                    .ThenByDescending(item => item.Purge.Status == RuntimeSchemaPurgeStatus.Waiting)
                    .ThenByDescending(item => item.EndedAt)
                    .First().Purge),
        ];
    }

    // The payload is no text on every provider, so it is searched by the caller.
    private static Task<List<string>> WaitingAsync(AsyncServiceScope own, string job, CancellationToken cancellationToken) =>
        own.ServiceProvider.GetRequiredService<CmsDbContext>().Set<Job>()
            .Where(row => row.Type == job && (row.Status == JobStatus.Pending || row.Status == JobStatus.Running))
            .Select(row => row.Payload)
            .ToListAsync(cancellationToken);

    private static void AssignIds(RuntimeSchemaMerge merge)
    {
        HashSet<string> taken = [.. merge.Types.SelectMany(type => type.After.Fields.Select(field => field.Id).Append(type.After.Id)).OfType<string>()];
        foreach (var type in merge.Types)
        {
            type.After.Id ??= Next();
            foreach (var field in type.After.Fields)
            {
                field.Id ??= Next();
            }
        }

        string Next()
        {
            string id;
            do
            {
                id = SchemaIds.Create();
            }
            while (!taken.Add(id));

            return id;
        }
    }

    // What comes back may have lost its references to a write that did not know it, and makes a draft differ again. An
    // instance that has not followed yet may do so once more, so the job runs again when every instance has.
    private Func<long, IReadOnlyList<Job>> RestoreJobs(IReadOnlyList<RuntimeSchemaChange> changes, SchemaModel model)
    {
        var walk = new DocumentWalk(model);
        List<string> types =
        [
            .. changes
                .Where(change => change.Kind == RuntimeSchemaChangeKind.FieldRestored || (change.Kind == RuntimeSchemaChangeKind.TypeRestored && change.TypeKind == SchemaTypeKind.Block))
                .SelectMany(change => change.Kind == RuntimeSchemaChangeKind.TypeRestored ? walk.WithRoomForBlocks() : walk.MayHold(walk.FindById(change.TypeId!)!))
                .Select(type => type.Id!)
                .Distinct(),
        ];
        var now = time.GetUtcNow();
        return version => types.Count == 0
            ? []
            : [.. new[] { now, now + times.PurgeDelay }.Select(at => jobs.Create<RestoredValuesJob, RestoredValuesPayload>(new RestoredValuesPayload(types, version), at, null))];
    }

    private static (SchemaType Owner, SchemaField Field)? NamedBy(SchemaModel model, SchemaType type) => RuntimeTypesOf(model)
        .Where(owner => owner != type)
        .SelectMany(owner => owner.DeclaredFields.Select(field => (Owner: owner, Field: field)))
        .Where(item => type.Kind switch
        {
            SchemaTypeKind.Component => item.Field.Settings.GetValueOrDefault(FieldSettings.Component) as string == type.Name,
            SchemaTypeKind.Block => SettingValues.List(item.Field, FieldSettings.Blocks).Contains(type.Name),
            _ => item.Field.Relation?.Target == type.Name,
        })
        .Select(item => ((SchemaType, SchemaField)?)item)
        .FirstOrDefault();

    private static (SchemaType Owner, SchemaField Field) FindField(SchemaModel model, string id) =>
        RuntimeTypesOf(model).SelectMany(type => type.DeclaredFields.Select(field => (Owner: type, Field: field))).FirstOrDefault(item => item.Field.Id == id) is { Field: not null } found
            ? found
            : throw Unknown(id);

    private static List<SchemaType> RuntimeTypesOf(SchemaModel model) =>
        [.. model.ContentTypes.Concat(model.Components).Concat(model.Blocks).Concat(model.RetiredTypes).Where(type => type.Origin == SchemaOrigin.Runtime)];

    private static List<TypeDraft> DraftsOf(SchemaModel model) => [.. RuntimeTypesOf(model).Select(SchemaModelFactory.Draft)];

    // Another build of the host may have stored definitions that this one cannot take.
    private SchemaModel ModelOf(SchemaSourceRow? row)
    {
        try
        {
            return row is null ? schemas.Current : SchemaComposition.Compose(schemas.Current, row.Definitions);
        }
        catch (SchemaValidationException invalid)
        {
            throw Refused(SchemaErrorCodes.DefinitionsNotTaken, $"this instance cannot take version {row!.Version} of the types, which another build of the host stored: {invalid.Errors[0].Message}");
        }
    }

    private RuntimeSchemaCounts CountsOf(AsyncServiceScope own, SchemaModel model) => new(own.ServiceProvider.GetRequiredService<CmsDbContext>(), model, own.ServiceProvider.GetRequiredService<IJsonSqlDialect>(), time);

    private static Task<SchemaSourceRow?> ReadRowAsync(AsyncServiceScope own, CancellationToken cancellationToken, string name = RuntimeSchemaKeeper.Source) =>
        own.ServiceProvider.GetRequiredService<CmsDbContext>().Set<SchemaSourceRow>().AsNoTracking().FirstOrDefaultAsync(row => row.Name == name, cancellationToken);

    private RuntimeSchemaState StateOf(SchemaSourceRow? row, IndexState indexes) => row is null
        ? new RuntimeSchemaState(SchemaJsonWriter.WriteDefinitions(new SchemaModel([], schemas.Current.FieldTypes)), 0, null, null)
        : new RuntimeSchemaState(SchemaJsonWriter.WithoutStoredFacts(row.Definitions), row.Version, row.UpdatedAt, row.UpdatedBy) { Building = indexes.Building() };

    private RuntimeSchemaException Moved(long expected, SchemaSourceRow? row, IndexState indexes) => new(
        [new RuntimeSchemaProblem(SchemaErrorCodes.DefinitionsMoved, row is null
            ? $"the change was made against version {expected} of the types, and there is none yet"
            : $"the change was made against version {expected} of the types, and version {row.Version} was saved at {row.UpdatedAt:u}{(row.UpdatedBy is { } by ? $" by user {by}" : "")}; read the types again and repeat the change")],
        StateOf(row, indexes));

    private static void ThrowIfPurging(SchemaType type)
    {
        if (type.Purging)
        {
            throw Refused(SchemaErrorCodes.BeingDeleted, $"{RuntimeSchemaMerge.Describe(type)} is being deleted for good", type.Name);
        }
    }

    private static RuntimeSchemaException Busy() => Refused(SchemaErrorCodes.DefinitionsBusy, "another change of the schema is running; try again in a moment");

    private static RuntimeSchemaException Unknown(string id) => Refused(SchemaErrorCodes.UnknownId, $"no type or field defined at run time has the id '{id}'");

    private static RuntimeSchemaException Refused(string code, string message, string? type = null, string? field = null) =>
        new([new RuntimeSchemaProblem(code, message) { Type = type, Field = field }]);

    private static RuntimeSchemaProblem ProblemOf(SchemaError error) => new(error.Code, error.Message);

    // What the payloads of both kinds of deletion have.
    private sealed record PurgePayload(string TypeId, string? FieldId = null);

    private sealed record Change(SchemaModel Model, IReadOnlyList<RuntimeSchemaChange> Changes, Func<long, IReadOnlyList<Job>> Jobs)
    {
        public IReadOnlyList<(RuntimeSchemaChange Change, SchemaType Owner)> WithoutEntries { get; init; } = [];
    }

    private sealed record Evaluated(SchemaModel? Model, IReadOnlyList<RuntimeSchemaChange> Changes, IReadOnlyList<RuntimeSchemaProblem> Problems, IReadOnlyList<(RuntimeSchemaChange Change, SchemaType Owner)> WithoutEntries);
}
