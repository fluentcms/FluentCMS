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
        var code = ReaderSources().Select(File.ReadAllText).ToList();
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

internal static class ResourceReaders
{
    // The stems the code passes to a part that adds one segment: the Prefix of SessionsCard and LoginsCard, the prefix of
    // EntryVersionsPanel.Named and the key of ContentForm.Confirmation.
    public static readonly string[] Stems =
    [
        "Account.Logins", "Account.Sessions", "Members.Logins", "Members.Sessions", "Users.Logins", "Users.Sessions",
        "Content.Versions.Kind", "Content.Versions.Origin", "Content.Form.Discard", "Content.Form.Unpublish",
    ];

    public static bool IsRead(string key, IReadOnlySet<string> literals, IEnumerable<Regex> built) =>
        literals.Contains(key)
        || built.Any(pattern => pattern.IsMatch(key))
        || Stems.Any(stem => key.Length > stem.Length + 1 && key.StartsWith(stem + ".", StringComparison.Ordinal)
            && !key.AsSpan(stem.Length + 1).Contains('.') && literals.Contains(stem));

    public static IEnumerable<string> Literals(string code)
    {
        foreach (Match match in Regex.Matches(code, @"(?<![$@\w])""([A-Za-z][A-Za-z0-9_.]*)"""))
        {
            yield return match.Groups[1].Value;
        }
    }

    // Each interpolated literal that starts with a key's text, as a pattern whose holes match any segments, or none.
    public static IEnumerable<string> Interpolations(string code)
    {
        for (var start = code.IndexOf("$\"", StringComparison.Ordinal); start >= 0; start = code.IndexOf("$\"", start + 2, StringComparison.Ordinal))
        {
            var pattern = new System.Text.StringBuilder();
            var depth = 0;
            var at = start + 2;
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

            if (start + 2 < code.Length && char.IsAsciiLetter(code[start + 2]) && pattern.ToString().Contains(@"\.", StringComparison.Ordinal))
            {
                yield return pattern.ToString();
            }

            start = Math.Max(start, at - 2);
        }
    }
}
