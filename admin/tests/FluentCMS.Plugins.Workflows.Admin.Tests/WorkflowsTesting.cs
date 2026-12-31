using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Bunit;
using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Plugins;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Plugins.Workflows.Admin.Tests;

// The components of the half with the admin's services they inject and the half's own, as its Configure adds them. The
// server answers JSON as the plugin writes it, so the records of the half are read as in the app.
public abstract class WorkflowsTestContext : BunitContext
{
    internal static readonly Guid Elena = new("0193a1b2-0000-7000-8000-000000000001");
    internal static readonly Guid Ada = new("0193a1b2-0000-7000-8000-000000000002");
    internal static readonly Guid Jonas = new("0193a1b2-0000-7000-8000-000000000003");
    internal static readonly Guid Entry = new("0193a1b2-0000-7000-8000-0000000000e1");
    internal static readonly DateTimeOffset Now = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    protected WorkflowsTestContext()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFluentCmsComponents();
        Services.AddLocalization();
        Services.AddSingleton<TimeProvider>(new FixedTime());
        Services.AddSingleton<IManagementApi>(Server);
        Services.AddSingleton<IAdminSchema>(Schema);
        Services.AddSingleton<IAdminContext>(Admin);
        Services.AddSingleton<IAdminFormats>(new FakeFormats());
        Services.AddSingleton<IFlToastService>(Toasts);
        Services.AddSingleton<IUnsavedChanges>(Unsaved);
        Services.AddSingleton<IAdminPluginServices>(provider => new HalfServices(provider));
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        Server.Answers["GET workflows"] = _ => """{ "items": [WORKFLOW] }""".Replace("WORKFLOW", Editorial, StringComparison.Ordinal);
    }

    internal const string Stages = """
        "stages": [
          { "name": "draft", "displayName": "Draft", "requiredForPublish": false },
          { "name": "review", "displayName": "In review", "requiredForPublish": false },
          { "name": "approved", "displayName": "Approved", "requiredForPublish": true }
        ]
        """;

    internal const string Submit = """{ "name": "submit", "from": "draft", "to": "review", "commentRequired": false, "fourEyes": false, "allowAgents": true }""";
    internal const string Approve = """{ "name": "approve", "from": "review", "to": "approved", "commentRequired": false, "fourEyes": true, "allowAgents": false }""";
    internal const string Reject = """{ "name": "reject", "from": "review", "to": "draft", "commentRequired": true, "fourEyes": false, "allowAgents": false }""";

    internal const string Editorial = $$"""
        { "name": "editorial", "displayName": "Editorial review", {{Stages}}, "transitions": [{{Submit}}, {{Approve}}, {{Reject}}], "onEdit": "draft", "types": ["article"] }
        """;

    internal FakeServer Server { get; } = new();

    internal FakeSchema Schema { get; } = new();

    internal FakeAdminContext Admin { get; } = new();

    internal FakeToasts Toasts { get; } = new();

    internal FakeUnsavedChanges Unsaved { get; } = new();

    internal static SchemaTypeDescription Article => FakeSchema.Types[0];

    internal static ApiProblemException Problem(int status, string code, string? path = null) =>
        new(new ApiProblem { Status = status, Code = code, Errors = path is null ? [] : [new ApiProblemError { Code = code, Path = path, Message = code }] });

    // The read of an entry. History holds the newest first, and is of the workflow the type has unless the entry never entered it.
    internal static string EntryRead(string stage, string transitions = "", string assignees = "", string history = "", int version = 3, bool stale = false, string? enteredBy = "Jonas Weber", bool entered = true, string secondPerson = "", bool mayAssign = true) => $$"""
        {
          "type": "article", "entryId": "{{Entry}}", "locale": "en", "version": {{version}}, "workflow": "editorial",
          "stage": { "name": "{{stage}}", "displayName": "{{(stage == "review" ? "In review" : stage == "draft" ? "Draft" : "Approved")}}", "requiredForPublish": {{(stage == "approved" ? "true" : "false")}} },
          "enteredVersion": {{(history.Length == 0 || !entered ? "null" : "3")}}, "stale": {{(stale ? "true" : "false")}}, "enteredAt": "2026-12-02T08:50:00Z",
          "enteredBy": {{(enteredBy is null || history.Length == 0 || !entered ? "null" : $$"""{ "kind": "adminUser", "id": "{{Jonas}}", "name": "{{enteredBy}}" }""")}},
          "transitions": [{{transitions}}], "needsSecondPerson": [{{secondPerson}}], "mayAssign": {{(mayAssign ? "true" : "false")}}, "tasks": [], "assignees": [{{assignees}}], "history": [{{history}}],
          "gate": { "open": false, "code": "FCMS1820", "message": "The draft needs a review.", "canBypass": false }
        }
        """;

    internal static string Assignee(Guid id, string name) => $$"""{ "id": "{{id}}", "name": "{{name}}", "assignedAt": "2026-12-02T08:50:00Z" }""";

    internal static string Move(string? transition, string from, string to, string by = "Jonas Weber", string origin = "admin", int version = 3, string? comment = null, string workflow = "editorial") => $$"""
        {
          "id": "{{Guid.NewGuid()}}", "workflow": "{{workflow}}", "transition": {{Text(transition)}}, "from": "{{from}}", "to": "{{to}}", "version": {{version}},
          "actor": { "kind": "{{(by == "System" ? "system" : "adminUser")}}", "id": "{{(by == "Elena Marsh" ? Elena : Jonas)}}", "name": "{{by}}" }, "origin": "{{origin}}",
          "clientId": {{(origin == "mcp" ? "\"content-agent\"" : "null")}}, "comment": {{Text(comment)}}, "occurredAt": "2026-12-02T08:50:00Z"
        }
        """;

    internal static string QueueItem(int number, string assignees = "") => $$"""
        {
          "type": "article", "entryId": "0193a1b2-0000-7000-8000-{{number:D12}}", "locale": "en", "readLocale": "en", "version": 2, "label": "Entry {{number}}", "workflow": "editorial",
          "stage": { "name": "review", "displayName": "In review", "requiredForPublish": false }, "enteredAt": "2026-11-29T08:00:00Z", "enteredBy": null, "assignees": [{{assignees}}]
        }
        """;

    internal static string Page(string? next, params string[] items) => $$"""{ "items": [{{string.Join(",", items)}}], "nextCursor": {{Text(next)}} }""";

    private static string Text(string? value) => value is null ? "null" : JsonValue.Create(value).ToJsonString();

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class HalfServices(IServiceProvider app) : IAdminPluginServices
    {
        private readonly ServiceProvider provider = Provider(app);

        public IServiceProvider ProviderOf(Type type) => provider;

        public ValueTask<TService?> FindAsync<TService>(CancellationToken cancellationToken = default)
            where TService : class => ValueTask.FromResult<TService?>(null);

        private static ServiceProvider Provider(IServiceProvider app)
        {
            var services = new ServiceCollection()
                .AddSingleton(app.GetRequiredService<IManagementApi>())
                .AddSingleton(app.GetRequiredService<IAdminContext>())
                .AddSingleton(app.GetRequiredService<Microsoft.JSInterop.IJSRuntime>());
            new WorkflowsAdminPlugin().Configure(new Builder(services));
            return services.BuildServiceProvider();
        }
    }

    private sealed class Builder(IServiceCollection services) : IAdminPluginBuilder
    {
        public string Name => "workflows";

        public IServiceCollection Services => services;

        public FluentCMS.Admin.Lists.ListFilterRegistry Filters { get; } = new();
    }

    private sealed class FakeFormats : IAdminFormats
    {
        public string TimeZoneId => "UTC";

        public string FormatDate(DateTimeOffset value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public string FormatTime(DateTimeOffset value) => value.ToString("HH:mm", CultureInfo.InvariantCulture);

        public string FormatDateTime(DateTimeOffset value) => value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        public string FormatNumber(decimal value, int? decimals = null) => value.ToString(CultureInfo.InvariantCulture);
    }
}

