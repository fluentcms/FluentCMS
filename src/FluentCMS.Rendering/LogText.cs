using System.Globalization;

namespace FluentCMS.Rendering;

// A text that may come from the content, as a log line can hold it: in one line and of a limited length.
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
        return string.Concat(text.Take(length).Select(character => BreaksLine(character) ? '\uFFFD' : character)) + (length < text.Length ? "..." : "");
    }

    private static bool BreaksLine(char character) =>
        char.GetUnicodeCategory(character) is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
