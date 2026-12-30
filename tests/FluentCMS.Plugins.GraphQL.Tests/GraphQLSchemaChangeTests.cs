using FluentCMS.Core.Authorization;
using FluentCMS.Testing;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types;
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
