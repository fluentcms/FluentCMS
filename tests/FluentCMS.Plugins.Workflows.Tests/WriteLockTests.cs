using FluentCMS.Authorization;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

// SQLite has one write lock for the whole database, and what only asks whether a user may update an entry does not wait for
// it (#4261). The database is a file, since the shared memory of the other tests lets no reader past a writer.
public sealed class WriteLockTests : IAsyncDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly WorkflowHost _workflows = new(services: services => services.Configure<ContentWriteOptions>(options => options.LockTimeout = TimeSpan.FromSeconds(1)));

    public WriteLockTests() => _workflows.Host.UseSqlite(null);

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task ReadingAWorkflowDoesNotWaitForAWriter()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var updater = await UpdaterAsync();
        var (popular, other) = (await admin.CreateAsync(views: 9), await admin.CreateAsync(views: 1));

        await WhileWritingAsync(admin, popular, async () =>
        {
            (await updater.WorkflowAsync(popular).WaitAsync(Limit, Token)).Transitions.ShouldHaveSingleItem().Name.ShouldBe("submit");
            (await updater.WorkflowAsync(other).WaitAsync(Limit, Token)).Transitions.ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task ListingWhoMayBeAssignedDoesNotWaitForAWriter()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var updater = await UpdaterAsync();
        var (popular, other) = (await admin.CreateAsync(views: 9), await admin.CreateAsync(views: 1));

        await WhileWritingAsync(admin, popular, async () =>
        {
            (await AssignableAsync(popular)).ShouldContain(updater.Principal.Id);
            (await AssignableAsync(other)).ShouldNotContain(updater.Principal.Id);
        });

        async Task<IEnumerable<Guid>> AssignableAsync(Guid id) =>
            (await admin.RunAsync<IWorkflowService, WorkflowAssignable>(workflows => workflows.AssignableAsync("article", id, new WorkflowAssignableQuery(), cancellationToken: Token)).WaitAsync(Limit, Token)).Items.Select(user => user.Id);
    }

    [Fact]
    public async Task FindingTheLocaleOfAnAssignmentsEmailDoesNotWaitForAWriter()
    {
        await _workflows.AddLocaleAsync("fr");
        var admin = await _workflows.UserAsync("Super Admin");
        var writer = await _workflows.UserAsync(("content.page.read", null), ("content.page.update", new PermissionConstraints { Locales = ["fr"] }), ("workflows.editorial.*", null));
        var page = await admin.CreateAsync("page");

        await WhileWritingAsync(admin, page, async () => (await EmailedInAsync(writer, page)).ShouldBe("fr"));
    }

    // A grant with a condition, which only the entry itself answers.
    private Task<TestActor> UpdaterAsync() =>
        _workflows.UserAsync(("content.article.read", null), ("content.article.update", new PermissionConstraints { RowRule = WorkflowHost.PopularRule }), ("workflows.editorial.*", null));

    // Ends with a write that is refused, so the lock was held all along.
    private async Task WhileWritingAsync(TestActor admin, Guid id, Func<Task> work)
    {
        var spare = await admin.CreateAsync();
        await using var scope = _workflows.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        await using (await context.Database.BeginTransactionAsync(Token))
        {
            await context.Documents.Where(document => document.DocumentId == id)
                .ExecuteUpdateAsync(set => set.SetProperty(document => document.DraftVersion, document => document.DraftVersion), Token);

            await work();

            await Should.ThrowAsync<EntryBusyException>(() => admin.EditAsync(spare, 1, "Changed").WaitAsync(Limit, Token));
        }
    }

    // What the email of an assignment asks before it is claimed, which is a write of its own.
    private async Task<string?> EmailedInAsync(TestActor user, Guid page)
    {
        string? locale = null;
        await _workflows.AsSystemAsync<IServiceProvider>(async services =>
        {
            var person = (await services.GetRequiredService<IUserDirectory>().FindAsync([user.Principal.Id], Token)).ShouldHaveSingleItem();
            var site = new SiteId(DefaultSite.Id);
            var draft = await services.GetRequiredService<WorkflowReader>().AsUserAsync(person, new WorkflowSubject("page", page, "", site), site, update: true, Token).WaitAsync(Limit, Token);
            locale = draft?.Locale;
        });
        return locale;
    }
}
