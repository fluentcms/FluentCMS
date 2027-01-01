using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Events;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.ApiKeys;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Plugins;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Events;
using FluentCMS.Providers;
using FluentCMS.Settings;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Role = FluentCMS.Core.Storage.Entities.Role;
using RoleGrant = FluentCMS.Core.Storage.Entities.RoleGrant;

namespace FluentCMS.Plugins.Workflows.Tests;

// A host with the workflow of ADR 0014 on articles, pages and terms, and a second one that no type uses until a setting says
// so. Its job runner has no workers, so what the outbox delivers is delivered when a test says so.
public sealed class WorkflowHost : IAsyncDisposable
{
    public const string PopularRule = "popular";

    public WorkflowHost(Action<WorkflowsPlugin>? define = null, Action<IServiceCollection>? services = null)
    {
        Host = new FluentCmsTestHost()
            .WithContentTypes(typeof(Article), typeof(Page), typeof(Term), typeof(Note))
            .Configure(cms =>
            {
                cms.Jobs.Options.MaintenanceInterval = TimeSpan.FromDays(1);
                cms.Jobs.Options.Queues[JobRunnerOptions.DefaultQueue] = 0;
                cms.Jobs.Options.Queues[OutboxDrainJob.Queue] = 0;
                cms.Jobs.Options.Queues[WorkflowMailJob.Queue] = 0;
                cms.Authorization.AddRowRule<Article>(PopularRule, _ => article => article.Views >= 5);
                cms.AddPlugin<WorkflowsPlugin>(define ?? Define);
            })
            .WithServices(all => all.AddSingleton<IEmailSender>(Mail));
        if (services is not null)
        {
            Host.WithServices(services);
        }
    }

    public FluentCmsTestHost Host { get; }

    public MailRecorder Mail { get; } = new();

    public IServiceProvider Services => Host.Services;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static void Define(WorkflowsPlugin workflows) => workflows
        .Add("editorial", "Editorial review", workflow => workflow
            .Stage("draft", "Draft")
            .Stage("review", "In review", stage => stage.FormerNames("in-review"))
            .Stage("approved", "Approved", stage => stage.RequiredForPublish())
            .Transition("submit", "draft", "review", transition => transition.ForAuthors().AllowAgents())
            .Transition("approve", "review", "approved")
            .Transition("reject", "review", "draft", transition => transition.CommentRequired())
            .Transition("reopen", "approved", "review")
            .ForTypes("article", "page", "term"))
        .Add("legal", "Legal review", workflow => workflow
            .Stage("open", "Open")
            .Stage("cleared", "Cleared", stage => stage.RequiredForPublish())
            .Transition("clear", "open", "cleared", transition => transition.FourEyes(false)));

    public async Task<TestActor> UserAsync(string role) => Host.As(await Host.CreateUserAsync(role, cancellationToken: Token));

    // A user with a user name, where the others have their email address for one.
    public async Task<TestActor> NamedUserAsync(string role, string name)
    {
        var user = await Host.CreateUserAsync(role, name, Token);
        await AsSystemAsync<CmsUserManager>(async users => (await users.SetUserNameAsync((await users.FindByIdAsync(user.Id.ToString("D")))!, name)).Succeeded.ShouldBeTrue());
        return Host.As(user);
    }

    // A user whose one role holds these permissions, each with its constraints.
    public async Task<TestActor> UserAsync(params (string Permission, PermissionConstraints? Constraints)[] grants) => await UserAsync((await RoleAsync(grants)).Name);

    internal async Task<Role> RoleAsync(params (string Permission, PermissionConstraints? Constraints)[] grants)
    {
        var role = new Role { Id = Guid.CreateVersion7(), Name = $"role-{Guid.NewGuid():N}" };
        await using var scope = Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        context.Add(role);
        context.AddRange(grants.Select(grant => new RoleGrant { Id = Guid.CreateVersion7(), RoleId = role.Id, Permission = grant.Permission, Constraints = grant.Constraints?.ToJson() }));
        await context.SaveChangesAsync(Token);
        return role;
    }

    // A Management key of Super Admin that the actor makes, as the admin's page of keys does for its user.
    public async Task<TestActor> KeyOfAsync(TestActor maker)
    {
        var id = await maker.RunAsync<ApiKeyService, Guid>(async keys => (await keys.CreateAsync(new ApiKeyRequest($"key-{Guid.NewGuid():N}", Core.Identity.ApiKeys.ApiKeyClass.Management, BuiltInRoles.SuperAdmin), Token)).Key.Id);
        await using var scope = Services.CreateAsyncScope();
        var principal = (await scope.ServiceProvider.GetRequiredService<ApiKeyPrincipals>().CurrentAsync(id, Token)).ShouldNotBeNull();
        return Host.As(new TestApiKey(id, "key", Testing.ApiKeyClass.Management, BuiltInRoles.SuperAdminName, BuiltInRoles.SuperAdmin, "", principal));
    }

