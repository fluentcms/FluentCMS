using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Events;
using FluentCMS.Jobs;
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
    IJobDeadLetters deadLetters,
    IEventBus events,
    IOptions<ContentTypesOptions> options)
{
    // The types of core's jobs that delete a type or a field for good.
    internal const string TypeDeletionJob = "schema.type.purge";
    internal const string FieldDeletionJob = "schema.field.purge";

    private const int DeadLetterPage = 100;
    private const int DeadLetterPages = 10;

    public async Task<TypeList> ListAsync(bool retired, CancellationToken cancellationToken)
    {
        await RequireAsync(null, cancellationToken);
        var catalogue = await ReadAsync(cancellationToken);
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
                await EntriesAsync(type, cancellationToken),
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
        return await DetailAsync(catalogue, type, retired, withSite: true, cancellationToken);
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
        return Definitions.Of((await ReadAsync(cancellationToken)).Runtime.Where(type => !type.Purging));
    }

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
        var plan = await PlanAsync(prepared.Json, cancellationToken);
        List<RuntimeSchemaProblem> problems = [.. prepared.Problems, .. Apart(plan.Changes)];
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
        var result = await SaveAsync(prepared, version, cancellationToken);
        var id = result.Changes.Single(change => change.Kind == RuntimeSchemaChangeKind.TypeAdded).TypeId!;
        await events.PublishAsync(new ContentTypeCreatedEvent(id, sent[0].Name, sent[0].Kind, result.State.Version), CancellationToken.None);
        return await ChangedAsync(result, id, cancellationToken);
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
        var result = await runtime.ApplyAsync(change.ToJsonString(), version, cancellationToken);
        foreach (var done in result.Changes)
        {
            await PublishAsync(done, result.State.Version);
        }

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

    // The entries go with the type, so its name has to be sent when it has any. A type that is being deleted already has its
    // job queued again when that has stopped, which core decides.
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

        // Kept before the type goes, so that its name is never free without a word of who had it.
        var kept = type is { Retired: true, Purging: false } && UsedNames.Covers(type.Kind) && await names.KeepAsync(type.Name, type.Id!, cancellationToken);
        RuntimeSchemaState state;
        try
        {
            state = await runtime.PurgeTypeAsync(type.Id!, version, cancellationToken);
        }
        catch when (kept)
        {
            await ForgetStillHeldAsync([type.Name]);
            throw;
        }

        await events.PublishAsync(new ContentTypeDeletedEvent(type.Id!, type.Name, type.Kind, state.Version, entries), CancellationToken.None);
        return new DeletionQueued(state.Version, type.Id!, type.Name, entries);
    }

    public async Task<DeletionQueued> DeleteFieldAsync(string name, SchemaTypeKind? kind, string fieldId, long? expected, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Delete, cancellationToken);
        var version = VersionOf(expected);
        var catalogue = await ReadAsync(version, cancellationToken);
        var type = FindDefinedHere(catalogue, name, kind);
        ThrowIfPurging(type);
        var field = type.Fields.FirstOrDefault(field => field.Id == fieldId);

        // A field that is being deleted has left the definitions. Core knows its id, and queues its job again when that has
        // stopped. An id that stands in another type is not one of those.
        if (field is null && (!Definitions.IsId(fieldId) || catalogue.Runtime.Any(other => other.Id == fieldId || other.Fields.Any(inner => inner.Id == fieldId))))
        {
            throw NoField(type, fieldId);
        }

        var entries = field is null ? 0 : await runtime.CountEntriesAsync(fieldId, cancellationToken);
        var state = await runtime.PurgeFieldAsync(fieldId, version, cancellationToken);
        await events.PublishAsync(new ContentFieldDeletedEvent(type.Id!, type.Name, type.Kind, state.Version, fieldId, field?.Name, entries), CancellationToken.None);
        return new DeletionQueued(state.Version, fieldId, field?.Name, entries);
    }

    // The types whose entries are still being deleted, and the jobs that stopped, as one does when a hook refuses the delete
    // of an entry. The same delete sent again queues the job again.
    public async Task<DeletionList> DeletionsAsync(CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Delete, cancellationToken);
        List<FailedDeletion> failed = [];
        for (var page = 0; page < DeadLetterPages; page++)
        {
            var jobs = await deadLetters.ListAsync(page * DeadLetterPage, DeadLetterPage, cancellationToken);
            failed.AddRange(jobs.Where(job => job.Type is TypeDeletionJob or FieldDeletionJob)
                .Select(job => new FailedDeletion(job.Id, job.Type == TypeDeletionJob ? "type" : "field", job.Attempts, job.LastError, job.DeadLetteredAt)));
            if (jobs.Count < DeadLetterPage)
            {
                break;
            }
        }

        var catalogue = await ReadAsync(cancellationToken);
        return new DeletionList([.. catalogue.Runtime.Where(type => type.Purging).Select(type => new DeletingType(type.Id!, type.Name, type.Kind))], failed);
    }

    public async Task<TypesImported> ImportAsync(TypeRequest request, CancellationToken cancellationToken)
    {
        await RequireAsync(ContentTypesPermissions.Import, cancellationToken);
        var version = VersionOf(request.Version);
        var sent = Definitions.Read(request.Definitions);
        var catalogue = await ReadAsync(version, cancellationToken);
        var prepared = await changes.ReadAsync(ChangeUse.Import, catalogue, sent, null, request.ReuseNames, cancellationToken);
        var result = await SaveAsync(prepared, version, cancellationToken);
        if (result.Changes.Count > 0)
        {
            var types = string.Join(", ", result.Changes.Select(change => change.Type).Distinct(StringComparer.Ordinal));
            await events.PublishAsync(new ContentTypesImportedEvent(result.State.Version, types, result.Changes.Count), CancellationToken.None);
        }

        return new TypesImported(result.State.Version, Shown([.. result.Changes.Select(change => change with { Entries = null, TrashedPastRetention = null })]));
    }

    private async Task<TypeChanged> UpdateAsync(Catalogue catalogue, TypeNode current, List<TypeNode> sent, IReadOnlyList<string>? reuse, long version, CancellationToken cancellationToken)
    {
        var prepared = await changes.ReadAsync(ChangeUse.Update, catalogue, sent, current, reuse, cancellationToken);
        var result = await SaveAsync(prepared, version, cancellationToken);
        if (result.Changes.Count > 0)
        {
            var summary = string.Join(", ", result.Changes.Select(Describe).Distinct(StringComparer.Ordinal));
            await events.PublishAsync(new ContentTypeChangedEvent(current.Id!, sent[0].Name, sent[0].Kind, result.State.Version, summary), CancellationToken.None);
        }

        return await ChangedAsync(result, current.Id!, cancellationToken);
    }

    // The plan comes first, since only it says what a change would do before it is done. Both are made against the same version,
    // so what the plan let through is what is applied.
    private async Task<RuntimeSchemaResult> SaveAsync(PreparedChange prepared, long version, CancellationToken cancellationToken)
    {
        ThrowIfRefused(prepared.Problems);
        var plan = await PlanAsync(prepared.Json, cancellationToken);
        if (plan.Version != version)
        {
            throw Moved(version, await runtime.ReadAsync(cancellationToken));
        }

        ThrowIfRefused([.. Apart(plan.Changes)]);
        if (plan.Problems.Count > 0)
        {
            throw new RuntimeSchemaException(plan.Problems);
        }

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

            var result = await runtime.ApplyAsync(prepared.Json.ToJsonString(), version, cancellationToken);
            foreach (var name in prepared.Taken)
            {
                await names.ForgetAsync(name, CancellationToken.None);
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

    // Core refuses what it cannot take with RuntimeSchemaException. A value it did not expect is the client's mistake too, and
    // a plan stores nothing, so it is answered as one here.
    private async Task<RuntimeSchemaPlan> PlanAsync(JsonObject definitions, CancellationToken cancellationToken)
    {
        try
        {
            return await runtime.PlanAsync(definitions.ToJsonString(), cancellationToken);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException or InvalidCastException or JsonException)
        {
            throw Definitions.Invalid("definitions hold a value that a type or a field cannot have");
        }
    }

    private static IEnumerable<RuntimeSchemaProblem> Apart(IReadOnlyList<RuntimeSchemaChange> planned) => planned
        .Where(change => change.Kind is RuntimeSchemaChangeKind.TypeRetired or RuntimeSchemaChangeKind.TypeRestored or RuntimeSchemaChangeKind.FieldRetired or RuntimeSchemaChangeKind.FieldRestored)
        .Select(change => new RuntimeSchemaProblem(ContentTypesErrorCodes.OwnRequest, $"{(change.Field is null ? $"The type '{change.Type}'" : $"The field '{change.Field}' of '{change.Type}'")} is not retired or restored by a save; use its own request.") { Type = change.Type, Field = change.Field });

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

    private async Task PublishAsync(RuntimeSchemaChange change, long version)
    {
        switch (change.Kind)
        {
            case RuntimeSchemaChangeKind.TypeRetired:
                await events.PublishAsync(new ContentTypeRetiredEvent(change.TypeId!, change.Type, change.TypeKind, version), CancellationToken.None);
                break;
            case RuntimeSchemaChangeKind.TypeRestored:
                await events.PublishAsync(new ContentTypeRestoredEvent(change.TypeId!, change.Type, change.TypeKind, version), CancellationToken.None);
                break;
            case RuntimeSchemaChangeKind.FieldRetired:
                await events.PublishAsync(new ContentFieldRetiredEvent(change.TypeId!, change.Type, change.TypeKind, version, change.FieldId!, change.Field!), CancellationToken.None);
                break;
            case RuntimeSchemaChangeKind.FieldRestored:
                await events.PublishAsync(new ContentFieldRestoredEvent(change.TypeId!, change.Type, change.TypeKind, version, change.FieldId!, change.Field!), CancellationToken.None);
                break;
        }
    }

    private static List<TypeChange> Shown(IReadOnlyList<RuntimeSchemaChange> done) =>
        [.. done.Select(change => new TypeChange(change.Kind, change.TypeKind, change.Type, change.TypeId, change.Field, change.FieldId, change.Property, change.FormerName, change.Effect, change.Entries, change.TrashedPastRetention))];

    private static string Describe(RuntimeSchemaChange change) => (change.Field, change.Property) switch
    {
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
        return catalogue.State.Version == version ? catalogue : throw Moved(version, catalogue.State);
    }

    private static RuntimeSchemaException Moved(long version, RuntimeSchemaState state) => new(
        [new RuntimeSchemaProblem(ContentTypesErrorCodes.DefinitionsMoved, string.Create(CultureInfo.InvariantCulture, $"The change was made against version {version} of the types, and version {state.Version} is in force since {state.UpdatedAt:u}; read the types again."))],
        state);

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
        return new TypeChanged(result.State.Version, await DetailAsync(catalogue, type, retired: true, withSite: false, cancellationToken), Shown([.. result.Changes.Select(change => change with { Entries = null, TrashedPastRetention = null })]));
    }

    private async Task<TypeDetail> DetailAsync(Catalogue catalogue, TypeNode type, bool retired, bool withSite, CancellationToken cancellationToken)
    {
        var limits = options.Value;
        var fields = type.Fields.ToList();
        var shown = retired ? type : type.With([.. fields.Where(field => !field.Retired).Select(field => field.Json)]);
        TypeEntries? entries = await EntriesAsync(type, cancellationToken) is { } total
            ? new TypeEntries(total, withSite && UsedNames.Covers(type.Kind) && !type.Retired ? await SiteEntriesAsync(type.Name, cancellationToken) : null)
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
                limits.MaxEntryBytes));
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

    // An address is personal data that types.read does not open.
    private async Task<TypeAuthor?> AuthorAsync(RuntimeSchemaState state, CancellationToken cancellationToken)
    {
        if (state.UpdatedBy is not { } id)
        {
            return null;
        }

        var name = await users.FindAsync([id], cancellationToken) is [var user, ..] ? user.DisplayName : null;
        return new TypeAuthor(id, name?.Contains('@', StringComparison.Ordinal) == true ? null : name);
    }
}
