using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Schema;
using static FluentCMS.Core.Content.Query.QueryExpressions;

namespace FluentCMS.Core.Content.Query;

// One key of the order of a query. Token is the key as the grammar writes it, so a cursor names the order it belongs to.
// IsText tells which text a key of text can have, when not all.
internal sealed record SortKey(string Token, Expression Value, bool Descending, bool Nullable, Func<string, bool>? IsText = null)
{
    // Set on a first key that goes by the index rows of its field. Value still is what data holds, which a cursor keeps.
    public SortIndex? Index { get; init; }
}

// Rank and Value are columns of the index row. MayBeCut says that the field has text that a row holds the beginning of, so
// that rows with equal text are in the order of data.
internal sealed record SortIndex(IndexedField Field, Expression Rank, Expression Value, bool MayBeCut);

// Where a text index row lies in the order of its index.
internal sealed record IndexPlace(short HasValue, string? Text);

// The order of a query and the keyset predicate that continues it. A missing value sorts lowest on every provider:
// SQLite and SQL Server already do, but PostgreSQL does not, so a nullable key is ranked explicitly.
internal static class SortKeys
{
    private const string Id = "id";

    // The field whose index rows the order goes by, which only the first key does: the rows of one field are one seek.
    public static IndexedField? IndexOf(QueryScope query, SchemaType type, IReadOnlyList<SortField> sort) =>
        sort.Count > 0 && query.Paths.Resolve(type, sort[0].Path) is FieldPath { Rest.Length: 0, Stored.Kind: FieldStorageKind.Column } path ? query.Indexed(type, path.Stored) : null;

    public static List<SortKey> Build(QueryScope query, SchemaType type, IReadOnlyList<SortField> sort, Expression row)
    {
        List<SortKey> keys = [];
        foreach (var field in sort)
        {
            var token = (field.Descending ? "-" : "") + field.Path;
            if (keys.Any(key => key.Token.TrimStart('-') == field.Path))
            {
                query.Report("sort", QueryErrorCodes.NotSortable, $"'{field.Path}' is named more than once.");
            }
            else if (Value(query, type, field.Path, row) is { } value)
            {
                keys.Add(new(token, value.Expression, field.Descending, value.Nullable, value.IsText));
            }
            else if (query.Paths.Reverse(type, field.Path) is { } reverse)
            {
                query.Report("sort", QueryErrorCodes.ReverseRelation, QueryPaths.ReverseMessage(type, field.Path, reverse));
            }
            else
            {
                query.Report("sort", QueryErrorCodes.NotSortable, $"'{field.Path}' is not a field of {type.Name} that can be sorted.");
            }
        }

        if (!keys.Any(key => key.Token.TrimStart('-') == Id))
        {
            // The entries of a document type with equal values of the one field of a sort go the way of that field, since only so
            // an index gives the order as it stands (decision record 0017).
            var descending = type.Storage == SchemaStorage.Document && keys is [{ Descending: true }] && query.Paths.Resolve(type, sort[0].Path) is FieldPath;
            keys.Add(new(descending ? "-" + Id : Id, DocumentId(row), descending, Nullable: false));
        }

        return keys;
    }

    // The same order with the first key by the index rows of its field.
    public static List<SortKey> ByIndex(List<SortKey> keys, Expression row, IndexedField index, bool mayBeCut)
    {
        var key = Expression.Property(row, nameof(QueryRow.Index));
        var value = Expression.Property(key, index.IsText ? nameof(EntryIndexRow.TextValue) : nameof(EntryIndexRow.NumberValue));
        List<SortKey> byIndex = [keys[0] with { Index = new SortIndex(index, Expression.Property(key, nameof(EntryIndexRow.HasValue)), value, index.IsText && mayBeCut) }, .. keys.Skip(1)];
        var id = byIndex.FindIndex(one => one.Token.TrimStart('-') == Id);
        byIndex[id] = byIndex[id] with { Value = Expression.Property(key, nameof(EntryIndexRow.DocumentId)) };
        return byIndex;
    }

    public static IQueryable<QueryRow> Apply(IQueryable<QueryRow> rows, IEnumerable<SortKey> keys, ParameterExpression row)
    {
        var first = true;
        foreach (var key in keys)
        {
            if (key.Index is { } index)
            {
                rows = Order(rows, index.Rank, key.Descending, first, row);
                rows = Order(rows, index.Value, key.Descending, first: false, row);
                first = false;
                if (!index.MayBeCut)
                {
                    continue;
                }
            }
            else if (key.Nullable)
            {
                var rank = Expression.Condition(Expression.Equal(key.Value, Expression.Constant(null, key.Value.Type)), Expression.Constant(0), Expression.Constant(1));
                rows = Order(rows, rank, key.Descending, first, row);
                first = false;
            }

            rows = Order(rows, key.Value, key.Descending, first, row);
            first = false;
        }

        return rows;
    }

