using System.Text.RegularExpressions;

namespace FluentCMS.Rendering;

// The BCP 47 syntax that core's LocaleTag accepts for a site's locales, which this package cannot reference.
internal static partial class LocaleTag
{
    private const int MaxLength = 16;

    private const string Alpha = "[A-Za-z]";
    private const string AlphaNum = "[A-Za-z0-9]";

    private const string Pattern =
        "^(?:"
        + $"(?:{Alpha}{{2,3}}|{Alpha}{{5,8}})(?:-{Alpha}{{3}}){{0,3}}"
        + $"(?:-{Alpha}{{4}})?"
        + $"(?:-(?:{Alpha}{{2}}|[0-9]{{3}}))?"
        + $"(?:-(?:{AlphaNum}{{5,8}}|[0-9]{AlphaNum}{{3}}))*"
        + $"(?:-[0-9A-WY-Za-wy-z](?:-{AlphaNum}{{2,8}})+)*"
        + $"(?:-x(?:-{AlphaNum}{{1,8}})+)?"
        + $"|x(?:-{AlphaNum}{{1,8}})+"
        + ")\\z";

    [GeneratedRegex(Pattern, RegexOptions.CultureInvariant)]
    private static partial Regex Tag();

    public static bool IsWellFormed(string? tag) =>
        !string.IsNullOrWhiteSpace(tag) && tag.Length <= MaxLength && Tag().IsMatch(tag);
}
