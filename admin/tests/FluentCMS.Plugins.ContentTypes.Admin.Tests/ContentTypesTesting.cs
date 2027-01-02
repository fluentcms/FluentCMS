using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop.Infrastructure;
using Shouldly;

namespace FluentCMS.Plugins.ContentTypes.Admin.Tests;

// The half's page with the admin's services it injects, on the components of the library in an interactive mode: the types of
// an instance in memory behind IManagementApi, and a caller who holds every permission of the half unless a test takes one.
public abstract class ContentTypesTestContext : BunitContext
{
    protected ContentTypesTestContext()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFluentCmsComponents();
        Services.AddLocalization();
        Services.AddSingleton<IManagementApi>(Server);
        Services.AddSingleton<IAdminSchema>(new FakeSchema());
        Services.AddSingleton<IAdminContext>(Context);
        Services.AddSingleton<IAnnouncer>(new FakeAnnouncer());
        Services.AddSingleton<IFlToastService>(Toasts);
        Services.AddSingleton<IAdminFormats>(new UtcFormats());
        var navigation = new FakeNavigation(this);
        Services.AddSingleton<NavigationManager>(navigation);
        JSInterop.AddInvocationHandler(new HistoryBack(navigation));
        Services.AddScoped<IAdminPluginServices, OwnServices>();
        Services.AddScoped<TypesInterop>();
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    internal FakeTypes Server { get; } = new();

    internal FakeContext Context { get; } = new();

    internal FakeToasts Toasts { get; } = new();

    protected NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    // The page at its address, once the types are read.
    protected IRenderedComponent<TypesPage> Open(string path)
    {
        Navigation.NavigateTo(path);
        var name = path.Split('?')[0].Split('/') is [_, var one] ? one : null;
        var cut = Render<TypesPage>(parameters => parameters.Add(page => page.Name, name));
        cut.WaitForAssertion(() => cut.FindAll("[role='status'] .fl-icon--spin").ShouldBeEmpty());
        cut.Settle();
        return cut;
    }

    protected static IElement Button<T>(IRenderedComponent<T> cut, string text)
        where T : IComponent
    {
        cut.Settle();
        return Buttons(cut).First(button => Said(button) == text || button.GetAttribute("aria-label") == text);
    }

    protected static bool HasButton<T>(IRenderedComponent<T> cut, string text)
        where T : IComponent
    {
        cut.Settle();
        return Buttons(cut).Any(button => Said(button) == text || button.GetAttribute("aria-label") == text);
    }

    // Finds an element and raises its event as one piece of the renderer's work, as a browser does. The answers of the server
    // render on another thread, such as the plan the field form asks for half a second after an input, and an element found
    // on this one during such a render keeps the handler the render replaces.
    protected static void Act<T>(IRenderedComponent<T> cut, Action act)
        where T : IComponent =>
        cut.InvokeAsync(act).GetAwaiter().GetResult();

    // The field drawer opens by the name of the field in its row.
    protected static void OpenField<T>(IRenderedComponent<T> cut, string id)
        where T : IComponent
    {
        cut.Settle();
        Act(cut, () => cut.Find($"#open-{id}").Click());
        cut.WaitForElement("#field-label");
        cut.Settle();
    }

    protected static void Rename<T>(IRenderedComponent<T> cut, string id, string label, string? name = null)
        where T : IComponent
    {
        OpenField(cut, id);
        Act(cut, () => cut.Find("#field-label").Input(label));
        if (name is not null)
        {
            cut.Settle();
            Act(cut, () => cut.Find("#field-name").Input(name));
        }

        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
    }

    // Opens the plan and waits until it is there.
    protected static IElement Review<T>(IRenderedComponent<T> cut, string button = "Review and save")
        where T : IComponent
    {
        Act(cut, () => Button(cut, button).Click());
        cut.WaitForAssertion(() => cut.Find("#plan").TextContent.ShouldNotContain("Counting the entries"));
        cut.Settle();
        return cut.Find("#plan");
    }

    private static IEnumerable<IElement> Buttons<T>(IRenderedComponent<T> cut)
        where T : IComponent => cut.FindAll("button, a.fl-button, .fl-menu__item");

