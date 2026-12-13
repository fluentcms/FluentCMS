using System.Net;
using System.Text;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Jobs;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Webhooks.Tests.WebhookTesting;

namespace FluentCMS.Plugins.Webhooks.Tests;

// Per-site enablement (#2830) gates the plugin through core alone: its outbox handlers, its delivery jobs and its endpoints.
public sealed class WebhookSiteTests
{
    [Fact]
    public async Task WebhooksDisabledForASiteSendNothingThereAndAnswer404UntilEnabledAgain()
    {
        await using var receiver = await TestReceiver.StartAsync();
        await using var host = Host();
        using var client = await AdminAsync(host);
        var webhook = await CreateAsync(client, new { name = "builds", url = receiver.Url().ToString(), events = new List<string> { "content.published" } });
        var articles = host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).Content<Article>();

        (await SetAsync(client, enabled: false)).ShouldBe(HttpStatusCode.OK);
        await articles.PublishAsync((await articles.CreateAsync(new Article { Title = "While off" }, Token)).Id, cancellationToken: Token);
        await PumpAsync(host);

        receiver.Requests.ShouldBeEmpty();
        (await OutboxHandlersAsync(host)).ShouldNotContain(handler => handler.StartsWith("webhooks.", StringComparison.Ordinal));
        using (var list = await client.GetAsync(new Uri("/api/management/v1/webhooks", UriKind.Relative), Token))
        {
            list.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(list)).ShouldBe("FCMS1550");
        }

        // A manual attempt is sent even to a disabled webhook, so only the plugin's gate keeps this one from going.
        var attempt = new WebhookAttempt(Id(webhook), Guid.CreateVersion7(), Guid.CreateVersion7(), "content.published", 1, Manual: true, "{}");
        await host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync<WebhookDeliveryJob, WebhookAttempt>(attempt, new JobOptions { Site = new SiteId(DefaultSite.Id) }, Token);
        await host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync<WebhookRetentionJob, WebhookRetentionPayload>(new WebhookRetentionPayload(), cancellationToken: Token);
        (await RunDueJobsAsync(host, WebhookDeliveryJob.Type, WebhookRetentionJob.Type)).ShouldBe(2);
        receiver.Requests.ShouldBeEmpty();
        (await DeliveriesAsync(host)).ShouldBeEmpty();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().AsNoTracking().Where(job => job.Type == WebhookRetentionJob.Type).Select(job => job.Status).ToListAsync(Token))
                .ShouldBe([JobStatus.Succeeded]);
        }

        // The queue job leaves the queues of the site alone while the plugin is off there.
        var stalled = new WebhookDelivery
        {
            Id = Guid.CreateVersion7(),
            DeliveryId = Guid.CreateVersion7(),
            WebhookId = Id(webhook),
            EventId = Guid.CreateVersion7(),
            Event = "content.published",
            Attempt = 1,
            State = DeliveryStates.Queued,
            RequestBody = """{"stalled":true}""",
            CreatedAt = host.Time.GetUtcNow() - TimeSpan.FromDays(1),
        };
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<PluginDbContext<WebhooksPlugin>>();
            database.Add(stalled);
            await database.SaveChangesAsync(Token);
        }

        await host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync<WebhookQueueJob, WebhookQueuePayload>(new WebhookQueuePayload(), cancellationToken: Token);
        (await RunDueJobsAsync(host, WebhookQueueJob.Type, WebhookDeliveryJob.Type)).ShouldBe(1, "the queue job enqueues no delivery of the site");

        // Back on, the next delivery wakes the stalled head first.
        (await SetAsync(client, enabled: true)).ShouldBe(HttpStatusCode.OK);
        await articles.PublishAsync((await articles.CreateAsync(new Article { Title = "Back on" }, Token)).Id, cancellationToken: Token);
        await PumpAsync(host);

        receiver.Requests.Count.ShouldBe(2);
        receiver.Requests[0].Body.ShouldBe(stalled.RequestBody);
    }

    // A deleted site takes its webhooks and their attempts with it, and another site keeps its own. The handler may run
    // again for the same event, and then finds nothing.
    [Fact]
    public async Task DeletingASiteRemovesItsWebhooksAndTheirAttempts()
    {
        await using var receiver = await TestReceiver.StartAsync();
        await using var host = Host();
        using var client = await AdminAsync(host);
        Guid site;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            site = (await scope.ServiceProvider.GetRequiredService<SiteManager>().CreateAsync("Gone", $"gone-{Guid.NewGuid():N}", "en", Token)).Id;
        }

        using var inTheSite = await AdminAsync(host);
        inTheSite.DefaultRequestHeaders.Add("X-Cms-Site", site.ToString());
        var gone = Id(await CreateAsync(inTheSite, new { name = "builds", url = receiver.Url().ToString(), events = new List<string> { "content.published" } }));
        var kept = Id(await CreateAsync(client, new { name = "builds", url = receiver.Url().ToString(), events = new List<string> { "content.published" } }));
        foreach (var (caller, webhook) in new[] { (inTheSite, gone), (client, kept) })
        {
            using var ping = await caller.PostAsync(new Uri($"/api/management/v1/webhooks/{webhook:D}/ping", UriKind.Relative), null, Token);
            ping.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        await PumpAsync(host);
        (await DeliveriesAsync(host, gone)).ShouldNotBeEmpty();

        await host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).RunAsync<ISiteAdministration, bool>(async sites =>
        {
            await sites.DeleteAsync(new SiteId(site), Token);
            return true;
        });
        await PumpAsync(host);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<PluginDbContext<WebhooksPlugin>>();
            (await database.Set<Webhook>().AsNoTracking().Select(webhook => webhook.Id).ToListAsync(Token)).ShouldBe([kept]);
            (await scope.ServiceProvider.GetRequiredService<WebhookService>().RemoveAllAsync(site, Token)).ShouldBe((0, 0));
        }

        (await DeliveriesAsync(host, gone)).ShouldBeEmpty();
        (await DeliveriesAsync(host, kept)).ShouldNotBeEmpty();
    }

    // Before DeletedSiteWebhooks runs, the webhooks of a deleted site are still there; their queued attempts send nothing.
    [Fact]
    public async Task AnAttemptOfADeletedSiteIsNotSentBeforeItsWebhooksAreRemoved()
    {
        await using var receiver = await TestReceiver.StartAsync();
        await using var host = Host();
        Guid site;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            site = (await scope.ServiceProvider.GetRequiredService<SiteManager>().CreateAsync("Gone", $"gone-{Guid.NewGuid():N}", "en", Token)).Id;
        }

        using var inTheSite = await AdminAsync(host);
        inTheSite.DefaultRequestHeaders.Add("X-Cms-Site", site.ToString());
        var webhook = Id(await CreateAsync(inTheSite, new { name = "builds", url = receiver.Url().ToString(), events = new List<string> { "content.published" } }));
        using (var ping = await inTheSite.PostAsync(new Uri($"/api/management/v1/webhooks/{webhook:D}/ping", UriKind.Relative), null, Token))
        {
            ping.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        await host.As(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token)).RunAsync<ISiteAdministration, bool>(async sites =>
        {
            await sites.DeleteAsync(new SiteId(site), Token);
            return true;
        });

        (await RunDueJobsAsync(host, WebhookDeliveryJob.Type)).ShouldBe(1);

        receiver.Requests.ShouldBeEmpty();
        (await DeliveriesAsync(host, webhook)).ShouldBeEmpty();
    }

    // The job reads the webhook's own site, once (#4018): an attempt of a second site that is still there is sent.
    [Fact]
    public async Task AnAttemptOfASecondSiteThatIsStillThereIsSent()
    {
        await using var receiver = await TestReceiver.StartAsync();
        await using var host = Host();
        Guid site;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            site = (await scope.ServiceProvider.GetRequiredService<SiteManager>().CreateAsync("Kept", $"kept-{Guid.NewGuid():N}", "en", Token)).Id;
        }

        using var inTheSite = await AdminAsync(host);
        inTheSite.DefaultRequestHeaders.Add("X-Cms-Site", site.ToString());
        var webhook = Id(await CreateAsync(inTheSite, new { name = "builds", url = receiver.Url().ToString(), events = new List<string> { "content.published" } }));
        using (var ping = await inTheSite.PostAsync(new Uri($"/api/management/v1/webhooks/{webhook:D}/ping", UriKind.Relative), null, Token))
        {
            ping.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        (await RunDueJobsAsync(host, WebhookDeliveryJob.Type)).ShouldBe(1);

        receiver.Requests.ShouldHaveSingleItem();
        (await DeliveriesAsync(host, webhook)).ShouldHaveSingleItem().State.ShouldBe(DeliveryStates.Succeeded);
    }

    private static async Task<HttpStatusCode> SetAsync(HttpClient client, bool enabled)
    {
        using var content = new StringContent($$"""{ "enabled": {{(enabled ? "true" : "false")}} }""", Encoding.UTF8, "application/json");
        using var response = await client.PutAsync(new Uri($"/api/management/v1/plugins/webhooks/sites/{DefaultSite.Id}", UriKind.Relative), content, Token);
        return response.StatusCode;
    }

    private static async Task<List<string>> OutboxHandlersAsync(Testing.FluentCmsTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<OutboxMessage>().AsNoTracking().Select(message => message.Handler).ToListAsync(Token);
    }
}
