using System.Text.RegularExpressions;
using System.Xml.Linq;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests;

// The test of the keys (spec 7): each culture's resource file of each admin assembly has every key of its neutral file, no key
// the neutral file lacks, and the placeholders of each of its texts.
public sealed class ResourceKeysTests
{
    private static readonly string Sources = Path.Combine(FindRoot(), "admin", "src");

    [Fact]
    public void EveryCultureOfEveryAssemblyHasTheKeysAndPlaceholdersOfItsNeutralFile()
    {
        var differences = new List<string>();
        foreach (var neutral in NeutralFiles())
        {
            var name = Path.GetFileNameWithoutExtension(neutral);
            foreach (var translated in Directory.EnumerateFiles(Path.GetDirectoryName(neutral)!, $"{name}.*.resx"))
            {
                var culture = Path.GetFileNameWithoutExtension(translated)[(name.Length + 1)..];
                differences.AddRange(ResourceKeyCheck.Differences(Relative(neutral), Texts(XDocument.Load(neutral)), culture, Texts(XDocument.Load(translated))));
            }
        }

        differences.ShouldBeEmpty();
    }

    // With English alone the test above compares nothing, so it is proven on the pseudo-cultures, written as the build writes them.
    [Theory]
    [InlineData(PseudoCulture.LeftToRight)]
    [InlineData(PseudoCulture.RightToLeft)]
    public void ThePseudoCulturesHaveTheKeysAndPlaceholdersOfEveryNeutralFile(string culture)
    {
        var files = NeutralFiles().ToList();
        var differences = files.SelectMany(file =>
        {
            var neutral = XDocument.Load(file);
            return ResourceKeyCheck.Differences(Relative(file), Texts(neutral), culture, Texts(PseudoCulture.Resources(neutral, culture)));
        });

        files.Count.ShouldBeGreaterThan(15);
        differences.ShouldBeEmpty();
    }

    // A key no code reads is a text no one sees (#3992): each key of a neutral file is named whole by a literal in the admin or
    // the templates, matched by an interpolated literal there, whose holes stand for any segments of a key, or is one segment
    // under a stem the code passes on to the part that builds the key.
    [Fact]
    public void EveryKeyOfEveryNeutralFileHasAReader()
    {
        var code = ReaderSources().Select(file => SourceText.WithoutComments(File.ReadAllText(file))).ToList();
        var literals = code.SelectMany(ResourceReaders.Literals).ToHashSet(StringComparer.Ordinal);
        var built = code.SelectMany(ResourceReaders.Interpolations).Distinct(StringComparer.Ordinal)
            .Select(pattern => new Regex($"^{pattern}$", RegexOptions.CultureInvariant)).ToList();

        var unread = NeutralFiles()
            .SelectMany(file => Texts(XDocument.Load(file)).Keys.Select(key => (File: Relative(file), Key: key)))
            .Where(found => !ResourceReaders.IsRead(found.Key, literals, built))
            .Select(found => $"{found.Key} of {found.File}")
            .ToList();

        unread.ShouldBeEmpty();
        ResourceReaders.Stems.Where(stem => !literals.Contains(stem)).ShouldBeEmpty("a stem no code names any more");
    }

    // The entry form's own texts come with its lazy assembly (#3986), so each key of its file is read by its own code, and a
    // text it shares with FluentCMS.Admin is in AdminResources.resx alone.
    [Fact]
    public void EveryKeyOfTheEditorsFileIsReadByTheEditorAndIsNoKeyOfTheAdminsFile()
    {
        var code = EditorSources().Select(file => SourceText.WithoutComments(File.ReadAllText(file))).ToList();
        var literals = code.SelectMany(ResourceReaders.Literals).ToHashSet(StringComparer.Ordinal);
        var built = code.SelectMany(ResourceReaders.Interpolations).Distinct(StringComparer.Ordinal)
            .Select(pattern => new Regex($"^{pattern}$", RegexOptions.CultureInvariant)).ToList();
        var editor = Texts(XDocument.Load(EditorFile)).Keys.ToList();

        editor.ShouldNotBeEmpty();
        editor.Where(key => !ResourceReaders.IsRead(key, literals, built)).ShouldBeEmpty("a key of EditorResources.resx the editor does not read");
        editor.Intersect(Texts(XDocument.Load(AdminFile)).Keys, StringComparer.Ordinal).ShouldBeEmpty("a key in both files");
    }

