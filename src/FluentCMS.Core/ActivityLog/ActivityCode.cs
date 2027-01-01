using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.ActivityLog;

// The code that a gate, a hook or a validator gave, or the permission a gate named, as it may stand before people who may not read the entry. The code is the
// free text of a plugin and could be built from a field's name or value, so one that is not a short token is replaced, and the
// log of the host says whose it was, without its text.
internal static partial class ActivityCode
{
    public const int MaxLength = 64;

    // The length of a permission in cms_role_permission.
    public const int PermissionMaxLength = 128;

    public const string Placeholder = "INVALID_CODE";

    private const string SourceKey = "FluentCMS.CodeSource";

    public static string Of(string code, string source, ILogger logger, int maxLength = MaxLength)
    {
        if (IsToken(code, maxLength))
        {
            return code;
        }

        Replaced(logger, source, code.Length, maxLength, Placeholder);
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

    // As many of the codes as fit, each of them whole.
    public static string Join(IReadOnlyList<string> codes, int maxLength)
    {
        var joined = string.Join(',', codes);
        return joined.Length <= maxLength ? joined : joined[..Math.Max(0, joined.LastIndexOf(',', maxLength))];
    }

    public static bool IsToken(string code, int maxLength = MaxLength) =>
        code.Length > 0 && code.Length <= maxLength && code.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-');

    [LoggerMessage(EventId = 9702, Level = LogLevel.Warning, Message = "A code or a permission that {Source} gave is not a short token (letters, digits, '_', '.' and '-', at most {MaxLength} characters). It has {Length} characters, and {Placeholder} is recorded in its place.")]
    private static partial void Replaced(ILogger logger, string source, int length, int maxLength, string placeholder);
}