    public async Task<HttpClient> ClientAsync(string role = BuiltInRoles.SuperAdminName, Testing.ApiKeyClass keyClass = Testing.ApiKeyClass.Management) =>
        Host.AsKey(await Host.CreateApiKeyAsync(keyClass, role, cancellationToken: Token));

    public async Task<SiteId> SiteAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        return new SiteId((await scope.ServiceProvider.GetRequiredService<SiteManager>().CreateAsync("Docs", $"docs-{Guid.NewGuid():N}", "en", Token)).Id);
    }

    public async Task AddLocaleAsync(string locale)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SiteManager>().EnsureLocaleAsync(DefaultSite.Id, locale, Token);
    }

    public async Task SetEnabledAsync(bool enabled) =>
        await AsSystemAsync<PluginAdministration>(plugins => plugins.SetEnabledAsync(WorkflowsPlugin.Name, DefaultSite.Id, enabled, Token));

    // Null for the instance default.
    public async Task AttachAsync(SiteId? site, params (string Type, string Workflow)[] types)
    {
        Host.Time.Advance(TimeSpan.FromSeconds(1));
        var value = new WorkflowsSettings { Types = types.ToDictionary(item => item.Type, item => item.Workflow) };
        await AsSystemAsync<ISettings<WorkflowsSettings>>(async settings =>
        {
            if (site is { } one)
            {
                await settings.SetAsync(one, value, Token);
            }
            else
            {
                await settings.SetDefaultAsync(value, Token);
            }
        });
    }

    // Runs the jobs of the mail queue that are due, and gives how many ran. The outbox is what enqueues them.
    public async Task<int> RunMailAsync()
    {
        await PumpAsync();
        for (var ran = 0; ; ran++)
        {
            await using var scope = Services.CreateAsyncScope();
            if (!await scope.ServiceProvider.GetRequiredService<JobExecutor>().RunNextAsync(WorkflowMailJob.Queue, "test", Token))
            {
                return ran;
            }
        }
    }

    public async Task DeactivateAsync(TestActor user) => await AsSystemAsync<CmsUserManager>(async users =>
        (await users.DeactivateAsync((await users.FindByIdAsync(user.Principal.Id.ToString("D")))!)).Succeeded.ShouldBeTrue());

    public async Task ReactivateAsync(TestActor user) => await AsSystemAsync<CmsUserManager>(async users =>
        (await users.ReactivateAsync((await users.FindByIdAsync(user.Principal.Id.ToString("D")))!)).Succeeded.ShouldBeTrue());

    // The user holds no permission from now on.
    public async Task TakeRolesAsync(TestActor user) => await AsSystemAsync<CmsDbContext>(async context =>
        (await context.Set<CmsUserRole>().Where(membership => membership.UserId == user.Principal.Id).ExecuteDeleteAsync(Token)).ShouldBe(1));

    internal Task<List<WorkflowNotification>> NotificationsAsync(TestActor? user = null) => ReadAsync(database => database.Set<WorkflowNotification>().AsNoTracking()
        .Where(row => user == null || row.UserId == user.Principal.Id).OrderBy(row => row.CreatedAt).ToListAsync(Token));

    internal Task<List<Guid>> AssigneeRowsAsync(Guid id) =>
        ReadAsync(database => database.Set<WorkflowAssignment>().Where(row => row.DocumentId == id).Select(row => row.UserId).ToListAsync(Token));

    public async Task PumpAsync()
    {
        while (await Services.GetRequiredService<OutboxDrainer>().DrainAsync(Token) > 0)
        {
        }
    }

    // Delivers the event of a save that the agent made in a locale.
    public async Task DeliverSavedAsync(TestActor agent, string client, Guid id, int version, string locale = "en")
    {
        var actor = agent.Principal;
        var saved = new EntryDraftSavedEvent("article", id, locale, version)
        {
            Source = new EventSource(Host.Time.GetUtcNow(), DefaultSite.Id, actor.Id, actor.Name, actor.Kind, Origin.Mcp, "", client),
        };
        await AsSystemAsync<WorkflowService>(service => service.RewriteStaleAsync(saved, Token));
    }

    public async Task AsSystemAsync<TService>(Func<TService, Task> work)
        where TService : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        using var system = SystemOperation.Begin(scope.ServiceProvider.GetRequiredService<IOperationContextAccessor>(), scope.ServiceProvider.GetRequiredService<TimeProvider>(), Origin.Seed, new SiteId(DefaultSite.Id));
        await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    internal async Task<T> ReadAsync<T>(Func<PluginDbContext<WorkflowsPlugin>, Task<T>> read)
    {
        await using var scope = Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<PluginDbContext<WorkflowsPlugin>>());
    }

    internal Task<WorkflowState?> StateAsync(Guid id, string locale = "en") =>
        ReadAsync(database => database.Set<WorkflowState>().AsNoTracking().FirstOrDefaultAsync(state => state.DocumentId == id && state.Locale == locale, Token));

    internal Task<(int States, int Tasks, int Moves)> RowsAsync(Guid id) => ReadAsync(async database => (
        await database.Set<WorkflowState>().CountAsync(row => row.DocumentId == id, Token),
        await database.Set<WorkflowTask>().CountAsync(row => row.DocumentId == id, Token),
        await database.Set<WorkflowMove>().CountAsync(row => row.DocumentId == id, Token)));

    // What a deployment that renamed or removed a stage finds.
    internal Task<int> RenameStoredStageAsync(Guid id, string stage) =>
        ReadAsync(database => database.Set<WorkflowState>().Where(state => state.DocumentId == id).ExecuteUpdateAsync(state => state.SetProperty(row => row.Stage, stage), Token));

    // The rows of the activity log of an action, the oldest first.
    internal async Task<List<Core.Storage.Entities.ActivityRow>> ActivityAsync(string action)
    {
        await PumpAsync();
        await using var scope = Services.CreateAsyncScope();
        return [.. (await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<Core.Storage.Entities.ActivityRow>().AsNoTracking().Where(row => row.Action == action).ToListAsync(Token)).OrderBy(row => row.OccurredAt)];
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

// Keeps every email, or fails as a mail server does, with the address in its text.
public sealed class MailRecorder : IEmailSender
{
    public List<EmailMessage> Sent { get; } = [];

    public Func<EmailMessage, Exception>? Fails { get; set; }

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        if (Fails is { } fails)
        {
            throw fails(message);
        }

        Sent.Add(message);
        return Task.CompletedTask;
    }
}