    private static string Said(IElement button) => string.Join(' ', button.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private sealed class HistoryBack(FakeNavigation navigation) : JSRuntimeInvocationHandlerBase<IJSVoidResult>(call => call.Identifier == "history.back", isCatchAllHandler: false)
    {
        protected override Task<IJSVoidResult> HandleAsync(JSRuntimeInvocation invocation)
        {
            navigation.Back();
            return Task.FromResult<IJSVoidResult>(null!);
        }
    }

    // One host in the tests, whose half-scoped services are the test's.
    private sealed class OwnServices(IServiceProvider services) : IAdminPluginServices
    {
        public IServiceProvider ProviderOf(Type type) => services;

        public ValueTask<TService?> FindAsync<TService>(CancellationToken cancellationToken = default)
            where TService : class => ValueTask.FromResult<TService?>(null);
    }
}

internal sealed class FakeContext : IAdminContext, IAdminAccess
{
    public HashSet<string> Permissions { get; } = ["types.read", "types.manage", "types.delete", "types.import", "jobs.manage"];

    public bool ManagesRoles { get; set; } = true;

    public MeResponse? User => null;

    public MySiteInfo? Site => null;

    public string? ContentLocale => "en";

    public IAdminAccess Access => this;

    public event Action? Changed;

    public Task ReadSitesAsync(Guid? gone = null)
    {
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    // A grant in one site is no grant for the types, which every site shares.
    public bool Allows(string permission) => permission != "roles.manage" || ManagesRoles;

    public bool AllowsForInstance(string permission) => Permissions.Contains(permission);

    public bool AllowsForSomeResources(string permission) => true;

    public TypeAccessInfo? ForType(string type) => null;
}

internal sealed class FakeToasts : IFlToastService
{
    private readonly Lock _lock = new();

    private readonly List<FlToastMessage> _shown = [];

    // A copy, since the page shows a toast while a test reads them.
    public List<FlToastMessage> Shown
    {
        get
        {
            lock (_lock)
            {
                return [.. _shown];
            }
        }
    }

    public List<long> Dismissed { get; } = [];

    public IEnumerable<string> Titles => Shown.Select(toast => toast.Title);

    public long Show(FlToastMessage message)
    {
        lock (_lock)
        {
            _shown.Add(message);
            return _shown.Count;
        }
    }

    public bool Dismiss(long id)
    {
        Dismissed.Add(id);
        return true;
    }

    public bool Announce(string message, bool assertive = false) => false;
}

// That of bUnit leaves the renderer's work once a page has answered whether it is left, and changes the address and tells the
// page of it on another thread, in the middle of a render of the test. Here all of it is the renderer's work, as in a browser,
// whose history it has too.
internal sealed class FakeNavigation : NavigationManager
{
    private readonly BunitContext _context;
    private readonly List<(string Uri, string? State)> _history = [("http://localhost/", null)];
    private int _at;

    public FakeNavigation(BunitContext context)
    {
        _context = context;
        Initialize("http://localhost/", "http://localhost/");
    }

    protected override void NavigateToCore(string uri, NavigationOptions options) => _ = _context.Renderer.Dispatcher.InvokeAsync(async () =>
    {
        var target = ToAbsoluteUri(uri).ToString();
        if (await NotifyLocationChangingAsync(target, options.HistoryEntryState, isNavigationIntercepted: false))
        {
            if (!options.ReplaceHistoryEntry)
            {
                _history.RemoveRange(++_at, _history.Count - _at);
                _history.Add(default);
            }

            _history[_at] = (target, options.HistoryEntryState);
            Arrive();
        }
    });

    // The addresses of the entries, without that of the host.
    public IEnumerable<string> History => _history.Select(entry => ToBaseRelativePath(entry.Uri));

    // Where the page is among them.
    public int At => _at;

    // A browser goes back after the call, and not in it; a test that sets this says when.
    public Task Returns { get; set; } = Task.CompletedTask;

    public void Back() => _ = _context.Renderer.Dispatcher.InvokeAsync(async () =>
    {
        await Returns;
        Go(-1);
    });

    public void Go(int by) => _ = _context.Renderer.Dispatcher.InvokeAsync(async () =>
    {
        var (target, state) = _history[_at + by];
        if (await NotifyLocationChangingAsync(target, state, isNavigationIntercepted: false))
        {
            _at += by;
            Arrive();
        }
    });

    private void Arrive()
    {
        (Uri, HistoryEntryState) = _history[_at];
        NotifyLocationChanged(isInterceptedLink: false);
    }

    protected override void SetNavigationLockState(bool value)
    {
    }
}

internal sealed class FakeAnnouncer : IAnnouncer
{
    public void Announce(string message, AnnouncementPoliteness politeness = AnnouncementPoliteness.Polite)
    {
    }
}

internal sealed class FakeSchema : IAdminSchema
{
    public string TypeLabel(SchemaTypeDescription type) => type.DisplayName ?? type.Name;

