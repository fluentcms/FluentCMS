using System.Buffers.Text;
using System.Globalization;
using System.Text;
using FluentCMS.Content;

namespace FluentCMS.Plugins.Workflows;

// A cursor is the place of the last row that was looked at: its time, its id and, for a state, its locale.
internal static class WorkflowPaging
{
    public static int SizeOf(int? asked, int byDefault, int max) => asked switch
    {
        null => byDefault,
        { } size when size >= 1 && size <= max => size,
        _ => throw Invalid("pageSize", $"The page size is from 1 to {max}."),
    };

    public static string Write((DateTimeOffset At, Guid Id, string Locale) row) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{row.At.UtcTicks}|{row.Id:N}|{row.Locale}")));

    public static (DateTimeOffset At, Guid Id, string Locale)? Read(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return null;
        }

        try
        {
            if (Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor)).Split('|') is [var ticks, var id, { Length: <= WorkflowModel.LocaleMaxLength } locale]
                && long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
                && at <= DateTimeOffset.MaxValue.UtcTicks
                && Guid.TryParseExact(id, "N", out var row)
                && !locale.Contains('\0', StringComparison.Ordinal))
            {
                return (new DateTimeOffset(at, TimeSpan.Zero), row, locale);
            }
        }
        catch (FormatException)
        {
        }

        throw Invalid("cursor", "The cursor is the nextCursor of the page before, sent back as it came.");
    }

    private static ValidationException Invalid(string path, string message) => new([new ValidationError(path, WorkflowErrorCodes.InvalidRequest, message)]);
}