// The directory of core, which tells what it was asked and does something first when a test says so.
internal sealed class WatchedDirectory
{
    public List<string> Asked { get; } = [];

    public Func<Task>? Before { get; set; }

    // Whether whoever asks for everyone gets as many as were asked for, the rest of them unknown to the host.
    public bool IsFull { get; set; }

    public void Register(IServiceCollection services) =>
        services.AddScoped<IUserDirectory>(provider => new Directory(this, ActivatorUtilities.CreateInstance<UserDirectory>(provider)));

    private sealed class Directory(WatchedDirectory watched, UserDirectory users) : IUserDirectory
    {
        public ValueTask<IReadOnlyList<DirectoryUser>> FindAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default) => users.FindAsync(ids, cancellationToken);

        public async ValueTask<IReadOnlyList<DirectoryUser>> HoldersAsync(string permission, SiteId? site, string? locale, int limit, IEnumerable<Guid>? among = null, CancellationToken cancellationToken = default)
        {
            watched.Asked.Add(permission);
            if (watched.Before is { } before)
            {
                await before();
            }

            var found = await users.HoldersAsync(permission, site, locale, limit, among, cancellationToken);
            return watched.IsFull && among is null
                ? [.. found, .. Enumerable.Range(0, limit - found.Count).Select(_ => new DirectoryUser { Id = Guid.NewGuid(), DisplayName = "unknown" })]
                : found;
        }

        public ValueTask<IReadOnlyDictionary<Guid, Guid>> KeyMakersAsync(IEnumerable<Guid> keyIds, CancellationToken cancellationToken = default) => users.KeyMakersAsync(keyIds, cancellationToken);
    }
}

// The access of core, which counts how often a caller's access to content is described.
internal sealed class WatchedAccess
{
    public int Described { get; set; }

    public void Register(IServiceCollection services) =>
        services.AddScoped<IEffectiveAccess>(provider => new Access(this, ActivatorUtilities.CreateInstance<EffectiveAccess>(provider)));

    private sealed class Access(WatchedAccess watched, EffectiveAccess access) : IEffectiveAccess
    {
        public ValueTask<ContentAccess> ContentAsync(CancellationToken cancellationToken = default)
        {
            watched.Described++;
            return access.ContentAsync(cancellationToken);
        }

        public ValueTask<IReadOnlySet<string>> HeldAsync(IEnumerable<string> permissions, CancellationToken cancellationToken = default) => access.HeldAsync(permissions, cancellationToken);
    }
}

