using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Providers;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

// An entry of a type that is not localized is read and moved in whichever locale a request names, so a user whose grants are
// limited to one that is not the default of the site reaches it there. What names people and entries follows that.
public sealed class LocaleReachTests : IAsyncDisposable
{
    private static readonly PermissionConstraints French = new() { Locales = ["fr"] };

    private readonly WatchedDirectory _directory = new();
    private readonly WorkflowHost _workflows;

    public LocaleReachTests() => _workflows = new WorkflowHost(services: services =>
    {
        _directory.Register(services);
        services.Configure<WorkflowsOptions>(options => options.AdminUrl = "https://admin.example.com");
    });

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task AReviewerOfAnotherLocaleHasTheEntryInTheQueueAndIsAssignedAndTold()
    {
        await _workflows.AddLocaleAsync("fr");
        var admin = await _workflows.UserAsync("Super Admin");
        var french = await _workflows.UserAsync(("content.page.read", French), ("workflows.editorial.approve", null));
        var (free, mine) = (await admin.CreateAsync("page", "Free"), await admin.CreateAsync("page", "Mine"));
        await admin.TakeAsync(_workflows, free, "submit", type: "page");
        await admin.TakeAsync(_workflows, mine, "submit", type: "page", assignees: french);

        await Should.ThrowAsync<ValidationException>(() => french.WorkflowAsync(mine, "page"));
        (await french.WorkflowAsync(mine, "page", "fr")).Assignees.ShouldHaveSingleItem().Id.ShouldBe(french.Principal.Id);
        (await admin.WorkflowAsync(mine, "page")).Assignees.ShouldHaveSingleItem().Id.ShouldBe(french.Principal.Id);
        (await french.QueueAsync()).Items.Select(item => (item.EntryId, item.Locale, item.Label)).ShouldBe([(free, "", "Free"), (mine, "", "Mine")]);
        (await french.QueuedAsync(new() { Assignee = "me" })).ShouldBe([mine]);
        (await french.InboxAsync()).Items.Select(item => (item.EntryId, item.Kind)).ShouldBe([(mine, NotificationKind.Assigned), (free, NotificationKind.Waiting)]);
        // Each names the locale to open the entry with.
        (await french.QueueAsync()).Items.Select(item => item.ReadLocale).ShouldBe(["fr", "fr"]);
        (await french.InboxAsync()).Items.Select(item => (item.Locale, item.ReadLocale)).ShouldBe([("", "fr"), ("", "fr")]);
        (await admin.QueueAsync()).Items.ShouldAllBe(item => item.ReadLocale == "en");
        await _workflows.RunMailAsync();
        var mail = _workflows.Mail.Sent.ShouldHaveSingleItem();
        mail.Subject.ShouldBe("Assigned to you: page \"Mine\"");
        mail.TextBody.ShouldContain($"https://admin.example.com/content/page/{mine:D}?locale=fr");
        (await french.TakeAsync(_workflows, mine, "approve", type: "page", locale: "fr")).Stage.Name.ShouldBe("approved");
    }

    // The queue of a locale holds what a read and a transition in that locale reach.
    [Fact]
    public async Task TheQueueOfALocaleHoldsTheEntriesOfTypesWithoutOneThatAreReadInIt()
    {
        await _workflows.AddLocaleAsync("fr");
        var admin = await _workflows.UserAsync("Super Admin");
        var (editor, french) = (await _workflows.UserAsync("Editor"), await _workflows.UserAsync(("content.*.read", French), ("workflows.editorial.approve", null)));
        var (article, page, term) = (await admin.CreateAsync(), await admin.CreateAsync("page"), await admin.CreateAsync("term"));
        await admin.TakeAsync(_workflows, article, "submit");
        await admin.TakeAsync(_workflows, page, "submit", type: "page");
        await admin.TakeAsync(_workflows, term, "submit", type: "term");

        (await editor.QueuedAsync(new() { Locale = "en" })).ShouldBe([article, page, term]);
        (await editor.QueuedAsync(new() { Locale = "fr" })).ShouldBe([page, term]);
        (await french.QueuedAsync(new() { Locale = "fr" })).ShouldBe([page, term]);
        (await french.QueuedAsync(new() { Locale = "en" })).ShouldBeEmpty();
        (await french.QueuedAsync(new() { Locale = "all" })).ShouldBe([page, term]);
    }

