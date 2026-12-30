using FluentCMS.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Providers;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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
    TimeProvider time) : IRuntimeSchema
{
    public async Task<RuntimeSchemaState> ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var own = scopes.CreateAsyncScope();
        return StateOf(await ReadRowAsync(own, cancellationToken));
    }

    public async Task<RuntimeSchemaPlan> PlanAsync(string definitions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        await using var own = scopes.CreateAsyncScope();
        var row = await ReadRowAsync(own, cancellationToken);
        var evaluated = await EvaluateAsync(own, ModelOf(row), definitions, forPlan: true, cancellationToken);
        return new RuntimeSchemaPlan(row?.Version ?? 0, evaluated.Changes, evaluated.Problems);
    }

    public async Task<RuntimeSchemaResult> ApplyAsync(string definitions, long expectedVersion, CancellationToken cancellationToken = default)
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

                return new Change(evaluated.Model!, evaluated.Changes, RestoreJobs(evaluated.Changes, evaluated.Model!));
            },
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

        var (owner, field) = FindField(model, id);
        return await counts.CountAsync(new CountRequest(EntryCount.WithValue, owner, field), cancellationToken);
    }

    public async Task<RuntimeSchemaState> PurgeFieldAsync(string fieldId, long expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fieldId);

        var result = await ChangeAsync(
            expectedVersion,
            (_, _, before) =>
            {
                var (owner, field) = FindField(before, fieldId);
                ThrowIfPurging(owner);
                if (!field.Retired)
                {
                    throw Refused(SchemaErrorCodes.NotRetired, $"the field '{field.Name}' of {RuntimeSchemaMerge.Describe(owner)} is not retired; retire it before it is deleted for good", owner.Name, field.Name);
                }

                var drafts = DraftsOf(before);
                drafts.Single(draft => draft.Id == owner.Id).Fields.RemoveAll(draft => draft.Id == fieldId);
                return Task.FromResult(new Change(
                    Build(before, drafts),
                    [],
                    version => [jobs.Create<FieldPurgeJob, FieldPurgePayload>(new FieldPurgePayload(owner.Id!, fieldId, version), time.GetUtcNow() + times.PurgeDelay, null)]));
            },
            cancellationToken);
        return result.State;
    }

    public async Task<RuntimeSchemaState> PurgeTypeAsync(string typeId, long expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(typeId);

        var result = await ChangeAsync(
            expectedVersion,
            (_, _, before) =>
            {
                var type = RuntimeTypesOf(before).FirstOrDefault(type => type.Id == typeId) ?? throw Unknown(typeId);
                ThrowIfPurging(type);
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
                    return Task.FromResult(new Change(Build(before, drafts), [], _ => []));
                }

                drafts.Single(draft => draft.Id == typeId).Purging = true;
                return Task.FromResult(new Change(
                    Build(before, drafts),
                    [],
                    version => [jobs.Create<TypePurgeJob, TypePurgePayload>(new TypePurgePayload(typeId, version), time.GetUtcNow() + times.PurgeDelay, null)]));
            },
            cancellationToken);
        return result.State;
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
        cancellationToken);

    // One change at a time over all instances, against the definitions as they are under the lock. The definitions, the row of
    // the history, the version and the jobs commit together or not at all, and only then is the new model put in force.
    private async Task<RuntimeSchemaResult> ChangeAsync(long? expected, Func<AsyncServiceScope, SchemaSourceRow?, SchemaModel, Task<Change>> change, CancellationToken cancellationToken)
    {
        schemas.ThrowIfNotReplaceable();
        await using var held = await locks.TryAcquireAsync(MigrationRunner.SchemaSyncLock, times.LockWait, cancellationToken)
            ?? throw Busy();
        using var guarded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, held.Lost);

        try
        {
            return await ChangeHeldAsync(expected, change, guarded.Token);
        }
        catch (Exception exception) when (provider.IsLockTimeout(exception) || (exception is OperationCanceledException && held.Lost.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
        {
            throw Busy();
        }
    }

    private async Task<RuntimeSchemaResult> ChangeHeldAsync(long? expected, Func<AsyncServiceScope, SchemaSourceRow?, SchemaModel, Task<Change>> change, CancellationToken cancellationToken)
    {
        await using var own = scopes.CreateAsyncScope();
        var row = await ReadRowAsync(own, cancellationToken);
        var version = row?.Version ?? 0;
        if (expected is { } made && made != version)
        {
            throw Moved(made, row);
        }

        var before = ModelOf(row);
        var changed = await change(own, row, before);
        var definitions = SchemaJsonWriter.WriteDefinitions(changed.Model);
        if (definitions == SchemaJsonWriter.WriteDefinitions(before))
        {
            return new RuntimeSchemaResult(StateOf(row), changed.Changes);
        }

        var stored = new SchemaSourceRow
        {
            Name = RuntimeSchemaKeeper.Source,
            Definitions = definitions,
            Version = version + 1,
            UpdatedAt = StorageConventions.ToMicroseconds(time.GetUtcNow()),
            UpdatedBy = operation.Current?.AuditPrincipal.Id is { } author && author != Guid.Empty ? author : null,
        };
        if (!await StoreAsync(own, stored, changed.Jobs(stored.Version), cancellationToken))
        {
            throw Moved(version, await ReadRowAsync(own, cancellationToken));
        }

        await keeper.PutInForceAsync(changed.Model, stored.Version);
        scope.Use(changed.Model);
        return new RuntimeSchemaResult(StateOf(stored), changed.Changes);
    }

    // False when the version moved although the lock was held, which a lease that ran out allows.
    private async Task<bool> StoreAsync(AsyncServiceScope own, SchemaSourceRow stored, IReadOnlyList<Job> enqueued, CancellationToken cancellationToken)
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

        context.Add(new SchemaHistoryRow
        {
            Hash = SchemaSnapshot.HashOf(stored.Definitions),
            Snapshot = stored.Definitions,
            AppliedAt = stored.UpdatedAt,
            FluentcmsVersion = SchemaHistory.Version,
            Source = RuntimeSchemaKeeper.Source,
        });
        context.AddRange(enqueued);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (provider.IsUniqueViolation(exception))
        {
            return false;
        }

        await transaction.CommitAsync(CancellationToken.None);
        return true;
    }

    private async Task<Evaluated> EvaluateAsync(AsyncServiceScope own, SchemaModel before, string definitions, bool forPlan, CancellationToken cancellationToken)
    {
        var reader = new SchemaBuilder(before.FieldTypes).AddRuntimeDefinitions(definitions);
        if (reader.Errors.Count > 0)
        {
            return new Evaluated(null, [], [.. reader.Errors.Select(ProblemOf)]);
        }

        var merge = RuntimeSchemaMerge.Of(RuntimeTypesOf(before), reader.Drafts);
        List<RuntimeSchemaProblem> problems = [.. merge.Problems];
        problems.AddRange(await DeletedIdsAsync(own, [.. merge.BroughtIds], cancellationToken));

        // A plan shows no id for what is new, since the change that follows it gives another.
        var compared = forPlan ? RuntimeSchemaComparison.Compare(merge.Types) : [];
        AssignIds(merge);
        if (!forPlan)
        {
            compared = RuntimeSchemaComparison.Compare(merge.Types);
        }

        var counts = CountsOf(own, before);
        Dictionary<SchemaType, long> entriesOf = [];
        List<RuntimeSchemaChange> changes = [];
        foreach (var item in compared)
        {
            var change = item.Change;
            if (item.Count is { } request)
            {
                change = change with { Entries = await counts.CountAsync(request, cancellationToken) };
            }

            changes.Add(change);
            if (item.RefusedWhenCounted && change.Entries > 0)
            {
                problems.Add(new RuntimeSchemaProblem(SchemaErrorCodes.UniqueBroken, $"the field '{change.Field}' of '{change.Type}' cannot be unique: {change.Entries} entries share a value with another") { Type = change.Type, Field = change.Field, Entries = change.Entries });
            }

            if (item is { RefusedWithEntries: true, Before: { } owner })
            {
                if (!entriesOf.TryGetValue(owner, out var entries))
                {
                    entriesOf[owner] = entries = await counts.EntriesOfAsync(owner, cancellationToken);
                }

                if (entries > 0)
                {
                    problems.Add(new RuntimeSchemaProblem(SchemaErrorCodes.FixedByEntries, FixedMessage(change, owner, entries)) { Type = change.Type, Field = change.Field, Entries = entries });
                }
            }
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

        return new Evaluated(model, changes, problems);
    }

    private static string FixedMessage(RuntimeSchemaChange change, SchemaType owner, long entries)
    {
        var what = (change.Kind, change.Property) switch
        {
            (RuntimeSchemaChangeKind.TypeRenamed, _) => $"the name of {RuntimeSchemaMerge.Describe(owner)}",
            (_, { } property) when change.Field is { } field => $"'{property}' of the field '{field}' of {RuntimeSchemaMerge.Describe(owner)}",
            _ => $"'{change.Property}' of {RuntimeSchemaMerge.Describe(owner)}",
        };
        return $"{what} is fixed: it has {entries} {(entries == 1 ? "entry" : "entries")}, those in the trash included";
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

    // An id that was deleted for good is never used again: a job may still be removing its values.
    private static async Task<List<RuntimeSchemaProblem>> DeletedIdsAsync(AsyncServiceScope own, List<string> brought, CancellationToken cancellationToken)
    {
        if (brought.Count == 0)
        {
            return [];
        }

        HashSet<string> known = new(StringComparer.Ordinal);
        await foreach (var snapshot in own.ServiceProvider.GetRequiredService<CmsDbContext>().Set<SchemaHistoryRow>().AsNoTracking()
            .Where(row => row.Source == RuntimeSchemaKeeper.Source)
            .Select(row => row.Snapshot)
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken))
        {
            known.UnionWith(brought.Where(id => snapshot.Contains($"\"id\": \"{id}\"", StringComparison.Ordinal)));
        }

        return [.. known.Select(id => new RuntimeSchemaProblem(SchemaErrorCodes.InvalidId, $"the id '{id}' was that of a type or field that was deleted for good, and is not used again; leave it out"))];
    }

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
                .SelectMany(change => change.Kind == RuntimeSchemaChangeKind.TypeRestored ? walk.WithRoomForBlocks() : walk.HoldersOf(walk.FindById(change.TypeId!)!))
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

    private SchemaModel ModelOf(SchemaSourceRow? row) => row is null ? schemas.Current : SchemaComposition.Compose(schemas.Current, row.Definitions);

    private RuntimeSchemaCounts CountsOf(AsyncServiceScope own, SchemaModel model) => new(own.ServiceProvider.GetRequiredService<CmsDbContext>(), model, time);

    private static Task<SchemaSourceRow?> ReadRowAsync(AsyncServiceScope own, CancellationToken cancellationToken) =>
        own.ServiceProvider.GetRequiredService<CmsDbContext>().Set<SchemaSourceRow>().AsNoTracking().FirstOrDefaultAsync(row => row.Name == RuntimeSchemaKeeper.Source, cancellationToken);

    private RuntimeSchemaState StateOf(SchemaSourceRow? row) => row is null
        ? new RuntimeSchemaState(SchemaJsonWriter.WriteDefinitions(new SchemaModel([], schemas.Current.FieldTypes)), 0, null, null)
        : new RuntimeSchemaState(row.Definitions, row.Version, row.UpdatedAt, row.UpdatedBy);

    private RuntimeSchemaException Moved(long expected, SchemaSourceRow? row) => new(
        [new RuntimeSchemaProblem(SchemaErrorCodes.DefinitionsMoved, row is null
            ? $"the change was made against version {expected} of the types, and there is none yet"
            : $"the change was made against version {expected} of the types, and version {row.Version} was saved at {row.UpdatedAt:u}{(row.UpdatedBy is { } by ? $" by user {by}" : "")}; read the types again and repeat the change")],
        StateOf(row));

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

    private sealed record Change(SchemaModel Model, IReadOnlyList<RuntimeSchemaChange> Changes, Func<long, IReadOnlyList<Job>> Jobs);

    private sealed record Evaluated(SchemaModel? Model, IReadOnlyList<RuntimeSchemaChange> Changes, IReadOnlyList<RuntimeSchemaProblem> Problems);
}