internal static class WorkflowTesting
{
    public const string Api = "/api/management/v1/workflows";

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<Guid> CreateAsync(this TestActor actor, string type = "article", string title = "One", int? views = null)
    {
        ContentDocument entry = new() { [type == "term" ? "name" : "title"] = title };
        if (views is not null)
        {
            entry["views"] = views;
        }

        return (Guid)(await actor.Content().CreateAsync(type, entry, Token))["id"]!;
    }

    public static async Task<int> EditAsync(this TestActor actor, Guid id, int version, string title, string type = "article") =>
        (await actor.Content().PatchAsync(type, id, new ContentDocument { ["title"] = title }, version, Token)).Get<int>("version");

    public static Task<EntryWorkflow> WorkflowAsync(this TestActor actor, Guid id, string type = "article", string? locale = null) =>
        actor.RunAsync<IWorkflowService, EntryWorkflow>(workflows => workflows.GetAsync(type, id, locale, Token));

    public static async Task AddFrenchAsync(this TestActor actor, Guid id) =>
        await actor.In("fr").Content().PatchAsync("article", id, new ContentDocument { ["title"] = "Un" }, 0, Token);

    // For the version of the draft as it is when none is given.
    public static async Task<EntryWorkflow> TakeAsync(this TestActor actor, WorkflowHost host, Guid id, string transition, int? version = null, string? comment = null, string type = "article", string? locale = null, params TestActor[] assignees)
    {
        host.Host.Time.Advance(TimeSpan.FromSeconds(1));
        var expected = version ?? (await actor.WorkflowAsync(id, type, locale)).Version;
        return await actor.RunAsync<IWorkflowService, EntryWorkflow>(workflows => workflows.TransitionAsync(type, id, transition, new WorkflowTransitionRequest(expected, comment, [.. assignees.Select(user => user.Principal.Id)]), locale, Token));
    }

    public static Task<EntryWorkflow> AssignAsync(this TestActor actor, WorkflowHost host, Guid id, params TestActor[] assignees) => actor.AssignAsync(host, id, "article", assignees);

    public static Task<EntryWorkflow> AssignAsync(this TestActor actor, WorkflowHost host, Guid id, string type, params TestActor[] assignees)
    {
        host.Host.Time.Advance(TimeSpan.FromSeconds(1));
        return actor.RunAsync<IWorkflowService, EntryWorkflow>(workflows => workflows.AssignAsync(type, id, new WorkflowAssignRequest([.. assignees.Select(user => user.Principal.Id)]), cancellationToken: Token));
    }

    public static Task<WorkflowQueuePage> QueueAsync(this TestActor actor, WorkflowQueueQuery? query = null) =>
        actor.RunAsync<IWorkflowService, WorkflowQueuePage>(workflows => workflows.QueueAsync(query ?? new WorkflowQueueQuery(), Token));

    // The entries of every page.
    public static async Task<List<Guid>> QueuedAsync(this TestActor actor, WorkflowQueueQuery? query = null)
    {
        List<Guid> ids = [];
        for (var next = query ?? new WorkflowQueueQuery(); ;)
        {
            var page = await actor.QueueAsync(next);
            ids.AddRange(page.Items.Select(item => item.EntryId));
            if (page.NextCursor is null)
            {
                return ids;
            }

            next = next with { Cursor = page.NextCursor };
        }
    }

    public static Task<WorkflowNotificationPage> InboxAsync(this TestActor actor, int? pageSize = null, string? cursor = null) =>
        actor.RunAsync<WorkflowInbox, WorkflowNotificationPage>(inbox => inbox.ListAsync(pageSize, cursor, Token));

    public static async Task PublishAsync(this TestActor actor, Guid id, string type = "article", string? locale = null) =>
        await actor.Content().PublishAsync(type, id, new LocaleWriteOptions { Locale = locale }, Token);

    public static async Task<string> RefusedAsync(Func<Task> call) => (await Should.ThrowAsync<PluginException>(call)).Code;

    public static async Task<string> InvalidAsync(Func<Task> call) => (await Should.ThrowAsync<ValidationException>(call)).Errors.ShouldHaveSingleItem().Code;

    // The gate of the plugin, which core names beside its own code.
    public static async Task<string> GateAsync(Func<Task> publish) => (await Should.ThrowAsync<Publishing.PublishGateClosedException>(publish)).GateCode;

    public static async Task<JsonNode> JsonAsync(HttpResponseMessage response, System.Net.HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(expected, text);
        return JsonNode.Parse(text)!;
    }

    public static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null) =>
        client.SendAsync(new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) }, Token);
}