    // A transition is one request in one locale, so what two grants give in two of them does not add up.
    [Fact]
    public async Task TheReadAndTheUpdateAreOfOneLocale()
    {
        await _workflows.AddLocaleAsync("fr");
        var admin = await _workflows.UserAsync("Super Admin");
        var english = new PermissionConstraints { Locales = ["en"] };
        var split = await _workflows.UserAsync(("content.page.read", english), ("content.page.update", French), ("workflows.editorial.submit", null));
        var whole = await _workflows.UserAsync(("content.page.read", null), ("content.page.update", French), ("workflows.editorial.submit", null));
        var (id, other) = (await admin.CreateAsync("page"), await admin.CreateAsync("page"));

        (await InvalidAsync(() => admin.AssignAsync(_workflows, id, "page", split))).ShouldBe("FCMS1832");
        await admin.AssignAsync(_workflows, id, "page", whole);
        await admin.AssignAsync(_workflows, other, "page", admin);

        (await split.QueuedAsync()).ShouldBeEmpty();
        (await whole.QueuedAsync()).ShouldBe([id, other]);
        (await whole.QueuedAsync(new() { Locale = "en" })).ShouldBeEmpty();
        // It may be read in the first locale too, and submitted in the other alone.
        (await whole.QueueAsync()).Items.ShouldAllBe(item => item.ReadLocale == "fr");
        (await whole.TakeAsync(_workflows, id, "submit", type: "page", locale: "fr")).Stage.Name.ShouldBe("review");
    }

    // The first locale of the site is one that both may read.
    [Fact]
    public async Task TheEmailOfAnAssignmentLinksToALocaleTheUserMayUpdateWhenThereIsOne()
    {
        await _workflows.AddLocaleAsync("fr");
        var admin = await _workflows.UserAsync("Super Admin");
        var writer = await _workflows.UserAsync(("content.page.read", null), ("content.page.update", French), ("workflows.editorial.submit", null));
        var reviewer = await _workflows.UserAsync(("content.page.read", null), ("workflows.editorial.approve", null));
        var (written, reviewed) = (await admin.CreateAsync("page", "Written"), await admin.CreateAsync("page", "Reviewed"));

        await admin.AssignAsync(_workflows, written, "page", writer);
        await admin.TakeAsync(_workflows, reviewed, "submit", type: "page", assignees: reviewer);
        await _workflows.RunMailAsync();

        _workflows.Mail.Sent.Count.ShouldBe(2);
        MailOf("Written").TextBody.ShouldContain($"https://admin.example.com/content/page/{written:D}?locale=fr");
        MailOf("Reviewed").TextBody.ShouldContain($"https://admin.example.com/content/page/{reviewed:D}?locale=en");

        // The mails are jobs of their own, and those due at the same time run in the order of their ids, which is not fixed.
        EmailMessage MailOf(string title) => _workflows.Mail.Sent.Single(mail => mail.Subject.Contains($"\"{title}\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AGrantInALocaleTheSiteDoesNotHaveReachesNothing()
    {
        await _workflows.AddLocaleAsync("fr");
        var admin = await _workflows.UserAsync("Super Admin");
        var german = await _workflows.UserAsync(("content.page.read", new PermissionConstraints { Locales = ["de"] }), ("workflows.editorial.approve", null));
        var id = await admin.CreateAsync("page");
        await admin.TakeAsync(_workflows, id, "submit", type: "page");

        (await german.QueuedAsync()).ShouldBeEmpty();
        (await german.InboxAsync()).Items.ShouldBeEmpty();
        (await _workflows.NotificationsAsync(german)).ShouldBeEmpty();
        (await InvalidAsync(() => admin.AssignAsync(_workflows, id, "page", german))).ShouldBe("FCMS1832");
    }

    // The draft of the page was read already, and the versions that four eyes compares are gone.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEntryTrashedOrPurgedWhileThePageIsReadIsLeftOut(bool purge)
    {
        var (admin, editor) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"));
        var reviewer = await _workflows.UserAsync(("content.article.read", null), ("workflows.editorial.approve", null));
        var (gone, there) = (await admin.CreateAsync(), await admin.CreateAsync());
        await admin.TakeAsync(_workflows, gone, "submit", assignees: editor);
        await admin.TakeAsync(_workflows, there, "submit", assignees: editor);
        _directory.Before = async () =>
        {
            _directory.Before = null;
            await admin.Content().DeleteAsync("article", gone, Token);
            if (purge)
            {
                await admin.Content().PurgeAsync("article", gone, Token);
            }
        };

        var page = await reviewer.QueueAsync();

        _directory.Before.ShouldBeNull();
        page.Items.ShouldHaveSingleItem().EntryId.ShouldBe(there);
    }
}
