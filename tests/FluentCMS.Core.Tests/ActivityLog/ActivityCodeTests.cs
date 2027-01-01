using FluentCMS.Core.ActivityLog;
using FluentCMS.Core.Content;
using FluentCMS.Core.Storage.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.ActivityLog;

public sealed class ActivityCodeTests
{
    private static string Of(string code) => ActivityCode.Of(code, "Acme.Gate", NullLogger.Instance);

    [Theory]
    [InlineData("FCMS2413")]
    [InlineData("ACME_REVIEW")]
    [InlineData("acme.review-2")]
    public void AShortTokenIsKept(string code) => Of(code).ShouldBe(code);

    [Theory]
    [InlineData("")]
    [InlineData("ACME REVIEW")]
    [InlineData("ACME,REVIEW")]
    [InlineData("ACME\nREVIEW")]
    [InlineData("ACME_REVIEW\n")]
    [InlineData("ACME]REVIEW")]
    [InlineData("ACMÉ")]
    public void AnyOtherCodeIsReplaced(string code) => Of(code).ShouldBe("INVALID_CODE");

    [Fact]
    public void ACodeHasAtMost64Characters()
    {
        Of(new string('A', 64)).ShouldBe(new string('A', 64));
        Of(new string('A', 65)).ShouldBe("INVALID_CODE");
    }

    // Many long codes neither push out the head of the stored error nor are cut in the middle of one.
    [Fact]
    public void TheCodesOfAStoredRefusalAreReadBackWhateverTheirNumber()
    {
        var codes = Enumerable.Range(0, 60).Select(index => $"{index:D2}{new string('A', 62)}").ToList();
        var error = RefusedSchedule.ErrorOf(codes, "title; body");

        error.IndexOf(']', StringComparison.Ordinal).ShouldBeLessThan(ScheduleRow.ErrorMaxLength);
        RefusedSchedule.CodesOf(new ScheduleRow { Status = ScheduleRow.Failed, Error = error }).ShouldBe(codes.Take(20));
        RefusedSchedule.CodesOf(new ScheduleRow { Status = ScheduleRow.Skipped, Error = error }).ShouldBeNull();
    }
}
