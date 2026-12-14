using System.Net;
using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using FluentCMS.Admin.Administration.Jobs;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Jobs;

// The page of one job: a running job, and a pending one that is due, is read again while it may change, and a change of its
// status is a toast; a cancel asks first, and one the job no longer allows reads it again under an alert (decided in slice S4).
public sealed class JobPageTests : JobsTestContext
{
    public static TheoryData<string, int, bool> States => new()
    {
        { "running", 0, true },
        { "pending", -1, true },
        { "pending", 0, true },
        { "pending", 1, false },
        { "succeeded", -1, false },
        { "dead_lettered", -1, false },
    };

    [Theory]
    [MemberData(nameof(States))]
    public void OnlyARunningJobAndAPendingOneThatIsDueAreFollowed(string status, int runsInMinutes, bool follows) =>
        JobTexts.Follows(new JobRecord { Id = Publish, Type = "content.publish", Queue = "default", Status = status, RunAt = Now.AddMinutes(runsInMinutes) }, Now)
            .ShouldBe(follows);

    [Fact]
    public void ARunningJobIsReadAgainUntilItsStatusChangesWhichIsAToast()
    {
        var app = Load($"jobs/{Publish:D}");
        app.WaitForAssertion(() => app.Find("main .fl-card__footer [role=status]").TextContent.ShouldBe("The status is read again every five seconds while it may change."));
        Eventually(() => Time.Waits.Contains(JobTexts.FollowEvery));
        JobOf(Publish)["status"] = "succeeded";

        Time.Tick();

        app.WaitForAssertion(() => Toasts(app).ShouldBe(["The job is now Succeeded."]));
        app.WaitForAssertion(() => app.FindAll("main .fl-card__footer [role=status]").ShouldBeEmpty());
        JobReads(Publish).ShouldBe(2);
    }

    [Fact]
    public void APendingJobSetForLaterIsNotFollowedAndItsCancelAsksFirst()
    {
        var app = Load($"jobs/{Mail:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("mail.send"));
        app.FindAll("main .fl-card__footer [role=status]").ShouldBeEmpty();
        Time.Waits.ShouldBeEmpty();

        app.Settle();
        Button(app, "Cancel the job…").Click();

        OnRenderer(() => app.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == "cancel-dialog").Instance.Open).ShouldBeTrue();
        Management.Calls.ShouldNotContain(call => call.Method == HttpMethod.Post);

        app.FindAll("dialog#cancel-dialog button").Single(button => button.TextContent.Trim() == "Cancel the job").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldBe(["Cancelled: the job is among the dead letters, where it can be retried."]));
        Management.Calls.ShouldContain(call => call.Method == HttpMethod.Post && call.Path == $"jobs/{Mail:D}/cancel");
        app.Find("main .fl-page-header__state").TextContent.Trim().ShouldBe("Dead-lettered");
        Alerts(app).ShouldNotContain(alert => alert.StartsWith("Not cancelled", StringComparison.Ordinal));
    }

    [Fact]
    public void ACancelOfAJobThatStartedMeanwhileReadsItAgainUnderAnAlert()
    {
        Management.Answer = (method, path) => method == HttpMethod.Post && path.EndsWith("/cancel", StringComparison.Ordinal) ? Problem(HttpStatusCode.Conflict, "FCMS3134", "id") : null;
        var app = Load($"jobs/{Mail:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("mail.send"));

        app.Settle();
        Button(app, "Cancel the job…").Click();
        app.FindAll("dialog#cancel-dialog button").Single(button => button.TextContent.Trim() == "Cancel the job").Click();

        app.WaitForAssertion(() => Alerts(app).ShouldContain("Not cancelled: only a pending job is cancelled, and this one has started meanwhile. It is shown as it is now."));
        JobReads(Mail).ShouldBe(2);
        Toasts(app).ShouldBeEmpty();
    }

    // The read after the refusal fails: the page shows its failed state, and the refusal still says why above it.
    [Fact]
    public void ARefusedCancelWhoseReadAgainFailsKeepsTheRefusalAboveTheFailedState()
    {
        var cancelled = false;
        Management.Answer = (method, path) =>
        {
            if (method == HttpMethod.Post && path.EndsWith("/cancel", StringComparison.Ordinal))
            {
                cancelled = true;
                return Problem(HttpStatusCode.Conflict, "FCMS3134", "id");
            }

            return cancelled && method == HttpMethod.Get && path == $"jobs/{Mail:D}" ? Problem(HttpStatusCode.InternalServerError, "FCMS0001") : null;
        };
        var app = Load($"jobs/{Mail:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("mail.send"));

        app.Settle();
        Button(app, "Cancel the job…").Click();
        app.FindAll("dialog#cancel-dialog button").Single(button => button.TextContent.Trim() == "Cancel the job").Click();

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("The job could not be read."));
        Alerts(app).ShouldContain("Not cancelled: only a pending job is cancelled, and this one has started meanwhile. It is shown as it is now.");
        JobReads(Mail).ShouldBe(2);
        Toasts(app).ShouldBeEmpty();
    }
}
