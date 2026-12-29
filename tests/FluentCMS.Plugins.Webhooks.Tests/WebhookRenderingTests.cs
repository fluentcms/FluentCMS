using System.Net;
using System.Text;
using FluentCMS.Core.Authorization;
using FluentCMS.Rendering;
using FluentCMS.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Webhooks.Tests.WebhookTesting;

namespace FluentCMS.Plugins.Webhooks.Tests;

// The receiver of the rendering package shares no code with the plugin, so here it gets what the plugin sent.
public sealed class WebhookRenderingTests(WebhookFixture hosts) : IClassFixture<WebhookFixture>
{
    [Fact]
    public async Task TheRenderingPackageEvictsThePagesOfADeliveredChange()
    {
        await using var receiver = await TestReceiver.StartAsync();
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        var webhook = await CreateAsync(client, new { name = "site", url = receiver.Url().ToString(), events = new List<string> { "content.published", "cache.invalidated" } });
        var articles = host.As(await host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.SuperAdminName, cancellationToken: Token)).Content<Article>();
        var article = await articles.CreateAsync(new Article { Title = "Boats" }, Token);
        await articles.PublishAsync(article.Id, cancellationToken: Token);

        await PumpAsync(host);
        receiver.Requests.Select(request => request.Headers[WebhookSender.EventHeader]).ShouldBe(["content.published", "cache.invalidated"], ignoreOrder: true);

        foreach (var request in receiver.Requests)
        {
            await using var site = await StartSiteAsync(host.Time, webhook["secret"]!.GetValue<string>());
            using var http = site.GetTestClient();
            var first = await http.GetStringAsync(new Uri("/articles", UriKind.Relative), Token);
            (await http.GetStringAsync(new Uri("/articles", UriKind.Relative), Token)).ShouldBe(first);

            using var delivery = new HttpRequestMessage(HttpMethod.Post, "/fluentcms/webhook") { Content = new StringContent(request.Body, Encoding.UTF8, "application/json") };
            delivery.Headers.Add(WebhookSender.SignatureHeader, request.Headers[WebhookSender.SignatureHeader]);
            using var answer = await http.SendAsync(delivery, Token);

            answer.StatusCode.ShouldBe(HttpStatusCode.OK, await TextAsync(answer));
            (await http.GetStringAsync(new Uri("/articles", UriKind.Relative), Token)).ShouldNotBe(first);
        }
    }

    private static async Task<WebApplication> StartSiteAsync(TimeProvider time, string secret)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(time);
        builder.Services.AddOutputCache();
        builder.Services.AddFluentCmsRendering(rendering =>
        {
            rendering.Origin = "https://www.example.com";
            rendering.Locales.Add("en");
            rendering.Webhook.Secret = secret;
        });

        var app = builder.Build();
        app.UseOutputCache();
        app.MapFluentCmsWebhook();
        app.MapGet("/articles", () => Results.Text(Guid.NewGuid().ToString())).CacheOutput(policy => policy.Expire(TimeSpan.FromHours(1)).Tag("article"));
        await app.StartAsync(Token);
        return app;
    }
}
