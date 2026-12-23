using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Settings;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

public sealed class MailTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new();

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task AssigneesAndTheSubmitterGetOneEmailEachThatNamesTheEntryAndQuotesNothing()
    {
        var (author, ann, bob) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync(title: "News");
        await author.Content().PatchAsync("article", id, new ContentDocument { ["tagline"] = "A secret line" }, 1, Token);

        await author.TakeAsync(_workflows, id, "submit", comment: "Between us.", assignees: ann);
        (await _workflows.RunMailAsync()).ShouldBe(1);
        var assigned = _workflows.Mail.Sent.ShouldHaveSingleItem();
        assigned.To.ShouldBe(await AddressAsync(ann));
        assigned.Subject.ShouldBe("Assigned to you: article \"News\" (en)");
        assigned.HtmlBody.ShouldBeNull();
        assigned.TextBody.ShouldNotContain("secret");
        assigned.TextBody.ShouldNotContain("Between us");

        await bob.TakeAsync(_workflows, id, "reject", comment: "Not yet.");
        await _workflows.RunMailAsync();
        _workflows.Mail.Sent.Skip(1).Select(mail => mail.To).ShouldBe([await AddressAsync(author), await AddressAsync(ann)], ignoreOrder: true);
        _workflows.Mail.Sent.ShouldContain(mail => mail.Subject == "Sent back: article \"News\" (en)" && mail.TextBody.Contains("\"Draft\"", StringComparison.Ordinal) && !mail.TextBody.Contains("Not yet", StringComparison.Ordinal));
        (await _workflows.NotificationsAsync()).Where(row => row.Kind != NotificationKind.Waiting).ShouldAllBe(row => row.EmailedAt != null);
        (await _workflows.NotificationsAsync()).Where(row => row.Kind == NotificationKind.Waiting).ShouldAllBe(row => row.EmailedAt == null);
    }

    [Theory]
    [InlineData("Hi\r\nBcc: everyone@example.com", "Hi Bcc: everyone@example.com")]
    [InlineData("a\u2028b\u202Ec\u0000d\te", "a b c d e")]
    [InlineData("<b>bold</b>", "<b>bold</b>")]
    [InlineData("  ", "")]
    public void ALabelIsOneLineOfPlainText(string label, string line) => MailText.Line(label).ShouldBe(line);

    [Fact]
    public void ALongLabelIsCutBetweenCharacters() =>
        MailText.Line(string.Concat(Enumerable.Repeat("\U0001F600", 200))).ShouldBe(string.Concat(Enumerable.Repeat("\U0001F600", MailText.MaxLength)) + "...");

    [Fact]
    public async Task ALabelWithALineBreakStaysOneLineOfTheSubject()
    {
        var (author, ann) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        await author.TakeAsync(_workflows, await author.CreateAsync(title: "Hi\r\nBcc: x@example.com\r\n\r\n<script>"), "submit", assignees: ann);
        await _workflows.RunMailAsync();

        var mail = _workflows.Mail.Sent.ShouldHaveSingleItem();
        mail.Subject.ShouldBe("Assigned to you: article \"Hi Bcc: x@example.com <script>\" (en)");
        mail.TextBody.Split('\n')[0].ShouldBe("article \"Hi Bcc: x@example.com <script>\" (en) was assigned to you.");
    }

    // What changed between the move and the run of the job.
    [Theory]
    [InlineData("deactivated")]
    [InlineData("roles")]
    [InlineData("unassigned")]
    [InlineData("edited")]
    [InlineData("trashed")]
    [InlineData("opted out")]
    [InlineData("site off")]
    [InlineData("instance off")]
    public async Task AnEmailThatIsNoLongerDueIsNotSent(string change)
    {
        var (admin, ann) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var id = await admin.CreateAsync();
        await admin.TakeAsync(_workflows, id, "submit", assignees: ann);

        await (change switch
        {
            "deactivated" => _workflows.DeactivateAsync(ann),
            "roles" => _workflows.TakeRolesAsync(ann),
            "unassigned" => admin.AssignAsync(_workflows, id),
            "edited" => admin.EditAsync(id, 1, "Two"),
            "trashed" => admin.Content().DeleteAsync("article", id, Token),
            "opted out" => PreferAsync(ann, false),
            "site off" => _workflows.AsSystemAsync<ISettings<WorkflowsSettings>>(async settings => await settings.SetAsync(new SiteId(DefaultSite.Id), new WorkflowsSettings { Email = false }, Token)),
            _ => _workflows.AsSystemAsync<ISettings<WorkflowsSettings>>(async settings =>
            {
                await settings.SetDefaultAsync(new WorkflowsSettings { Email = false }, Token);
                // A site that says nothing of email does as the default says.
                await settings.SetAsync(new SiteId(DefaultSite.Id), new WorkflowsSettings { Types = new() { ["note"] = "none" } }, Token);
            }),
        });

        (await _workflows.RunMailAsync()).ShouldBe(1);
        _workflows.Mail.Sent.ShouldBeEmpty();
    }

    // The job is tried again after a failure, sends once, and keeps no address.
    [Fact]
    public async Task ASenderThatFailsIsTriedAgainAndNoLogHoldsTheAddress()
    {
        var (author, ann) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        await author.TakeAsync(_workflows, await author.CreateAsync(), "submit", assignees: ann);
        _workflows.Mail.Fails = message => new InvalidOperationException($"550 {message.To} is unknown.");

        await _workflows.RunMailAsync();
        (await _workflows.NotificationsAsync(ann))[0].EmailedAt.ShouldBeNull();
        var job = await JobAsync();
        job.LastError.ShouldNotBeNull();
        job.LastError.ShouldNotContain("@");

        _workflows.Mail.Fails = null;
        _workflows.Host.Time.Advance(TimeSpan.FromHours(1));
        (await _workflows.RunMailAsync()).ShouldBe(1);
        _workflows.Mail.Sent.Count.ShouldBe(1);

        // Another run of the same job, as after a lease that ran out.
        await _workflows.AsSystemAsync<Jobs.IJobScheduler>(async jobs => await jobs.EnqueueAsync<WorkflowMailJob, WorkflowMailPayload>(new WorkflowMailPayload((await _workflows.NotificationsAsync(ann))[0].Id), new Jobs.JobOptions { Queue = WorkflowMailJob.Queue, Site = new SiteId(DefaultSite.Id) }, Token));
        (await _workflows.RunMailAsync()).ShouldBe(1);
        _workflows.Mail.Sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AHostWithoutASenderLosesTheEmailAndKeepsNoFailedJob()
    {
        var (author, ann) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        await author.TakeAsync(_workflows, await author.CreateAsync(), "submit", assignees: ann);
        _workflows.Mail.Fails = _ => new InvalidOperationException("FCMS3008: no email sender is registered.");

        await _workflows.RunMailAsync();

        (await JobAsync()).LastError.ShouldBeNull();
        (await _workflows.NotificationsAsync(ann))[0].EmailedAt.ShouldBeNull();
    }

    [Fact]
    public async Task APreferenceIsOfTheUserWhoSetsIt()
    {
        var (admin, ann, bob) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        (await ann.RunAsync<WorkflowInbox, WorkflowPreferences>(inbox => inbox.PreferencesAsync(Token))).Email.ShouldBe(true);
        await PreferAsync(ann, false);
        await PreferAsync(ann, false);
        await admin.TakeAsync(_workflows, await admin.CreateAsync(), "submit", assignees: [ann, bob]);

        await _workflows.RunMailAsync();

        _workflows.Mail.Sent.ShouldHaveSingleItem().To.ShouldBe(await AddressAsync(bob));
        (await ann.RunAsync<WorkflowInbox, WorkflowPreferences>(inbox => inbox.PreferencesAsync(Token))).Email.ShouldBe(false);
        (await InvalidAsync(() => PreferAsync(ann, null))).ShouldBe("FCMS1830");
        var key = await _workflows.KeyOfAsync(admin);
        (await RefusedAsync(() => PreferAsync(key, true))).ShouldBe("FCMS1833");
    }

    [Fact]
    public async Task AUserWhoTurnedEmailOffStillGetsNoneOnceReactivated()
    {
        var (admin, ann) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        await PreferAsync(ann, false);
        await _workflows.DeactivateAsync(ann);
        await _workflows.PumpAsync();
        await _workflows.ReactivateAsync(ann);

        (await ann.RunAsync<WorkflowInbox, WorkflowPreferences>(inbox => inbox.PreferencesAsync(Token))).Email.ShouldBe(false);
        await admin.TakeAsync(_workflows, await admin.CreateAsync(), "submit", assignees: ann);
        (await _workflows.RunMailAsync()).ShouldBe(1);
        _workflows.Mail.Sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("https://cms.example.com", null, "https://cms.example.com/admin/content/article/")]
    [InlineData("https://cms.example.com/cms", "/cms", "https://cms.example.com/cms/admin/content/article/")]
    [InlineData(null, null, null)]
    public void ALinkIsBuiltFromThePublicOriginAndNeverFromARequest(string? origin, string? pathBase, string? begins)
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationManager { ["FluentCms:PublicOrigin"] = origin, ["FluentCms:ReverseProxy:PathBase"] = pathBase };
        var id = Guid.CreateVersion7();

        new WorkflowLinks(Microsoft.Extensions.Options.Options.Create(new WorkflowsOptions()), configuration).ToEntry("article", id, "fr").ShouldBe(begins is null ? null : $"{begins}{id:D}?locale=fr");
        new WorkflowLinks(Microsoft.Extensions.Options.Options.Create(new WorkflowsOptions { AdminUrl = "https://admin.example.com/" }), configuration).ToEntry("page", id, "").ShouldBe($"https://admin.example.com/content/page/{id:D}");
    }

    private static Task<WorkflowPreferences> PreferAsync(TestActor user, bool? email) =>
        user.RunAsync<WorkflowInbox, WorkflowPreferences>(inbox => inbox.SetPreferencesAsync(new WorkflowPreferences(email), Token));

    private async Task<string> AddressAsync(TestActor user)
    {
        await using var scope = _workflows.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<FluentCMS.Authorization.IUserDirectory>().FindAsync([user.Principal.Id], Token))[0].Email!;
    }

    private async Task<Job> JobAsync()
    {
        await using var scope = _workflows.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().AsNoTracking().SingleAsync(job => job.Type == WorkflowMailJob.Type, Token);
    }
}