    public Task<SchemaDescription> GetSchemaAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new SchemaDescription { Types = [], Components = [], Blocks = [] });
}

// The routes of the content types plugin as the server answers them, over types in memory. A write names the version of all
// definitions and moves it, else it is refused with FCMS1225; a new field gets an id. What a plan says is given by the test.
internal sealed class FakeTypes : IManagementApi
{
    private static readonly string[] FieldTypes = ["text", "longText", "richText", "slug", "email", "url", "integer", "decimal", "boolean", "date", "dateTime", "select", "relation", "media", "component", "blocks", "json"];

    private readonly Lock _lock = new();

    private readonly List<ApiRequest> _requests = [];

    private int ids;

    public long Version { get; private set; } = 1;

    public List<StoredType> Types { get; } = [];

    // A copy, since the page sends requests while a test reads them.
    public List<ApiRequest> Requests
    {
        get
        {
            lock (_lock)
            {
                return [.. _requests];
            }
        }
    }

    // What a plugin's field types say of themselves, besides those of the host.
    public List<JsonObject> PluginFieldTypes { get; } = [];

    public JsonArray Deletions { get; } = [];

    public JsonArray PlannedChanges { get; } = [];

    public JsonArray PlannedProblems { get; } = [];

    public Func<ApiRequest, ApiProblemException?>? Refuse { get; set; }

    // Holds the answers of writes until it is set.
    public TaskCompletionSource? Holds { get; set; }

    // Holds the answers of plans until it is set.
    public TaskCompletionSource? HoldsPlan { get; set; }

    // Entries that hold a value of a field, by its id.
    public Dictionary<string, long> Values { get; } = [];

    public IEnumerable<ApiRequest> Writes => Requests.Where(request => request.Method != HttpMethod.Get && request.Path != "types/plan");

    public IEnumerable<JsonObject> Plans => Requests.Where(request => request.Path == "types/plan").Select(request => request.Body!.AsObject());

    public StoredType Add(string kind, string name, string displayName, long entries = 0, params JsonObject[] fields)
    {
        var type = new StoredType(kind, new JsonObject { ["name"] = name, ["id"] = $"type-{name}", ["displayName"] = displayName, ["fields"] = new JsonArray([.. fields]) }) { Entries = entries };
        Types.Add(type);
        return type;
    }

    public static JsonObject Field(string name, string type = "text", string? label = null) =>
        new() { ["name"] = name, ["type"] = type, ["id"] = $"f-{name}", ["display"] = new JsonObject { ["label"] = label ?? char.ToUpperInvariant(name[0]) + name[1..] } };

    // A change made elsewhere meanwhile.
    public void ChangeElsewhere(Action change)
    {
        lock (_lock)
        {
            change();
            Version++;
        }
    }

    public static ApiProblemException Problem(int status, string code, string message) =>
        new(new ApiProblem { Status = status, Code = code, Detail = message, Errors = [] });

    public async Task<ApiResponse<T>> SendAsync<T>(ApiRequest request, JsonTypeInfo<T> answer, CancellationToken cancellationToken)
    {
        var (holds, holdsPlan) = (Holds, HoldsPlan);
        await Task.Yield();
        if (holds is { } held && request.Method != HttpMethod.Get && request.Path != "types/plan")
        {
            await held.Task;
        }

        if (holdsPlan is { } plan && request.Path == "types/plan")
        {
            await plan.Task;
        }

        lock (_lock)
        {
            _requests.Add(request);
            return Refuse?.Invoke(request) is { } refused
                ? throw refused
                : new ApiResponse<T>(HttpStatusCode.OK, null, Answer(request).Deserialize(answer)!);
        }
    }

