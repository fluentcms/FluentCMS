using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Plugins.Mcp.Admin.Tests;

// The half's pages with the services they inject: the MCP routes, the roles and the activity log in memory behind
// IManagementApi, the schema of the site, the caller's access, and toasts that keep what they were shown.
public abstract class McpTestContext : BunitContext
{
    internal static readonly Guid Editor = new("0193a1b2-0000-7000-8000-00000000b001");
    internal static readonly Guid Reader = new("0193a1b2-0000-7000-8000-00000000b002");
    internal static readonly Guid SiteRole = new("0193a1b2-0000-7000-8000-00000000b003");

    protected McpTestContext()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFluentCmsComponents();
        Services.AddLocalization();
        Services.AddSingleton<IFlToastService>(Toasts);
        Services.AddSingleton<IManagementApi>(Server);
        Services.AddSingleton<IAdminContext>(Admin);
        Services.AddSingleton<IAdminSchema>(Schema);
        Services.AddSingleton<IAdminFormats>(new UtcFormats());
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    internal FakeMcp Server { get; } = new();

    internal FakeSchema Schema { get; } = new();

    internal FakeAdminContext Admin { get; } = new();

    internal FakeToasts Toasts { get; } = new();

    protected static IElement Button(IElement scope, string name) =>
        scope.QuerySelectorAll("button, a.fl-button").Single(button => (button.GetAttribute("aria-label") ?? button.TextContent.Trim()) == name);

    // The helpers that take the page settle it first, and a scope is read from a settled page.
    protected static IElement Button<T>(IRenderedComponent<T> cut, string name)
        where T : IComponent
    {
        cut.Settle();
        return Button(cut.Find(".fl-app-shell__page"), name);
    }

    protected static IElement Dialog<T>(IRenderedComponent<T> cut, string id)
        where T : IComponent
    {
        cut.Settle();
        return cut.Find($"#{id}");
    }

    // The control a label names, inside a scope.
    protected static IElement Field(IElement scope, string label)
    {
        var found = scope.QuerySelectorAll("label").Last(element => element.TextContent.Trim().TrimEnd('*').TrimEnd() == label);
        return scope.QuerySelector("#" + found.GetAttribute("for"))!;
    }

    // The menu item of a row's menu, by its text.
    protected static IElement MenuItem<T>(IRenderedComponent<T> cut, string menu, string text)
        where T : IComponent
    {
        cut.Settle();
        return cut.Find($"#{menu}").QuerySelectorAll("[role=menuitem]").Single(item => item.TextContent.Trim() == text);
    }

    internal static ApiProblemException Problem(int status, string code, string? path = null) =>
        new(new ApiProblem { Status = status, Code = code, Errors = path is null ? [] : [new ApiProblemError { Path = path, Code = code, Message = "Refused." }] });
}

internal sealed class FakeToasts : IFlToastService
{
    public List<FlToastMessage> Shown { get; } = [];

    public IEnumerable<string> Titles => Shown.Select(toast => toast.Title ?? string.Empty);

    public long Show(FlToastMessage message)
    {
        Shown.Add(message);
        return Shown.Count;
    }

    public bool Dismiss(long id) => false;

    public bool Announce(string message, bool assertive = false) => false;
}

// What the caller holds: every permission, unless the test takes one away, in the site or for the instance.
internal sealed class FakeAdminContext : IAdminContext, IAdminAccess
{
    public MeResponse? User => null;

    public MySiteInfo? Site => null;

    public string? ContentLocale => "en";

    public IAdminAccess Access => this;

    public HashSet<string> Denied { get; } = new(StringComparer.Ordinal);

    public HashSet<string> SiteOnly { get; } = new(StringComparer.Ordinal);

    public event Action? Changed;

    public bool Allows(string permission) => !Denied.Contains(permission);

    public bool AllowsForInstance(string permission) => Allows(permission) && !SiteOnly.Contains(permission);

    public bool AllowsForSomeResources(string permission) => Allows(permission);

    public TypeAccessInfo? ForType(string type) => null;

    public Task ReadSitesAsync(Guid? gone = null)
    {
        Changed?.Invoke();
        return Task.CompletedTask;
    }
}

internal sealed class FakeSchema : IAdminSchema
{
    // The app's ContentType.{name} texts the shell would read, by type name.
    public Dictionary<string, string> AppTexts { get; } = new(StringComparer.Ordinal);

