using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Plugins.Webhooks.Admin.Tests;

// The half's pages with the admin's services they inject, on the components of the library in an interactive mode: the
// webhooks of a site and their deliveries in memory behind IManagementApi, a schema of two types, and an announcer and
// toasts that keep what they were given.
public abstract class WebhooksTestContext : BunitContext
{
    internal const string Secret = "whsec_0123456789abcdef0123456789abcdef";

    protected WebhooksTestContext()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFluentCmsComponents();
        Services.AddLocalization();
        Services.AddSingleton<IManagementApi>(Server);
        Services.AddSingleton<IAdminSchema>(Schema);
        Services.AddSingleton<IAnnouncer>(Announcer);
        Services.AddSingleton<IFlToastService>(Toasts);
        Services.AddSingleton<IUnsavedChanges>(Unsaved);
        Services.AddSingleton<IAdminFormats>(new UtcFormats());
        Services.AddSingleton<TimeProvider>(new QuickClock());
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    internal FakeWebhooks Server { get; } = new();

    internal FakeSchema Schema { get; } = new();

    internal FakeAnnouncer Announcer { get; } = new();

    internal FakeToasts Toasts { get; } = new();

    internal FakeUnsavedChanges Unsaved { get; } = new();

    protected static IElement Button<T>(IRenderedComponent<T> cut, string text)
        where T : IComponent
    {
        cut.Settle();
        return cut.FindAll("button").First(button => button.TextContent.Trim() == text || button.GetAttribute("aria-label") == text);
    }

    // The input of a field by the id the form gives it.
    protected static IElement Input<T>(IRenderedComponent<T> cut, string id)
        where T : IComponent =>
        cut.Find($"#{id}");

    // The checkbox of an event or a type by its label.
    protected static IElement Box<T>(IRenderedComponent<T> cut, string label)
        where T : IComponent
    {
        var found = cut.FindAll("label").First(element => element.TextContent.Trim() == label);
        return cut.Find("#" + found.GetAttribute("for"));
    }

    // The error under a field, by the id of its input.
    protected static string? Error<T>(IRenderedComponent<T> cut, string id)
        where T : IComponent =>
        cut.Find($"#{id}").Closest(".fl-field")?.QuerySelector(".fl-field__error")?.TextContent.Trim();

    internal static ApiProblemException Problem(int status, string code, string? path = null) =>
        new(new ApiProblem { Status = status, Code = code, Errors = path is null ? [] : [new ApiProblemError { Path = path, Code = code, Message = "Refused." }] });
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

    public IEnumerable<string> Titles => Shown.Select(toast => toast.Title);

    public long Show(FlToastMessage message)
    {
        Shown.Add(message);
        return Shown.Count;
    }

    public bool Dismiss(long id) => false;

    public bool Announce(string message, bool assertive = false) => false;
}

// The page waits between reads of a queued delivery; here the wait is over at once.
internal sealed class QuickClock : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
}

internal sealed class FakeAnnouncer : IAnnouncer
{
    public List<string> Messages { get; } = [];

    public void Announce(string message, AnnouncementPoliteness politeness = AnnouncementPoliteness.Polite) => Messages.Add(message);
}

// The label marks the names of the types, as the sweep of the pseudo-cultures does with data.
internal sealed class FakeSchema(Func<string, string>? label = null) : IAdminSchema
{
    private readonly Func<string, string> label = label ?? (name => name);

    // The app's ContentType.{name} texts the shell would read, by type name.
    public Dictionary<string, string> AppTexts { get; } = new(StringComparer.Ordinal);

    public string TypeLabel(SchemaTypeDescription type) =>
        AppTexts.TryGetValue(type.Name, out var text) ? text
            : !string.IsNullOrWhiteSpace(type.DisplayName) ? type.DisplayName
            : Readable(type.Name);

    // As AdminLabels.Readable of the shell: the words of a kebab-case name, trimmed, with a capital first letter.
    private static string Readable(string name) =>
        name.Replace('-', ' ').Trim() is { Length: > 0 } words ? char.ToUpperInvariant(words[0]) + words[1..] : name;

    // Holds the read of the schema until it is set.
    public TaskCompletionSource? Hold { get; set; }

