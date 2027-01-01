using FluentCMS.Core.ActivityLog;
using FluentCMS.Core.Storage.Entities;

namespace FluentCMS.Core.Content;

// The codes of a refusal at the head of the error of a cms_schedule row, as "[FCMS2413,ACME_REVIEW] ...". What follows holds
// the paths of fields, for the host alone, and is never read back. A schedule that failed otherwise has no such head, nor has
// one refused before 1.5.0.
internal static class RefusedSchedule
{
    // So that the codes always fit the column.
    private const int MaxCodes = 20;

    public static string ErrorOf(IReadOnlyList<string> codes, string text) => $"[{string.Join(',', codes.Take(MaxCodes))}] {text}";

    public static IReadOnlyList<string>? CodesOf(ScheduleRow row)
    {
        if (row.Status != ScheduleRow.Failed || row.Error is not ['[', ..] error || error.IndexOf(']', StringComparison.Ordinal) is not (> 1 and var end))
        {
            return null;
        }

        var codes = error[1..end].Split(',');
        return codes.All(code => ActivityCode.IsToken(code)) ? codes : null;
    }
}
