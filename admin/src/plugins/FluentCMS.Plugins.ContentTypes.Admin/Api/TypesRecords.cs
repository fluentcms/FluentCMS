using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FluentCMS.Admin.Api;

namespace FluentCMS.Plugins.ContentTypes.Admin.Api;

public sealed record TypeAuthor(Guid Id, string? Name);

public sealed record TypeLimit(int Used, int Max);

public sealed record TypeListLimits(TypeLimit Types, int MaxFieldsPerType, int MaxIndexedFieldsPerType, int MaxPatternLength, int MaxEntryBytes);

// Entries is null where the API gives no count: a type of the host's code, a component or a block. HeldBy counts the types with
// a field of the component or block.
public sealed record TypeSummary
{
    public required string Name { get; init; }

    public required string Kind { get; init; }

    public required string Origin { get; init; }

    public string? Id { get; init; }

    public string? DisplayName { get; init; }

    public bool Retired { get; init; }

    public bool Purging { get; init; }

    public int Fields { get; init; }

    public int RetiredFields { get; init; }

    public long? Entries { get; init; }

    public int? HeldBy { get; init; }

    [JsonIgnore]
    public bool Runtime => Origin == TypeKinds.Runtime;
}

public sealed record TypeList
{
    public long Version { get; init; }

    public required TypeListLimits Limits { get; init; }

    public required IReadOnlyList<TypeSummary> Items { get; init; }
}

public sealed record SiteEntries(long Published, long Drafts, long Trash);

public sealed record TypeEntries(long Total, SiteEntries? Site);

public sealed record TypeUse(string Type, string Kind, string Origin, string Field, string? FieldId, bool Retired);

public sealed record TypeLimits(TypeLimit Types, TypeLimit Fields, TypeLimit IndexedFields, int MaxPatternLength, int MaxEntryBytes);

// Definitions holds the type alone, in the form a change takes it in.
public sealed record TypeDetail
{
    public long Version { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }

    public TypeAuthor? UpdatedBy { get; init; }

    public required string Name { get; init; }

    public required string Kind { get; init; }

    public required string Origin { get; init; }

    public string? Id { get; init; }

    public bool Retired { get; init; }

    public bool Purging { get; init; }

    public required JsonObject Definitions { get; init; }

    public TypeEntries? Entries { get; init; }

    public IReadOnlyList<TypeUse> UsedBy { get; init; } = [];

    public required TypeLimits Limits { get; init; }

    // The ids of the fields whose index a job still fills.
    public IReadOnlyList<string>? Building { get; init; }

    [JsonIgnore]
    public bool Runtime => Origin == TypeKinds.Runtime;
}

public sealed record TypeChange
{
    public required string Kind { get; init; }

    public required string TypeKind { get; init; }

    public required string Type { get; init; }

    public string? TypeId { get; init; }

    public string? Field { get; init; }

    public string? FieldId { get; init; }

    public string? Property { get; init; }

    public string? FormerName { get; init; }

    public string Effect { get; init; } = "none";

    public long? Entries { get; init; }

    public long? TrashedPastRetention { get; init; }
}

public sealed record TypeProblem
{
    public string? Code { get; init; }

    public string Message { get; init; } = "";

    public string? Type { get; init; }

    public string? Field { get; init; }

    public long? Entries { get; init; }
}

public sealed record TypePlan
{
    public long Version { get; init; }

    public IReadOnlyList<TypeChange> Changes { get; init; } = [];

    public IReadOnlyList<TypeProblem> Problems { get; init; } = [];
}

public sealed record TypeChanged
{
    public long Version { get; init; }

    public required TypeDetail Type { get; init; }

    public IReadOnlyList<TypeChange> Changes { get; init; } = [];
}

public sealed record TypesImported
{
    public long Version { get; init; }

    public required JsonObject Definitions { get; init; }

    public IReadOnlyList<TypeChange> Changes { get; init; } = [];
}

public sealed record EntryCount(long Entries);

public sealed record DeletionQueued
{
    public long Version { get; init; }

    public required string Id { get; init; }

    public string? Name { get; init; }

    public long Entries { get; init; }

    public Guid? JobId { get; init; }
}

// Of a type, or with FieldId of a field. State is waiting, running, failed or done.
public sealed record Deletion
{
    public const string Waiting = "waiting";
    public const string Failed = "failed";
    public const string Done = "done";

    public required string TypeId { get; init; }

    public required string Type { get; init; }

    public required string Kind { get; init; }

    public string? FieldId { get; init; }

    public string? Field { get; init; }

    public required string State { get; init; }

    public Guid? JobId { get; init; }

    public string? Error { get; init; }
}

public sealed record DeletionList
{
    public IReadOnlyList<Deletion> Items { get; init; } = [];
}

public sealed record FieldTypeSetting(string Key, string Kind, bool Required);

public sealed record FieldTypeItem
{
    public required string Name { get; init; }

    public bool SupportsMultiple { get; init; }

    public bool AcceptsAnySetting { get; init; }

    public IReadOnlyList<FieldTypeSetting> Settings { get; init; } = [];

    public string? Storage { get; init; }

    public string? ValueKind { get; init; }

    // Null for a type that could not say it, as the two below.
    public bool? SupportsUnique { get; init; }

    public bool? SupportsIndexed { get; init; }

    public bool? SupportsLength { get; init; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(TypeList))]
[JsonSerializable(typeof(TypeDetail))]
[JsonSerializable(typeof(TypePlan))]
[JsonSerializable(typeof(TypeChanged))]
[JsonSerializable(typeof(TypesImported))]
[JsonSerializable(typeof(EntryCount))]
[JsonSerializable(typeof(DeletionQueued))]
[JsonSerializable(typeof(DeletionList))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(ItemList<FieldTypeItem>))]
internal sealed partial class TypesJsonContext : JsonSerializerContext;