    public Task<ApiResponse> SendAsync(ApiRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    private JsonObject Answer(ApiRequest request)
    {
        var parts = request.Path.Split('?', 2);
        var query = (parts.Length > 1 ? parts[1] : "").Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => pair[1]);
        var body = request.Body as JsonObject;
        var segments = parts[0].Split('/');
        StoredType Named(string name)
        {
            var found = Types.Where(type => type.Name == name && (!query.TryGetValue("kind", out var kind) || kind == type.Kind)).ToList();
            return found.Count == 1 ? found[0] : throw (found.Count == 0 ? Problem(404, "FCMS1904", "There is no such type.") : Problem(400, "FCMS1903", "Send the kind."));
        }


        switch (request.Method.Method, segments)
        {
            case ("GET", ["types"]):
                return new JsonObject
                {
                    ["version"] = Version,
                    ["limits"] = new JsonObject { ["types"] = Limit(Types.Count(type => type.Runtime), 100), ["maxFieldsPerType"] = 100, ["maxIndexedFieldsPerType"] = 20, ["maxPatternLength"] = 500, ["maxEntryBytes"] = 1048576 },
                    ["items"] = new JsonArray([.. Types.Select(Summary)]),
                };
            case ("GET", ["schema", "field-types"]):
                return new JsonObject { ["items"] = new JsonArray([.. FieldTypes.Select(name => new JsonObject { ["name"] = name, ["supportsMultiple"] = name is "select" or "media" or "component", ["acceptsAnySetting"] = false, ["settings"] = new JsonArray() }), .. PluginFieldTypes.Select(type => type.DeepClone())]) };
            case ("GET", ["types", "deletions"]):
                return new JsonObject { ["items"] = Deletions.DeepClone() };
            case ("GET", ["types", "export"]):
                return Export();
            case ("POST", ["types", "plan"]):
                return new JsonObject { ["version"] = Version, ["changes"] = PlannedChanges.DeepClone(), ["problems"] = PlannedProblems.DeepClone() };
            case ("GET", ["types", var name, "detail"]):
                return Detail(Named(name));
            case ("GET", ["types", var name, "entries"]):
                return new JsonObject { ["entries"] = Named(name).Entries };
            case ("GET", ["types", var name, "fields", var id, "entries"]):
                return new JsonObject { ["entries"] = Values.GetValueOrDefault(id) };
        }

        var version = body?["version"]?.GetValue<long>() ?? long.Parse(query["version"], CultureInfo.InvariantCulture);
        if (version != Version)
        {
            throw Problem(409, "FCMS1225", "The definitions were changed.");
        }

        Version++;
        switch (request.Method.Method, segments)
        {
            case ("POST", ["types"]):
                return Changed(Take(body!, null));
            case ("PATCH", ["types", var name]):
                return Changed(Take(body!, Named(name)));
            case ("POST", ["types", "import"]):
                var (kind, sent) = Sent(body!);
                var isNew = Types.All(type => type.Name != (string)sent["name"]!);
                Take(body!, Types.FirstOrDefault(type => type.Name == (string)sent["name"]!));
                return new JsonObject { ["version"] = Version, ["definitions"] = Export(), ["changes"] = new JsonArray(new JsonObject { ["kind"] = isNew ? "typeAdded" : "fieldChanged", ["typeKind"] = kind, ["type"] = (string)sent["name"]! }) };
            case ("POST", ["types", var name, var action]) when action is "retire" or "restore":
                var type = Named(name);
                type.Retired = action == "retire";
                return Changed(type);
            case ("POST", ["types", var name, "fields", var id, var action]):
                var field = Named(name).Fields.Single(field => (string)field["id"]! == id);
                if (action == "retire")
                {
                    field["retired"] = true;
                }
                else
                {
                    field.Remove("retired");
                }

                return Changed(Named(name));
            case ("DELETE", ["types", var name]):
                var gone = Named(name);
                if (gone.Entries > 0 && query.GetValueOrDefault("confirm") != name)
                {
                    throw Problem(409, "FCMS1913", "Send the name of the type.");
                }

                gone.Purging = true;
                return Queued(gone.Id, name, gone, null);
            case ("DELETE", ["types", var name, "fields", var id]):
                var of = Named(name);
                var fields = of.Definition["fields"]!.AsArray();
                fields.Remove(fields.FirstOrDefault(field => (string)field!["id"]! == id));
                return Queued(id, null, of, id);
            default:
                throw new InvalidOperationException($"No answer for {request.Method} {request.Path}.");
        }
    }

    private JsonObject Queued(string id, string? name, StoredType type, string? field)
    {
        var job = Guid.NewGuid();
        Deletions.Add(new JsonObject { ["typeId"] = type.Id, ["type"] = type.Name, ["kind"] = type.Kind, ["fieldId"] = field, ["field"] = field?[2..], ["state"] = "waiting", ["jobId"] = job });
        return new JsonObject { ["version"] = Version, ["id"] = id, ["name"] = name, ["entries"] = type.Entries, ["jobId"] = job };
    }

    private static (string Kind, JsonObject Type) Sent(JsonObject body)
    {
        var (key, list) = body["definitions"]!.AsObject().Single();
        return (key switch { "collections" => "collection", "singletons" => "singleton", "components" => "component", _ => "block" }, list!.AsArray().Single()!.AsObject());
    }

