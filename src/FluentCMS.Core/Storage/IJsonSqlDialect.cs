using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Storage;

// Builds the JSON filters of the query compiler as LINQ expressions over a provider's EF function mappings,
// limited to what Q7 supports. Each method returns a bool expression, so filters compose with And, Or and Not.
//
// A json argument is a string expression holding JSON: EF.Property<string>(row, "sections"), or the block that
// AnyBlock hands to its predicate. A value argument is the compiler's parameter expression; bind it by reading
// a member of a holder object, because a bare constant becomes a SQL literal.
public interface IJsonSqlDialect
{
    // The provider's = takes two texts that differ only by spaces at the end for equal.
    bool IgnoresTrailingSpaces => false;

    // An order that an index gives the first keys of is sorted whole, and not each run of equal keys by itself.
    internal bool SortsWhole => false;

    // The provider stores a text with a U+0000 and takes one as a parameter. No write lets one through, so only data of an
    // earlier version has it, and a cursor of a list sorted by such a value is then read.
    bool HoldsNul => false;

    // The place of a fragment of at most 4,000 characters in a text, as string.IndexOf gives it by code units: an int, 0 for an
    // empty fragment and -1 for one that is not there.
    Expression IndexOf(Expression text, Expression fragment) => Expression.Call(text, nameof(string.IndexOf), null, fragment);

    // Declares the functions the expressions below call. CmsDbContext applies this to its model.
    void ConfigureFunctions(ModelBuilder modelBuilder);

    // The block list holds a block of this type. blockType is a string expression. otherKinds says that the list may hold what
    // is no object, which is then no block; without it such an item may fail the query.
    Expression HasBlock(Expression json, Expression blockType, bool otherKinds = false);

    // The block list holds a block of this type that also satisfies the predicate, so that every condition
    // applies to the same block. The predicate receives the block and calls the Scalar and Array methods on it.
    Expression AnyBlock(Expression json, Expression blockType, Func<Expression, Expression> predicate);

    // The value at the top-level key has this type and equals the value, whose CLR type is JsonScalar.ClrType(type).
    // A JSON number never equals the text '12'.
    Expression ScalarEquals(Expression json, string field, JsonScalarType type, Expression value);

    // The value at the top-level key is JSON text that contains the string value, case-sensitively.
    Expression ScalarContains(Expression json, string field, Expression value);

    // The value at the top-level key is an array holding the string value as an element.
    Expression ArrayContains(Expression json, string field, Expression value);

    // The JSON is itself an array holding the string value as an element: a multi select column.
    Expression ListContains(Expression json, Expression value);

    // The value at the path of keys as string?, long? or bool?, null for a JSON null and for a missing key.
    // longText says that the text may be over 4,000 characters. otherKinds says that the key may hold JSON of another type,
    // which is then null too; without it such a value may read as anything, or fail the query on PostgreSQL.
    Expression Value(Expression json, IReadOnlyList<string> path, JsonScalarType type, bool longText = false, bool otherKinds = false);

    // The object or the list at the path of keys, null for anything else: a json argument for the methods above. With a kind,
    // the other of the two is null as well: Document is an object.
    Expression Fragment(Expression json, IReadOnlyList<string> path, JsonFragmentKind kind = JsonFragmentKind.Any);
}

public enum JsonFragmentKind
{
    Any,
    Document,
    List,
}