    public async Task<SchemaDescription> GetSchemaAsync(CancellationToken cancellationToken = default)
    {
        if (Hold is { } hold)
        {
            await hold.Task;
        }

        return new SchemaDescription
        {
            Types = [Type("article", "Article"), Type("site-settings", null)],
            Components = [],
            Blocks = [],
        };
    }

    private SchemaTypeDescription Type(string name, string? displayName) =>
        new() { Name = label(name), Kind = "collection", DisplayName = displayName is null ? null : label(displayName), Fields = [] };
}

// The webhooks routes as the server answers them, over webhooks in memory. A header's value never comes back: an answer gives
// *** for each, and *** sent in a PUT keeps the stored value only while the URL keeps its scheme, host and port, else it is
// refused with FCMS1560 on headers.{name}. A create without a secret answers Secret. A ping or a redelivery queues a
// delivery that the next read of the log shows with the result Outcome gives it. A webhook has a version that each change
// moves on: a PUT needs it as If-Match (428 without, 412 when another), and enable and disable check it when sent.
internal sealed class FakeWebhooks : IManagementApi
{
    public Dictionary<Guid, JsonObject> Webhooks { get; } = [];

    // The real header values, by webhook.
    public Dictionary<Guid, Dictionary<string, string>> Headers { get; } = [];

    public Dictionary<Guid, List<JsonObject>> Deliveries { get; } = [];

    // The webhooks whose stored headers the key ring cannot read: an answer lists none and says headersUnreadable, a PUT
    // without headers keeps them unless the URL moves, which is refused with FCMS1560 on headers, and one with headers replaces them.
    public HashSet<Guid> Unreadable { get; } = [];

    public List<ApiRequest> Requests { get; } = [];

    public Func<ApiRequest, ApiProblemException?>? Refuse { get; set; }

    // The state, status code and error of a queued delivery once it is read.
    public (string State, int? Status, string? Error) Outcome { get; set; } = ("succeeded", 200, null);

    // How many reads of the log a queued delivery stays queued for.
    public int QueuedFor { get; set; }

    private readonly List<(Guid Webhook, JsonObject Delivery, int Reads)> queued = [];

    public Guid Add(string name, string url, string[] events, Dictionary<string, string>? headers = null, bool enabled = true)
    {
        var id = Guid.NewGuid();
        Webhooks[id] = new JsonObject
        {
            ["id"] = id,
            ["siteId"] = Guid.Empty,
            ["name"] = name,
            ["url"] = url,
            ["events"] = new JsonArray([.. events.Select(item => JsonValue.Create(item))]),
            ["types"] = new JsonArray(),
            ["enabled"] = enabled,
            ["createdAt"] = "2026-11-20T08:00:00+00:00",
            ["createdBy"] = Guid.Empty,
            ["updatedAt"] = "2026-11-20T08:00:00+00:00",
            ["updatedBy"] = Guid.Empty,
            ["version"] = 1,
        };
        Headers[id] = headers ?? [];
        Deliveries[id] = [];
        return id;
    }

    // A change made elsewhere, as by another user: the name changes and the version moves on.
    public void ChangeElsewhere(Guid id, string name)
    {
        Webhooks[id]["name"] = name;
        Moved(Webhooks[id]);
    }

    public JsonObject AddDelivery(Guid webhook, string @event, string state, int? status, string? response = null, string? error = null, Guid? deliveryId = null, int attempt = 1)
    {
        var delivery = Delivery(@event, state, status, response, error, deliveryId ?? Guid.NewGuid(), attempt);
        Deliveries[webhook].Insert(0, delivery);
        return delivery;
    }

    public async Task<ApiResponse<T>> SendAsync<T>(ApiRequest request, JsonTypeInfo<T> answer, CancellationToken cancellationToken)
    {
        await Task.Yield();
        await Held(request);
        return new ApiResponse<T>(HttpStatusCode.OK, null, Answer(request).Deserialize(answer)!);
    }

    public async Task<ApiResponse> SendAsync(ApiRequest request, CancellationToken cancellationToken)
    {
        await Task.Yield();
        await Held(request);
        Answer(request);
        return new ApiResponse(HttpStatusCode.NoContent, null);
    }

    // While set, a request of this method waits until the test lets it go.
    public (HttpMethod Method, TaskCompletionSource Release)? Gate { get; set; }

    private Task Held(ApiRequest request) => Gate is { } gate && gate.Method == request.Method ? gate.Release.Task : Task.CompletedTask;