    private StoredType Take(JsonObject body, StoredType? current)
    {
        var (kind, sent) = Sent(body);
        var definition = sent.DeepClone().AsObject();
        definition["id"] ??= $"type-{++ids}";
        foreach (var field in definition["fields"]!.AsArray().OfType<JsonObject>())
        {
            field["id"] ??= $"f-{++ids}";
        }

        if (current is null)
        {
            Types.Add(current = new StoredType(kind, definition));
        }
        else
        {
            // What is left out stays, as a retired field does.
            foreach (var kept in current.Fields.Where(field => definition["fields"]!.AsArray().All(other => (string)other!["id"]! != (string)field["id"]!)).ToList())
            {
                definition["fields"]!.AsArray().Add(kept.DeepClone());
            }

            current.Definition = definition;
        }

        return current;
    }

    private JsonObject Export()
    {
        var made = new JsonObject();
        foreach (var kind in Types.Where(type => type.Runtime).GroupBy(type => type.Kind))
        {
            made[Key(kind.Key)] = new JsonArray([.. kind.Select(type => type.Definition.DeepClone())]);
        }

        return made;
    }

    private JsonObject Changed(StoredType type) => new() { ["version"] = Version, ["type"] = Detail(type), ["changes"] = new JsonArray() };

    private JsonObject Summary(StoredType type) => new()
    {
        ["name"] = type.Name,
        ["kind"] = type.Kind,
        ["origin"] = type.Runtime ? "runtime" : "host",
        ["id"] = type.Runtime ? type.Id : null,
        ["displayName"] = type.Definition["displayName"]?.DeepClone(),
        ["retired"] = type.Retired || type.Purging,
        ["purging"] = type.Purging,
        ["fields"] = type.Fields.Count(field => field["retired"] is null),
        ["retiredFields"] = type.Fields.Count(field => field["retired"] is not null),
        ["entries"] = type.Runtime && type.Kind is "collection" or "singleton" ? type.Entries : null,
        ["heldBy"] = type.Kind is "component" or "block" ? type.UsedBy.Count : null,
    };

    private JsonObject Detail(StoredType type) => new()
    {
        ["version"] = Version,
        ["updatedAt"] = "2026-12-30T09:00:00+00:00",
        ["building"] = new JsonArray([.. type.Building.Select(id => (JsonNode)id)]),
        ["updatedBy"] = new JsonObject { ["id"] = Guid.Empty, ["name"] = "Tomas Novak" },
        ["name"] = type.Name,
        ["kind"] = type.Kind,
        ["origin"] = type.Runtime ? "runtime" : "host",
        ["id"] = type.Runtime ? type.Id : null,
        ["retired"] = type.Retired || type.Purging,
        ["purging"] = type.Purging,
        ["definitions"] = new JsonObject { [Key(type.Kind)] = new JsonArray(type.Definition.DeepClone()) },
        ["entries"] = type.Kind is "collection" or "singleton" ? new JsonObject { ["total"] = type.Entries, ["site"] = new JsonObject { ["published"] = type.Entries, ["drafts"] = 0, ["trash"] = 0 } } : type.Kind == "block" ? new JsonObject { ["total"] = type.Entries } : null,
        ["usedBy"] = type.UsedBy.DeepClone(),
        ["limits"] = new JsonObject { ["types"] = Limit(1, 100), ["fields"] = Limit(type.Fields.Count(), 100), ["indexedFields"] = Limit(0, 20), ["maxPatternLength"] = 500, ["maxEntryBytes"] = 1048576 },
    };

    private static JsonObject Limit(int used, int max) => new() { ["used"] = used, ["max"] = max };

    private static string Key(string kind) => kind + "s";
}

internal sealed class StoredType(string kind, JsonObject definition)
{
    public string Kind { get; } = kind;

    public JsonObject Definition { get; set; } = definition;

    public bool Runtime { get; init; } = true;

    public bool Retired { get; set; }

    public bool Purging { get; set; }

    public long Entries { get; set; }

    public JsonArray UsedBy { get; } = [];

    public List<string> Building { get; } = [];

    public string Name => (string)Definition["name"]!;

    public string Id => (string)Definition["id"]!;

    public IEnumerable<JsonObject> Fields => Definition["fields"]!.AsArray().OfType<JsonObject>();
}

// The user's formats as the shell gives them, in UTC and a pattern of no culture, so that a test tells a moment the page
// wrote through the contract from one it wrote by itself.
internal sealed class UtcFormats : IAdminFormats
{
    public string TimeZoneId => "UTC";

    public string FormatDate(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string FormatTime(DateTimeOffset value) => value.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);

    public string FormatDateTime(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public string FormatNumber(decimal value, int? decimals = null) => value.ToString(CultureInfo.InvariantCulture);
}
