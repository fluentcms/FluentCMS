using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Events;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Hooks;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.ContentTypes.Tests;

[FluentCMS.Schema.Collection("article", DisplayName = "Articles", Localized = true)]
[PublishPolicy(MaxVersions = 7)]
public sealed class Article : ContentItem
{
    [Text(MaxLength = 80)]
    [Required]
    [Display(Label = "Title", Help = "What it is about", Width = 6)]
    public string Title { get; set; } = "";

    [Slug(Source = nameof(Title))]
    [Unique]
    public string? Slug { get; set; }

    [Component]
    public Seo? Seo { get; set; }

    [Relation]
    public Ref<Article>? Next { get; set; }

    [Text]
    [RegularExpression("^[a-z]+$")]
    public string? Code { get; set; }

    [Integer]
    [Range(1, 5)]
    [DefaultValue(3)]
    [Indexed]
    public int? Stars { get; set; }

    [Select("small", "large")]
    public string? Size { get; set; }
}

[Component]
public sealed class Seo
{
    [Text]
    public string? MetaTitle { get; set; }
}

// Refuses the delete of an entry while it is on.
public sealed class Refusal : IBeforeDeleteHook<ContentDocument>
{
    public bool On { get; set; }

    public ValueTask BeforeDeleteAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
    {
        if (On)
        {
            context.Cancel("ACME1", "Not now.");
        }

        return ValueTask.CompletedTask;
    }
}

// A host whose jobs and outbox run when a test says so, and its Management API as a holder of the given permissions.
public sealed class TypesHost : IAsyncDisposable
{
    public const string Root = "/api/management/v1/";

    public TypesHost(Action<ContentTypesOptions>? limits = null, FluentCmsTestHost? host = null)
    {
        Host = (host ?? new FluentCmsTestHost().WithContentTypes<Article>())
            .Configure(cms =>
            {
                cms.Jobs.Options.MaintenanceInterval = TimeSpan.FromDays(1);
                cms.Jobs.Options.Queues[JobRunnerOptions.DefaultQueue] = 0;
                cms.Jobs.Options.Queues[OutboxDrainJob.Queue] = 0;
                cms.AddPlugin<ContentTypesPlugin>();
            })
            .WithServices(services =>
            {
                services.AddSingleton<IBeforeDeleteHook<ContentDocument>>(Refusal);
                services.AddSingleton(new RuntimeSchemaTimes { Refresh = TimeSpan.FromHours(1) });
                services.PostConfigure<ContentTypesOptions>(options => limits?.Invoke(options));
            });
    }

    public FluentCmsTestHost Host { get; }

