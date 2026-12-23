using System.Globalization;
using FluentCMS.Admin;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.Workflows.Admin;

// How long ago something happened and how long an entry waits, as the other screens of the admin say it, in the user's zone.
public sealed class WorkflowTime(IAdminFormats formats, TimeProvider time, IStringLocalizer localizer)
{
    private readonly DateTimeOffset now = time.GetUtcNow();
    private readonly TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(formats.TimeZoneId);

    // At the start of a line; within a sentence the words are in lower case.
    public string Ago(DateTimeOffset at, bool within = false)
    {
        var passed = now - at;
        var (day, today) = (Local(at).Date, Local(now).Date);
        if (passed < TimeSpan.FromMinutes(1))
        {
            return localizer[within ? "Workflows.Time.NowWithin" : "Workflows.Time.Now"];
        }

        if (passed < TimeSpan.FromHours(1))
        {
            return localizer["Workflows.Time.MinutesAgo", Number((int)passed.TotalMinutes)];
        }

        if (day == today)
        {
            return localizer["Workflows.Time.HoursAgo", Number((int)passed.TotalHours)];
        }

        return day == today.AddDays(-1) ? localizer[within ? "Workflows.Time.YesterdayWithin" : "Workflows.Time.Yesterday"]
            : day.Year == today.Year ? day.ToString(Short(Culture.DateTimeFormat.MonthDayPattern), Culture)
            : Day(day);
    }

    public string Waiting(DateTimeOffset since)
    {
        var passed = now - since;
        return passed < TimeSpan.FromMinutes(1) ? localizer["Workflows.Time.WaitsShort"]
            : passed < TimeSpan.FromHours(1) ? localizer["Workflows.Time.WaitsMinutes", Number((int)passed.TotalMinutes)]
            : passed < TimeSpan.FromDays(1) ? localizer["Workflows.Time.WaitsHours", Number((int)passed.TotalHours)]
            : passed < TimeSpan.FromDays(2) ? localizer["Workflows.Time.WaitsDay"]
            : localizer["Workflows.Time.WaitsDays", Number((int)passed.TotalDays)];
    }

    // The day with its year and the time, as 2 Dec 2026, 08:50.
    public string Moment(DateTimeOffset at) => localizer["Workflows.Time.DayAndTime", Day(Local(at)), formats.FormatTime(at)];

    public string Number(int value) => formats.FormatNumber(value);

    public static string Machine(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    // The app's current culture is the one the user chose for dates.
    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    private DateTime Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, zone).DateTime;

    private static string Day(DateTime day) =>
        day.ToString(Short(Culture.DateTimeFormat.LongDatePattern.Replace("dddd", "", StringComparison.Ordinal)).Trim(' ', ','), Culture);

    private static string Short(string pattern) => pattern.Replace("MMMM", "MMM", StringComparison.Ordinal);
}