    // key1 after v1, or key1 = v1 and (key2 after v2, or key2 = v2 and ...).
    public static Expression After(IReadOnlyList<SortKey> keys, IReadOnlyList<object?> values, int index = 0)
    {
        var strict = Strict(keys[index], values[index]);
        if (index == keys.Count - 1)
        {
            return strict;
        }

        return Expression.OrElse(strict, Expression.AndAlso(Tie(keys[index], values[index]), After(keys, values, index + 1)));
    }

    // What the entries after a cursor have of the first key, as a range that an index row is sought by, which the condition of
    // After is not. It is not all of them when IsWhole is false: those with no value come last in a descending order.
    public static (Expression? Range, bool IsWhole) RangeAfter(IReadOnlyList<SortKey> keys, IReadOnlyList<object?> values) => (keys[0], values[0]) switch
    {
        ({ Index: null }, _) or ({ Descending: false }, null) => (null, true),
        ({ Index: { } index }, null) => (HasValue(index, 0), true),
        ({ Index: { } index } key, { } value) => (
            Expression.AndAlso(HasValue(index, 1), Compare(key.Descending ? ExpressionType.LessThanOrEqual : ExpressionType.GreaterThanOrEqual, index.Value, OfIndex(index, value))),
            !key.Descending || !key.Nullable),
    };

    // The rows up to those at a place, in an order whose first key goes by the index. Every other row comes behind them,
    // whatever data says of rows at one place, since the columns of the index come first in the order.
    public static Expression UpTo(SortKey first, IndexPlace last)
    {
        var index = first.Index!;
        if (last.HasValue == 0)
        {
            return first.Descending ? Expression.Constant(true) : HasValue(index, 0);
        }

        Expression upTo = Expression.AndAlso(HasValue(index, 1), Compare(first.Descending ? ExpressionType.GreaterThanOrEqual : ExpressionType.LessThanOrEqual, index.Value, Bind(last.Text!, index.Value.Type)));
        return first is { Descending: false, Nullable: true } ? Expression.OrElse(HasValue(index, 0), upTo) : upTo;
    }

    // Base64url of the sort values as JSON, neither opaque nor signed. That leaks nothing, since a value the cursor holds was
    // in the page that gave it and decoding binds every value as a parameter, but clients are told not to read or build one.
    public static string Encode(IReadOnlyList<SortKey> keys, IReadOnlyList<object?> values)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            for (var index = 0; index < keys.Count; index++)
            {
                writer.WritePropertyName(keys[index].Token);
                WriteValue(writer, values[index]);
            }

