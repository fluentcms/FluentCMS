using System.Linq.Expressions;

namespace FluentCMS.Core.Storage;

// Filled by a data provider whose text equality counts other text as equal, such as by case or by trailing spaces. Only SQL
// Server does; elsewhere the database's = is exact, on a column of SQLite's BINARY collation and of a deterministic collation
// of PostgreSQL.
internal interface IExactTextEquality
{
    // A condition of a LINQ query: the text is the value, character for character.
    Expression<Func<string, bool>> EqualsExactly(string value);
}
