using FluentCMS.Schema;

namespace FluentCMS.Core.Schema.FieldTypes;

// The longest value a field takes: its own maximum, or the default of its type (spec 4.3). The column is sized with it and
// validation refuses a longer value, so no provider sees one. text, longText and the types of plugins have no default.
internal static class FieldLengths
{
    public const int Slug = 200;
    public const int Url = 2048;
    public const int Select = 64;

    // The longest address SMTP carries (RFC 5321), so a longer one is not an address at all.
    public const int Email = 254;

    // The longest text that JSON_VALUE of SQL Server reads.
    private const int ShortText = 4000;

    public static int? Max(SchemaField field) => field.MaxLength ?? Default(field);

    // Whether an entry may hold a longer one: the maximum allows it, or one before it did when the entry was written. The type
    // of a plugin may keep a text in a value that is no string, such as a JsonValue, whose length validation does not see.
    public static bool MayHoldLongText(SchemaField field) => field.HeldLongText || !GivesString(field) || Max(field) is null or > ShortText;

    private static bool GivesString(SchemaField field) =>
        field.FieldType is FieldTypeNames.Text or FieldTypeNames.LongText or FieldTypeNames.Slug or FieldTypeNames.Url or FieldTypeNames.Email or FieldTypeNames.Select;

    // A multiple field counts items and is stored as JSON, so it has no default.
    private static int? Default(SchemaField field) => field.Multiple ? null : field.FieldType switch
    {
        FieldTypeNames.Slug => Slug,
        FieldTypeNames.Url => Url,
        FieldTypeNames.Email => Email,
        FieldTypeNames.Select => Select,
        _ => null,
    };
}