    public string TypeLabel(SchemaTypeDescription type) =>
        AppTexts.TryGetValue(type.Name, out var text) ? text
            : !string.IsNullOrWhiteSpace(type.DisplayName) ? type.DisplayName
            : Readable(type.Name);

    // As AdminLabels.Readable of the shell: the words of a kebab-case name, trimmed, with a capital first letter.
    private static string Readable(string name) =>
        name.Replace('-', ' ').Trim() is { Length: > 0 } words ? char.ToUpperInvariant(words[0]) + words[1..] : name;

    public Task<SchemaDescription> GetSchemaAsync(CancellationToken cancellationToken = default) => Task.FromResult(new SchemaDescription
    {
        Types = [Type("article", "Article"), Type("product", null)],
        Components = [],
        Blocks = [],
    });

    private static SchemaTypeDescription Type(string name, string? displayName) =>
        new() { Name = name, Kind = "collection", DisplayName = displayName, Fields = [] };
}

// The routes of the half as the server answers them, over clients, roles, instructions, prompts and activity rows in memory.
// A text and a prompt have a version that each save moves on, which a save needs as If-Match (428 without, 412 when another);
// a text not written is at 0.
internal sealed class FakeMcp : IManagementApi
{
    public List<JsonObject> Clients { get; } = [];

    public List<JsonObject> Instructions { get; } = [];

    public List<JsonObject> Prompts { get; } = [];

    public List<JsonObject> Activity { get; } = [];

    public List<ApiRequest> Requests { get; } = [];

    // Answers a request with a problem instead, when it gives one.
    public Func<ApiRequest, ApiProblemException?>? Refuse { get; set; }

    // Roles deleted meanwhile: no longer read, and refused with FCMS1606 when sent.
    public HashSet<Guid> DeletedRoles { get; } = [];

    public IEnumerable<string> Writes => Requests.Where(request => request.Method != HttpMethod.Get).Select(request => $"{request.Method} {request.Path}");

    public Guid AddClient(string name, string status, Guid? role = null)
    {
        var id = Guid.NewGuid();
        Clients.Add(new JsonObject
        {
            ["id"] = id,
            ["clientId"] = "mcp_" + id.ToString("N")[..8],
            ["name"] = name,
            ["status"] = status,
            ["roleId"] = role,
            ["roleName"] = role is { } known ? RoleName(known) : null,
            ["redirectUris"] = new JsonArray("http://127.0.0.1:33418/callback"),
            ["registeredAt"] = "2026-11-20T08:00:00+00:00",
            ["lastActivityAt"] = null,
        });
        return id;
    }

    public void AddInstruction(string? type, string text, bool orphaned = false, int version = 1) =>
        Instructions.Add(new JsonObject { ["type"] = type, ["text"] = text, ["orphaned"] = orphaned, ["updatedAt"] = "2026-11-21T09:00:00+00:00", ["updatedBy"] = Guid.Empty, ["version"] = version });

    // A save made elsewhere, as by another user: the text or the template changes and the version moves on.
    public void ChangeInstructionElsewhere(string? type, string text)
    {
        var row = Instructions.First(row => (string?)row["type"] == type);
        (row["text"], row["version"]) = (text, (int)row["version"]! + 1);
    }

    public void ChangePromptElsewhere(Guid id, string template)
    {
        var prompt = Prompts.First(prompt => (Guid)prompt["id"]! == id);
        (prompt["template"], prompt["version"]) = (template, (int)prompt["version"]! + 1);
    }

    public Guid AddPrompt(string name, string template, params string[] arguments)
    {
        var id = Guid.NewGuid();
        Prompts.Add(Prompt(id, new JsonObject
        {
            ["name"] = name,
            ["title"] = null,
            ["description"] = null,
            ["arguments"] = new JsonArray([.. arguments.Select(argument => (JsonNode)new JsonObject { ["name"] = argument, ["description"] = null, ["required"] = true })]),
            ["template"] = template,
        }));
        return id;
    }

    public void AddActivity(int count)
    {
        for (var index = 0; index < count; index++)
        {
            Activity.Add(new JsonObject
            {
                ["id"] = Guid.NewGuid(),
                ["occurredAt"] = "2026-11-21T09:00:00+00:00",
                ["actorName"] = "Ada",
                ["clientId"] = "mcp_desk",
                ["action"] = "content.created",
                ["targetType"] = "article",
                ["targetId"] = index.ToString(CultureInfo.InvariantCulture),
                ["targetLabel"] = $"Entry {index + 1}",
                ["locale"] = "en",
                ["origin"] = "mcp",
            });
        }
    }

