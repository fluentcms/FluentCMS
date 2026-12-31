namespace FluentCMS.Core.Storage;

// The tables, columns and indexes that the SQL of a migration makes, drops or renames, in SQLite's, PostgreSQL's and SQL
// Server's words. It reads names, quoted or bare and with or without a schema, and no more of the grammar than that takes, so
// a name that is only read or written, as in an UPDATE, is no change. What stands in a string counts, since it can be run.
internal static class MigrationSql
{
    public static IReadOnlyList<NameChange> ChangesOf(string sql) => new Reader(Tokenize(sql)).Read();

    private static List<Token> Tokenize(string sql)
    {
        var tokens = new List<Token>();
        var inString = false;
        var at = 0;
        while (at < sql.Length)
        {
            var character = sql[at];
            var rest = sql.AsSpan(at);
            if (character == '\'')
            {
                inString = !inString;
                at++;
            }
            else if (!inString && rest.StartsWith("--", StringComparison.Ordinal))
            {
                at = End(sql.IndexOf('\n', at), 1);
            }
            else if (!inString && rest.StartsWith("/*", StringComparison.Ordinal))
            {
                at = End(sql.IndexOf("*/", at, StringComparison.Ordinal), 2);
            }
            else if (character is '"' or '[' or '`' && QuotedEnd(sql, at, inString) is var close and > 0)
            {
                var quote = sql[close];
                tokens.Add(new Token(sql[(at + 1)..close].Replace($"{quote}{quote}", $"{quote}", StringComparison.Ordinal), IsQuoted: true));
                at = close + 1;
            }
            else if (character == '$' && DollarQuoteLength(rest) is var length and > 0)
            {
                at += length;
            }
            else if (IsWord(character))
            {
                var end = at + 1;
                while (end < sql.Length && IsWord(sql[end]))
                {
                    end++;
                }

                // The N of N'...' is a part of the string.
                if (inString || end == sql.Length || sql[end] != '\'' || end - at > 1)
                {
                    tokens.Add(new Token(sql[at..end], IsQuoted: false));
                }

                at = end;
            }
            else
            {
                if (!char.IsWhiteSpace(character))
                {
                    tokens.Add(new Token(character.ToString(), IsQuoted: false));
                }

                at++;
            }
        }

        return tokens;

        int End(int found, int length) => found < 0 ? sql.Length : found + length;
    }

    // A quote in the text of a string need not be closed there.
    private static int QuotedEnd(string sql, int start, bool inString)
    {
        var close = sql[start] == '[' ? ']' : sql[start];
        for (var at = start + 1; at < sql.Length; at++)
        {
            if (sql[at] == close)
            {
                if (at + 1 == sql.Length || sql[at + 1] != close)
                {
                    return at;
                }

                at++;
            }
            else if (inString && sql[at] == '\'')
            {
                return -1;
            }
        }

        return -1;
    }