    // The editor reads its own texts through L, IStringLocalizer<EditorResources>, and the shared ones through Admin,
    // IStringLocalizer<AdminResources>: a key read through one that its file lacks shows as the key itself.
    [Fact]
    public void EveryKeyTheEditorReadsIsInTheFileOfItsLocalizer()
    {
        var files = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal)
        {
            ["L"] = Texts(XDocument.Load(EditorFile)).Keys,
            ["Admin"] = Texts(XDocument.Load(AdminFile)).Keys,
        };
        var missing = new List<string>();
        var read = 0;
        foreach (var file in EditorSources())
        {
            foreach (var (localizer, argument) in ResourceReaders.Indexers(SourceText.WithoutComments(File.ReadAllText(file)), files.Keys))
            {
                var keys = files[localizer];
                var named = ResourceReaders.Literals(argument).ToList();
                var built = ResourceReaders.Interpolations(argument).ToList();
                read += named.Count + built.Count;
                missing.AddRange(named.Where(key => !keys.Contains(key)).Select(key => $"{key} through {localizer} in {Path.GetFileName(file)}"));
                missing.AddRange(built.Where(pattern => !keys.Any(key => Regex.IsMatch(key, $"^{pattern}$")))
                    .Select(pattern => $"{pattern} through {localizer} in {Path.GetFileName(file)}"));
            }
        }

