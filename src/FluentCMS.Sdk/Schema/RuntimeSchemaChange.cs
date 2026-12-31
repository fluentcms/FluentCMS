namespace FluentCMS.Schema;

/// <summary>One change of a type or field defined at run time.</summary>
/// <param name="Kind">What happens.</param>
/// <param name="TypeKind">The kind of the type.</param>
/// <param name="Type">The name of the type after the change.</param>
/// <param name="Effect">What it means for stored entries.</param>
public sealed record RuntimeSchemaChange(RuntimeSchemaChangeKind Kind, SchemaTypeKind TypeKind, string Type, RuntimeSchemaEffect Effect)
{
    /// <summary>The id of the type, or <see langword="null"/> in the plan of a new one that has none yet.</summary>
    public string? TypeId { get; init; }

    /// <summary>The name of the field after the change, or <see langword="null"/> when the type itself changes.</summary>
    public string? Field { get; init; }

    /// <summary>The id of the field, or <see langword="null"/> when there is no field, or it is new and has none yet.</summary>
    public string? FieldId { get; init; }

    /// <summary>The key of the definition that changes, such as <c>required</c>, for a type or field that is changed.</summary>
    public string? Property { get; init; }

    /// <summary>The name before the change, for a type or field that is renamed.</summary>
    public string? FormerName { get; init; }

    /// <summary>
    /// How many entries the change touches, those in the trash included, or <see langword="null"/> when they are not counted:
    /// those that break a tightened rule, that hold a value of a retired or restored field, or that belong to a retired or
    /// restored type. A plan counts them, and an apply only those that can refuse the change.
    /// </summary>
    public long? Entries { get; init; }

    /// <summary>
    /// In the plan of a content type that is restored, how many of its entries have been in the trash for longer than it keeps
    /// them, which the next purge of the trash deletes for good; else <see langword="null"/>.
    /// </summary>
    public long? TrashedPastRetention { get; init; }
}