    private JsonObject Answer(ApiRequest request)
    {
        Requests.Add(request);
        if (Refuse?.Invoke(request) is { } refused)
        {
            throw refused;
        }

        var parts = request.Path.Split('?', 2);
        var segments = parts[0].Split('/');
        return (request.Method.Method, segments) switch
        {
            ("GET", ["webhooks"]) => new JsonObject { ["items"] = new JsonArray([.. Webhooks.Values.OrderBy(item => (string)item["name"]!, StringComparer.Ordinal).Select(Redacted)]) },
            ("POST", ["webhooks"]) => Create(request.Body!.AsObject()),
            ("GET", ["webhooks", var id]) => Redacted(Webhook(Guid.Parse(id))),
            ("PUT", ["webhooks", var id]) => Update(Guid.Parse(id), request.Body!.AsObject(), request.IfMatch),
            ("POST", ["webhooks", var id, var action]) when action is "enable" or "disable" => Switch(Guid.Parse(id), action == "enable", request.IfMatch),
            ("DELETE", ["webhooks", var id]) => Delete(Guid.Parse(id)),
            ("GET", ["webhooks", var id, "deliveries"]) => Log(Guid.Parse(id), parts[1]),
            ("POST", ["webhooks", var id, "ping"]) => Queue(Guid.Parse(id), "ping", "{\"event\":\"ping\"}"),
            ("POST", ["webhooks", var id, "deliveries", var delivery, "redeliver"]) => Redeliver(Guid.Parse(id), Guid.Parse(delivery)),
            _ => throw new InvalidOperationException($"No answer for {request.Method} {request.Path}."),
        };
    }

    private JsonObject Webhook(Guid id) =>
        Webhooks.TryGetValue(id, out var webhook) ? webhook : throw WebhooksTestContext.Problem(404, "FCMS1564");

    private JsonObject Redacted(JsonObject webhook)
    {
        var copy = webhook.DeepClone().AsObject();
        var headers = new JsonObject();
        foreach (var name in Headers[(Guid)webhook["id"]!].Keys)
        {
            headers[name] = "***";
        }

        copy["headers"] = headers;
        if (Unreadable.Contains((Guid)webhook["id"]!))
        {
            copy["headersUnreadable"] = true;
        }

        return copy;
    }

    private JsonObject Create(JsonObject body)
    {
        var id = Add(
            body["name"]!.GetValue<string>(),
            body["url"]!.GetValue<string>(),
            [.. body["events"]!.AsArray().Select(item => item!.GetValue<string>())],
            body["headers"]!.AsObject().ToDictionary(pair => pair.Key, pair => pair.Value!.GetValue<string>()),
            body["enabled"]!.GetValue<bool>());
        Webhooks[id]["types"] = body["types"]!.DeepClone();
        var answer = Redacted(Webhooks[id]);
        if (body["secret"] is null)
        {
            answer["secret"] = WebhooksTestContext.Secret;
        }

        return answer;
    }

    private JsonObject Update(Guid id, JsonObject body, string? ifMatch)
    {
        var webhook = Webhook(id);
        Expect(webhook, ifMatch ?? throw WebhooksTestContext.Problem(428, "FCMS3130"));
        var stored = Headers[id];
        var url = body["url"]!.GetValue<string>();
        var sameOrigin = SameOrigin((string)webhook["url"]!, url);
        var headers = new Dictionary<string, string>();
        List<ApiProblemError> errors = [];
        foreach (var (name, node) in body["headers"]!.AsObject())
        {
            var value = node!.GetValue<string>();
            if (value == "***")
            {
                if (sameOrigin && stored.TryGetValue(name, out var kept))
                {
                    headers[name] = kept;
                }
                else
                {
                    errors.Add(new ApiProblemError { Path = $"headers.{name}", Code = "FCMS1560", Message = $"The header '{name}' needs its value." });
                }
            }
            else
            {
                headers[name] = value;
            }
        }

        var keep = Unreadable.Contains(id) && body["headers"]!.AsObject().Count == 0;
        if (keep && !sameOrigin)
        {
            errors.Add(new ApiProblemError { Path = "headers", Code = "FCMS1560", Message = "Send the headers again." });
        }

        if (errors.Count > 0)
        {
            throw new ApiProblemException(new ApiProblem { Status = 422, Code = "FCMS0001", Errors = errors });
        }

        foreach (var member in (string[])["name", "url", "events", "types", "enabled"])
        {
            webhook[member] = body[member]!.DeepClone();
        }

        if (!keep)
        {
            Unreadable.Remove(id);
            Headers[id] = headers;
        }

        if (body["secret"] is not null)
        {
            webhook["previousSecretExpiresAt"] = "2999-01-01T00:00:00+00:00";
        }

        Moved(webhook);
        return Redacted(webhook);
    }

