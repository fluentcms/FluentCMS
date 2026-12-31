using FluentCMS.Events;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.ContentTypes;

// The activity rows of a change of the types. Version is that of the definitions after the change, and ReusedNames are the
// names of other types that the request took on purpose.
public abstract record ContentTypeEvent(string TypeId, string Name, SchemaTypeKind Kind, long Version) : CmsEvent;

public sealed record ContentTypeCreatedEvent(string TypeId, string Name, SchemaTypeKind Kind, long Version, string? ReusedNames) : ContentTypeEvent(TypeId, Name, Kind, Version);

public sealed record ContentTypeChangedEvent(string TypeId, string Name, SchemaTypeKind Kind, long Version, string Changes, string? ReusedNames) : ContentTypeEvent(TypeId, Name, Kind, Version);

public sealed record ContentTypeRetiredEvent(string TypeId, string Name, SchemaTypeKind Kind, long Version) : ContentTypeEvent(TypeId, Name, Kind, Version);

public sealed record ContentTypeRestoredEvent(string TypeId, string Name, SchemaTypeKind Kind, long Version) : ContentTypeEvent(TypeId, Name, Kind, Version);

// Entries is how many the job was to delete when it was asked for.
public sealed record ContentTypeDeletedEvent(string TypeId, string Name, SchemaTypeKind Kind, long Version, long Entries) : ContentTypeEvent(TypeId, Name, Kind, Version);

public sealed record ContentFieldRetiredEvent(string TypeId, string Name, SchemaTypeKind Kind, long Version, string FieldId, string Field) : ContentTypeEvent(TypeId, Name, Kind, Version);

public sealed record ContentFieldRestoredEvent(string TypeId, string Name, SchemaTypeKind Kind, long Version, string FieldId, string Field) : ContentTypeEvent(TypeId, Name, Kind, Version);

// Field is null when the field had left the definitions before, and its deletion was asked for again.
public sealed record ContentFieldDeletedEvent(string TypeId, string Name, SchemaTypeKind Kind, long Version, string FieldId, string? Field, long Entries) : ContentTypeEvent(TypeId, Name, Kind, Version);

public sealed record ContentTypesImportedEvent(long Version, string Types, int Changes, string? ReusedNames) : CmsEvent;
