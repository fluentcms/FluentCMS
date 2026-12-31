using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.ContentTypes;

// An enum as the rest of the Management API writes one: its name, in camel case.
public sealed class CamelCaseNames<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    where TEnum : struct, Enum;

// A RuntimeSchemaChange of core. Only a plan has the counts, since a save counts no more than what can refuse it.
public sealed record TypeChange(
    [property: JsonConverter(typeof(CamelCaseNames<RuntimeSchemaChangeKind>))] RuntimeSchemaChangeKind Kind,
    [property: JsonConverter(typeof(CamelCaseNames<SchemaTypeKind>))] SchemaTypeKind TypeKind,
    string Type,
    string? TypeId,
    string? Field,
    string? FieldId,
    string? Property,
    string? FormerName,
    [property: JsonConverter(typeof(CamelCaseNames<RuntimeSchemaEffect>))] RuntimeSchemaEffect Effect,
    long? Entries,
    long? TrashedPastRetention);

// Name is null for a user whose only name is an email address, and for a key or a job.
public sealed record TypeAuthor(Guid Id, string? Name);

public sealed record TypeLimit(int Used, int Max);

public sealed record TypeListLimits(TypeLimit Types, int MaxFieldsPerType, int MaxIndexedFieldsPerType, int MaxPatternLength, int MaxEntryBytes);

// Entries are those of every site, the trash included. It is null for a component, for a block, whose count reads every entry
// that may hold one and is in the detail, and for a type of the host's code. HeldBy is how many types have a field that holds the component or block, null for the others.
public sealed record TypeSummary(
    string Name,
    [property: JsonConverter(typeof(CamelCaseNames<SchemaTypeKind>))] SchemaTypeKind Kind,
    [property: JsonConverter(typeof(CamelCaseNames<SchemaOrigin>))] SchemaOrigin Origin,
    string? Id,
    string? DisplayName,
    bool Retired,
    bool Purging,
    int Fields,
    int RetiredFields,
    long? Entries,
    int? HeldBy);

public sealed record TypeList(long Version, DateTimeOffset? UpdatedAt, TypeAuthor? UpdatedBy, TypeListLimits Limits, IReadOnlyList<TypeSummary> Items);

// The entries of the site and locale of the request. Drafts are those that are not published.
public sealed record SiteEntries(long Published, long Drafts, long Trash);

public sealed record TypeEntries(long Total, SiteEntries? Site);

public sealed record TypeUse(string Type, [property: JsonConverter(typeof(CamelCaseNames<SchemaTypeKind>))] SchemaTypeKind Kind, [property: JsonConverter(typeof(CamelCaseNames<SchemaOrigin>))] SchemaOrigin Origin, string Field, string? FieldId, bool Retired);

public sealed record TypeLimits(TypeLimit Types, TypeLimit Fields, TypeLimit IndexedFields, int MaxPatternLength, int MaxEntryBytes);

// Building has the ids of the fields whose index is being built. Entries is null for a component, for a type of the host's code and, in the answer of a write, for a block. Definitions is the type in the form that a change takes it in, with this type alone.
public sealed record TypeDetail(
    long Version,
    DateTimeOffset? UpdatedAt,
    TypeAuthor? UpdatedBy,
    string Name,
    [property: JsonConverter(typeof(CamelCaseNames<SchemaTypeKind>))] SchemaTypeKind Kind,
    [property: JsonConverter(typeof(CamelCaseNames<SchemaOrigin>))] SchemaOrigin Origin,
    string? Id,
    bool Retired,
    bool Purging,
    JsonObject Definitions,
    TypeEntries? Entries,
    IReadOnlyList<TypeUse> UsedBy,
    TypeLimits Limits,
    IReadOnlyList<string> Building);

public sealed record TypeChanged(long Version, TypeDetail Type, IReadOnlyList<TypeChange> Changes);

// Definitions is what an export answers now: every type defined at run time, with the ids that are in force.
public sealed record TypesImported(long Version, JsonObject Definitions, IReadOnlyList<TypeChange> Changes);

public sealed record TypePlan(long Version, IReadOnlyList<TypeChange> Changes, IReadOnlyList<RuntimeSchemaProblem> Problems);

public sealed record EntryCount(long Entries);

// Entries is how many the job was to change or delete when it was asked for. JobId is null for a component, which is gone at once.
public sealed record DeletionQueued(long Version, string Id, string? Name, long Entries, Guid? JobId);

// FieldId is null for the deletion of a type. JobId is that of its newest job. Entries, By and At are of the last request, and
// null when it did not come through these endpoints.
public sealed record Deletion(
    string TypeId,
    string Type,
    [property: JsonConverter(typeof(CamelCaseNames<SchemaTypeKind>))] SchemaTypeKind Kind,
    string? FieldId,
    string? Field,
    [property: JsonConverter(typeof(CamelCaseNames<RuntimeSchemaPurgeStatus>))] RuntimeSchemaPurgeStatus State,
    Guid? JobId,
    string? Error,
    long? Entries,
    TypeAuthor? By,
    DateTimeOffset? At);

public sealed record DeletionList(IReadOnlyList<Deletion> Items);

// ReuseNames are the names of types that were deleted or renamed and that this change takes on purpose.
public sealed record TypeRequest(long? Version, JsonElement Definitions, IReadOnlyList<string>? ReuseNames = null);

public sealed record FieldRequest(long? Version, JsonElement Field);

public sealed record VersionRequest(long? Version);

// Name and Kind say which type an update is of; without them the plan is that of a create, or with Import that of an import.
// Retired, with a name, plans a retire or a restore of the type, or of the field with FieldId, and takes no definitions.
// Version may be sent, as the body of the save has it, and is not checked: the answer has the version the plan is for.
public sealed record PlanRequest(JsonElement? Definitions = null, string? Name = null, [property: JsonConverter(typeof(CamelCaseNames<SchemaTypeKind>))] SchemaTypeKind? Kind = null, bool Import = false, IReadOnlyList<string>? ReuseNames = null, bool? Retired = null, string? FieldId = null, long? Version = null);
