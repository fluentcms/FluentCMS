using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Events;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Data.Tests.Events;
using FluentCMS.Data.Tests.Identity;
using FluentCMS.Data.Tests.Jobs;
using FluentCMS.Data.Tests.Migrations;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Plugins;
using FluentCMS.Plugins.Webhooks;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Providers;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Workflows;

// ADR 0018: what follows from a move or an assignment is staged in its transaction, so a host that stops right after the
// commit still does it once it runs again.
public sealed class WorkflowEventTests : IAsyncLifetime
{
    private static readonly string[] Names = ["content.stage_changed", "content.assigned"];

    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly RecordingEmailSender _email = new();
    private readonly JobFaults _faults = new();
    private readonly StopAtCommit _stop;
    private readonly IHost _host;

    public WorkflowEventTests()
    {
        _stop = new StopAtCommit(_faults);
        _host = NewHost();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);

    public ValueTask DisposeAsync()
    {
        _host.Dispose();
        _database.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStopRightAfterTheCommitLosesNoActivityNoWebhookAndNoEmail(bool assign)
    {
        var (ann, id) = (await UserAsync("ann"), Guid.Empty);
        await AddWebhookAsync();
        await RunAsync<IContentService>(async content => id = (Guid)(await content.CreateAsync("article", new ContentDocument { ["title"] = "One" }, Token))["id"]!);
        await DrainAsync(_host);

        // Nobody hears how the request ends, since its process is gone with what it has not committed.
        _stop.Armed = true;
        _ = await Record.ExceptionAsync(() => RunAsync<IWorkflowService>(workflows => assign
            ? workflows.AssignAsync("article", id, new WorkflowAssignRequest([ann]), cancellationToken: Token)
            : workflows.TransitionAsync("article", id, "submit", new WorkflowTransitionRequest(1, Assignees: [ann]), cancellationToken: Token)));
        _stop.Armed = false;
        _faults.Recover();
        (await ActionsAsync()).ShouldBeEmpty();
        (await WebhooksAsync()).ShouldBeEmpty();

        using var restarted = NewHost();
        (await restarted.Services.GetRequiredService<OutboxDrainer>().SweepAsync(Token)).ShouldBeTrue();
        await DrainAsync(restarted);

        (await ActionsAsync()).ShouldBe(assign ? ["workflows.assigned"] : ["workflows.stage_changed", "workflows.assigned"], ignoreOrder: true);
        (await WebhooksAsync()).ShouldBe(assign ? ["content.assigned"] : ["content.stage_changed", "content.assigned"], ignoreOrder: true);
        await RunMailAsync(restarted);
        _email.Sent.ShouldHaveSingleItem().To.ShouldBe("ann@example.com");

        // A repeat of the delivery queues the job again, which finds the email sent.
        await using (var scope = restarted.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<OutboxMessage>().Where(row => row.Handler == "workflows.mail")
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, OutboxStatus.Pending), Token)).ShouldBe(1);
        }

        (await DrainAsync(restarted)).ShouldBe(1);
        (await RunMailAsync(restarted)).ShouldBe(1);
        _email.Sent.Count.ShouldBe(1);
    }

    private static async Task<int> DrainAsync(IHost host)
    {
        var delivered = 0;
        while (await host.Services.GetRequiredService<OutboxDrainer>().DrainAsync(Token) is > 0 and var count)
        {
            delivered += count;
        }

        return delivered;
    }

    private static async Task<int> RunMailAsync(IHost host)
    {
        for (var ran = 0; ; ran++)
        {
            await using var scope = host.Services.CreateAsyncScope();
            if (!await scope.ServiceProvider.GetRequiredService<JobExecutor>().RunNextAsync(WorkflowMailJob.Queue, "test", Token))
            {
                return ran;
            }
        }
    }

    private IHost NewHost() => _database.CreateHost(
        ArticleSchemas.Titled,
        "Production",
        GeneratedMigrations.CompileFirst(ArticleSchemas.Titled),
        configure: cms =>
        {
            cms.Activity.Enabled = true;
            cms.AddPlugin<WebhooksPlugin>();
            cms.AddPlugin<WorkflowsPlugin>(workflows => workflows.Add("editorial", "Editorial review", workflow => workflow
                .Stage("draft", "Draft")
                .Stage("review", "In review")
                .Stage("approved", "Approved", stage => stage.RequiredForPublish())
                .Transition("submit", "draft", "review")
                .Transition("approve", "review", "approved")
                .ForTypes("article")));
            cms.Services.AddSingleton<IEmailSender>(_email);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(_faults));
            cms.Services.ConfigureDbContext<PluginDbContext<WorkflowsPlugin>>(options => options.AddInterceptors(_stop));
        });

    private Task AddWebhookAsync() => RunAsync<PluginDbContext<WebhooksPlugin>>(async webhooks =>
    {
        var now = DateTimeOffset.UtcNow;
        webhooks.Add(new Webhook
        {
            Id = Guid.CreateVersion7(),
            SiteId = DefaultSite.Id,
            Name = "moves",
            Url = "https://example.com/hook",
            Secret = "protected",
            Events = """["content.stage_changed","content.assigned"]""",
            Enabled = true,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await webhooks.SaveChangesAsync(Token);
    });

    private async Task<Guid> UserAsync(string name)
    {
        var user = new CmsUser { UserName = name, Email = $"{name}@example.com" };
        await RunAsync<CmsUserManager>(async users =>
        {
            (await users.CreateAsync(user)).Succeeded.ShouldBeTrue();
            (await users.AddToRolesAsync(user, [BuiltInRoles.SuperAdmin])).Succeeded.ShouldBeTrue();
        });
        return user.Id;
    }

    private async Task<List<string>> ActionsAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<ActivityRow>().Where(row => row.Action.StartsWith("workflows.")).Select(row => row.Action).ToListAsync(Token);
    }

    // The deliveries that are queued, each a job of its own that outlives the process.
    private async Task<List<string>> WebhooksAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var payloads = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().Where(job => job.Queue == WebhookDeliveryJob.Queue).Select(job => job.Payload).ToListAsync(Token);
        return payloads.ConvertAll(payload => Names.Single(name => payload.Contains(name, StringComparison.Ordinal)));
    }

    private async Task RunAsync<TService>(Func<TService, Task> work)
        where TService : notnull
    {
        await using var scope = _host.Services.CreateAsyncScope();
        using var system = SystemOperation.Begin(scope.ServiceProvider.GetRequiredService<IOperationContextAccessor>(), scope.ServiceProvider.GetRequiredService<TimeProvider>(), Origin.Job, new SiteId(DefaultSite.Id));
        await work(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