        read.ShouldBeGreaterThan(200);
        missing.ShouldBeEmpty();
    }

    [Fact]
    public void TheIndexerCheckFindsTheKeysOfEachLocalizer()
    {
        const string code = """L["Content.Form.Save"]; Admin[ready ? "Content.Status.draft" : $"Content.Badge.{name}", L[$"A.{x[0]}"]];""";

        ResourceReaders.Indexers(code, ["L", "Admin"]).ShouldBe(
        [
            ("L", "\"Content.Form.Save\""),
            ("Admin", "ready ? \"Content.Status.draft\" : $\"Content.Badge.{name}\", L[$\"A.{x[0]}\"]"),
            ("L", "$\"A.{x[0]}\""),
        ]);
    }

    [Fact]
    public void TheReaderCheckTellsAReadKeyFromAnUnreadOne()
    {
        const string code = """
            L["Shell.Save"]; L[$"Roles.Grid.Operation.{operation}"]; L[$"Home.Activity.Action.{row.Action}"];
            L[$"Common.List.CountMatch{by}{(total == 1 ? "One" : "")}", counted]; <SessionsCard Prefix="Users.Sessions" />
            """;
        var literals = ResourceReaders.Literals(code).ToHashSet(StringComparer.Ordinal);
        var built = ResourceReaders.Interpolations(code).Select(pattern => new Regex($"^{pattern}$")).ToList();

        string[] read = ["Shell.Save", "Roles.Grid.Operation.read", "Home.Activity.Action.content.published", "Common.List.CountMatchSearchOne", "Users.Sessions.Heading"];
        string[] unread = ["Shell.Close", "Roles.Grid.Every", "Users.Sessions.End.Twice", "Members.Sessions.Heading"];
        read.Where(key => !ResourceReaders.IsRead(key, literals, built)).ShouldBeEmpty();
        unread.Where(key => ResourceReaders.IsRead(key, literals, built)).ShouldBeEmpty();
    }

    // A key named only in a comment is not read, a one-word literal is no key, and a verbatim interpolated literal builds one.
    [Fact]
    public void TheReaderCheckSkipsCommentsAndOneWordLiteralsAndReadsVerbatimInterpolations()
    {
        const string code = """
            // L["Shell.Gone"]
            var url = "https://example.com/Shell.Url"; /* L["Shell.Block"] */ @* L["Shell.Razor"] *@
            L["Save"]; L[$@"Home.Card.{name}"]; var quote = '"'; L["Shell.After"];
            """;
        var text = SourceText.WithoutComments(code);
        var literals = ResourceReaders.Literals(text).ToHashSet(StringComparer.Ordinal);
        var built = ResourceReaders.Interpolations(text).Select(pattern => new Regex($"^{pattern}$")).ToList();

        string[] read = ["Home.Card.Drafts", "Shell.After"];
        string[] unread = ["Shell.Gone", "Shell.Block", "Shell.Razor", "Save"];
        read.Where(key => !ResourceReaders.IsRead(key, literals, built)).ShouldBeEmpty();
        unread.Where(key => ResourceReaders.IsRead(key, literals, built)).ShouldBeEmpty();
        text.ShouldContain("https://example.com/Shell.Url");
    }

    [Fact]
    public void TheCheckNamesAKeyACultureLacks()
    {
        ResourceKeyCheck.Differences("A.resx", Map(("Shell.Save", "Save"), ("Shell.Close", "Close")), "fr", Map(("Shell.Save", "Enregistrer")))
            .ShouldBe(["A.fr.resx lacks Shell.Close, which A.resx has"]);
    }

    [Fact]
    public void TheCheckNamesAKeyTheNeutralFileLacks()
    {
        ResourceKeyCheck.Differences("A.resx", Map(("Shell.Save", "Save")), "fr", Map(("Shell.Save", "Enregistrer"), ("Shell.Gone", "Parti")))
            .ShouldBe(["A.fr.resx has Shell.Gone, which A.resx lacks"]);
    }

    [Fact]
    public void TheCheckNamesATextWhosePlaceholdersDiffer()
    {
        ResourceKeyCheck.Differences(
                "A.resx",
                Map(("Content.List.Count", "{0} of {1} entries"), ("Content.List.Escaped", "{{0}} is shown as is"), ("Content.List.Format", "Saved at {0:t}")),
                "fr",
                Map(("Content.List.Count", "{0} entrées"), ("Content.List.Escaped", "{{0}} est montré tel quel"), ("Content.List.Format", "Enregistré à {0}")))
            .ShouldBe(["Content.List.Count of A.fr.resx has the placeholders {0}, and A.resx has {0}, {1}"]);
    }

    private static IEnumerable<string> NeutralFiles() =>
        Directory.EnumerateFiles(Sources, "*.resx", SearchOption.AllDirectories)
            .Where(file => !Path.GetFileNameWithoutExtension(file).Contains('.', StringComparison.Ordinal))
            .Where(file => !file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(segment => segment is "bin" or "obj"))
            .Order(StringComparer.Ordinal);

    private static IEnumerable<string> ReaderSources() =>
        new[] { Sources, Path.Combine(FindRoot(), "templates") }
            .SelectMany(root => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            .Where(file => Path.GetExtension(file) is ".cs" or ".razor")
            .Where(file => !file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(segment => segment is "bin" or "obj"));

    private static readonly string EditorFile = Path.Combine(Sources, "FluentCMS.Admin.Editor", "EditorResources.resx");

    private static readonly string AdminFile = Path.Combine(Sources, "FluentCMS.Admin", "Localization", "AdminResources.resx");

    private static IEnumerable<string> EditorSources() =>
        Directory.EnumerateFiles(Path.Combine(Sources, "FluentCMS.Admin.Editor"), "*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".razor")
            .Where(file => !file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(segment => segment is "bin" or "obj"));

    private static string Relative(string file) => Path.GetRelativePath(Sources, file).Replace('\\', '/');

    private static Dictionary<string, string> Texts(XDocument resources) =>
        resources.Root!.Elements("data").Where(PseudoCulture.IsText)
            .ToDictionary(data => (string)data.Attribute("name")!, data => (string?)data.Element("value") ?? "", StringComparer.Ordinal);

    private static Dictionary<string, string> Map(params (string Key, string Text)[] texts) =>
        texts.ToDictionary(text => text.Key, text => text.Text, StringComparer.Ordinal);

    internal static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FluentCMS.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"No FluentCMS.slnx above {AppContext.BaseDirectory}; the test of the keys reads the checkout.");
    }
}