    public Refusal Refusal { get; } = new();

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public async Task<HttpClient> AdminAsync() => Host.AsKey(await Host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.SuperAdminName, cancellationToken: Token));

    public async Task<HttpClient> WithAsync(params string[] permissions)
    {
        var role = $"role-{Guid.NewGuid():N}";
        await Host.CreateRoleAsync(role, permissions, Token);
        return Host.AsKey(await Host.CreateApiKeyAsync(ApiKeyClass.Management, role, cancellationToken: Token));
    }

    public static async Task<Answer> SendAsync(HttpClient client, HttpMethod method, string path, JsonNode? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(Root + path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        return await ReadAsync(await client.SendAsync(request, Token));
    }

    public static Task<Answer> GetAsync(HttpClient client, string path) => SendAsync(client, HttpMethod.Get, path);

    public static Task<Answer> PostAsync(HttpClient client, string path, JsonNode? body = null) => SendAsync(client, HttpMethod.Post, path, body);

    public static Task<Answer> PatchAsync(HttpClient client, string path, JsonNode body) => SendAsync(client, HttpMethod.Patch, path, body);

    public static Task<Answer> DeleteAsync(HttpClient client, string path) => SendAsync(client, HttpMethod.Delete, path);

    public static async Task<Answer> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Token);
            return new Answer(response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text), response.Headers.TryGetValues("X-Cms-Schema", out var schema) ? schema.Single() : null);
        }
    }

    public static async Task<long> VersionAsync(HttpClient client) => (await GetAsync(client, "types")).Ok()["version"]!.GetValue<long>();

    // The body of a save: one type in its list.
    public static JsonObject Save(long version, string type, string group = "collections") =>
        new() { ["version"] = version, ["definitions"] = Of(type, group) };

    public static JsonObject Of(string type, string group = "collections") => new() { [group] = new JsonArray(JsonNode.Parse(type)) };

    public static JsonObject Version(long version) => new() { ["version"] = version };

    public static async Task<JsonNode> CreateAsync(HttpClient client, string type, string group = "collections")
    {
        var created = await PostAsync(client, "types", Save(await VersionAsync(client), type, group));
        created.Status.ShouldBe(HttpStatusCode.Created, created.Body?.ToJsonString());
        return created.Body!;
    }

    public static async Task<Guid> EntryAsync(HttpClient client, string type, string entry, bool publish = false)
    {
        var created = await PostAsync(client, $"content/{type}", JsonNode.Parse(entry));
        created.Status.ShouldBe(HttpStatusCode.Created, created.Body?.ToJsonString());
        var id = created.Body!["id"]!.GetValue<Guid>();
        if (publish)
        {
            (await PostAsync(client, $"content/{type}/{id}/publish")).Ok();
        }

        return id;
    }

    // The id of a field in the detail of a type.
    public static string FieldId(JsonNode type, string field) => Fields(type).Single(item => item["name"]!.GetValue<string>() == field)["id"]!.GetValue<string>();

    public static List<JsonNode> Fields(JsonNode type) => [.. type["definitions"]!.AsObject().Single().Value![0]!["fields"]!.AsArray().Select(field => field!)];

    // Runs the jobs that are due after a time, until none is.
    public async Task RunJobsAsync(TimeSpan after)
    {
        for (var round = 0; round < 5; round++)
        {
            Host.Time.Advance(after);
            while (await Host.Services.GetRequiredService<JobStore>().ClaimAsync(JobRunnerOptions.DefaultQueue, "test", Token) is { } job)
            {
                await Host.Services.GetRequiredService<JobExecutor>().RunAsync(job);
            }
        }
    }

    // As the runner leaves a job that ran out of attempts.
    public async Task StopJobAsync(Guid id, string error)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        var stopped = await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().Where(job => job.Id == id)
            .ExecuteUpdateAsync(job => job.SetProperty(row => row.Status, JobStatus.DeadLettered).SetProperty(row => row.LastError, error).SetProperty(row => row.CompletedAt, Host.Time.GetUtcNow()), Token);
        stopped.ShouldBe(1);
        Host.Time.Advance(TimeSpan.FromSeconds(1));
    }

    // As the retention of jobs leaves them.
    public async Task RemoveJobsAsync(string status)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Job>().Where(job => job.Status == status && job.Type.StartsWith("schema.")).ExecuteDeleteAsync(Token)).ShouldBeGreaterThan(0);
    }

    public async Task<List<JsonNode>> ActivityAsync(HttpClient client)
    {
        while (await Host.Services.GetRequiredService<OutboxDrainer>().DrainAsync(Token) > 0)
        {
        }

        return [.. (await GetAsync(client, "activity?pageSize=100")).Ok()["items"]!.AsArray().Select(item => item!).Where(item => item["action"]!.GetValue<string>().StartsWith("type.", StringComparison.Ordinal))];
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

public sealed record Answer(HttpStatusCode Status, JsonNode? Body, string? Schema)
{
    public string? Code => Body?["code"]?.GetValue<string>();

    public JsonNode Ok()
    {
        ((int)Status).ShouldBeInRange(200, 299, Body?.ToJsonString());
        return Body!;
    }

    public void Refused(HttpStatusCode status, string code)
    {
        Status.ShouldBe(status, Body?.ToJsonString());
        Code.ShouldBe(code, Body?.ToJsonString());
    }
}