internal sealed class FakeSchema : IAdminSchema
{
    public static IReadOnlyList<SchemaTypeDescription> Types { get; } = [Type("article", "Article"), Type("page", "Page"), Type("tag", "Tag", "global")];

    public Exception? Failure { get; set; }

    public string TypeLabel(SchemaTypeDescription type) => type.DisplayName ?? type.Name;

    public Task<SchemaDescription> GetSchemaAsync(CancellationToken cancellationToken = default) =>
        Failure is { } failure ? Task.FromException<SchemaDescription>(failure) : Task.FromResult(new SchemaDescription { Types = Types, Components = [], Blocks = [] });

    private static SchemaTypeDescription Type(string name, string label, string? scope = null) => new()
    {
        Name = name,
        Kind = "collection",
        DisplayName = label,
        Localized = true,
        Scope = scope,
        Fields = [new SchemaFieldDescription { Name = "title", Type = "text", Validation = new FieldValidationDescription() }],
    };
}

internal sealed class FakeAdminContext : IAdminContext, IAdminAccess
{
    public MeResponse? User { get; } = new() { Kind = "adminUser", Id = WorkflowsTestContext.Elena, Name = "Elena Marsh", Email = "elena@example.com" };

    public MySiteInfo? Site => null;

    public string? ContentLocale => "en";

