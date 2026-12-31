using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

// A field type as a schema builder draws it: what a field of it may set. What depends on the field is said of one that holds
// a single value and has no settings.
internal sealed record FieldTypeDescription(string Name, bool SupportsMultiple, bool AcceptsAnySetting, IReadOnlyList<FieldSettingDescription> Settings)
{
    // Null, as the others below, for a type that could not say it.
    public FieldStorageKind? Storage { get; init; }

    // Null for a value that is not one text, number or boolean, such as a reference or JSON.
    public FieldValueKind? ValueKind { get; init; }

    public bool? SupportsUnique { get; init; }

    public bool? SupportsIndexed { get; init; }

    // Whether minLength and maxLength limit a single value: a text in characters, blocks in items. Those of a field that
    // holds several always limit its items.
    public bool? SupportsLength { get; init; }

    public static FieldTypeDescription Of(IFieldType fieldType) => new(
        fieldType.Name,
        fieldType.SupportsMultiple,
        fieldType.AcceptsAnySetting,
        [.. fieldType.Settings.Select(setting => new FieldSettingDescription(setting.Key, setting.Kind, setting.Required))]);

    // Asks the type about a field without the settings it may need, so a type of a plugin can throw here.
    public FieldTypeDescription WithValueOf(IFieldType fieldType)
    {
        var field = SchemaModelFactory.Create(new FieldDraft("field", fieldType.Name));
        var storage = fieldType.StorageKind(field);

        // A single component is flattened into columns, one for each of its fields and none of its own.
        var hasColumn = storage == FieldStorageKind.Column && fieldType.Name != FieldTypeNames.Component;
        return this with
        {
            Storage = storage,
            ValueKind = hasColumn ? fieldType.ClrTypes.Select(KindOf).FirstOrDefault(kind => kind is not null) : null,
            SupportsUnique = hasColumn,
            SupportsIndexed = fieldType.Indexable(field),
            SupportsLength = fieldType.Name == FieldTypeNames.Blocks || (hasColumn && fieldType.ClrTypes.Contains(typeof(string))),
        };
    }

    // As a condition and the API have a value of the type, which is what SchemaValue makes of it.
    private static FieldValueKind? KindOf(Type clrType)
    {
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        return type == typeof(Enum) || type.IsEnum ? FieldValueKind.String : Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean => FieldValueKind.Boolean,
            TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => FieldValueKind.Integer,
            TypeCode.Single or TypeCode.Double or TypeCode.Decimal => FieldValueKind.Decimal,
            TypeCode.String or TypeCode.Char or TypeCode.DateTime => FieldValueKind.String,
            _ when type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(DateTimeOffset) || type == typeof(Guid) => FieldValueKind.String,
            _ => null,
        };
    }
}

internal enum FieldValueKind
{
    String,
    Boolean,
    Integer,
    Decimal,
}

internal sealed record FieldSettingDescription(string Key, FieldSettingKind Kind, bool Required);
