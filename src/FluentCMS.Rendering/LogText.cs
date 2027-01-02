using System.Globalization;
using System.Text;

namespace FluentCMS.Rendering;

// A text that may come from the content, as a log line can hold it: in one line, shown in its own order and of a limited
// length.
internal static class LogText
{
    private const int MaxLength = 200;

    public static string Of(string? text)
    {
        if (text is null)
        {
            return "";
        }

        var length = text.Length <= MaxLength ? text.Length : char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return string.Concat(text[..length].EnumerateRunes().Select(rune => ChangesLine(rune) ? "\uFFFD" : rune.ToString())) + (length < text.Length ? "..." : "");
    }

    // A format character, such as U+202E, can show the rest of the line in another order or hide a part of it.
    private static bool ChangesLine(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