    public IAdminAccess Access => this;

    public HashSet<string> Held { get; } = ["workflows.editorial.submit", "workflows.editorial.approve", "workflows.editorial.reject", "workflows.editorial.assign", "settings.workflows.manage"];

    public bool Instance { get; set; } = true;

    public event Action? Changed;

    public bool Allows(string permission) => Held.Contains(permission);

    public bool AllowsForInstance(string permission) => Instance && Allows(permission);

    public bool AllowsForSomeResources(string permission) => Allows(permission);

    public TypeAccessInfo? ForType(string type) => null;

    public Task ReadSitesAsync(Guid? gone = null)
    {
        Changed?.Invoke();
        return Task.CompletedTask;
    }
}

// The admin's guard: whether leaving would ask, and whether a closed tab would, which asks while a form is tracked.
internal sealed class FakeUnsavedChanges : IUnsavedChanges
{
    private readonly List<Tracked> tracked = [];

    public bool Asks => tracked.Exists(form => form.IsChanged());

    public int Count => tracked.Count;

    public IDisposable Track(Func<bool> isChanged)
    {
        var form = new Tracked(this, isChanged);
        tracked.Add(form);
        return form;
    }

    private sealed class Tracked(FakeUnsavedChanges owner, Func<bool> isChanged) : IDisposable
    {
        public Func<bool> IsChanged => isChanged;

        public void Dispose() => owner.tracked.Remove(this);
    }
}

internal sealed class FakeToasts : IFlToastService
{
    public List<FlToastMessage> Shown { get; } = [];

    public long Show(FlToastMessage message)
    {
        Shown.Add(message);
        return Shown.Count;
    }

    public bool Dismiss(long id) => false;

    public bool Announce(string message, bool assertive = false) => false;
}

// Answers by method and path without its query. An answer may throw the problem of the server.
internal sealed class FakeServer : IManagementApi
{
    public Dictionary<string, Func<ApiRequest, string>> Answers { get; } = new(StringComparer.Ordinal);

    public List<ApiRequest> Requests { get; } = [];

    // Answers wait for the task of their route.
    public Dictionary<string, Task> Holds { get; } = new(StringComparer.Ordinal);

    public IEnumerable<string> Calls(string to) => Requests.Where(request => Route(request) == to).Select(request => request.Path);

    public JsonNode? Body(string to) => Requests.Last(request => Route(request) == to).Body;

    public async Task<ApiResponse<T>> SendAsync<T>(ApiRequest request, JsonTypeInfo<T> answer, CancellationToken cancellationToken) =>
        new(HttpStatusCode.OK, null, JsonSerializer.Deserialize(await AnswerAsync(request), answer)!);

    public async Task<ApiResponse> SendAsync(ApiRequest request, CancellationToken cancellationToken)
    {
        await AnswerAsync(request);
        return new ApiResponse(HttpStatusCode.NoContent, null);
    }

    private async Task<string> AnswerAsync(ApiRequest request)
    {
        await Task.Yield();
        Requests.Add(request);
        if (Holds.TryGetValue(Route(request), out var hold))
        {
            await hold;
        }

        return Answers.TryGetValue(Route(request), out var answer) ? answer(request) : throw new HttpRequestException($"No answer for {Route(request)}.");
    }

    private static string Route(ApiRequest request) => $"{request.Method} {request.Path.Split('?')[0]}";
}
