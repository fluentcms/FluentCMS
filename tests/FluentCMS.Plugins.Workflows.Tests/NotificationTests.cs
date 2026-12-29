using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Sites;
using FluentCMS.Jobs;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

public sealed class NotificationTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new();

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task AReviewTellsItsPeopleAndNobodyOfWhatTheyDidThemselves()
    {
        var (author, ann, bob) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync(title: "News");

        await author.TakeAsync(_workflows, id, "submit", assignees: [ann, bob]);
        (await KindsAsync()).ShouldBe([(ann, NotificationKind.Assigned), (bob, NotificationKind.Assigned)], ignoreOrder: true);

        await ann.TakeAsync(_workflows, id, "reject", comment: "No.");
        (await KindsAsync(author)).ShouldBe([(author, NotificationKind.Rejected)]);
        (await KindsAsync(bob))[^1].ShouldBe((bob, NotificationKind.Moved));
        (await KindsAsync(ann)).Count.ShouldBe(1);

        var item = (await author.InboxAsync()).Items.ShouldHaveSingleItem();
        (item.Kind, item.EntryId, item.Label, item.Transition, item.From, item.To, item.Actor!.Id, item.ReadAt).ShouldBe((NotificationKind.Rejected, id, "News", "reject", "review", "draft", ann.Principal.Id, null));

        async Task<List<(TestActor, NotificationKind)>> KindsAsync(TestActor? of = null) =>
            [.. (await _workflows.NotificationsAsync(of)).Select(row => (((TestActor[])[author, ann, bob]).Single(user => user.Principal.Id == row.UserId), row.Kind))];
    }

    [Fact]
    public async Task WithoutAnAssigneeThoseWhoMayTakeItAreToldAndNotByEmail()
    {
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var other = await _workflows.UserAsync("Author");
        await _workflows.UserAsync(("workflows.editorial.approve", null));
        var id = await author.CreateAsync();

        await author.TakeAsync(_workflows, id, "submit");

        var row = (await _workflows.NotificationsAsync()).ShouldHaveSingleItem();
        (row.UserId, row.Kind, row.SiteId, row.Type, row.Locale).ShouldBe((editor.Principal.Id, NotificationKind.Waiting, DefaultSite.Id, "article", "en"));
        (await _workflows.RunMailAsync()).ShouldBe(0);
        (await other.InboxAsync()).Items.ShouldBeEmpty();
        // The submitter hears of the approval, and nobody waits for it to be published.
        await editor.TakeAsync(_workflows, id, "approve");
        (await _workflows.NotificationsAsync(author)).ShouldHaveSingleItem().Kind.ShouldBe(NotificationKind.Moved);
    }

    // An unread notice of another stage does not say that the entry waits where it is now.
    [Fact]
    public async Task AReviewerIsToldAgainOnceTheEntryWaitsAtAnotherStage()
    {
        var (author, editor, other) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");
        (await editor.InboxAsync()).Items.ShouldHaveSingleItem().To.ShouldBe("review");
        await MarkAsync(editor, new WorkflowReadRequest(null, All: true));

        await other.TakeAsync(_workflows, id, "reject", comment: "No.");
        await author.TakeAsync(_workflows, id, "submit");

        (await editor.InboxAsync()).Items.Where(item => item.ReadAt is null && item.Kind == NotificationKind.Waiting && item.To == "review").ShouldHaveSingleItem();
    }

    // The newest one the user has not read says where the entry waits, whatever an older one says.
    [Fact]
    public async Task AReviewerWhoReadNothingIsToldThatTheEntryWaitsAtItsStageOnceMore()
    {
        var (author, editor, other) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");
        await other.TakeAsync(_workflows, id, "reject", comment: "No.");
        await author.TakeAsync(_workflows, id, "submit");

        (await editor.InboxAsync()).Items.Select(item => (item.Kind, item.To)).ShouldBe([(NotificationKind.Waiting, "review"), (NotificationKind.Waiting, "draft"), (NotificationKind.Waiting, "review")]);
    }

    // The move it tells of has the name the stage had then.
    [Fact]
    public async Task AReviewerIsNotToldAgainOfAStageThatWasRenamedSince()
    {
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var id = await author.CreateAsync();
        await author.TakeAsync(_workflows, id, "submit");
        await _workflows.RenameStoredStageAsync(id, "in-review");
        await _workflows.ReadAsync(database => database.Set<WorkflowMove>().Where(move => move.DocumentId == id).ExecuteUpdateAsync(move => move.SetProperty(row => row.ToStage, "in-review"), Token));
        await author.EditAsync(id, 1, "Two");
        await _workflows.PumpAsync();

        await author.TakeAsync(_workflows, id, "submit");

        (await _workflows.NotificationsAsync(editor)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AtMostFiftyAreToldThatAnEntryWaits()
    {
        var author = await _workflows.UserAsync("Author");
        for (var at = 0; at < 53; at++)
        {
            await _workflows.UserAsync("Editor");
        }

        await author.TakeAsync(_workflows, await author.CreateAsync(), "submit");

        (await _workflows.NotificationsAsync()).Count.ShouldBe(50);
    }

    // A key counts as the person that made it, both as the one who acts and as the one who submitted.
    [Fact]
    public async Task AKeyIsThePersonThatMadeIt()
    {
        var (admin, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var key = await _workflows.KeyOfAsync(admin);
        var id = await key.CreateAsync();

        await key.TakeAsync(_workflows, id, "submit", assignees: [admin, editor]);
        (await _workflows.NotificationsAsync(admin)).ShouldBeEmpty();
        await editor.TakeAsync(_workflows, id, "reject", comment: "No.");

        (await _workflows.NotificationsAsync(admin)).ShouldHaveSingleItem().Kind.ShouldBe(NotificationKind.Rejected);
        (await _workflows.NotificationsAsync(key)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEntryTheUserMayNoLongerReadIsNotNamed()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var popular = await _workflows.UserAsync(("content.article.read", new PermissionConstraints { RowRule = WorkflowHost.PopularRule }), ("workflows.editorial.approve", null));
        var (one, two) = (await admin.CreateAsync(views: 9), await admin.CreateAsync(views: 9));
        await admin.TakeAsync(_workflows, one, "submit", assignees: popular);
        await admin.TakeAsync(_workflows, two, "submit", assignees: popular);
        (await popular.InboxAsync()).Items.Select(item => item.EntryId).ShouldBe([two, one]);

        await admin.Content().PatchAsync("article", two, new ContentDocument { ["views"] = 1 }, 1, Token);

        (await popular.InboxAsync()).Items.ShouldHaveSingleItem().EntryId.ShouldBe(one);
        await _workflows.TakeRolesAsync(popular);
        (await popular.InboxAsync()).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task AUserSeesAndMarksOnlyTheirOwn()
    {
        var (author, ann, bob) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Editor"));
        for (var at = 0; at < 5; at++)
        {
            await author.TakeAsync(_workflows, await author.CreateAsync(), "submit", assignees: [ann, bob]);
        }

        List<Guid> mine = [];
        for (string? cursor = null; ;)
        {
            var page = await ann.InboxAsync(2, cursor);
            mine.AddRange(page.Items.Select(item => item.Id));
            if ((cursor = page.NextCursor) is null)
            {
                break;
            }
        }

        mine.ShouldBe([.. (await _workflows.NotificationsAsync(ann)).Select(row => row.Id).Reverse()]);
        await MarkAsync(bob, new([mine[0], mine[1]]));
        (await _workflows.NotificationsAsync()).ShouldAllBe(row => row.ReadAt == null);
        await MarkAsync(ann, new([mine[0], (await _workflows.NotificationsAsync(bob))[0].Id]));
        (await _workflows.NotificationsAsync()).Count(row => row.ReadAt is not null).ShouldBe(1);
        (await ann.InboxAsync()).Items[0].ReadAt.ShouldNotBeNull();
        await MarkAsync(ann, new(null, All: true));
        (await _workflows.NotificationsAsync(ann)).ShouldAllBe(row => row.ReadAt != null);
        (await _workflows.NotificationsAsync(bob)).ShouldAllBe(row => row.ReadAt == null);
        (await InvalidAsync(() => MarkAsync(ann, new(null)))).ShouldBe("FCMS1830");
        (await InvalidAsync(() => MarkAsync(ann, new([mine[0]], All: true)))).ShouldBe("FCMS1830");
        (await RefusedAsync(async () => await (await _workflows.KeyOfAsync(await _workflows.UserAsync("Super Admin"))).InboxAsync())).ShouldBe("FCMS1833");
    }

    [Fact]
    public async Task TheyAreOfTheirSiteAndThoseOfAGlobalEntryOfEverySite()
    {
        var (admin, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var site = await _workflows.SiteAsync();
        var (here, there, term) = (await admin.CreateAsync(), await admin.In(site).CreateAsync(), await admin.CreateAsync("term"));
        await admin.TakeAsync(_workflows, here, "submit");
        await admin.In(site).TakeAsync(_workflows, there, "submit");
        await admin.TakeAsync(_workflows, term, "submit", type: "term");

        (await editor.InboxAsync()).Items.Select(item => item.EntryId).ShouldBe([term, here]);
        (await editor.In(site).InboxAsync()).Items.Select(item => item.EntryId).ShouldBe([term, there]);

        await admin.Content().DeleteAsync("term", term, Token);
        await admin.Content().PurgeAsync("term", term, Token);
        await _workflows.PumpAsync();
        (await _workflows.NotificationsAsync()).Select(row => row.DocumentId).ShouldBe([here, there]);
    }

    [Fact]
    public async Task TheRetentionRemovesTheOldOnesAndRunsDaily()
    {
        var (author, editor) = (await _workflows.UserAsync("Author"), await _workflows.UserAsync("Editor"));
        var (old, late) = (await author.CreateAsync(), await author.CreateAsync());
        await author.TakeAsync(_workflows, old, "submit");
        _workflows.Host.Time.Advance(TimeSpan.FromDays(89));
        await author.TakeAsync(_workflows, late, "submit");
        await RunAsync();
        (await _workflows.NotificationsAsync(editor)).Count.ShouldBe(2);

        _workflows.Host.Time.Advance(TimeSpan.FromDays(2));
        await RunAsync();

        (await _workflows.NotificationsAsync(editor)).ShouldHaveSingleItem().DocumentId.ShouldBe(late);

        async Task RunAsync()
        {
            await using var scope = _workflows.Services.CreateAsyncScope();
            var job = ActivatorUtilities.CreateInstance<WorkflowRetentionJob>(scope.ServiceProvider);
            await job.ExecuteAsync(new WorkflowRetentionPayload(), new JobContext(Guid.CreateVersion7(), WorkflowRetentionJob.Type, "default", 1, 5, new OperationContext(Principal.System, Origin.Job, new SiteId(DefaultSite.Id), "en", null, "test", DateTimeOffset.UtcNow), Token));
        }
    }

    private static Task<bool> MarkAsync(TestActor user, WorkflowReadRequest request) => user.RunAsync<WorkflowInbox, bool>(async inbox =>
    {
        await inbox.MarkReadAsync(request, Token);
        return true;
    });
}
