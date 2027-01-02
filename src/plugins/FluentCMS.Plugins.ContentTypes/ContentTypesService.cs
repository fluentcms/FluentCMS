using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Events;
using FluentCMS.Schema;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.ContentTypes;

// Who may see and change the types defined at run time, and the record of who did. The types are those of the instance, so
// every permission is asked for in the instance and not in the site of the request, and before anything is read. A change
// needs types.read beside its own permission, since its answers and refusals name types.
internal sealed class ContentTypesService(
    IRuntimeSchema runtime,
    ISchemaAccessor schemas,
    IPermissionChecker permissions,
    ChangeReader changes,
    UsedNames names,
    IContentService content,
    IUserDirectory users,
    Deletions deletions,
    IOperationContextAccessor operation,
    TimeProvider time,
    IOptions<ContentTypesOptions> options)
{
    // The most characters of a detail that the activity log keeps.
    private const int DetailMaxLength = 256;

    private const string JobGone = "The job of the deletion is not known any more; delete it again to start another.";

    private const string ValuesLeft = "The job of the deletion has ended and entries still hold values of the field; delete it again to start another.";

    // The permission that core asks for on the list of jobs. The error of a job can name internals of the host.
    private const string JobsPermission = "jobs.manage";

    private const string AttemptFailed = "An attempt of its job failed. The list of jobs has the error, for those with the permission jobs.manage.";

    // How long a deletion that has ended stays in the list, from when it was first seen there.
    private static readonly TimeSpan EndedShown = TimeSpan.FromDays(1);

    public async Task<TypeList> ListAsync(bool retired, CancellationToken cancellationToken)
    {
        await RequireAsync(null, cancellationToken);
        var catalogue = await ReadAsync(cancellationToken);
        var entries = await runtime.CountEntriesByTypeAsync(cancellationToken);
        List<TypeSummary> items = [];
        foreach (var type in catalogue.Types.Where(type => retired || !type.Retired).OrderBy(type => type.Name, StringComparer.Ordinal).ThenBy(type => type.Kind))
        {
            items.Add(new TypeSummary(
                type.Name,
                type.Kind,
                type.Origin,
                type.Id,
                type.DisplayName,
                type.Retired,
                type.Purging,
                type.Fields.Count(field => !field.Retired),
                type.Fields.Count(field => field.Retired),
                type.Id is { } id && entries.TryGetValue(id, out var count) ? count : null,
                UsedNames.Covers(type.Kind) ? null : UsesOf(catalogue, type).DistinctBy(use => (use.Type, use.Kind)).Count()));
        }

        var limits = options.Value;
        return new TypeList(
            catalogue.State.Version,
            catalogue.State.UpdatedAt,
            await AuthorAsync(catalogue.State, cancellationToken),
            new TypeListLimits(new TypeLimit(catalogue.Runtime.Count, limits.MaxTypes), limits.MaxFieldsPerType, limits.MaxIndexedFieldsPerType, limits.MaxPatternLength, limits.MaxEntryBytes),
            items);
    }

    public async Task<TypeDetail> GetAsync(string name, SchemaTypeKind? kind, bool retired, CancellationToken cancellationToken)
    {
        await RequireAsync(null, cancellationToken);
        var catalogue = await ReadAsync(cancellationToken);
        var type = Find(catalogue.Types.Where(type => retired || !type.Retired), name, kind);
        return await DetailAsync(catalogue, type, retired, isRead: true, cancellationToken);
    }

    public async Task<EntryCount> CountAsync(string name, SchemaTypeKind? kind, string? fieldId, CancellationToken cancellationToken)
    {
        await RequireAsync(null, cancellationToken);
        var type = FindDefinedHere(await ReadAsync(cancellationToken), name, kind);
        return new EntryCount(await runtime.CountEntriesAsync(fieldId is null ? type.Id! : FindField(type, fieldId).Id!, cancellationToken));
    }

    // What an import takes. A type that is being deleted for good is left out, since it cannot come back.
    public async Task<JsonObject> ExportAsync(CancellationToken cancellationToken)
    {
        await RequireAsync(null, cancellationToken);
        return Exported(await runtime.ReadAsync(cancellationToken));
    }

    private static JsonObject Exported(RuntimeSchemaState state) => Definitions.Of(Definitions.Types(Definitions.Parse(state.Definitions)).Where(type => !type.Purging));

    public async Task<TypePlan> PlanAsync(PlanRequest request, CancellationToken cancellationToken)
    {
        await RequireAsync(request.Import ? ContentTypesPermissions.Import : ContentTypesPermissions.Manage, cancellationToken);
        if (request.Retired is { } retired)
        {
            if (request.Name is null || request.Import)
            {
                throw Definitions.Invalid("plan of a retire or a restore needs the name of a type and is not one of an import");
            }

            var (_, change) = RetiredChange(await ReadAsync(cancellationToken), request.Name, request.Kind, request.FieldId, retired);
            var planned = await PlanAsync(change, cancellationToken);
            return new TypePlan(planned.Version, Shown(planned.Changes), planned.Problems);
        }

        var sent = Definitions.Read(request.Definitions ?? default);
        var catalogue = await ReadAsync(cancellationToken);
        var use = request.Import ? ChangeUse.Import : request.Name is null ? ChangeUse.Create : ChangeUse.Update;
        var current = use == ChangeUse.Update ? FindInUse(catalogue, request.Name!, request.Kind) : null;
        var prepared = await changes.ReadAsync(use, catalogue, sent, current, request.ReuseNames, cancellationToken);

        // What is over a limit is not worked through, nor its entries read.
        if (prepared.Problems.Any(ChangeReader.IsLimit))
        {
            return new TypePlan(catalogue.State.Version, [], prepared.Problems);
        }

        var plan = await PlanAsync(prepared.Json, cancellationToken);
        List<RuntimeSchemaProblem> problems = [.. prepared.Problems];
        problems.AddRange(plan.Problems.Where(problem => !problems.Any(own => own.Code == problem.Code && own.Type == problem.Type && own.Field == problem.Field)));
        return new TypePlan(plan.Version, Shown(plan.Changes), problems);
    }

    public async Task<TypeChanged> CreateAsync(TypeRequest request, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Manage, cancellationToken);
        var version = VersionOf(request.Version);
        var sent = Definitions.Read(request.Definitions);
        var catalogue = await ReadAsync(version, cancellationToken);
        var prepared = await changes.ReadAsync(ChangeUse.Create, catalogue, sent, null, request.ReuseNames, cancellationToken);
        var result = await SaveAsync(prepared, version, done => [new ContentTypeCreatedEvent(AddedId(done), sent[0].Name, sent[0].Kind, done.State.Version, Reused(prepared, done.State.Version))], cancellationToken);
        return await ChangedAsync(result, AddedId(result), cancellationToken);

        static string AddedId(RuntimeSchemaResult done) => done.Changes.Single(change => change.Kind == RuntimeSchemaChangeKind.TypeAdded).TypeId!;
    }

    public async Task<TypeChanged> UpdateAsync(string name, SchemaTypeKind? kind, TypeRequest request, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Manage, cancellationToken);
        var version = VersionOf(request.Version);
        var sent = Definitions.Read(request.Definitions);
        var catalogue = await ReadAsync(version, cancellationToken);
        return await UpdateAsync(catalogue, FindInUse(catalogue, name, kind), sent, request.ReuseNames, version, cancellationToken);
    }

    public async Task<TypeChanged> AddFieldAsync(string name, SchemaTypeKind? kind, FieldRequest request, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Manage, cancellationToken);
        var version = VersionOf(request.Version);
        var field = Definitions.ReadField(request.Field);
        var catalogue = await ReadAsync(version, cancellationToken);
        var type = FindInUse(catalogue, name, kind);
        var added = new FieldNode(field);
        if (added.Id is { } id)
        {
            throw new PluginException(ContentTypesErrorCodes.IdNotAccepted, $"The id '{id}' was sent for a new field; an id is given by the server, so leave it out.");
        }

        // A former name would make it a rename of the field that has the name.
        if (type.Fields.FirstOrDefault(other => !other.Retired && added.FormerNames.Append(added.Name).Contains(other.Name, StringComparer.OrdinalIgnoreCase)) is { } taken)
        {
            throw new PluginException(ContentTypesErrorCodes.NameTaken, $"The type '{type.Name}' has a field '{taken.Name}' already.");
        }

        return await UpdateAsync(catalogue, type, [type.With(field)], null, version, cancellationToken);
    }

    public async Task<TypeChanged> UpdateFieldAsync(string name, SchemaTypeKind? kind, string fieldId, FieldRequest request, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Manage, cancellationToken);
        var version = VersionOf(request.Version);
        var field = Definitions.ReadField(request.Field);
        var catalogue = await ReadAsync(version, cancellationToken);
        var type = FindInUse(catalogue, name, kind);
        var id = FindField(type, fieldId).Id!;
        if (new FieldNode(field).Id is { } sent && sent != id)
        {
            throw new PluginException(ContentTypesErrorCodes.IdNotAccepted, $"The field has the id '{id}' and not '{sent}'.");
        }

        field["id"] = id;
        return await UpdateAsync(catalogue, type, [type.With(field)], null, version, cancellationToken);
    }

    public async Task<TypeChanged> SetRetiredAsync(string name, SchemaTypeKind? kind, string? fieldId, bool retired, long? expected, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Manage, cancellationToken);
        var version = VersionOf(expected);
        var catalogue = await ReadAsync(version, cancellationToken);
        var (type, change) = RetiredChange(catalogue, name, kind, fieldId, retired);
        var result = await runtime.ApplyAsync(change.ToJsonString(), version, done => [.. done.Changes.Select(one => EventOf(one, done.State.Version)).OfType<CmsEvent>()], cancellationToken);
        return await ChangedAsync(result, type.Id!, cancellationToken);
    }

    private static (TypeNode Type, JsonObject Change) RetiredChange(Catalogue catalogue, string name, SchemaTypeKind? kind, string? fieldId, bool retired)
    {
        var type = fieldId is null ? FindDefinedHere(catalogue, name, kind) : FindInUse(catalogue, name, kind);
        ThrowIfPurging(type);
        if (fieldId is null)
        {
            var whole = type.With();
            whole.Json["retired"] = retired;
            return (type, Definitions.Of([whole]));
        }

        var field = FindField(type, fieldId).Json.DeepClone().AsObject();
        field["retired"] = retired;
        return (type, Definitions.Of([type.With(field)]));
    }

    // The entries go with the type, so its name has to be sent when it has any. A type that is being deleted already gets
    // another job when its own has stopped, which core decides, and is otherwise answered with the job it has.
    public async Task<DeletionQueued> DeleteTypeAsync(string name, SchemaTypeKind? kind, long? expected, string? confirm, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Delete, cancellationToken);
        var version = VersionOf(expected);
        var catalogue = await ReadAsync(version, cancellationToken);
        var type = FindDefinedHere(catalogue, name, kind);
        var entries = await runtime.CountEntriesAsync(type.Id!, cancellationToken);
        if (type.Retired && !type.Purging && entries > 0 && confirm != type.Name)
        {
            throw new PluginException(ContentTypesErrorCodes.ConfirmationMissing, $"The type '{type.Name}' has {entries} {(entries == 1 ? "entry" : "entries")}, those in the trash included, which would be deleted for good with it; send its name as confirm.");
        }

        var known = await runtime.ListPurgesAsync(cancellationToken);
        var earlier = await deletions.FindAsync(type.Id!, cancellationToken);

        // Kept before the type goes, so that its name is never free without a word of who had it.
        var kept = type is { Retired: true, Purging: false } && UsedNames.Covers(type.Kind) && await names.KeepAsync(type.Name, type.Id!, cancellationToken);
        RuntimeSchemaPurgeResult result;
        try
        {
            result = await runtime.PurgeTypeAsync(type.Id!, version, done => [new ContentTypeDeletedEvent(type.Id!, type.Name, type.Kind, done.State.Version, entries)], cancellationToken);
        }
        catch when (kept)
        {
            await ForgetStillHeldAsync([type.Name]);
            throw;
        }

        await KeepAsync(new KeptDeletion(type.Id!, type.Name, type.Kind, null, null, default, null, default, entries), result, known, earlier);
        return new DeletionQueued(result.State.Version, type.Id!, type.Name, entries, result.JobId);
    }

    public async Task<DeletionQueued> DeleteFieldAsync(string name, SchemaTypeKind? kind, string fieldId, long? expected, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Delete, cancellationToken);
        var version = VersionOf(expected);
        var catalogue = await ReadAsync(version, cancellationToken);
        var type = FindDefinedHere(catalogue, name, kind);
        ThrowIfPurging(type);
        var field = type.Fields.FirstOrDefault(field => field.Id == fieldId);
        var known = await runtime.ListPurgesAsync(cancellationToken);
        var earlier = Definitions.IsId(fieldId) ? await deletions.FindAsync(fieldId, cancellationToken) : null;
        KeptDeletion? kept = null;

        // A field that is being deleted has left the definitions, and its deletion may be asked for again until it has ended.
        // Core would take the id of any field that was ever deleted, so what became of this one is looked up first.
        if (field is null)
        {
            kept = earlier?.FieldId == fieldId && earlier.TypeId == type.Id ? earlier : null;
            var purge = known.FirstOrDefault(purge => purge.FieldId == fieldId && purge.TypeId == type.Id);
            if ((kept is null ? purge?.Status ?? RuntimeSchemaPurgeStatus.Done : (await StateOfAsync(kept, purge, type, cancellationToken)).State) == RuntimeSchemaPurgeStatus.Done)
            {
                throw NoField(type, fieldId);
            }
        }

        var label = field?.Name ?? kept?.Field;
        var entries = field is null ? kept?.Entries ?? 0 : await runtime.CountEntriesAsync(fieldId, cancellationToken);
        var result = await runtime.PurgeFieldAsync(fieldId, version, done => [new ContentFieldDeletedEvent(type.Id!, type.Name, type.Kind, done.State.Version, fieldId, label, entries)], cancellationToken);
        await KeepAsync(new KeptDeletion(type.Id!, type.Name, type.Kind, fieldId, label, default, null, default, entries), result, known, earlier);
        return new DeletionQueued(result.State.Version, fieldId, label, entries, result.JobId);
    }

    // Nothing is kept of a deletion without a job, nor again of one that was under way already.
    private async Task KeepAsync(KeptDeletion asked, RuntimeSchemaPurgeResult result, IReadOnlyList<RuntimeSchemaPurge> known, KeptDeletion? earlier)
    {
        if (result.JobId is not { } job || known.Any(purge => purge.JobId == job))
        {
            return;
        }

        var by = operation.Current?.AuditPrincipal.Id is { } id && id != Guid.Empty ? id : (Guid?)null;
        var replaces = known.FirstOrDefault(purge => purge.TypeId == asked.TypeId && purge.FieldId == asked.FieldId)?.JobId;
        await deletions.KeepAsync(asked with { JobId = job, By = by, At = time.GetUtcNow(), Replaces = replaces }, earlier?.JobId, CancellationToken.None);
    }

    // A type leaves the definitions when its deletion ends, and a field when it is asked for. So a field was deleted when none of
    // its values is left, whatever the jobs say: a deletion takes several, one after another, and the retention or somebody may
    // have removed the last. A failed job outlives a succeeded one, which may have ended after it.
    private async Task<(RuntimeSchemaPurgeStatus State, string? Error)> StateOfAsync(KeptDeletion deletion, RuntimeSchemaPurge? purge, TypeNode? type, CancellationToken cancellationToken)
    {
        if (deletion.Ended is not null || type is null)
        {
            return (RuntimeSchemaPurgeStatus.Done, null);
        }

        var hasEnded = purge?.Status == RuntimeSchemaPurgeStatus.Done;
        var hasFailed = purge?.Status == RuntimeSchemaPurgeStatus.Failed && purge.JobId != deletion.Replaces;
        if (purge is not null && (hasEnded || hasFailed ? deletion.FieldId is null : purge.Status != RuntimeSchemaPurgeStatus.Failed))
        {
            return (purge.Status, purge.Error);
        }

        return deletion.FieldId is { } field && (type.Purging || await runtime.CountEntriesAsync(field, cancellationToken) == 0)
            ? (RuntimeSchemaPurgeStatus.Done, null)
            : (RuntimeSchemaPurgeStatus.Failed, hasFailed ? purge!.Error : deletion.Failed ?? (hasEnded ? ValuesLeft : JobGone));
    }

    // The deletions that were asked for here, and those that host code asked core for. One that has ended stays for a day after
    // it was first seen here, so that every reader learns of it.
    public async Task<DeletionList> DeletionsAsync(CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Delete, cancellationToken);

        // The jobs are read last, so that a deletion asked for in between is not taken for one that lost its job.
        var kept = await deletions.ReadAsync(cancellationToken);
        var types = (await ReadAsync(cancellationToken)).Runtime.ToDictionary(type => type.Id!, StringComparer.Ordinal);
        var purges = (await runtime.ListPurgesAsync(cancellationToken)).ToDictionary(purge => purge.FieldId ?? purge.TypeId, StringComparer.Ordinal);
        var authors = await AuthorsAsync([.. kept.Select(deletion => deletion.By).OfType<Guid>()], cancellationToken);
        var now = time.GetUtcNow();
        var seesErrors = await permissions.AllowsAsync(JobsPermission, null, cancellationToken);
        string? Shown(string? error) => error is null or JobGone or ValuesLeft || seesErrors ? error : AttemptFailed;
        List<Deletion> items = [];
        List<string> forgotten = [];
        foreach (var deletion in kept.OrderBy(deletion => deletion.At))
        {
            var purge = purges.GetValueOrDefault(deletion.Id);
            if (deletion.Ended < now - EndedShown)
            {
                // While a job of it is left, only what is kept tells that the deletion ended.
                if (purge is null)
                {
                    forgotten.Add(deletion.Id);
                }

                continue;
            }

            var (state, error) = await StateOfAsync(deletion, purge, types.GetValueOrDefault(deletion.TypeId), cancellationToken);
            if (state == RuntimeSchemaPurgeStatus.Done && deletion.Ended is null)
            {
                await deletions.NoteAsync(deletion.Id, deletion.JobId, one => one with { Ended = now }, cancellationToken);
            }

            items.Add(new Deletion(deletion.TypeId, deletion.Type, deletion.Kind, deletion.FieldId, deletion.Field, state, purge?.JobId ?? deletion.JobId, Shown(error), deletion.Entries, deletion.By is { } by ? authors[by] : null, deletion.At));
        }

        var asked = kept.Select(deletion => deletion.Id).ToHashSet(StringComparer.Ordinal);
        items.AddRange(purges.Values
            .Where(purge => purge.Status != RuntimeSchemaPurgeStatus.Done && !asked.Contains(purge.FieldId ?? purge.TypeId) && types.ContainsKey(purge.TypeId))
            .Select(purge => new Deletion(purge.TypeId, types[purge.TypeId].Name, types[purge.TypeId].Kind, purge.FieldId, null, purge.Status, purge.JobId, Shown(purge.Error), null, null, null)));
        items.AddRange(types.Values
            .Where(type => type.Purging && !asked.Contains(type.Id!) && !purges.ContainsKey(type.Id!))
            .Select(type => new Deletion(type.Id!, type.Name, type.Kind, null, null, RuntimeSchemaPurgeStatus.Failed, null, JobGone, null, null, null)));

        if (forgotten.Count > 0)
        {
            await deletions.ForgetAsync(forgotten, cancellationToken);
        }

        return new DeletionList(items);
    }

    public async Task<TypesImported> ImportAsync(TypeRequest request, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Import, cancellationToken);
        var version = VersionOf(request.Version);
        var sent = Definitions.Read(request.Definitions);
        var catalogue = await ReadAsync(version, cancellationToken);
        var prepared = await changes.ReadAsync(ChangeUse.Import, catalogue, sent, null, request.ReuseNames, cancellationToken);
        var result = await SaveAsync(prepared, version, Imported, cancellationToken);
        return new TypesImported(result.State.Version, Exported(result.State), Shown([.. result.Changes.Select(change => change with { Entries = null, TrashedPastRetention = null })]));

        IReadOnlyList<CmsEvent> Imported(RuntimeSchemaResult done)
        {
            if (done.Changes.Count == 0)
            {
                return [];
            }

            var renamed = done.Changes.Where(change => change.Kind == RuntimeSchemaChangeKind.TypeRenamed).ToLookup(change => change.Type, change => change.FormerName, StringComparer.Ordinal);
            var types = done.Changes.Select(change => change.Type).Distinct(StringComparer.Ordinal).Select(type => renamed[type].FirstOrDefault() is { } former ? $"{type} (was {former})" : type);
            return [new ContentTypesImportedEvent(done.State.Version, Detail([.. types], "types", done.State.Version), done.Changes.Count, Reused(prepared, done.State.Version))];
        }
    }

    private async Task<TypeChanged> UpdateAsync(Catalogue catalogue, TypeNode current, List<TypeNode> sent, IReadOnlyList<string>? reuse, long version, CancellationToken cancellationToken)
    {
        var prepared = await changes.ReadAsync(ChangeUse.Update, catalogue, sent, current, reuse, cancellationToken);
        var result = await SaveAsync(prepared, version, Changed, cancellationToken);
        return await ChangedAsync(result, current.Id!, cancellationToken);

        IReadOnlyList<CmsEvent> Changed(RuntimeSchemaResult done)
        {
            if (done.Changes.Count == 0)
            {
                return [];
            }

            var summary = Detail([.. done.Changes.Select(Describe).Distinct(StringComparer.Ordinal)], "changes", done.State.Version);
            return [new ContentTypeChangedEvent(current.Id!, sent[0].Name, sent[0].Kind, done.State.Version, summary, Reused(prepared, done.State.Version))];
        }
    }

    private async Task<RuntimeSchemaResult> SaveAsync(PreparedChange prepared, long version, Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>> raise, CancellationToken cancellationToken)
    {
        ThrowIfRefused(prepared.Problems);
        List<string> kept = [];
        try
        {
            foreach (var (name, typeId) in prepared.Left)
            {
                if (await names.KeepAsync(name, typeId, cancellationToken))
                {
                    kept.Add(name);
                }
            }

            // Event handlers run before the apply returns. One that renames or deletes the type keeps the name anew, and that
            // must stay, or a later type would take the name, and the access that still names it, without a word.
            List<(string Name, long Version)> taken = [];
            foreach (var name in prepared.Taken)
            {
                if (await names.VersionAsync(name, cancellationToken) is { } read)
                {
                    taken.Add((name, read));
                }
            }

            var result = await ApplyAsync(prepared.Json, version, raise, cancellationToken);
            foreach (var (name, read) in taken)
            {
                await names.ForgetAsync(name, read, CancellationToken.None);
            }

            return result;
        }
        catch (Exception) when (kept.Count > 0)
        {
            await ForgetStillHeldAsync(kept);
            throw;
        }
    }

    // After a change that failed: a name that its type still has was not given up. A change that was stored before it failed
    // keeps it.
    private async Task ForgetStillHeldAsync(IReadOnlyList<string> kept)
    {
        var catalogue = await ReadAsync(CancellationToken.None);
        foreach (var name in kept.Where(name => catalogue.Runtime.Any(type => type.Name == name && UsedNames.Covers(type.Kind) && !type.Purging)))
        {
            await names.ForgetAsync(name, CancellationToken.None);
        }
    }

    // Core refuses what it cannot take with RuntimeSchemaException. A value it did not expect is the client's mistake too, so
    // it is answered as one here, unless core had taken the change, as it has once it asks for the events.
    private async Task<RuntimeSchemaResult> ApplyAsync(JsonObject definitions, long version, Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>> raise, CancellationToken cancellationToken)
    {
        var accepted = false;
        try
        {
            return await runtime.ApplyAsync(definitions.ToJsonString(), version, Raise, cancellationToken);
        }
        catch (Exception exception) when (!accepted && IsUnexpectedValue(exception))
        {
            throw UnexpectedValue();
        }

        IReadOnlyList<CmsEvent> Raise(RuntimeSchemaResult done)
        {
            accepted = true;
            return raise(done);
        }
    }

    private async Task<RuntimeSchemaPlan> PlanAsync(JsonObject definitions, CancellationToken cancellationToken)
    {
        try
        {
            return await runtime.PlanAsync(definitions.ToJsonString(), cancellationToken);
        }
        catch (Exception exception) when (IsUnexpectedValue(exception))
        {
            throw UnexpectedValue();
        }
    }

    private static bool IsUnexpectedValue(Exception exception) => exception is ArgumentException or FormatException or OverflowException or InvalidCastException or JsonException;

    private static PluginException UnexpectedValue() => Definitions.Invalid("definitions hold a value that a type or a field cannot have");

    private static void ThrowIfRefused(IReadOnlyList<RuntimeSchemaProblem> problems)
    {
        if (problems.Count == 0)
        {
            return;
        }

        if (problems[0].Code == ContentTypesErrorCodes.BeingDeleted)
        {
            throw new RuntimeSchemaException([problems[0]]);
        }

        throw new PluginException(problems[0].Code, string.Join(" ", problems.Select(problem => problem.Message)));
    }

    private static ContentTypeEvent? EventOf(RuntimeSchemaChange change, long version) => change.Kind switch
    {
        RuntimeSchemaChangeKind.TypeRetired => new ContentTypeRetiredEvent(change.TypeId!, change.Type, change.TypeKind, version),
        RuntimeSchemaChangeKind.TypeRestored => new ContentTypeRestoredEvent(change.TypeId!, change.Type, change.TypeKind, version),
        RuntimeSchemaChangeKind.FieldRetired => new ContentFieldRetiredEvent(change.TypeId!, change.Type, change.TypeKind, version, change.FieldId!, change.Field!),
        RuntimeSchemaChangeKind.FieldRestored => new ContentFieldRestoredEvent(change.TypeId!, change.Type, change.TypeKind, version, change.FieldId!, change.Field!),
        _ => null,
    };

    private static List<TypeChange> Shown(IReadOnlyList<RuntimeSchemaChange> done) =>
        [.. done.Select(change => new TypeChange(change.Kind, change.TypeKind, change.Type, change.TypeId, change.Field, change.FieldId, change.Property, change.FormerName, change.Effect, change.Entries, change.TrashedPastRetention))];

    private static string? Reused(PreparedChange prepared, long version) => prepared.Taken.Count == 0 ? null : Detail(prepared.Taken, "names", version);

    // The activity log cuts a long detail, so that is a count, and the schema history, with a row for each version, has the rest.
    private static string Detail(IReadOnlyCollection<string> items, string what, long version)
    {
        var all = string.Join(", ", items);
        return all.Length <= DetailMaxLength ? all : string.Create(CultureInfo.InvariantCulture, $"{items.Count} {what}; see version {version} in the schema history");
    }

    private static string Describe(RuntimeSchemaChange change) => (change.Field, change.Property) switch
    {
        _ when change.FormerName is { } former => $"{change.Kind} {change.Field ?? change.Type} (was {former})",
        ({ } field, { } property) => $"{change.Kind} {field}.{property}",
        ({ } field, null) => $"{change.Kind} {field}",
        (null, { } property) => $"{change.Kind} {property}",
        _ => change.Kind.ToString(),
    };

    private async Task RequireAsync(string? permission, CancellationToken cancellationToken)
    {
        await permissions.RequireAsync(ContentTypesPermissions.Read, null, cancellationToken);
        if (permission is not null)
        {
            await permissions.RequireAsync(permission, null, cancellationToken);
        }
    }

    private async Task<Catalogue> ReadAsync(CancellationToken cancellationToken)
    {
        var state = await runtime.ReadAsync(cancellationToken);
        return new Catalogue(state, Definitions.Types(Definitions.Parse(state.Definitions)), [.. HostTypes.Of(schemas.Current)]);
    }

    // A version that moved is refused before anything else about the change, since what is wrong with it may be that.
    private async Task<Catalogue> ReadAsync(long version, CancellationToken cancellationToken)
    {
        var catalogue = await ReadAsync(cancellationToken);
        return catalogue.State.Version == version ? catalogue : throw await MovedAsync(version, catalogue.State, cancellationToken);
    }

    private async Task<RuntimeSchemaException> MovedAsync(long version, RuntimeSchemaState state, CancellationToken cancellationToken)
    {
        var by = await AuthorAsync(state, cancellationToken) switch
        {
            { Name: { } name } author => $" by {name} ({author.Id})",
            { } author => $" by {author.Id}",
            null => "",
        };
        var since = state.UpdatedAt is { } at ? string.Create(CultureInfo.InvariantCulture, $"version {state.Version} was saved at {at:u}{by}") : "there is none yet";
        return new RuntimeSchemaException(
            [new RuntimeSchemaProblem(ContentTypesErrorCodes.DefinitionsMoved, string.Create(CultureInfo.InvariantCulture, $"The change was made against version {version} of the types, and {since}; read the types again."))],
            state);
    }

    private static long VersionOf(long? version) =>
        version ?? throw new PluginException(ContentTypesErrorCodes.VersionMissing, "Send the version of the types that the change was made against, as the read of a type answers it.");

    private static TypeNode Find(IEnumerable<TypeNode> types, string name, SchemaTypeKind? kind)
    {
        var found = types.Where(type => type.Name == name && (kind is not { } asked || Definitions.SameSpace(type.Kind, asked))).ToList();
        return found.Count switch
        {
            0 => throw new PluginException(ContentTypesErrorCodes.TypeNotFound, "There is no such type."),
            1 => found[0],
            _ => throw new PluginException(ContentTypesErrorCodes.AmbiguousName, $"The name '{name}' is that of a {string.Join(" and a ", found.Select(type => ChangeReader.KindName(type.Kind)))}; say which with kind."),
        };
    }

    private static TypeNode FindDefinedHere(Catalogue catalogue, string name, SchemaTypeKind? kind)
    {
        var type = Find(catalogue.Types, name, kind);
        return type.Origin == SchemaOrigin.Runtime
            ? type
            : throw new PluginException(ContentTypesErrorCodes.DefinedInCode, $"The {ChangeReader.KindName(type.Kind)} '{name}' is defined in the code of the host, which alone changes it.");
    }

    private static TypeNode FindInUse(Catalogue catalogue, string name, SchemaTypeKind? kind)
    {
        var type = FindDefinedHere(catalogue, name, kind);
        ThrowIfPurging(type);
        return type.Retired
            ? throw new PluginException(ContentTypesErrorCodes.TypeRetired, $"The {ChangeReader.KindName(type.Kind)} '{name}' is retired; restore it before it is changed.")
            : type;
    }

    private static void ThrowIfPurging(TypeNode type)
    {
        if (type.Purging)
        {
            throw new RuntimeSchemaException([new RuntimeSchemaProblem(ContentTypesErrorCodes.BeingDeleted, $"The {ChangeReader.KindName(type.Kind)} '{type.Name}' is being deleted for good.") { Type = type.Name }]);
        }
    }

    private static FieldNode FindField(TypeNode type, string id) => type.Fields.FirstOrDefault(field => field.Id == id) ?? throw NoField(type, id);

    private static PluginException NoField(TypeNode type, string id) =>
        new(ContentTypesErrorCodes.FieldNotFound, Definitions.IsId(id) ? $"The type '{type.Name}' has no field with the id '{id}'." : $"The type '{type.Name}' has no such field; a field is named by its id.");

    private async Task<TypeChanged> ChangedAsync(RuntimeSchemaResult result, string typeId, CancellationToken cancellationToken)
    {
        var catalogue = new Catalogue(result.State, Definitions.Types(Definitions.Parse(result.State.Definitions)), [.. HostTypes.Of(schemas.Current)]);
        var type = catalogue.Runtime.Single(type => type.Id == typeId);
        return new TypeChanged(result.State.Version, await DetailAsync(catalogue, type, retired: true, isRead: false, cancellationToken), Shown([.. result.Changes.Select(change => change with { Entries = null, TrashedPastRetention = null })]));
    }

    // The count of a block reads every entry that may hold one, so only a read has it.
    private async Task<TypeDetail> DetailAsync(Catalogue catalogue, TypeNode type, bool retired, bool isRead, CancellationToken cancellationToken)
    {
        var limits = options.Value;
        var fields = type.Fields.ToList();
        var shown = retired ? type : type.With([.. fields.Where(field => !field.Retired).Select(field => field.Json)]);
        TypeEntries? entries = (isRead || UsedNames.Covers(type.Kind)) && await EntriesAsync(type, cancellationToken) is { } total
            ? new TypeEntries(total, isRead && UsedNames.Covers(type.Kind) && !type.Retired ? await SiteEntriesAsync(type.Name, cancellationToken) : null)
            : null;
        return new TypeDetail(
            catalogue.State.Version,
            catalogue.State.UpdatedAt,
            await AuthorAsync(catalogue.State, cancellationToken),
            type.Name,
            type.Kind,
            type.Origin,
            type.Id,
            type.Retired,
            type.Purging,
            Definitions.Of([shown]),
            entries,
            UsesOf(catalogue, type),
            new TypeLimits(
                new TypeLimit(catalogue.Runtime.Count, limits.MaxTypes),
                new TypeLimit(fields.Count, limits.MaxFieldsPerType),
                new TypeLimit(fields.Count(field => field.Indexed), limits.MaxIndexedFieldsPerType),
                limits.MaxPatternLength,
                limits.MaxEntryBytes),
            [.. fields.Select(field => field.Id).OfType<string>().Intersect(catalogue.State.Building)]);
    }

    private static List<TypeUse> UsesOf(Catalogue catalogue, TypeNode type) =>
        [.. catalogue.Types
            .SelectMany(holder => holder.Fields.Where(field => field.Refers(type.Kind, type.Name))
                .Select(field => new TypeUse(holder.Name, holder.Kind, holder.Origin, field.Name, field.Id, holder.Retired || field.Retired)))
            .OrderBy(use => use.Type, StringComparer.Ordinal)];

    // Null for what has no count, and for a type that was deleted since the definitions were read.
    private async Task<long?> EntriesAsync(TypeNode type, CancellationToken cancellationToken)
    {
        if (type.Origin != SchemaOrigin.Runtime || type.Kind == SchemaTypeKind.Component)
        {
            return null;
        }

        try
        {
            return await runtime.CountEntriesAsync(type.Id!, cancellationToken);
        }
        catch (RuntimeSchemaException)
        {
            return null;
        }
    }

    // The content service counts what the caller may read, so a caller without the type has no counts here.
    private async Task<SiteEntries?> SiteEntriesAsync(string type, CancellationToken cancellationToken)
    {
        try
        {
            var published = await content.CountAsync(type, new CountOptions { Status = QueryStatus.Published }, cancellationToken);
            var all = await content.CountAsync(type, new CountOptions { Status = QueryStatus.Draft }, cancellationToken);
            var trash = await content.QueryTrashAsync(type, new ContentQuery { Page = new PageRequest { Size = 1 } }, cancellationToken);
            return new SiteEntries(published, Math.Max(0, all - published), trash.Total ?? 0);
        }
        catch (Exception exception) when (exception is ContentAccessDeniedException or PermissionDeniedException or ValidationException)
        {
            return null;
        }
    }

    private async Task<TypeAuthor?> AuthorAsync(RuntimeSchemaState state, CancellationToken cancellationToken) =>
        state.UpdatedBy is { } id ? (await AuthorsAsync([id], cancellationToken))[id] : null;

    // An address is personal data that types.read does not open.
    private async Task<Dictionary<Guid, TypeAuthor>> AuthorsAsync(HashSet<Guid> ids, CancellationToken cancellationToken)
    {
        var names = ids.Count == 0 ? [] : (await users.FindAsync(ids, cancellationToken)).ToDictionary(user => user.Id, user => user.DisplayName);
        return ids.ToDictionary(id => id, id => new TypeAuthor(id, names.GetValueOrDefault(id) is { } name && !name.Contains('@', StringComparison.Ordinal) ? name : null));
    }
}
