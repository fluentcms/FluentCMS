using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Jobs;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Content;

// A database whose types defined at run time are changed through the service, by the names of the types and fields.
internal sealed class RuntimeSchemaDatabase(Action<FluentCmsBuilder>? configure = null, TimeSpan? pass = null) : IDisposable
{
    // Every kind of holder: a localized type with a shared and a localized list, a component used once and repeated, a block
    // in a list and inline.
    public const string Page = """
        {
          "collections": [{ "name": "page", "localized": true, "fields": [
            { "name": "title", "type": "text", "localizable": true },
            { "name": "code", "type": "text" },
            { "name": "kind", "type": "select", "options": ["a", "b"] },
            { "name": "author", "type": "relation", "target": "author" },
            { "name": "sections", "type": "blocks", "blocks": ["card", "strip"] },
            { "name": "extra", "type": "component", "component": "details" },
            { "name": "items", "type": "component", "component": "details", "multiple": true },
            { "name": "body", "type": "richText", "localizable": true, "blocks": ["card"] }
          ] }],
          "components": [{ "name": "details", "fields": [
            { "name": "label", "type": "text" }, { "name": "note", "type": "text" }
          ] }],
          "blocks": [
            { "name": "card", "fields": [{ "name": "heading", "type": "text" }, { "name": "source", "type": "text" }, { "name": "writer", "type": "relation", "target": "author" }] },
            { "name": "strip", "fields": [{ "name": "text", "type": "text" }] }
          ]
        }
        """;

    private readonly ServiceDatabase _database = new(builder =>
    {
        builder.Services.AddSingleton(new RuntimeSchemaTimes { LockWait = TimeSpan.FromSeconds(2), Pass = pass ?? TimeSpan.FromMinutes(20) });
        configure?.Invoke(builder);
    });

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public ServiceDatabase Database => _database;

    public SchemaModel InForce => _database.Database.Services.GetRequiredService<ISchemaAccessor>().Current;

    public Task<T> AsSystemAsync<T>(Func<IServiceProvider, Task<T>> work, string locale = "en") =>
        _database.AsAsync(Principal.System, work, locale, origin: Origin.Job);

    public Task<RuntimeSchemaState> ReadAsync() => AsSystemAsync(services => services.GetRequiredService<IRuntimeSchema>().ReadAsync(Token));

    public Task<RuntimeSchemaPlan> PlanAsync(string definitions) => AsSystemAsync(services => services.GetRequiredService<IRuntimeSchema>().PlanAsync(definitions, Token));

    public async Task<RuntimeSchemaResult> ApplyAsync(string definitions, long? version = null)
    {
        var made = version ?? (await ReadAsync()).Version;
        return await AsSystemAsync(services => services.GetRequiredService<IRuntimeSchema>().ApplyAsync(definitions, made, cancellationToken: Token));
    }

    // Changes one type of the definitions in force and applies it.
    public async Task<RuntimeSchemaResult> ChangeAsync(string type, Action<JsonObject> change) => await ApplyAsync(await ChangedAsync(type, change));

    public async Task<string> ChangedAsync(string type, Action<JsonObject> change)
    {
        var definitions = JsonNode.Parse((await ReadAsync()).Definitions)!.AsObject();
        change(definitions.SelectMany(group => group.Value!.AsArray()).Select(item => item!.AsObject()).Single(item => item["name"]!.GetValue<string>() == type));
        return definitions.ToJsonString();
    }

    // The entries that the plan counts for the one change this makes.
    public async Task<long?> CountedAsync(string type, Action<JsonObject> change) =>
        (await PlanAsync(await ChangedAsync(type, change))).Changes.ShouldHaveSingleItem().Entries;

    public static JsonObject Field(JsonObject type, string name) =>
        type["fields"]!.AsArray().Select(field => field!.AsObject()).Single(field => field["name"]!.GetValue<string>() == name);

    public Task<RuntimeSchemaResult> RetireFieldAsync(string type, string field, bool retired = true) =>
        ChangeAsync(type, one => Field(one, field)["retired"] = retired);

    public string IdOf(string type, string? field = null)
    {
        var owner = InForce.ContentTypes.Concat(InForce.Components).Concat(InForce.Blocks).Concat(InForce.RetiredTypes).Single(item => item.Name == type && item.Origin == SchemaOrigin.Runtime);
        return field is null ? owner.Id! : owner.Fields.Concat(owner.RetiredFields).Single(item => item.Name == field).Id!;
    }

    public async Task<RuntimeSchemaPurgeResult> PurgeFieldAsync(string id)
    {
        var version = (await ReadAsync()).Version;
        return await AsSystemAsync(services => services.GetRequiredService<IRuntimeSchema>().PurgeFieldAsync(id, version, cancellationToken: Token));
    }

    public async Task<RuntimeSchemaPurgeResult> PurgeTypeAsync(string id)
    {
        var version = (await ReadAsync()).Version;
        return await AsSystemAsync(services => services.GetRequiredService<IRuntimeSchema>().PurgeTypeAsync(id, version, cancellationToken: Token));
    }

    public Task<IReadOnlyList<RuntimeSchemaPurge>> PurgesAsync() => AsSystemAsync(services => services.GetRequiredService<IRuntimeSchema>().ListPurgesAsync(Token));

    public Task<IReadOnlyDictionary<string, long>> CountsAsync() => AsSystemAsync(services => services.GetRequiredService<IRuntimeSchema>().CountEntriesByTypeAsync(Token));