            writer.WriteEndObject();
        }

        return Base64Url.EncodeToString(buffer.WrittenSpan);
    }

    // Null when the cursor is not one this query produced: bad text, or another order. So is a text with a U+0000 where the
    // database holds none, since it would fail on the parameter.
    public static object?[]? Decode(string cursor, IReadOnlyList<SortKey> keys, bool holdsNul)
    {
        try
        {
            using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(cursor));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var properties = document.RootElement.EnumerateObject().ToList();
            if (properties.Count != keys.Count)
            {
                return null;
            }

            var values = new object?[keys.Count];
            for (var index = 0; index < keys.Count; index++)
            {
                if (properties[index].Name != keys[index].Token || !TryReadValue(properties[index].Value, keys[index], holdsNul, out values[index]))
                {
                    return null;
                }
            }

            return values;
        }
        catch (Exception exception) when (exception is FormatException or JsonException or OverflowException or InvalidOperationException)
        {
            return null;
        }
    }

    private static (Expression Expression, bool Nullable, Func<string, bool>? IsText)? Value(QueryScope query, SchemaType type, string path, Expression row)
    {
        switch (query.Paths.Resolve(type, path))
        {
            case SystemPath { Field.Sortable: true } system:
                var read = system.Field.ReadFrom(row, query.State);
                return (read, Nullable.GetUnderlyingType(read.Type) is not null, null);
            case FieldPath { Rest.Length: 0, Stored.Kind: FieldStorageKind.Column } column when query.Schema.FieldTypes.Find(column.Stored.Field.FieldType)!.Sortable(column.Stored.Field):
                return (FieldExpressions.Of(query, type, column.Stored, row), IsNullable(column.Stored), type.Storage == SchemaStorage.Document ? text => FieldExpressions.IsText(column.Stored, text) : null);
            default:
                return null;
        }
    }

    private static IQueryable<QueryRow> Order(IQueryable<QueryRow> rows, Expression key, bool descending, bool first, ParameterExpression row)
    {
        var method = (first ? "OrderBy" : "ThenBy") + (descending ? "Descending" : "");
        var call = Expression.Call(typeof(Queryable), method, [typeof(QueryRow), key.Type], rows.Expression, Expression.Quote(Expression.Lambda(key, row)));
        return rows.Provider.CreateQuery<QueryRow>(call);
    }

    private static BinaryExpression HasValue(SortIndex index, short rank) => Expression.Equal(index.Rank, Expression.Constant(rank));

    private static MemberExpression OfIndex(SortIndex index, object value) => Bind(IndexedValues.OfStored(index.Field, value), index.Value.Type);

    private static Expression StrictByIndex(SortKey key, SortIndex index, object? value)
    {
        if (value is null)
        {
            return key.Descending ? Expression.Constant(false) : HasValue(index, 1);
        }

        var comparison = key.Descending ? ExpressionType.LessThan : ExpressionType.GreaterThan;
        Expression after = Compare(comparison, index.Value, OfIndex(index, value));
        if (index.MayBeCut)
        {
            after = Expression.OrElse(after, Expression.AndAlso(Expression.Equal(index.Value, OfIndex(index, value)), Beyond(key.Value, value, comparison)));
        }

        after = Expression.AndAlso(HasValue(index, 1), after);
        return key.Descending && key.Nullable ? Expression.OrElse(after, HasValue(index, 0)) : after;
    }

    private static Expression Strict(SortKey key, object? value)
    {
        if (key.Index is { } index)
        {
            return StrictByIndex(key, index, value);
        }

        var column = key.Value;
        if (value is null)
        {
            return key.Descending ? Expression.Constant(false) : Expression.NotEqual(column, Expression.Constant(null, column.Type));
        }

        var after = Beyond(column, value, key.Descending ? ExpressionType.LessThan : ExpressionType.GreaterThan);

        // Missing values come last in a descending order, so they are still ahead of any value.
        return key.Descending && key.Nullable
            ? Expression.OrElse(after, Expression.Equal(column, Expression.Constant(null, column.Type)))
            : after;
    }

    private static Expression Beyond(Expression column, object value, ExpressionType comparison)
    {
        // bool has no ordering operators: false sorts below true.
        if (value is bool flag)
        {
            var wanted = comparison == ExpressionType.GreaterThan;
            return flag == wanted ? Expression.Constant(false) : Expression.Equal(column, Bind(wanted, column.Type));
        }

        return Compare(comparison, column, Bind(value, column.Type));
    }

    private static BinaryExpression Tie(SortKey key, object? value)
    {
        if (key.Index is { } index)
        {
            if (value is null)
            {
                return HasValue(index, 0);
            }

            var tie = Expression.AndAlso(HasValue(index, 1), Expression.Equal(index.Value, OfIndex(index, value)));
            return index.MayBeCut ? Expression.AndAlso(tie, Expression.Equal(key.Value, Bind(value, key.Value.Type))) : tie;
        }

        return value is null
            ? Expression.Equal(key.Value, Expression.Constant(null, key.Value.Type))
            : Expression.Equal(key.Value, Bind(value, key.Value.Type));
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case DateTimeOffset moment:
                writer.WriteStringValue(moment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                break;
            case DateOnly day:
                writer.WriteStringValue(day.ToString("O", CultureInfo.InvariantCulture));
                break;
            case IFormattable formattable:
                writer.WriteStringValue(formattable.ToString(null, CultureInfo.InvariantCulture));
                break;
            default:
                writer.WriteStringValue(value.ToString());
                break;
        }
    }

    private static bool TryReadValue(JsonElement element, SortKey key, bool holdsNul, out object? value)
    {
        value = null;
        var type = Nullable.GetUnderlyingType(key.Value.Type) ?? key.Value.Type;
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                return key.Nullable;
            case JsonValueKind.True or JsonValueKind.False when type == typeof(bool):
                value = element.GetBoolean();
                return true;
            case JsonValueKind.String:
                var text = element.GetString()!;
                return TryReadText(text, type, out value) && (type != typeof(string) || ((holdsNul || !NulText.In(text)) && key.IsText?.Invoke(text) != false));
            default:
                return false;
        }
    }

    private static bool TryReadText(string text, Type type, out object? value)
    {
        var parsed = true;
        if (type == typeof(string))
        {
            value = text;
        }
        else if (type == typeof(long))
        {
            parsed = long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole);
            value = whole;
        }
        else if (type == typeof(decimal))
        {
            parsed = decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number);
            value = number;
        }
        else if (type == typeof(DateOnly))
        {
            parsed = DateOnly.TryParse(text, CultureInfo.InvariantCulture, out var day);
            value = day;
        }
        else
        {
            return SystemField.TryRead(text, type, out value);
        }

        return parsed;
    }
}
