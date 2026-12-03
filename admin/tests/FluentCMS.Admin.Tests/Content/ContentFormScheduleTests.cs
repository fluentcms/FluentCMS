using FluentCMS.Admin.Localization;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Content;

// The time zone a schedule is sent with (A-27). The dialog of the schedules is checked again once the form is rebuilt (#3743).
public sealed class ContentFormScheduleTests
{
    private const string Berlin = "Europe/Berlin";

    // The server takes an IANA id only; a zone a desktop found by its Windows id goes by its IANA one.
    [Fact]
    public void AZoneIsSentByItsIanaId()
    {
        FormatService.IanaId(TimeZoneInfo.FindSystemTimeZoneById(Berlin)).ShouldBe(Berlin);
        FormatService.IanaId(TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time")).ShouldBe(Berlin);
    }
}
