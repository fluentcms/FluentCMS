using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Events;
using FluentCMS.Publishing;
using FluentCMS.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Webhooks.Tests.WebhookTesting;

namespace FluentCMS.Plugins.Webhooks.Tests;

public sealed class WebhookQueueTests(WebhookFixture hosts) : IClassFixture<WebhookFixture>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task TheWebhooksQueueTakesItsWorkersFromTheOptionsUnlessTheHostSetsThem()
    {
        await using (var defaults = new FluentCmsTestHost())
        {
            defaults.Services.GetRequiredService<JobRunnerOptions>().Queues[WebhookDeliveryJob.Queue].ShouldBe(2);
        }

        await using (var configured = new FluentCmsTestHost().WithServices(services => services.PostConfigure<WebhooksOptions>(options => options.Workers = 5)))
        {
            configured.Services.GetRequiredService<JobRunnerOptions>().Queues[WebhookDeliveryJob.Queue].ShouldBe(5);
        }

        await using var host = new FluentCmsTestHost()
            .WithServices(services => services.PostConfigure<WebhooksOptions>(options => options.Workers = 5))
            .Configure(cms => cms.Jobs.Options.Queues[WebhookDeliveryJob.Queue] = 1);
        host.Services.GetRequiredService<JobRunnerOptions>().Queues[WebhookDeliveryJob.Queue].ShouldBe(1);
    }

    [Fact]
    public async Task EveryDeliveryRetryRedeliveryAndPingRunsOnTheWebhooksQueue()
    {
        await using var receiver = await TestReceiver.StartAsync();
        receiver.Status = 500;
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        var webhook = await CreateAsync(client, new { name = "builds", url = receiver.Url().ToString(), events = new List<string> { "content.published" } });
        var articles = host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).Content<Article>();
        await articles.PublishAsync((await articles.CreateAsync(new Article { Title = "Queued" }, Token)).Id, cancellationToken: Token);
        await DrainOutboxAsync(host);

        (await DeliveriesOnTheDefaultQueueAsync(host)).ShouldBe(0, "a delivery is not on the default queue");
        (await RunNextAsync(host, WebhookDeliveryJob.Queue)).ShouldBeTrue();
        host.Time.Advance(TimeSpan.FromMinutes(1));
        (await DeliveriesOnTheDefaultQueueAsync(host)).ShouldBe(0, "nor is its retry");
        (await RunNextAsync(host, WebhookDeliveryJob.Queue)).ShouldBeTrue();

        var root = $"/api/management/v1/webhooks/{Id(webhook):D}";
        var first = (await DeliveriesAsync(host, Id(webhook)))[0];
        using (await client.PostAsync(new Uri($"{root}/deliveries/{first.DeliveryId:D}/redeliver", UriKind.Relative), null, Token))
        using (await client.PostAsync(new Uri($"{root}/ping", UriKind.Relative), null, Token))
        {
        }

        (await DeliveriesOnTheDefaultQueueAsync(host)).ShouldBe(0, "nor a redelivery or a ping");
        (await RunNextAsync(host, WebhookDeliveryJob.Queue)).ShouldBeTrue();
        (await RunNextAsync(host, WebhookDeliveryJob.Queue)).ShouldBeTrue();
        receiver.Requests.Count.ShouldBe(4);
    }

    // Deliveries used to share the default queue, whose two workers a receiver that hangs held for the whole timeout. Three
    // webhooks hold every worker of their queue, which one webhook would not, since it has one attempt in flight at a time.
    [Fact]
    public async Task AHangingReceiverDoesNotDelayAScheduledPublishOnTheSameNode()
    {
        await using var receiver = await TestReceiver.StartAsync();
        receiver.Hold();
        var published = new Published();
        var logs = new LogCapture();
        using var trace = new DatabaseTrace();
        await using var host = new FluentCmsTestHost()
            .WithContentTypes<Article, Page>()
            .WithServices(services =>
            {
                trace.AddTo(services);
                services.PostConfigure<WebhooksOptions>(options =>
                {
                    options.AllowPrivateNetworks = true;
                    options.Timeout = TimeSpan.FromMinutes(5);
                    options.Workers = 2;
                });
                services.AddSingleton(published);
                services.AddSingleton<ILoggerProvider>(logs);
            })
            .Configure(cms =>
            {
                cms.Jobs.Options.PollInterval = TimeSpan.FromMilliseconds(50);
                cms.Events.AddHandler<EntryPublishedEvent, Published.Handler>();
            });
        using var client = await AdminAsync(host);
        for (var index = 0; index < 3; index++)
        {
            await CreateAsync(client, new { name = $"dark {index}", url = receiver.Url($"/hook/{index}").ToString(), events = new List<string> { "content.published" } });
        }

        var articles = host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).Content<Article>();
        await articles.PublishAsync((await articles.CreateAsync(new Article { Title = "Burst" }, Token)).Id, cancellationToken: Token);
        await receiver.ArrivedAsync(2).WaitAsync(Patience, Token);

        var scheduled = await articles.CreateAsync(new Article { Title = "Scheduled" }, Token);
        await articles.ScheduleAsync(scheduled.Id, ScheduleRequest.At(ScheduleAction.Publish, host.Time.GetUtcNow().AddSeconds(30)), cancellationToken: Token);
        host.Time.Advance(TimeSpan.FromSeconds(30));

        await PublishedAsync(host, published.Of(scheduled.Id), logs, trace);
        receiver.Requests.Count.ShouldBe(2, "the receiver holds both workers of the webhooks queue, and the third delivery waits for one");
        receiver.Release();
    }

    // With an hour between polls, only the wakes of the outbox kick and of the delivery's enqueue can send it in time.
    [Fact]
    public async Task AnIdleInstanceSendsADeliveryAtOnceRatherThanAtItsNextPoll()
    {
        await using var receiver = await TestReceiver.StartAsync();
        await using var host = new FluentCmsTestHost()
            .WithContentTypes<Article, Page>()
            .WithServices(services => services.PostConfigure<WebhooksOptions>(options => options.AllowPrivateNetworks = true))
            .Configure(cms => cms.Jobs.Options.PollInterval = TimeSpan.FromHours(1));
        using var client = await AdminAsync(host);
        await CreateAsync(client, new { name = "builds", url = receiver.Url().ToString(), events = new List<string> { "content.published" } });
        var articles = host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).Content<Article>();

        await articles.PublishAsync((await articles.CreateAsync(new Article { Title = "Now" }, Token)).Id, cancellationToken: Token);

        await receiver.ArrivedAsync(1).WaitAsync(Patience, Token);
    }

    [Fact]
    public async Task TwoDeliveriesToOneWebhookNeverRunAtOnce()
    {
        await using var receiver = await TestReceiver.StartAsync();
        receiver.Hold();
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        var webhook = Id(await CreateAsync(client, new { name = "slow", url = receiver.Url().ToString(), events = new List<string> { "content.published" } }));
        var articles = host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).Content<Article>();
        await articles.PublishAsync((await articles.CreateAsync(new Article { Title = "One" }, Token)).Id, cancellationToken: Token);
        await articles.PublishAsync((await articles.CreateAsync(new Article { Title = "Two" }, Token)).Id, cancellationToken: Token);
        await DrainOutboxAsync(host);

        Task<bool>[] workers = [RunNextAsync(host, WebhookDeliveryJob.Queue), RunNextAsync(host, WebhookDeliveryJob.Queue)];
        var waited = await (await Task.WhenAny(workers)).WaitAsync(Patience, Token);
        waited.ShouldBeTrue();
        await receiver.Entered.WaitAsync(Patience, Token);
        receiver.Requests.Count.ShouldBe(1);
        (await DeliveriesAsync(host, webhook)).Count(delivery => delivery.State == DeliveryStates.Pending).ShouldBe(1);

        receiver.Release();
        (await Task.WhenAll(workers).WaitAsync(Patience, Token)).ShouldAllBe(ran => ran);

        // The second delivery waited in the webhook's queue, and the first one's job woke it as it finished.
        (await RunDueJobsAsync(host)).ShouldBe(1);
        receiver.Requests.Count.ShouldBe(2);
        receiver.MostOpen.ShouldBe(1);
        var deliveries = await DeliveriesAsync(host, webhook);
        deliveries.Count.ShouldBe(2);
        deliveries.ShouldAllBe(delivery => delivery.State == DeliveryStates.Succeeded);
        deliveries.Select(delivery => delivery.DeliveryId).Distinct().Count().ShouldBe(2);
    }

    // A burst used to wait for the worst-case end of each send, its claim plus the timeout, and every waiting job ran again
    // each round. Now the attempts wait in the webhook's queue without running and go in order, each as the one before ends.
    [Fact]
    public async Task ABurstToOneWebhookGoesInOrderAsEachAttemptEndsWithoutRunningTheWaitingJobs()
    {
        const int Burst = 8;
        await using var receiver = await TestReceiver.StartAsync();
        receiver.Hold();
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        var webhook = Id(await CreateAsync(client, new { name = "burst", url = receiver.Url().ToString(), events = new List<string> { "content.published" } }));
        var articles = host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).Content<Article>();
        List<Guid> published = [];
        for (var index = 0; index < Burst; index++)
        {
            var entry = (await articles.CreateAsync(new Article { Title = $"Burst {index}" }, Token)).Id;
            await articles.PublishAsync(entry, cancellationToken: Token);
            published.Add(entry);
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
        }

        await DrainOutboxAsync(host);
        var first = RunNextAsync(host, WebhookDeliveryJob.Queue);
        await receiver.Entered.WaitAsync(Patience, Token);
        for (var index = 1; index < Burst; index++)
        {
            (await RunNextAsync(host, WebhookDeliveryJob.Queue)).ShouldBeTrue();
        }

        (await DeliveriesAsync(host, webhook)).Count(delivery => delivery.State == DeliveryStates.Queued).ShouldBe(Burst - 1);
        (await RunDueJobsAsync(host)).ShouldBe(0, "a waiting attempt does not run while another is in flight");

        receiver.Release();
        (await first.WaitAsync(Patience, Token)).ShouldBeTrue();
        (await RunDueJobsAsync(host)).ShouldBe(Burst - 1, "each attempt's job wakes the next once");
        receiver.Requests.Select(request => Guid.Parse(JsonNode.Parse(request.Body)!["data"]!["documentId"]!.GetValue<string>())).ShouldBe(published);
        receiver.MostOpen.ShouldBe(1);
        (await DeliveriesAsync(host, webhook)).ShouldAllBe(delivery => delivery.State == DeliveryStates.Succeeded);

        // No job of the burst is left to run later.
        host.Time.Advance(TimeSpan.FromDays(2));
        (await RunDueJobsAsync(host)).ShouldBe(0);
        receiver.Requests.Count.ShouldBe(Burst);
    }

    [Fact]
    public async Task AnotherWebhookIsNotHeldUpByABusyOne()
    {
        await using var slow = await TestReceiver.StartAsync();
        slow.Hold();
        await using var fast = await TestReceiver.StartAsync();
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        await CreateAsync(client, new { name = "slow", url = slow.Url().ToString(), events = new List<string> { "content.published" } });
        await CreateAsync(client, new { name = "fast", url = fast.Url().ToString(), events = new List<string> { "content.published" } });
        var articles = host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).Content<Article>();
        await articles.PublishAsync((await articles.CreateAsync(new Article { Title = "Both" }, Token)).Id, cancellationToken: Token);
        await DrainOutboxAsync(host);

        var first = RunNextAsync(host, WebhookDeliveryJob.Queue);
        var second = RunNextAsync(host, WebhookDeliveryJob.Queue);
        await Task.WhenAny(first, second).WaitAsync(Patience, Token);
        await slow.Entered.WaitAsync(Patience, Token);
        await fast.Entered.WaitAsync(Patience, Token);

        slow.Release();
        await Task.WhenAll(first, second).WaitAsync(Patience, Token);
        (slow.Requests.Count, fast.Requests.Count).ShouldBe((1, 1));
    }

    // The clock goes on while the test waits, so that a failed attempt of the publish, or a job put back for a poll, comes due
    // again rather than past the test. Two minutes take the first two retries and stay far inside the lease and the timeout of
    // the held deliveries. The errors of earlier attempts are written out, and a publish that never runs reports its job.
    private static async Task PublishedAsync(FluentCmsTestHost host, Task published, LogCapture logs, DatabaseTrace trace)
    {
        var moved = TimeSpan.Zero;
        var waited = Stopwatch.StartNew();
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(Patience);
        while (!published.IsCompleted && !patience.IsCancellationRequested)
        {
            if (moved < TimeSpan.FromMinutes(2))
            {
                host.Time.Advance(TimeSpan.FromSeconds(1));
                moved += TimeSpan.FromSeconds(1);
            }

            await Task.WhenAny(published, Task.Delay(TimeSpan.FromMilliseconds(100), patience.Token));
        }

        Token.ThrowIfCancellationRequested();
        if (!published.IsCompleted)
        {
            // The trace first: the report's queries wait on a held lock themselves, and may fail on it.
            var traced = trace.Report();
            string rows;
            try
            {
                rows = await StuckAsync(host, logs, waited.Elapsed, traced);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                rows = $"The scheduled publish did not run within {waited.Elapsed.TotalSeconds:F1} s, and its rows could not be read: {exception.Message}{Environment.NewLine}{traced}";
            }

            throw new TimeoutException(rows);
        }

        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var job = await context.Set<Job>().AsNoTracking().SingleAsync(row => row.Type == ScheduledPublishJob.Type, Token);
        var errors = await context.Set<JobAttempt>().AsNoTracking().Where(row => row.JobId == job.Id && row.Error != null).OrderBy(row => row.Attempt).Select(row => row.Error).ToListAsync(Token);
        if (job.Attempts > 1)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"The scheduled publish ran on attempt {job.Attempts}; earlier errors: {string.Join(" | ", errors)}");
        }
    }

    // What a next failure needs to tell a publish that waits on something from one that never got a worker or a thread (#4038).
    private static async Task<string> StuckAsync(FluentCmsTestHost host, LogCapture logs, TimeSpan waited, string traced)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var system = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var job = await system.Set<Job>().AsNoTracking().SingleAsync(row => row.Type == ScheduledPublishJob.Type, Token);
        var attempts = await system.Set<JobAttempt>().AsNoTracking().Where(row => row.JobId == job.Id).OrderBy(row => row.Attempt).ToListAsync(Token);
        var others = await system.Set<Job>().AsNoTracking()
            .Where(row => row.Id != job.Id && row.Status != JobStatus.Succeeded)
            .OrderBy(row => row.Queue).ThenBy(row => row.RunAt)
            .Select(row => new { row.Type, row.Queue, row.Status, row.Attempts, row.RunAt, row.LeaseOwner, row.LeaseUntil })
            .ToListAsync(Token);
        var schedule = await scope.ServiceProvider.GetRequiredService<CmsDbContext>().Set<ScheduleRow>().AsNoTracking()
            .Where(row => row.JobId == job.Id)
            .Select(row => new { row.Status, row.Error })
            .FirstOrDefaultAsync(Token);
        ThreadPool.GetAvailableThreads(out var workers, out _);
        var report = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"The scheduled publish did not run within {waited.TotalSeconds:F1} s: its job is {job.Status} after {job.Attempts} attempts, due at {job.RunAt:O} on a clock at {host.Time.GetUtcNow():O}, held by {job.LeaseOwner ?? "nobody"} until {job.LeaseUntil:O}, last error: {job.LastError ?? "none"}.")
            .AppendLine(CultureInfo.InvariantCulture, $"Its schedule: {schedule?.Status ?? "missing"} {schedule?.Error}")
            .AppendLine(CultureInfo.InvariantCulture, $"Attempts: {string.Join(" | ", attempts.Select(row => $"{row.Attempt} from {row.StartedAt:O} to {row.FinishedAt:O} {row.Outcome} {row.Error}"))}")
            .AppendLine(CultureInfo.InvariantCulture, $"Thread pool: {ThreadPool.ThreadCount} threads, {workers} more available, {ThreadPool.PendingWorkItemCount} work items waiting.")
            .AppendLine(CultureInfo.InvariantCulture, $"The write lock of the database: {WriteLockOf(system.Database.GetConnectionString()!)}")
            .AppendLine("Unfinished jobs:");
        foreach (var other in others)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"  {other.Type} on {other.Queue}: {other.Status} after {other.Attempts}, due {other.RunAt:O}, held by {other.LeaseOwner ?? "nobody"} until {other.LeaseUntil:O}");
        }

        report.AppendLine("Webhook claims:");
        foreach (var delivery in await DeliveriesAsync(host))
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"  {delivery.WebhookId} attempt {delivery.Attempt}: {delivery.State} since {delivery.CreatedAt:O}");
        }

        report.AppendLine("Outbox rows not delivered:");
        foreach (var row in await system.Set<OutboxMessage>().AsNoTracking()
            .Where(row => row.Status != OutboxStatus.Delivered)
            .OrderBy(row => row.Sequence)
            .Select(row => new { row.Handler, row.EventType, row.Status, row.Attempts, row.AvailableAt, row.LeaseOwner, row.LeaseUntil, row.LastError })
            .ToListAsync(Token))
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"  {row.Handler} for {row.EventType}: {row.Status} after {row.Attempts}, available {row.AvailableAt:O}, held by {row.LeaseOwner ?? "nobody"} until {row.LeaseUntil:O}, last error: {row.LastError ?? "none"}");
        }

        report.Append(traced).AppendLine("Warnings:");
        foreach (var warning in logs.Warnings.TakeLast(40))
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"  {warning}");
        }

        return report.ToString();
    }

    // SQLite has one write lock, which a writer that waits on something else would hold.
    private static string WriteLockOf(string connectionString)
    {
        using var connection = new SqliteConnection(connectionString) { DefaultTimeout = 1 };
        connection.Open();
        try
        {
            using var transaction = connection.BeginTransaction();
            transaction.Rollback();
            return "free";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return $"held ({exception.Message})";
        }
    }

    // The delivery jobs ever put on the default queue. Whether that queue has a job due would also count a recurring job that
    // the moved clock made due (#3409).
    private static async Task<int> DeliveriesOnTheDefaultQueueAsync(FluentCmsTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().AsNoTracking()
            .CountAsync(job => job.Type == WebhookDeliveryJob.Type && job.Queue == JobRunnerOptions.DefaultQueue, Token);
    }

    private sealed class Published
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _entries = new();

        public Task Of(Guid entry) => Source(entry).Task;

        private TaskCompletionSource Source(Guid entry) => _entries.GetOrAdd(entry, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public sealed class Handler(Published published) : IEventHandler<EntryPublishedEvent>
        {
            public ValueTask HandleAsync(EntryPublishedEvent message, CancellationToken cancellationToken)
            {
                published.Source(message.EntryId).TrySetResult();
                return ValueTask.CompletedTask;
            }
        }
    }
}
