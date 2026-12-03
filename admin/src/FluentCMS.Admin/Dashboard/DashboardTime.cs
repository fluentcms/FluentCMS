using System.Globalization;
using FluentCMS.Admin.Localization;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin.Dashboard;

// The moments of the home page in the user's time zone and date format: the greeting by the hour, today's date, the start of
// the week, which is Monday, and how long ago something happened.
internal sealed class DashboardTime(FormatService formats, TimeProvider time, IStringLocalizer localizer)
{
    public DateTimeOffset Now { get; } = time.GetUtcNow();

    public string Greeting(string name)
    {
        var first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? name;
        var hour = formats.Local(Now).Hour;
        return localizer[hour < 12 ? "Home.Page.Morning" : hour < 18 ? "Home.Page.Afternoon" : "Home.Page.Evening", first];
    }

    public string Today => formats.Local(Now).ToString("D", formats.Culture);

    // Monday at midnight in the user's time zone. A midnight that the clock skips is taken an hour later.
    public DateTimeOffset WeekStart
    {
        get
        {
            var today = formats.Local(Now).Date;
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            if (formats.TimeZone.IsInvalidTime(monday))
            {
                monday = monday.AddHours(1);
            }

            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(monday, formats.TimeZone), TimeSpan.Zero);
        }
    }

    public string Ago(DateTimeOffset at)
    {
        var passed = Now - at;
        var (day, today) = (formats.Local(at).Date, formats.Local(Now).Date);
        if (passed < TimeSpan.FromMinutes(1))
        {
            return localizer["Home.Time.Now"];
        }

        if (passed < TimeSpan.FromHours(1))
        {
            return localizer["Home.Time.Minutes", formats.Number((int)passed.TotalMinutes)];
        }

        if (day == today)
        {
            return localizer["Home.Time.Hours", formats.Number((int)passed.TotalHours)];
        }

        return day == today.AddDays(-1) ? localizer["Home.Time.Yesterday"] : Day(at);
    }

    // A day of this year by its day and month, as 30 Nov; one of another year in full.
    public string Day(DateTimeOffset at)
    {
        var local = formats.Local(at);
        return local.Year == formats.Local(Now).Year
            ? local.ToString(formats.Culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal), formats.Culture)
            : formats.Date(at);
    }

    public string DayAndTime(DateTimeOffset at) => localizer["Home.Time.DayAndTime", Day(at), formats.Time(at)];

    // A moment of this year by its day and month, as Dec 9, 3:00 AM; one of another year as FullDayAndTime gives it.
    public string Moment(DateTimeOffset at) =>
        formats.Local(at).Year == formats.Local(Now).Year ? DayAndTime(at) : FullDayAndTime(formats, localizer, at);

    // The day of a date field in a list, always with its year and the short month, as 24 Nov 2026: the culture's long date
    // without the weekday (decided in slice S2).
    public static string FullDay(FormatService formats, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(formats);
        var pattern = formats.Culture.DateTimeFormat.LongDatePattern
            .Replace("dddd", "", StringComparison.Ordinal)
            .Replace("MMMM", "MMM", StringComparison.Ordinal)
            .Trim(' ', ',');
        return day.ToString(pattern, formats.Culture);
    }

    // The moment of a date and time field in a list, as 26 Nov 2026, 18:00, in the user's time zone.
    public static string FullDayAndTime(FormatService formats, IStringLocalizer localizer, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(formats);
        ArgumentNullException.ThrowIfNull(localizer);
        return localizer["Home.Time.DayAndTime", FullDay(formats, DateOnly.FromDateTime(formats.Local(at))), formats.Time(at)];
    }

    public string Number(long value) => formats.Number(value);

    public static string Code(string? locale) => (locale ?? "").ToUpper(CultureInfo.InvariantCulture);
}