internal static partial class ResourceKeyCheck
{
    // One sentence per difference between a culture's texts and the neutral ones of the file named.
    public static IReadOnlyList<string> Differences(string neutralFile, IReadOnlyDictionary<string, string> neutral, string culture, IReadOnlyDictionary<string, string> translated)
    {
        var cultureFile = $"{neutralFile[..^".resx".Length]}.{culture}.resx";
        var differences = new List<string>();
        foreach (var key in neutral.Keys.Where(key => !translated.ContainsKey(key)).Order(StringComparer.Ordinal))
        {
            differences.Add($"{cultureFile} lacks {key}, which {neutralFile} has");
        }

        foreach (var key in translated.Keys.Where(key => !neutral.ContainsKey(key)).Order(StringComparer.Ordinal))
        {
            differences.Add($"{cultureFile} has {key}, which {neutralFile} lacks");
        }

        foreach (var (key, text) in translated.Where(pair => neutral.ContainsKey(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var expected = Placeholders(neutral[key]);
            var found = Placeholders(text);
            if (!expected.SequenceEqual(found))
            {
                differences.Add($"{key} of {cultureFile} has the placeholders {Describe(found)}, and {neutralFile} has {Describe(expected)}");
            }
        }

        return differences;
    }

    // The indexes of a format string's items, an escaped brace aside: a translation may move an item, not drop or add one.
    public static int[] Placeholders(string text) =>
        [.. FormatItem().Matches(text.Replace("{{", "", StringComparison.Ordinal).Replace("}}", "", StringComparison.Ordinal))
            .Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .Distinct()
            .Order()];

    private static string Describe(int[] placeholders) =>
        placeholders.Length == 0 ? "none" : string.Join(", ", placeholders.Select(index => $"{{{index}}}"));

    [GeneratedRegex(@"\{(\d+)(?:,[^}:]*)?(?::[^}]*)?\}")]
    private static partial Regex FormatItem();
}

internal static partial class ResourceReaders
{
    // The stems the code passes to a part that adds one segment: the Prefix of SessionsCard and LoginsCard, the prefix of
    // EntryVersionsPanel.Named and the key of ContentForm.Confirmation.
    public static readonly string[] Stems =
    [
        "Account.Logins", "Account.Sessions", "Members.Logins", "Members.Sessions", "Users.Logins", "Users.Sessions",
        "Content.Versions.Kind", "Content.Versions.Origin", "Content.Form.Bypass", "Content.Form.Discard", "Content.Form.Unpublish",
    ];

    public static bool IsRead(string key, IReadOnlySet<string> literals, IEnumerable<Regex> built) =>
        literals.Contains(key)
        || built.Any(pattern => pattern.IsMatch(key))
        || Stems.Any(stem => key.Length > stem.Length + 1 && key.StartsWith(stem + ".", StringComparison.Ordinal)
            && !key.AsSpan(stem.Length + 1).Contains('.') && literals.Contains(stem));

    // Each indexer of a localizer named, such as L[...], with the text between its brackets.
    public static IEnumerable<(string Localizer, string Argument)> Indexers(string code, IEnumerable<string> localizers)
    {
        foreach (Match match in Regex.Matches(code, $@"(?<![\w.])({string.Join('|', localizers.Select(Regex.Escape))})\["))
        {
            var start = match.Index + match.Length;
            var depth = 1;
            var at = start;
            for (; at < code.Length && depth > 0; at++)
            {
                depth += code[at] == '[' ? 1 : code[at] == ']' ? -1 : 0;
            }

            yield return (match.Groups[1].Value, code[start..(at - 1)]);
        }
    }

    // A key has at least two segments, so a one-word literal such as "Save" names none.
    public static IEnumerable<string> Literals(string code)
    {
        foreach (Match match in Regex.Matches(code, @"(?<![$@\w])""([A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+)"""))
        {
            yield return match.Groups[1].Value;
        }
    }

    // Each interpolated literal, verbatim or not, that starts with a key's text, as a pattern whose holes match any segments,
    // or none.
    public static IEnumerable<string> Interpolations(string code)
    {
        var next = 0;
        for (var opening = Opening().Match(code); opening.Success; opening = Opening().Match(code, Math.Max(opening.Index + opening.Length, next)))
        {
            var start = opening.Index + opening.Length;
            var pattern = new System.Text.StringBuilder();
            var depth = 0;
            var at = start;
            for (; at < code.Length && (depth > 0 || code[at] != '"'); at++)
            {
                var c = code[at];
                if (depth > 0)
                {
                    if (c == '"')
                    {
                        at = code.IndexOf('"', at + 1);
                        if (at < 0)
                        {
                            yield break;
                        }
                    }
                    else
                    {
                        depth += c == '{' ? 1 : c == '}' ? -1 : 0;
                    }
                }
                else if (c == '{' && at + 1 < code.Length && code[at + 1] == '{')
                {
                    pattern.Append(@"\{");
                    at++;
                }
                else if (c == '{')
                {
                    pattern.Append(@"[A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)*");
                    depth = 1;
                }
                else
                {
                    pattern.Append(Regex.Escape(c.ToString()));
                }
            }

            next = at;
            if (start < code.Length && char.IsAsciiLetter(code[start]) && pattern.ToString().Contains(@"\.", StringComparison.Ordinal))
            {
                yield return pattern.ToString();
            }
        }
    }

    [GeneratedRegex(@"\$@?""|@\$""")]
    private static partial Regex Opening();
}

// The text of a source file without its comments, so that a name in a comment is no use of it. Strings are kept whole, so a
// "//" in one is no comment; a single quote opens a string in script only, since in markup it is text.
internal static class SourceText
{
    public static string WithoutComments(string code, bool script = false)
    {
        var text = new System.Text.StringBuilder(code.Length);
        for (var at = 0; at < code.Length; at++)
        {
            var c = code[at];
            var rest = code.AsSpan(at);
            if (rest.StartsWith("//"))
            {
                at = End(code, at, "\n") - 1;
            }
            else if (rest.StartsWith("/*") || rest.StartsWith("@*"))
            {
                at = End(code, at + 2, c == '/' ? "*/" : "*@") + 1;
            }
            else if (rest.StartsWith("<!--"))
            {
                at = End(code, at + 4, "-->") + 2;
            }
            else if (!script && c == '\'' && CharLiteral(rest) is > 0 and var length)
            {
                text.Append(rest[..length]);
                at += length - 1;
            }
            else if (c is '"' or '`' || (script && c == '\''))
            {
                var close = Close(code, at);
                text.Append(code, at, close - at + 1);
                at = close;
            }
            else
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    private static int End(string code, int from, string token)
    {
        var found = from <= code.Length ? code.IndexOf(token, from, StringComparison.Ordinal) : -1;
        return found < 0 ? code.Length : found;
    }

    // The length of a C# character literal at the start, such as 'x' or '\u0001', or 0.
    private static int CharLiteral(ReadOnlySpan<char> rest)
    {
        if (rest.Length >= 3 && rest[1] != '\\' && rest[2] == '\'')
        {
            return 3;
        }

        var close = rest.Length > 2 && rest[1] == '\\' ? rest[2..].IndexOf('\'') : -1;
        return close is >= 1 and <= 6 ? close + 3 : 0;
    }

    // The index of the quote that closes the string opened at the index: a raw string at its three quotes, a verbatim one
    // at a quote not doubled, any other at an unescaped quote or the end of its line.
    private static int Close(string code, int open)
    {
        var quote = code[open];
        if (quote == '"' && code.AsSpan(open).StartsWith("\"\"\""))
        {
            return Math.Min(End(code, open + 3, "\"\"\"") + 2, code.Length - 1);
        }

        var verbatim = quote == '"' && open > 0 && (code[open - 1] == '@' || (open > 1 && code[open - 1] == '$' && code[open - 2] == '@'));
        for (var at = open + 1; at < code.Length; at++)
        {
            if (verbatim && code[at] == '"' && at + 1 < code.Length && code[at + 1] == '"')
            {
                at++;
            }
            else if (!verbatim && code[at] == '\\')
            {
                at++;
            }
            else if (code[at] == quote || (!verbatim && quote != '`' && code[at] == '\n'))
            {
                return at;
            }
        }

        return code.Length - 1;
    }
}
