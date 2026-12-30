namespace FluentCMS.Core.Schema;

// The id of a runtime type or field: a lower case letter and seven lower case letters or digits, so that it can stand in a
// JSON path on every provider (decision record 0017).
internal static class SchemaIds
{
    public const int Length = 8;

    public static bool IsValid(string? id) =>
        id is { Length: Length } && char.IsAsciiLetterLower(id[0]) && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c));
}
