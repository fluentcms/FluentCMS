using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.ActivityLog;

// The code that a gate, a hook or a validator gave, as it may stand before people who may not read the entry. The code is the
// free text of a plugin and could be built from a field's name or value, so one that is not a short token is replaced, and the
// log of the host says whose it was, without its text.
internal static partial class ActivityCode
{
    public const int MaxLength = 64;

    public const string Placeholder = "INVALID_CODE";

    private const string SourceKey = "FluentCMS.CodeSource";

    public static string Of(string code, string source, ILogger logger)
    {
        if (IsToken(code))
        {
            return code;
        }

        Replaced(logger, source, code.Length, MaxLength, Placeholder);
        return Placeholder;
    }

    // Keeps the class that gave the code with the exception that carries it. The first one stays: a hook that calls the
    // service passes on what a gate or another hook refused.
    public static void SetSource(Exception exception, Type source)
    {
        if (!exception.Data.Contains(SourceKey))
        {
            exception.Data[SourceKey] = source.FullName ?? source.Name;
        }
    }

    public static string? SourceOf(Exception exception) => exception.Data[SourceKey] as string;

    public static bool IsToken(string code) =>
        code.Length is > 0 and <= MaxLength && code.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-');

    [LoggerMessage(EventId = 9702, Level = LogLevel.Warning, Message = "A code that {Source} gave is not a short token (letters, digits, '_', '.' and '-', at most {MaxLength} characters). It has {Length} characters, and {Placeholder} is recorded in its place.")]
    private static partial void Replaced(ILogger logger, string source, int length, int maxLength, string placeholder);
}