    public JsonObject Client(Guid id) => Clients.First(client => (Guid)client["id"]! == id);

    public async Task<ApiResponse<T>> SendAsync<T>(ApiRequest request, JsonTypeInfo<T> answer, CancellationToken cancellationToken)
    {
        await Task.Yield();
        return new ApiResponse<T>(HttpStatusCode.OK, null, Answer(request).Deserialize(answer)!);
    }

    public async Task<ApiResponse> SendAsync(ApiRequest request, CancellationToken cancellationToken)
    {
        await Task.Yield();
        Answer(request);
        return new ApiResponse(HttpStatusCode.NoContent, null);
    }

    private static string RoleName(Guid role) => role == McpTestContext.Editor ? "Editor" : role == McpTestContext.Reader ? "Reader" : "Shop editor";

    private JsonNode Answer(ApiRequest request)
    {
        Requests.Add(request);
        if (Refuse?.Invoke(request) is { } refused)
        {
            throw refused;
        }

        var (path, query) = request.Path.Split('?') is [var before, var after] ? (before, after) : (request.Path, string.Empty);
        var segments = path.Split('/').Select(Uri.UnescapeDataString).ToArray();
        return (request.Method.Method, segments) switch
        {
            ("GET", ["roles"]) => Items(new JsonNode[]
            {
                new JsonObject { ["id"] = McpTestContext.Editor, ["siteId"] = null, ["name"] = "Editor" },
                new JsonObject { ["id"] = McpTestContext.Reader, ["siteId"] = null, ["name"] = "Reader" },
                new JsonObject { ["id"] = McpTestContext.SiteRole, ["siteId"] = Guid.NewGuid(), ["name"] = "Shop editor" },
            }.Where(role => !DeletedRoles.Contains((Guid)role["id"]!))),
            ("GET", ["mcp", "clients"]) => Items(Clients),
            ("POST", ["mcp", "clients"]) => Register(request.Body!),
            ("POST", ["mcp", "clients", var id, "approve"]) => SetRole(Guid.Parse(id), request.Body!, "pending"),
            ("PUT", ["mcp", "clients", var id, "role"]) => SetRole(Guid.Parse(id), request.Body!, "approved"),
            ("POST", ["mcp", "clients", var id, "reject"]) => Reject(Guid.Parse(id)),
            ("DELETE", ["mcp", "clients", var id]) => Revoke(Guid.Parse(id)),
            ("GET", ["mcp", "instructions"]) => Items(Instructions),
            ("PUT", ["mcp", "instructions"]) => SaveInstruction(null, request.Body!, request.IfMatch),
            ("PUT", ["mcp", "instructions", var type]) => SaveInstruction(type, request.Body!, request.IfMatch),
            ("DELETE", ["mcp", "instructions"]) => DeleteInstruction(null),
            ("DELETE", ["mcp", "instructions", var type]) => DeleteInstruction(type),
            ("GET", ["mcp", "prompts"]) => Items(Prompts),
            ("POST", ["mcp", "prompts"]) => SavePrompt(null, request.Body!, null),
            ("PUT", ["mcp", "prompts", var id]) => SavePrompt(Guid.Parse(id), request.Body!, request.IfMatch ?? throw McpTestContext.Problem(428, "FCMS3130")),
            ("DELETE", ["mcp", "prompts", var id]) => DeletePrompt(Guid.Parse(id)),
            ("GET", ["activity"]) => ActivityPage(query),
            _ => throw new InvalidOperationException($"No answer for {request.Method} {request.Path}."),
        };
    }

    private static JsonObject Items(IEnumerable<JsonNode> items) => new() { ["items"] = new JsonArray([.. items.Select(item => item.DeepClone())]) };

    private JsonObject Found(Guid id) => Clients.FirstOrDefault(client => (Guid)client["id"]! == id) ?? throw McpTestContext.Problem(404, "FCMS1603");

    private JsonNode Register(JsonNode body)
    {
        var id = AddClient(body["name"]?.GetValue<string>() ?? "MCP client", "approved", Guid.Parse(body["role"]!.GetValue<string>()));
        Client(id)["redirectUris"] = body["redirectUris"]!.DeepClone();
        return Client(id).DeepClone();
    }

