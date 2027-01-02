using FluentCMS.Core.Authorization;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Schema;
using FluentCMS.Testing;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.GraphQL.Tests;

// The GraphQL schema of a host whose content schema is replaced while it runs. The new one is built in the background.
public sealed class GraphQLSchemaChangeTests : IDisposable
{
    private const string Event = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "required": true }] }] }""";

    private const string RetiredEvent = """{ "collections": [{ "name": "event", "id": "tevent01", "retired": true, "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";

    // The list of note is noteList, and the type below is NoteList.
    private const string Conflicting = """
        {
          "collections": [
            { "name": "note-list", "id": "tlist001", "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }, { "name": "note", "type": "relation", "id": "fnote001", "target": "note", "reverse": "lists" }] },
            { "name": "speech", "id": "tspeech1", "fields": [{ "name": "list", "type": "relation", "id": "flist001", "target": "note-list" }, { "name": "topic", "type": "component", "id": "ftopic01", "component": "bare" }] }
          ],
          "components": [{ "name": "bare", "id": "tbare001", "fields": [{ "name": "gone", "type": "text", "id": "fgone001", "retired": true }] }]
        }
        """;

    private const string Shop = """{ "collections": [{ "name": "shop", "id": "tshop001", "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";

    // The only field that visit could be written by, or filtered by, holds a component that has none.
    private const string ReadOnlyInside = """
        {
          "collections": [{ "name": "visit", "id": "tvisit01", "fields": [{ "name": "outer", "type": "component", "id": "fouter01", "component": "outer" }] }],
          "components": [
            { "name": "outer", "id": "touter01", "fields": [{ "name": "inner", "type": "component", "id": "finner01", "component": "inner" }] },
            { "name": "inner", "id": "tinner01", "fields": [{ "name": "body", "type": "richText", "id": "fbody001", "readOnly": true }] }
          ]
        }
        """;

    private readonly LogCapture _logs = new();
    private readonly Evictions _evicted = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _logs.Dispose();

    [Fact]
    public async Task ATypeThatAppearsIsReadAndWrittenAndOneThatIsRetiredIsGone()
    {
        await using var host = Host();
        using var admin = await AdminAsync(host);
        (await FieldsAsync(admin)).ShouldNotContain("event");

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        await BuiltAsync(2);

        var id = (await admin.QueryAsync("mutation { createEvent(input: { title: \"Launch\" }) { id } }"))["createEvent"]!["id"]!.GetValue<string>();
        (await admin.QueryAsync("query($id: ID) { event(id: $id, status: DRAFT) { title } }", new { id }))["event"]!["title"]!.GetValue<string>().ShouldBe("Launch");
        (await admin.QueryAsync("{ noteList(status: DRAFT) { items { title } } }"))["noteList"]!["items"].Strings("title").ShouldBe(["Seeded"]);

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RetiredEvent), Token);
        await BuiltAsync(3);

        (await FieldsAsync(admin)).ShouldNotContain("event");
        (await FieldsAsync(admin)).ShouldContain("note");
    }

    // Another build of the host stored them, as in a rolling deployment (#4331).
    [Fact]
    public async Task AWriteOnAnInstanceThatCannotTakeTheDefinitionsNamesTheCodeAndTheStatus()
    {
        await using var host = Host();
        using var admin = await AdminAsync(host);
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IRuntimeSchema>().ApplyAsync(Event, 0, cancellationToken: Token);
        await BuiltAsync(2);
        await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<SchemaSourceRow>().Where(row => row.Name == RuntimeSchemaKeeper.Source)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Definitions, """{ "format": 2 }""").SetProperty(row => row.Version, row => row.Version + 1), Token);

        var (_, errors) = await admin.FailAsync("mutation { createEvent(input: { title: \"Launch\" }) { id } }");

        errors.Codes().ShouldBe(["FCMS2416"]);
        errors[0]!["extensions"]!["status"]!.GetValue<int>().ShouldBe(503);
        (await admin.QueryAsync("{ eventList(status: DRAFT) { items { title } } }"))["eventList"]!["items"]!.AsArray().ShouldBeEmpty();
    }

    // Entries of a runtime type with one value go the way of the sort, by id (decision record 0017), and so does the cursor.
    [Theory]
    [InlineData("ASC")]
    [InlineData("DESC")]
    public async Task EntriesOfARuntimeTypeWithOneValueGoTheWayOfTheSort(string direction)
    {
        await using var host = Host();
        using var admin = await AdminAsync(host);
        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(Shop), Token);
        await BuiltAsync(2);
        List<string> ids = [];
        for (var i = 0; i < 5; i++)
        {
            ids.Add((await admin.QueryAsync("mutation { createShop(input: { title: \"Same\" }) { id } }"))["createShop"]!["id"]!.GetValue<string>());
        }

        List<string> found = [];
        string? cursor = null;
        do
        {
            var page = (await admin.QueryAsync($$"""query($cursor: String) { shopList(status: DRAFT, sort: [{ field: TITLE, direction: {{direction}} }], pageSize: 2, cursor: $cursor) { nextCursor items { id } } }""", new { cursor }))["shopList"]!;
            found.AddRange(page["items"].Strings("id"));
            cursor = page["nextCursor"]?.GetValue<string>();
        }
        while (cursor is not null);

        found.ShouldBe(direction == "DESC" ? ids.OrderDescending(StringComparer.Ordinal) : ids.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AQueryThatWasAcceptedIsValidatedOnTheNextSchema()
    {
        const string query = "{ eventList(status: DRAFT) { items { title } } }";
        await using var host = Host();
        using var admin = await AdminAsync(host);
        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        await BuiltAsync(2);
        await admin.QueryAsync(query);
        await admin.QueryAsync(query);

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RetiredEvent), Token);
        await BuiltAsync(3);

        var repeated = (await admin.FailAsync(query)).Errors.ToJsonString();
        var fresh = (await admin.FailAsync(query + " ")).Errors.ToJsonString();
        repeated.ShouldBe(fresh);
        repeated.ShouldContain("does not exist");
    }

    [Fact]
    public async Task AStartWithARuntimeTypeThatAContributorsTypeClashesWithLeavesRuntimeTypesOut()
    {
        await using var host = Host(configure: services =>
        {
            services.AddSingleton<IGraphQLSchemaContributor, ShopContributor>();
            StartWith(services, Shop);
        });
        using var admin = await AdminAsync(host);

        (await FieldsAsync(admin)).ShouldNotContain("shopList");
        (await admin.QueryAsync("{ noteList(status: DRAFT) { items { title } } }"))["noteList"]!["items"].Strings("title").ShouldBe(["Seeded"]);
        _logs.Lines.Count(line => line.Id == 9325).ShouldBe(1);

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(Shop.Replace("\"shop\"", "\"store\"", StringComparison.Ordinal)), Token);
        await BuiltAsync(2);
        (await FieldsAsync(admin)).ShouldContain("storeList");
    }

    [Fact]
    public async Task AStartThatFailsWithoutTheRuntimeTypesTooStopsTheHost()
    {
        await using var host = Host(configure: services =>
        {
            services.AddSingleton<IGraphQLSchemaContributor>(new FailingContributor { Fails = true });
            StartWith(services, Shop);
        });

        Should.Throw<HotChocolate.SchemaException>(() => host.Services);
        _logs.Lines.Count(line => line.Id == 9325).ShouldBe(1);
    }

    [Fact]
    public async Task AStartWithAComponentThatHasNoWritableFieldServesItsTypeWithoutAnInput()
    {
        await using var host = Host(configure: services => StartWith(services, ReadOnlyInside));
        using var admin = await AdminAsync(host);

        (await FieldsAsync(admin)).ShouldContain("visitList");
        var mutations = (await admin.QueryAsync("""{ __type(name: "Mutation") { fields { name } } }"""))["__type"]!["fields"].Strings("name");
        mutations.ShouldContain("deleteVisit");
        mutations.ShouldNotContain("createVisit");
        _logs.Lines.ShouldNotContain(line => line.Id == 9324 || line.Id == 9325);
    }

    // The limits, the codes and the rule on introspection are steps that each build adds again.
    [Fact]
    public async Task ARebuiltSchemaRefusesAsTheFirstOneDid()
    {
        await using var host = Host(options =>
        {
            options.OpenIntrospection = false;
            options.MaxDepth = 3;
        });
        using var admin = await AdminAsync(host);
        using var anonymous = host.CreateClient();
        var before = await RefusalsAsync();
        before.Take(2).ShouldAllBe(refusal => refusal.Contains("FCMS", StringComparison.Ordinal));

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        await BuiltAsync(2);
        await host.SwapSchemaAsync(_ => { }, Token);
        await BuiltAsync(3);

        (await RefusalsAsync()).ShouldBe(before);

        async Task<List<string>> RefusalsAsync()
        {
            (HttpClient Client, string Query)[] requests =
            [
                (anonymous, "{ __schema { queryType { name } } }"),
                (admin, "{ noteList { items { parent { parent { title } } } } }"),
                (admin, "{ missing }"),
                (admin, "{ note("),
            ];
            List<string> refusals = [];
            foreach (var (client, query) in requests)
            {
                refusals.Add((await client.FailAsync(query)).Errors.ToJsonString());
            }

            return refusals;
        }
    }

    [Fact]
    public async Task ARequestThatARebuildFallsIntoEndsWithoutAnError()
    {
        var gate = new GateContributor();
        await using var host = Host(configure: services => services.AddSingleton<IGraphQLSchemaContributor>(gate));
        using var admin = await AdminAsync(host);

        // The fields of a mutation run one after the other, so the note is written after the schema was replaced.
        var running = admin.QueryAsync("mutation { wait createNote(input: { title: \"Late\" }) { title } }");
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        await BuiltAsync(2);
        (await FieldsAsync(admin)).ShouldContain("event");
        gate.Release.SetResult();

        (await running)["createNote"]!["title"]!.GetValue<string>().ShouldBe("Late");
        host.Services.GetRequiredService<IOptionsMonitor<RequestExecutorSetup>>().Get(GraphQLPlugin.SchemaName).EvictionTimeout
            .ShouldBeGreaterThan(host.Services.GetRequiredService<IOptions<GraphQLOptions>>().Value.ExecutionTimeout);
    }

    [Fact]
    public async Task ARuntimeTypeWhoseNameIsTakenIsLeftOutAndTheOthersAreServed()
    {
        await using var host = Host();
        using var admin = await AdminAsync(host);

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(Conflicting), Token);
        await BuiltAsync(2);

        var fields = await FieldsAsync(admin);
        fields.ShouldContain("speech");
        fields.ShouldContain("noteList");
        fields.ShouldNotContain("noteListList");
        (await admin.QueryAsync("{ noteList(status: DRAFT) { items { title } } }"))["noteList"]!["items"].Strings("title").ShouldBe(["Seeded"]);
        _logs.Lines.Where(line => line.Id == 9324).ShouldHaveSingleItem().Message.ShouldContain("note-list");
    }

    [Fact]
    public async Task ARebuildThatFailsIsLoggedAndTheSchemaBeforeItGoesOnServing()
    {
        var contributor = new FailingContributor();
        await using var host = Host(configure: services => services.AddSingleton<IGraphQLSchemaContributor>(contributor));
        using var admin = await AdminAsync(host);
        contributor.Fails = true;

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        await UntilAsync(() => _logs.Lines.Any(line => line.Id == 9323));
        (await FieldsAsync(admin)).ShouldNotContain("event");
        (await FieldsAsync(admin)).ShouldContain("note");

        contributor.Fails = false;
        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        await BuiltAsync(2);
        (await FieldsAsync(admin)).ShouldContain("event");
    }

    private FluentCmsTestHost Host(Action<GraphQLOptions>? options = null, Action<IServiceCollection>? configure = null) =>
        new FluentCmsTestHost()
            .WithContentTypes(typeof(Note), typeof(Link), typeof(Aside))
            .WithServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(_logs);
                if (options is not null)
                {
                    services.PostConfigure(options);
                }

                configure?.Invoke(services);
            })
            .Seed(new Note { Title = "Seeded" });

    // The schema that the host starts with, as one that has applied definitions does.
    private static void StartWith(IServiceCollection services, string definitions) => services.AddSingleton(provider =>
    {
        var builder = new Core.Schema.SchemaBuilder(provider.GetRequiredService<Schema.IFieldTypeRegistry>());
        foreach (var type in (Type[])[typeof(Note), typeof(Link), typeof(Aside)])
        {
            builder.AddContentType(type);
        }

        return builder.AddRuntimeDefinitions(definitions).Build();
    });

    private async Task<HttpClient> AdminAsync(FluentCmsTestHost host)
    {
        host.Services.GetRequiredService<IRequestExecutorEvents>().Subscribe(_evicted);
        return host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.SuperAdminName, cancellationToken: Token));
    }

    private static async Task<List<string>> FieldsAsync(HttpClient client) =>
        (await client.QueryAsync("""{ __type(name: "Query") { fields { name } } }"""))["__type"]!["fields"].Strings("name");

    // The builds, the first at the start of the host. One is logged before its schema is in place, and a schema that is
    // replaced is evicted after.
    private Task BuiltAsync(int builds) => UntilAsync(() => _evicted.Count >= builds - 1);

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }
    }

    private sealed class Evictions : IObserver<RequestExecutorEvent>
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void OnNext(RequestExecutorEvent value)
        {
            if (value.Type == RequestExecutorEventType.Evicted)
            {
                Interlocked.Increment(ref _count);
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    private sealed class GateContributor : IGraphQLSchemaContributor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Configure(HotChocolate.ISchemaBuilder schema) => schema.AddType(new ObjectTypeExtension(mutation =>
        {
            mutation.Name("Mutation");
            mutation.Field("wait").Type<BooleanType>().Resolve(async context =>
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(context.RequestAborted);
                return true;
            });
        }));
    }

    private sealed class ShopContributor : IGraphQLSchemaContributor
    {
        public void Configure(HotChocolate.ISchemaBuilder schema) =>
            schema.AddType(new ObjectType(type => type.Name("Shop").Field("open").Type<BooleanType>().Resolve(true)));
    }

    // Fails once the types are put together, where the build of the plugin has ended.
    private sealed class FailingContributor : IGraphQLSchemaContributor
    {
        public bool Fails { get; set; }

        public void Configure(HotChocolate.ISchemaBuilder schema)
        {
            if (Fails)
            {
                schema.AddType(new ObjectType(type => type.Name("Note").Field("twice").Type<BooleanType>().Resolve(true)));
            }
        }
    }
}