    private static int DollarQuoteLength(ReadOnlySpan<char> text)
    {
        var at = 1;
        while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] == '_'))
        {
            at++;
        }

        return at < text.Length && text[at] == '$' ? at + 1 : 0;
    }

    private static bool IsWord(char character) => char.IsLetterOrDigit(character) || character is '_' or '@' or '#' or '$';

    private readonly record struct Token(string Text, bool IsQuoted)
    {
        public bool IsName => IsQuoted || IsWord(Text[0]);

        public bool Is(string word) => !IsQuoted && Text.Equals(word, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Reader(List<Token> tokens)
    {
        private readonly List<NameChange> _changes = [];
        private int _at;
        private string? _table;

        public List<NameChange> Read()
        {
            while (_at < tokens.Count)
            {
                if (Take("CREATE"))
                {
                    ReadCreate();
                }
                else if (Take("DROP"))
                {
                    ReadDrop();
                }
                else if (Take("ALTER"))
                {
                    ReadAlter();
                }
                else if (Take("sp_rename"))
                {
                    ReadStoredRename();
                }
                else if (Take("CONSTRAINT"))
                {
                    ReadConstraint();
                }
                else if (Is("INDEX") && Before("(", ","))
                {
                    _at++;
                    ReadIndex(_table);
                }
                else if (Take("INTO"))
                {
                    ReadInto();
                }
                else
                {
                    _at++;
                }
            }

            return _changes;
        }

        private void ReadCreate()
        {
            var temporary = false;
            while (Is("TEMP", "TEMPORARY", "GLOBAL", "LOCAL", "UNLOGGED", "FOREIGN", "VIRTUAL", "UNIQUE", "CLUSTERED", "NONCLUSTERED", "COLUMNSTORE"))
            {
                temporary |= Is("TEMP", "TEMPORARY");
                _at++;
            }

            if (Take("TABLE"))
            {
                SkipExists();
                _table = Name();
                if (!temporary)
                {
                    Add(NamedObject.Table, null, null, _table);
                }
            }
            else if (Take("INDEX"))
            {
                ReadIndex(table: null);
            }
        }

        private void ReadIndex(string? table)
        {
            Take("CONCURRENTLY");
            SkipExists();
            if (Is("ON"))
            {
                return;
            }

            var name = Name();
            if (Take("ON"))
            {
                Take("ONLY");
                table = Name();
            }

            Add(NamedObject.Index, table, null, name);
        }

        private void ReadDrop()
        {
            if (Take("TABLE"))
            {
                SkipExists();
                do
                {
                    Add(NamedObject.Table, null, Name(), null);
                }
                while (Take(","));
            }
            else if (Take("INDEX"))
            {
                Take("CONCURRENTLY");
                SkipExists();
                do
                {
                    var name = Name();
                    Add(NamedObject.Index, Take("ON") ? Name() : null, name, null);
                }
                while (Take(","));
            }
        }

        private void ReadAlter()
        {
            if (Take("INDEX"))
            {
                SkipExists();
                var name = Name();
                if (Take("RENAME") && Take("TO"))
                {
                    Rename(NamedObject.Index, null, name, Name());
                }
            }
            else if (Take("TABLE"))
            {
                SkipExists();
                Take("ONLY");
                if (Name() is { } table)
                {
                    ReadAlterTable(table);
                }
            }
        }

        // PostgreSQL writes ADD or DROP before each item of a list, and SQL Server only before the first.
        private void ReadAlterTable(string table)
        {
            _table = table;
            while (Take("WITH", "CHECK", "NOCHECK"))
            {
            }

            string? verb = null;
            var kind = "COLUMN";
            do
            {
                if (Is("ADD", "DROP"))
                {
                    verb = Is("ADD") ? "ADD" : "DROP";
                    kind = "COLUMN";
                    _at++;
                }
                else if (Is("ALTER", "SET", "ENABLE", "DISABLE", "VALIDATE", "OWNER"))
                {
                    verb = null;
                }
                else if (Take("RENAME"))
                {
                    verb = null;
                    ReadRename(table);
                }

                if (verb is not null)
                {
                    ReadItem(table, verb == "ADD", ref kind);
                }
            }
            while (SkipToNextItem());
        }

        private void ReadItem(string table, bool adds, ref string kind)
        {
            if (Is("COLUMN", "CONSTRAINT", "INDEX"))
            {
                kind = tokens[_at++].Text.ToUpperInvariant();
            }
            else if (adds)
            {
                kind = "COLUMN";
            }

            SkipExists();
            if (adds && kind == "CONSTRAINT")
            {
                ReadConstraint();
            }
            else if (!adds || !Is("UNIQUE", "PRIMARY", "FOREIGN", "CHECK", "DEFAULT", "EXCLUDE", "PERIOD"))
            {
                var name = Name();
                Add(kind == "COLUMN" ? NamedObject.Column : NamedObject.Index, table, adds ? null : name, adds ? name : null);
            }
        }

        private void ReadRename(string table)
        {
            if (Take("TO"))
            {
                Rename(NamedObject.Table, null, table, Name());
                return;
            }

            var kind = Take("CONSTRAINT") ? NamedObject.Index : NamedObject.Column;
            Take("COLUMN");
            var from = Name();
            if (Take("TO"))
            {
                Rename(kind, table, from, Name());
            }
        }

        // sp_rename 'table.column', 'name', 'COLUMN'. Without a type the object is a table or a constraint.
        private void ReadStoredRename()
        {
            SkipParameter("@objname");
            var from = Parts();
            if (from.Count == 0 || !Take(","))
            {
                return;
            }

            SkipParameter("@newname");
            var to = Name();
            var typed = Take(",");
            SkipParameter("@objtype");
            var kind = typed && Is("COLUMN") ? NamedObject.Column : NamedObject.Index;
            if (typed && Is("COLUMN", "INDEX"))
            {
                if (from.Count > 1)
                {
                    Rename(kind, from[^2], from[^1], to);
                }

                return;
            }

            Rename(NamedObject.Table, null, from[^1], to);
            Rename(NamedObject.Index, null, from[^1], to);
        }

        // A key or a unique constraint has an index of its name.
        private void ReadConstraint()
        {
            var name = Name();
            if (Is("UNIQUE", "PRIMARY", "EXCLUDE"))
            {
                Add(NamedObject.Index, _table, null, name);
            }
        }

        // SELECT ... INTO makes a table. INSERT INTO and the like fill one.
        private void ReadInto()
        {
            var start = _at - 2;
            while (start >= 0 && !IsAt(start, "SELECT", "INSERT", "MERGE", "OUTPUT", "RETURNING", "FETCH", ";") && !(start == _at - 2 && IsAt(start, "REPLACE")))
            {
                start--;
            }

            if (!IsAt(start, "SELECT"))
            {
                return;
            }

            var temporary = false;
            while (Is("TEMP", "TEMPORARY", "UNLOGGED", "TABLE"))
            {
                temporary |= Is("TEMP", "TEMPORARY");
                _at++;
            }

            var name = Name();
            if (!temporary)
            {
                Add(NamedObject.Table, null, null, name);
            }
        }

        private bool SkipToNextItem()
        {
            var depth = 0;
            while (_at < tokens.Count)
            {
                if (depth == 0 && (Is(";") || StartsStatement()))
                {
                    return false;
                }

                if (depth == 0 && Take(","))
                {
                    return true;
                }

                if (Take("CONSTRAINT"))
                {
                    ReadConstraint();
                    continue;
                }

                depth += Is("(") ? 1 : Is(")") ? -1 : 0;
                if (depth < 0)
                {
                    return false;
                }

                _at++;
            }

            return false;
        }

        // SQL Server needs no semicolon between statements.
        private bool StartsStatement() =>
            Is("CREATE", "INSERT", "SELECT", "MERGE", "EXEC", "EXECUTE", "GO", "BEGIN", "DECLARE", "IF", "GRANT", "TRUNCATE")
            || (Is("UPDATE", "DELETE") && !Before("ON"))
            || (Is("ALTER", "DROP") && IsAt(_at + 1, "TABLE", "INDEX"));

        private void SkipExists()
        {
            if (Take("IF"))
            {
                Take("NOT");
                Take("EXISTS");
            }
        }

        private void SkipParameter(string name)
        {
            if (Take(name))
            {
                Take("=");
            }
        }

        private string? Name() => Parts() is [.., var name] ? name : null;

        private List<string> Parts()
        {
            var parts = new List<string>();
            while (_at < tokens.Count && tokens[_at].IsName)
            {
                parts.Add(tokens[_at++].Text);
                if (!Is("."))
                {
                    break;
                }

                while (Take("."))
                {
                }
            }

            return parts;
        }

        private bool Is(params ReadOnlySpan<string> words) => IsAt(_at, words);

        private bool Before(params ReadOnlySpan<string> words) => IsAt(_at - 1, words);

        private bool IsAt(int position, params ReadOnlySpan<string> words)
        {
            if (position < 0 || position >= tokens.Count)
            {
                return false;
            }

            foreach (var word in words)
            {
                if (tokens[position].Is(word))
                {
                    return true;
                }
            }

            return false;
        }

        private bool Take(params ReadOnlySpan<string> words)
        {
            var taken = Is(words);
            _at += taken ? 1 : 0;
            return taken;
        }

        private void Rename(NamedObject kind, string? table, string? from, string? to)
        {
            if (from is not null && to is not null)
            {
                _changes.Add(new NameChange(kind, table, from, to));
            }
        }

        private void Add(NamedObject kind, string? table, string? from, string? to)
        {
            if (from is not null || to is not null)
            {
                _changes.Add(new NameChange(kind, table, from, to));
            }
        }
    }
}
