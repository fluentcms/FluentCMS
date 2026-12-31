namespace FluentCMS.Schema;

/// <summary>What happens to a type or field in a <see cref="RuntimeSchemaChange"/>.</summary>
public enum RuntimeSchemaChangeKind
{
    /// <summary>A type is added.</summary>
    TypeAdded,

    /// <summary>A setting of a type changes.</summary>
    TypeChanged,

    /// <summary>A type is renamed.</summary>
    TypeRenamed,

    /// <summary>A type is retired: it is no longer served, and its entries are kept.</summary>
    TypeRetired,

    /// <summary>A retired type is restored with its entries.</summary>
    TypeRestored,

    /// <summary>A field is added.</summary>
    FieldAdded,

    /// <summary>A setting of a field changes.</summary>
    FieldChanged,

    /// <summary>A field is renamed; its values stay with it.</summary>
    FieldRenamed,

    /// <summary>A field is retired: it is no longer shown, and its values are kept.</summary>
    FieldRetired,

    /// <summary>A retired field is restored with its values.</summary>
    FieldRestored,

    /// <summary>The order of the fields of a type changes.</summary>
    FieldsReordered,
}