    public List<Job> Waiting() => _database.Read(context => context.Set<Job>().AsNoTracking().Where(job => job.Type.StartsWith("schema.")).ToList());

    // Runs the jobs that wait, whenever they are due, until none is left, and says how many there were.
    public async Task<int> RunJobsAsync()
    {
        var ran = 0;
        while (Waiting() is { Count: > 0 } waiting)
        {
            foreach (var job in waiting)
            {
                LoseJob(job.Id);
                (++ran).ShouldBeLessThan(200);
                await RunAsync(job);
            }
        }

        return ran;
    }

    public async Task RunOneAsync(Job job)
    {
        LoseJob(job.Id);
        await RunAsync(job);
    }

    // Runs the jobs that wait through the runner, whenever they are due, until none is left, and gives those that failed for good.
    public async Task<List<Job>> RunThroughRunnerAsync()
    {
        for (var ran = 0; Waiting().Exists(job => job.Status == JobStatus.Pending); ran++)
        {
            ran.ShouldBeLessThan(200);
            var due = DateTimeOffset.UtcNow.AddMinutes(-1);
            _database.Read(context => context.Set<Job>().Where(job => job.Status == JobStatus.Pending && job.Type.StartsWith("schema.")).ExecuteUpdate(set => set.SetProperty(job => job.RunAt, due)));
            await _database.Database.Services.GetRequiredService<JobExecutor>().RunNextAsync(JobRunnerOptions.DefaultQueue, "worker", Token);
        }

        return [.. Waiting().Where(job => job.Status == JobStatus.DeadLettered)];
    }

    public void LoseJob(Guid id) => _database.Read(context => context.Set<Job>().Where(row => row.Id == id).ExecuteDelete());

    private Task<object?> RunAsync(Job job) => AsSystemAsync<object?>(async services =>
    {
        var context = new JobContext(job.Id, job.Type, "default", 1, 1, services.GetRequiredService<IOperationContextAccessor>().Current!, Token);
        await (job.Type switch
        {
            FieldPurgeJob.Type => services.GetRequiredService<FieldPurgeJob>().ExecuteAsync((FieldPurgePayload)JobJson.Deserialize<FieldPurgePayload>(job.Payload)!, context),
            TypePurgeJob.Type => services.GetRequiredService<TypePurgeJob>().ExecuteAsync((TypePurgePayload)JobJson.Deserialize<TypePurgePayload>(job.Payload)!, context),
            IndexFillJob.Type => services.GetRequiredService<IndexFillJob>().ExecuteAsync((IndexFillPayload)JobJson.Deserialize<IndexFillPayload>(job.Payload)!, context),
            _ => services.GetRequiredService<RestoredValuesJob>().ExecuteAsync((RestoredValuesPayload)JobJson.Deserialize<RestoredValuesPayload>(job.Payload)!, context),
        });
        return null;
    });

    public Task<ContentDocument> CreateAsync(string type, string json, string locale = "en") =>
        AsSystemAsync(services => services.GetRequiredService<IContentService>().CreateAsync(type, Entry(json), Token), locale);

    public Task<ContentDocument> PatchAsync(string type, Guid id, string json, string locale = "en") =>
        AsSystemAsync(
            async services =>
            {
                var content = services.GetRequiredService<IContentService>();
                var entry = await content.GetAsync(type, id, new GetOptions { Status = QueryStatus.Draft }, Token);
                return await content.PatchAsync(type, id, Entry(json), ServiceDatabase.VersionOf(entry!), Token);
            },
            locale);

    public Task<T> ContentAsync<T>(Func<IContentService, Task<T>> work, string locale = "en") => AsSystemAsync(services => work(services.GetRequiredService<IContentService>()), locale);

    public Task<PublishResult<ContentDocument>> PublishAsync(string type, Guid id, string locale = "en") => ContentAsync(content => content.PublishAsync(type, id, cancellationToken: Token), locale);

    public Task<ContentDocument?> DraftAsync(string type, Guid id, string locale = "en") =>
        ContentAsync(content => content.GetAsync(type, id, new GetOptions { Status = QueryStatus.Draft }, Token), locale);

    public Document Document(Guid id, string locale = "en") =>
        _database.Read(context => context.Documents.IgnoreQueryFilters().AsNoTracking().Single(document => document.DocumentId == id && document.Locale == locale));

    // The data of a row as it is stored.
    public string Data(Guid id, short state = ContentState.Draft, string? locale = null) => _database.Read(context => (string)context
        .Rows(locale is null ? StorageNames.Entry : StorageNames.EntryLocale).AsNoTracking()
        .Single(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id && EF.Property<short>(row, StorageNames.State) == state
            && (locale == null || EF.Property<string>(row, StorageNames.Locale) == locale))[StorageNames.Data]);

    public string AllData(Guid id) => _database.Read(context => string.Concat(new[] { StorageNames.Entry, StorageNames.EntryLocale }
        .SelectMany(table => context.Rows(table).AsNoTracking().Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id).ToList())
        .Select(row => (string)row[StorageNames.Data])));

    public static async Task<RuntimeSchemaProblem> RefusedAsync(Func<Task> change, string code)
    {
        var refused = await Should.ThrowAsync<RuntimeSchemaException>(change);
        return refused.Problems.FirstOrDefault(problem => problem.Code == code).ShouldNotBeNull(refused.Message);
    }

    private static ContentDocument Entry(string json) =>
        new(JsonNode.Parse(json)!.AsObject().ToDictionary(pair => pair.Key, pair => (object?)pair.Value?.DeepClone()));

    public void Dispose() => _database.Dispose();
}