    private JsonNode SetRole(Guid id, JsonNode body, string from)
    {
        var client = Found(id);
        if ((string)client["status"]! != from)
        {
            throw McpTestContext.Problem(409, from == "pending" ? "FCMS1604" : "FCMS1607");
        }

        var role = Guid.Parse(body["role"]!.GetValue<string>());
        if (DeletedRoles.Contains(role))
        {
            throw McpTestContext.Problem(422, "FCMS1606", "role");
        }

        (client["status"], client["roleId"], client["roleName"]) = ("approved", role, RoleName(role));
        return client.DeepClone();
    }

    private JsonNode Reject(Guid id)
    {
        var client = Found(id);
        client["status"] = "rejected";
        return client.DeepClone();
    }

    private JsonObject Revoke(Guid id)
    {
        Clients.Remove(Found(id));
        return [];
    }

    private JsonNode SaveInstruction(string? type, JsonNode body, string? ifMatch)
    {
        var version = Instructions.FirstOrDefault(row => (string?)row["type"] == type)?["version"]!.GetValue<int>() ?? 0;
        Expect(version, ifMatch ?? throw McpTestContext.Problem(428, "FCMS3130"));
        Instructions.RemoveAll(row => (string?)row["type"] == type);
        AddInstruction(type, body["text"]!.GetValue<string>(), version: version + 1);
        return Instructions[^1].DeepClone();
    }

    private static void Expect(int version, string ifMatch)
    {
        if (ifMatch != version.ToString(CultureInfo.InvariantCulture))
        {
            throw McpTestContext.Problem(412, "FCMS3105");
        }
    }

    private JsonObject DeleteInstruction(string? type)
    {
        if (Instructions.RemoveAll(row => (string?)row["type"] == type) == 0)
        {
            throw McpTestContext.Problem(404, "FCMS1622");
        }

        return [];
    }

    private static JsonObject Prompt(Guid id, JsonNode body, int version = 1)
    {
        var prompt = body.DeepClone().AsObject();
        prompt["id"] = id;
        prompt["siteId"] = Guid.Empty;
        prompt["updatedAt"] = "2026-11-21T09:00:00+00:00";
        prompt["updatedBy"] = Guid.Empty;
        prompt["version"] = version;
        return prompt;
    }

    private JsonNode SavePrompt(Guid? id, JsonNode body, string? ifMatch)
    {
        var name = body["name"]!.GetValue<string>();
        if (Prompts.Any(prompt => (string)prompt["name"]! == name && (Guid)prompt["id"]! != id))
        {
            throw McpTestContext.Problem(409, "FCMS1625");
        }

        if (id is { } existing)
        {
            var index = Prompts.FindIndex(prompt => (Guid)prompt["id"]! == existing);
            if (index < 0)
            {
                throw McpTestContext.Problem(404, "FCMS1624");
            }

            var version = Prompts[index]["version"]!.GetValue<int>();
            Expect(version, ifMatch!);
            Prompts[index] = Prompt(existing, body, version + 1);
            return Prompts[index].DeepClone();
        }

        Prompts.Add(Prompt(Guid.NewGuid(), body));
        return Prompts[^1].DeepClone();
    }

    private JsonObject DeletePrompt(Guid id)
    {
        if (Prompts.RemoveAll(prompt => (Guid)prompt["id"]! == id) == 0)
        {
            throw McpTestContext.Problem(404, "FCMS1624");
        }

        return [];
    }

    private JsonObject ActivityPage(string query)
    {
        var values = query.Split('&').Select(part => part.Split('=')).ToDictionary(part => part[0], part => part[1], StringComparer.Ordinal);
        var (page, size) = (int.Parse(values["page"], CultureInfo.InvariantCulture), int.Parse(values["pageSize"], CultureInfo.InvariantCulture));
        var rows = Activity.Where(row => (string)row["origin"]! == values["origin"]).ToList();
        return new JsonObject
        {
            ["items"] = new JsonArray([.. rows.Skip((page - 1) * size).Take(size).Select(row => row.DeepClone())]),
            ["total"] = rows.Count,
            ["page"] = page,
            ["pageSize"] = size,
        };
    }
}

// The user's formats in UTC and a pattern of no culture.
internal sealed class UtcFormats : IAdminFormats
{
    public string TimeZoneId => "UTC";

    public string FormatDate(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string FormatTime(DateTimeOffset value) => value.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);

    public string FormatDateTime(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public string FormatNumber(decimal value, int? decimals = null) => value.ToString(CultureInfo.InvariantCulture);
}
