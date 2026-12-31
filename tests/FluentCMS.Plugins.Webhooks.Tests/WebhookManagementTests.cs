using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Webhooks.Tests.WebhookTesting;

namespace FluentCMS.Plugins.Webhooks.Tests;

public sealed class WebhookManagementTests(WebhookFixture hosts) : IClassFixture<WebhookFixture>
{
    private const string Root = "/api/management/v1/webhooks";

    [Fact]
    public async Task AWebhookIsCreatedReadChangedAndDeleted()
    {
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);

        var created = await CreateAsync(client, new { name = "builds", url = "https://example.com/hooks", events = new List<string> { "content.published", "cache.invalidated" }, headers = new Dictionary<string, string> { ["X-Build"] = "site" } });
        var id = Id(created);
        created["secret"]!.GetValue<string>().ShouldStartWith("whsec_");
        created["enabled"]!.GetValue<bool>().ShouldBeTrue();
        created["siteId"]!.GetValue<string>().ShouldBe(Core.Sites.DefaultSite.Id.ToString("D"));

        using var read = await client.GetAsync(new Uri($"{Root}/{id:D}", UriKind.Relative), Token);
        using var list = await client.GetAsync(new Uri(Root, UriKind.Relative), Token);
        using var changed = await ChangeAsync(client, new Uri($"{Root}/{id:D}", UriKind.Relative), new { name = "deploys", url = "https://example.com/deploy", events = new List<string> { "content.unpublished" }, types = new List<string> { "article" }, enabled = false });
        using var deleted = await client.DeleteAsync(new Uri($"{Root}/{id:D}", UriKind.Relative), Token);
        using var gone = await client.GetAsync(new Uri($"{Root}/{id:D}", UriKind.Relative), Token);

        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        var stored = JsonNode.Parse(await TextAsync(read))!;
        stored["name"]!.GetValue<string>().ShouldBe("builds");
        stored["headers"]!["X-Build"]!.GetValue<string>().ShouldBe(WebhookService.RedactedValue);
        stored.AsObject().ContainsKey("secret").ShouldBeFalse();
        JsonNode.Parse(await TextAsync(list))!["items"]!.AsArray().ShouldContain(item => item!["id"]!.GetValue<string>() == id.ToString("D"));
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await TextAsync(changed));
        var update = JsonNode.Parse(await TextAsync(changed))!;
        (update["name"]!.GetValue<string>(), update["enabled"]!.GetValue<bool>(), update["types"]!.AsArray().Single()!.GetValue<string>()).ShouldBe(("deploys", false, "article"));
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(gone)).ShouldBe(WebhookErrorCodes.NotFound);
    }

    [Fact]
    public async Task AChangeNeedsTheVersionItWasBasedOnAndAStaleOneChangesNothing()
    {
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        var webhook = new Uri($"{Root}/{Id(await CreateAsync(client, new { name = "builds", url = "https://example.com/hooks", events = new List<string> { "content.published" } })):D}", UriKind.Relative);
        object Body(string name) => new { name, url = "https://example.com/hooks", events = new List<string> { "content.published" } };

        using var read = await client.GetAsync(webhook, Token);
        using var fresh = await PutAsync(client, webhook, Body("first"), read.Headers.ETag!.Tag);
        using var stale = await PutAsync(client, webhook, Body("second"), read.Headers.ETag.Tag);
        using var missing = await PutAsync(client, webhook, Body("third"), ifMatch: null);
        using var any = await PutAsync(client, webhook, Body("fourth"), "*");
        using var weak = await PutAsync(client, webhook, Body("fifth"), "W/\"2\"");
        using var after = await client.GetAsync(webhook, Token);
        using var list = await client.GetAsync(new Uri(Root, UriKind.Relative), Token);

        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        read.Headers.ETag.Tag.ShouldBe("\"1\"");
        JsonNode.Parse(await TextAsync(read))!["version"]!.GetValue<int>().ShouldBe(1);
        fresh.StatusCode.ShouldBe(HttpStatusCode.OK, await TextAsync(fresh));
        fresh.Headers.ETag!.Tag.ShouldBe("\"2\"");
        JsonNode.Parse(await TextAsync(fresh))!["version"]!.GetValue<int>().ShouldBe(2);
        stale.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await CodeAsync(stale)).ShouldBe(WebhookErrorCodes.VersionConflict);
        missing.StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);
        (await CodeAsync(missing)).ShouldBe("FCMS3130");
        any.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await CodeAsync(any)).ShouldBe("FCMS3131");
        weak.StatusCode.ShouldBe(HttpStatusCode.OK, await TextAsync(weak));
        weak.Headers.ETag!.Tag.ShouldBe("\"3\"");
        var stored = JsonNode.Parse(await TextAsync(after))!;
        (stored["name"]!.GetValue<string>(), stored["version"]!.GetValue<int>()).ShouldBe(("fifth", 3));
        after.Headers.ETag!.Tag.ShouldBe("\"3\"");
        JsonNode.Parse(await TextAsync(list))!["items"]!.AsArray().ShouldHaveSingleItem()!["version"]!.GetValue<int>().ShouldBe(3);
    }

    [Fact]
    public async Task EnableAndDisableChangeOnlyTheFlagAndAStaleIfMatchChangesNothing()
    {
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        var id = Id(await CreateAsync(client, new { name = "builds", url = "https://example.com/hooks", events = new List<string> { "content.published" }, headers = new Dictionary<string, string> { ["X-Build"] = "site" } }));

        using var stale = await SwitchAsync(client, id, "disable", "\"7\"");
        using var disabled = await SwitchAsync(client, id, "disable", "\"1\"");
        using var staleNoChange = await SwitchAsync(client, id, "disable", "\"1\"");
        using var again = await SwitchAsync(client, id, "disable", ifMatch: null);
        using var enabled = await SwitchAsync(client, id, "enable", ifMatch: null);
        using var unknown = await SwitchAsync(client, Guid.NewGuid(), "enable", ifMatch: null);
        await PumpAsync(host);
        using var activity = await client.GetAsync(new Uri($"/api/management/v1/activity?action=webhook.updated&targetId={id:D}", UriKind.Relative), Token);

        stale.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await CodeAsync(stale)).ShouldBe(WebhookErrorCodes.VersionConflict);
        disabled.StatusCode.ShouldBe(HttpStatusCode.OK, await TextAsync(disabled));
        disabled.Headers.ETag!.Tag.ShouldBe("\"2\"");
        var off = JsonNode.Parse(await TextAsync(disabled))!;
        (off["enabled"]!.GetValue<bool>(), off["name"]!.GetValue<string>(), off["headers"]!["X-Build"]!.GetValue<string>()).ShouldBe((false, "builds", WebhookService.RedactedValue));
        staleNoChange.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        again.Headers.ETag!.Tag.ShouldBe("\"2\"");
        enabled.StatusCode.ShouldBe(HttpStatusCode.OK);
        enabled.Headers.ETag!.Tag.ShouldBe("\"3\"");
        JsonNode.Parse(await TextAsync(enabled))!["enabled"]!.GetValue<bool>().ShouldBeTrue();
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        JsonNode.Parse(await TextAsync(activity))!["items"]!.AsArray().Count.ShouldBe(2);

        await using var scope = host.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<PluginDbContext<WebhooksPlugin>>().Set<Webhook>().AsNoTracking().SingleAsync(webhook => webhook.Id == id, Token);
        scope.ServiceProvider.GetRequiredService<WebhookSigning>().UnprotectHeaders(stored.Headers).ShouldBe(new Dictionary<string, string> { ["X-Build"] = "site" });
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, Uri webhook, object body, string? ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, webhook) { Content = JsonContent.Create(body) };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, Token);
    }

    private static async Task<HttpResponseMessage> SwitchAsync(HttpClient client, Guid id, string action, string? ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"{Root}/{id:D}/{action}", UriKind.Relative));
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, Token);
    }

    [Fact]
    public async Task DeletingAWebhookRemovesItsLogInOneTransactionAndStillWritesItsActivityRow()
    {
        await using var receiver = await TestReceiver.StartAsync();
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        var id = Id(await CreateAsync(client, new { name = "builds", url = receiver.Url().ToString(), events = new List<string> { "content.published" } }));
        using (var pinged = await client.PostAsync(new Uri($"{Root}/{id:D}/ping", UriKind.Relative), null, Token))
        {
            pinged.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        await PumpAsync(host);
        (await DeliveriesAsync(host, id)).ShouldHaveSingleItem().WebhookId.ShouldBe(id);

        using var deleted = await client.DeleteAsync(new Uri($"{Root}/{id:D}", UriKind.Relative), Token);
        await PumpAsync(host);
        using var activity = await client.GetAsync(new Uri($"/api/management/v1/activity?action=webhook.deleted&targetId={id:D}", UriKind.Relative), Token);

        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await TextAsync(deleted));
        receiver.Requests.ShouldHaveSingleItem();
        (await DeliveriesAsync(host, id)).ShouldBeEmpty();
        var row = JsonNode.Parse(await TextAsync(activity))!["items"]!.AsArray().ShouldHaveSingleItem()!;
        (row["targetType"]!.GetValue<string>(), row["targetLabel"]!.GetValue<string>()).ShouldBe(("webhook", "builds"));
    }

    [Fact]
    public async Task TheSecretIsInNoResponseAfterCreateAndInNoEventActivityRowOrLogLine()
    {
        const string secret = "s3cr3t-value-that-must-not-leak";
        const string rotated = "r0tated-value-that-must-not-leak";
        var logs = new LogCapture();
        var directory = Directory.CreateTempSubdirectory("fluentcms-webhooks-");
        try
        {
            string[] bodies;
            await using (var host = Host(logs: logs).UseSqlite(Path.Combine(directory.FullName, "cms.db")))
            {
                using var client = await AdminAsync(host);
                var created = await CreateAsync(client, new { name = "builds", url = "https://example.com/hooks", events = new List<string> { "content.published" }, secret });
                var id = Id(created);
                using var read = await client.GetAsync(new Uri($"{Root}/{id:D}", UriKind.Relative), Token);
                using var list = await client.GetAsync(new Uri(Root, UriKind.Relative), Token);
                using var changed = await ChangeAsync(client, new Uri($"{Root}/{id:D}", UriKind.Relative), new { name = "builds", url = "https://example.com/hooks", events = new List<string> { "content.published" }, secret = rotated });
                using var invalid = await ChangeAsync(client, new Uri($"{Root}/{id:D}", UriKind.Relative), new { name = "", url = "https://example.com/hooks", events = new List<string> { "content.published" }, secret = "short" });
                await PumpAsync(host);
                using var activity = await client.GetAsync(new Uri("/api/management/v1/activity", UriKind.Relative), Token);
                bodies = [created.ToJsonString(), await TextAsync(read), await TextAsync(list), await TextAsync(changed), await TextAsync(invalid), await TextAsync(activity)];

                created.AsObject().ContainsKey("secret").ShouldBeFalse("a secret the caller gave is not returned");
                changed.StatusCode.ShouldBe(HttpStatusCode.OK, "a webhook keeps its own name");
                invalid.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                var actions = JsonNode.Parse(await TextAsync(activity))!["items"]!.AsArray().Select(item => item!["action"]!.GetValue<string>()).ToList();
                actions.ShouldContain("webhook.created");
                actions.ShouldContain("webhook.updated");

                await using var scope = host.Services.CreateAsyncScope();
                var row = await scope.ServiceProvider.GetRequiredService<PluginDbContext<WebhooksPlugin>>().Set<Webhook>().FindAsync([id], Token);
                scope.ServiceProvider.GetRequiredService<WebhookSigning>().Unprotect(row!.Secret).ShouldBe(rotated);
            }

            foreach (var body in bodies)
            {
                body.ShouldNotContain(secret);
                body.ShouldNotContain(rotated);
            }

            logs.Lines.ShouldNotBeEmpty();
            logs.Lines.ShouldAllBe(line => !line.Contains(secret) && !line.Contains(rotated));

            // The outbox, the activity log and the job table are in the database file, where only the protected form is.
            foreach (var file in directory.EnumerateFiles())
            {
                var bytes = await File.ReadAllBytesAsync(file.FullName, Token);
                bytes.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(secret)).ShouldBe(-1, file.Name);
                bytes.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(rotated)).ShouldBe(-1, file.Name);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task TheEndpointsNeedWebhooksManageForTheSite()
    {
        var host = await hosts.HostAsync();
        using var admin = await AdminAsync(host);
        await host.CreateRoleAsync("hook-keeper", [WebhookPermissions.Manage], Token);
        await host.CreateRoleAsync("reader", ["content.article.read"], Token);
        await CreateRoleAsync(host, "elsewhere", WebhookPermissions.Manage, new SiteId(Guid.CreateVersion7()));
        using var keeper = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "hook-keeper", cancellationToken: Token));
        using var reader = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "reader", cancellationToken: Token));
        using var elsewhere = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "elsewhere", cancellationToken: Token));
        var webhook = await CreateAsync(admin, new { name = "builds", url = "https://example.com/hooks", events = new List<string> { "content.published" } });
        var root = new Uri(Root, UriKind.Relative);
        var ping = new Uri($"{Root}/{Id(webhook):D}/ping", UriKind.Relative);

        using var anonymous = await host.CreateClient().GetAsync(root, Token);
        using var refused = await reader.GetAsync(root, Token);
        using var otherSite = await elsewhere.GetAsync(root, Token);
        using var otherSitePing = await elsewhere.PostAsync(ping, null, Token);
        using var allowed = await keeper.GetAsync(root, Token);
        using var allowedPing = await keeper.PostAsync(ping, null, Token);
        using var permissions = await admin.GetAsync(new Uri("/api/management/v1/permissions", UriKind.Relative), Token);

        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await TextAsync(refused)).ShouldContain(WebhookPermissions.Manage);
        otherSite.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        otherSitePing.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await TextAsync(allowed));
        allowedPing.StatusCode.ShouldBe(HttpStatusCode.Accepted, await TextAsync(allowedPing));
        var entry = JsonNode.Parse(await TextAsync(permissions))!["items"]!.AsArray().Single(item => item!["name"]!.GetValue<string>() == WebhookPermissions.Manage)!;
        entry["source"]!.GetValue<string>().ShouldBe("plugin");
    }

    [Fact]
    public async Task AWebhookThatCannotBeSavedIsRefusedWithItsCodes()
    {
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);
        await CreateAsync(client, new { name = "builds", url = "https://example.com/hooks", events = new List<string> { "content.published" } });

        var empty = await RefusalAsync(client, new { });
        var wrong = await RefusalAsync(client, new
        {
            name = "wrong",
            url = "ftp://example.com/hooks",
            events = new List<string> { "content.published", "content.exploded" },
            types = new List<string> { "nothing" },
            headers = new Dictionary<string, string> { ["Content-Type"] = "text/plain", ["X-FluentCMS-Event"] = "forged", ["Bad Name"] = "x" },
            secret = "short",
        });
        using var taken = await client.PostAsJsonAsync(new Uri(Root, UriKind.Relative), new { name = "builds", url = "https://example.com/other", events = new List<string> { "content.published" } }, Token);

        List<(string, string)> missing = [("name", WebhookErrorCodes.InvalidField), ("url", WebhookErrorCodes.InvalidUrl), ("events", WebhookErrorCodes.UnknownEvent)];
        List<(string, string)> refused =
            [
                ("url", WebhookErrorCodes.InvalidUrl),
                ("events[1]", WebhookErrorCodes.UnknownEvent),
                ("types[0]", WebhookErrorCodes.InvalidField),
                ("headers.Content-Type", WebhookErrorCodes.InvalidField),
                ("headers.X-FluentCMS-Event", WebhookErrorCodes.InvalidField),
                ("headers.Bad Name", WebhookErrorCodes.InvalidField),
                ("secret", WebhookErrorCodes.InvalidField),
            ];
        empty.ShouldBe(missing, ignoreOrder: true);
        wrong.ShouldBe(refused, ignoreOrder: true);
        taken.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(taken)).ShouldBe(WebhookErrorCodes.NameTaken);
    }

    // #4356: PostgreSQL holds no such text.
    [Fact]
    public async Task ANameOrAUrlWithTheCharacterU0000IsRefused()
    {
        var host = await hosts.HostAsync();
        using var client = await AdminAsync(host);

        var refused = await RefusalAsync(client, new { name = "a\0b", url = "https://example.com/a\0b", events = new List<string> { "content.published" } });

        refused.ShouldBe([("name", WebhookErrorCodes.InvalidField), ("url", WebhookErrorCodes.InvalidUrl)]);
    }

    [Fact]
    public async Task TheStreamsMigrationAppliesAndMatchesTheModel()
    {
        var host = await hosts.HostAsync();

        await using var scope = host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PluginDbContext<WebhooksPlugin>>();
        var applied = await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetAppliedMigrationsAsync(database.Database, Token);
        applied.Select(migration => migration[15..]).ShouldBe(["Initial"]);
        Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.HasPendingModelChanges(database.Database).ShouldBeFalse();
    }

    private static async Task<List<(string Path, string Code)>> RefusalAsync(HttpClient client, object webhook)
    {
        using var response = await client.PostAsJsonAsync(new Uri(Root, UriKind.Relative), webhook, Token);
        var text = await TextAsync(response);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
        return [.. JsonNode.Parse(text)!["errors"]!.AsArray().Select(error => (error!["path"]!.GetValue<string>(), error["code"]!.GetValue<string>()))];
    }

    private static async Task CreateRoleAsync(FluentCmsTestHost host, string name, string permission, SiteId site)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        var role = new Role { Id = Guid.CreateVersion7(), Name = name };
        context.Set<Role>().Add(role);
        context.Set<RoleGrant>().Add(new RoleGrant { Id = Guid.CreateVersion7(), RoleId = role.Id, Permission = permission, Constraints = new PermissionConstraints { Sites = [site] }.ToJson() });
        await context.SaveChangesAsync(Token);
    }
}
