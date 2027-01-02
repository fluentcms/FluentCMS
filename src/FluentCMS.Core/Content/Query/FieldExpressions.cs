using System.Linq.Expressions;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Schema;

namespace FluentCMS.Core.Content.Query;

// A field of a row as filters and sorts compare it: its column, or for a document type the value under its keys in data. There
// a decimal, a date and a date and time are the text that DocumentCodec writes, whose order is the order of the values.
internal static class FieldExpressions
{
    // JSON_VALUE of SQL Server reads text up to this length.
    private const int LongText = 4000;

    public static Expression Of(QueryScope query, SchemaType type, StoredField stored, Expression row)
    {
        if (type.Storage == SchemaStorage.Table)
        {
            return QueryExpressions.Column(Owner(row, stored), stored.Column, stored.ClrType!);
        }

        if (stored.Kind == FieldStorageKind.Json)
        {
            return query.Dialect.Fragment(Data(row, stored), stored.Keys, MayBeOfAnotherKind(stored) ? KindOf(stored.Field) : JsonFragmentKind.Any);
        }

        return InData(query.Dialect, stored, Data(row, stored));
    }

    // The value of a column field in the data of a row of its document type. anyLength finds a text longer than the field may
    // have by now too.
    public static Expression InData(IJsonSqlDialect dialect, StoredField stored, Expression data, bool anyLength = false)
    {
        var clrType = Nullable.GetUnderlyingType(stored.ClrType!) ?? stored.ClrType!;
        var scalar = clrType == typeof(long) ? JsonScalarType.WholeNumber : clrType == typeof(bool) ? JsonScalarType.Boolean : JsonScalarType.Text;
        var longText = clrType == typeof(string) && (anyLength || stored.MaxLength is null or > LongText);

        var value = dialect.Value(data, stored.Keys, scalar, longText, otherKinds: MayBeOfAnotherKind(stored));

        // As DocumentCodec reads it: an entry written before the field was there or was required has the placeholder.
        return stored.Required ? Expression.Coalesce(value, Expression.Constant(EntryStore.Placeholder(stored))) : value;
    }

    // A field without an id is one of a component of the host, which may have had another type when the entry was written.
    public static bool MayBeOfAnotherKind(StoredField stored) => stored.Field.Id is null;

    // Whether text of a cursor is what Of gives for the field of a document type. What another type of the field left is in an
    // order as it is, so the next page has to take it back.
    public static bool IsText(StoredField stored, string text)
    {
        var clrType = Nullable.GetUnderlyingType(stored.ClrType!) ?? stored.ClrType!;
        return clrType == typeof(string)
            || MayBeOfAnotherKind(stored)
            || (DocumentCodec.OfText(text, clrType) is { } value && text.Equals(DocumentCodec.InData(value)));
    }

    private static JsonFragmentKind KindOf(SchemaField field) =>
        field.Multiple || field.FieldType == FieldTypeNames.Blocks ? JsonFragmentKind.List
        : field.FieldType == FieldTypeNames.RichText ? JsonFragmentKind.Document
        : JsonFragmentKind.Any;

    // The field holds JSON that is neither an object nor a list, which Of leaves out: a json field may be any JSON.
    public static Expression HoldsScalar(QueryScope query, StoredField stored, Expression row) => Expression.NotEqual(
        query.Dialect.Value(Data(row, stored), stored.Keys, JsonScalarType.Text, longText: true),
        Expression.Constant(null, typeof(string)));

    private static MemberExpression Owner(Expression row, StoredField stored) =>
        Expression.Property(row, stored.Localized ? nameof(QueryRow.Localized) : nameof(QueryRow.Shared));

    private static MethodCallExpression Data(Expression row, StoredField stored) =>
        QueryExpressions.Column(Owner(row, stored), StorageNames.Data, typeof(string));
}