    private JsonObject Switch(Guid id, bool enabled, string? ifMatch)
    {
        var webhook = Webhook(id);
        if (ifMatch is not null)
        {
            Expect(webhook, ifMatch);
        }

        if ((bool)webhook["enabled"]! != enabled)
        {
            webhook["enabled"] = enabled;
            Moved(webhook);
        }

        return Redacted(webhook);
    }

    private static void Expect(JsonObject webhook, string ifMatch)
    {
        if (ifMatch != webhook["version"]!.ToJsonString())
        {
            throw WebhooksTestContext.Problem(412, "FCMS3105");
        }
    }

    private static void Moved(JsonObject webhook) => webhook["version"] = (int)webhook["version"]! + 1;

    private JsonObject Delete(Guid id)
    {
        Webhook(id);
        Webhooks.Remove(id);
        Deliveries.Remove(id);
        return [];
    }

    private JsonObject Log(Guid id, string query)
    {
        Webhook(id);
        foreach (var item in queued.ToList())
        {
            queued.Remove(item);
            if (item.Reads < QueuedFor)
            {
                queued.Add(item with { Reads = item.Reads + 1 });
                continue;
            }

            item.Delivery["state"] = Outcome.State;
            item.Delivery["statusCode"] = Outcome.Status;
            item.Delivery["error"] = Outcome.Error;
            item.Delivery["response"] = Outcome.Status is null ? null : "ok";
        }

        var values = query.Split('&').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => int.Parse(pair[1], CultureInfo.InvariantCulture));
        var (page, size) = (values["page"], values["pageSize"]);
        var all = Deliveries[id];
        return new JsonObject
        {
            ["items"] = new JsonArray([.. all.Skip((page - 1) * size).Take(size).Select(item => item.DeepClone())]),
            ["total"] = all.Count,
            ["page"] = page,
            ["pageSize"] = size,
        };
    }

    private JsonObject Queue(Guid id, string @event, string body)
    {
        Webhook(id);
        var delivery = Delivery(@event, "queued", null, null, null, Guid.NewGuid(), 1);
        delivery["request"] = body;
        Deliveries[id].Insert(0, delivery);
        queued.Add((id, delivery, 0));
        return new JsonObject { ["deliveryId"] = delivery["deliveryId"]!.DeepClone() };
    }

    private JsonObject Redeliver(Guid id, Guid deliveryId)
    {
        var sent = Deliveries[id].FirstOrDefault(item => (Guid)item["deliveryId"]! == deliveryId) ?? throw WebhooksTestContext.Problem(404, "FCMS1565");
        return Queue(id, (string)sent["event"]!, (string)sent["request"]!);
    }

    private static JsonObject Delivery(string @event, string state, int? status, string? response, string? error, Guid deliveryId, int attempt) => new()
    {
        ["id"] = Guid.NewGuid(),
        ["deliveryId"] = deliveryId,
        ["eventId"] = Guid.NewGuid(),
        ["event"] = @event,
        ["attempt"] = attempt,
        ["state"] = state,
        ["statusCode"] = status,
        ["durationMs"] = 42,
        ["request"] = $"{{\"version\":1,\"event\":\"{@event}\",\"data\":{{\"type\":\"article\"}}}}",
        ["response"] = response,
        ["error"] = error,
        ["nextRetryAt"] = null,
        ["createdAt"] = "2026-11-20T09:00:00+00:00",
    };

    private static bool SameOrigin(string stored, string url) =>
        Uri.TryCreate(stored, UriKind.Absolute, out var before) && Uri.TryCreate(url, UriKind.Absolute, out var after)
        && before.Scheme == after.Scheme && string.Equals(before.IdnHost, after.IdnHost, StringComparison.OrdinalIgnoreCase) && before.Port == after.Port;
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
