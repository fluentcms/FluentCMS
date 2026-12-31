using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FluentCMS.Admin.Api;

namespace FluentCMS.Plugins.Workflows.Admin.Api;

public sealed record WorkflowStageInfo(string Name, string DisplayName, bool RequiredForPublish);

public sealed record WorkflowTransitionInfo(string Name, string From, string To, bool CommentRequired, bool FourEyes, bool AllowAgents);

// A workflow of the site, with the types of the site that use it.
public sealed record WorkflowInfo(
    string Name,
    string DisplayName,
    IReadOnlyList<WorkflowStageInfo> Stages,
    IReadOnlyList<WorkflowTransitionInfo> Transitions,
    string OnEdit,
    IReadOnlyList<string> Types);

// A type whose setting names a workflow the host does not have.
internal sealed record UnknownWorkflow(string Type, string Workflow);

internal sealed record WorkflowList(IReadOnlyList<WorkflowInfo> Items, IReadOnlyList<UnknownWorkflow>? Unknown);

// A workflow the host defines, also one no type uses, with the types the code of the host gives it in every site.
public sealed record WorkflowDefinition(
    string Name,
    string DisplayName,
    IReadOnlyList<WorkflowStageInfo> Stages,
    IReadOnlyList<WorkflowTransitionInfo> Transitions,
    string OnEdit,
    string? AgentDraftStage,
    IReadOnlyList<string> Types);

public sealed record WorkflowActor(string Kind, Guid Id, string Name)
{
    [JsonIgnore]
    public bool IsSystem => Kind == "system";
}

public sealed record WorkflowAssignee(Guid Id, string Name, DateTimeOffset AssignedAt);

// Transition is null where the plugin moved the entry itself: a save, or an agent's draft.
public sealed record WorkflowHistoryItem(
    Guid Id,
    string? Transition,
    string From,
    string To,
    int Version,
    WorkflowActor Actor,
    string Origin,
    string? ClientId,
    string? Comment,
    DateTimeOffset OccurredAt)
{
    public const string Mcp = "mcp";

    // The workflow the move was made in, by name; null from a host that does not say it.
    public string? Workflow { get; init; }

    [JsonIgnore]
    public bool IsOfAgent => Origin == Mcp;
}

// Where an entry is in its workflow. Transitions holds the steps the caller may take now, NeedsSecondPerson the names of those
// that only the four-eyes rule keeps from the caller, and History the newest moves first.
internal sealed record EntryWorkflow(
    string Type,
    Guid EntryId,
    string Locale,
    int Version,
    string Workflow,
    WorkflowStageInfo Stage,
    int? EnteredVersion,
    bool Stale,
    DateTimeOffset? EnteredAt,
    WorkflowActor? EnteredBy,
    IReadOnlyList<WorkflowTransitionInfo> Transitions,
    IReadOnlyList<string> NeedsSecondPerson,
    bool MayAssign,
    IReadOnlyList<WorkflowAssignee> Assignees,
    IReadOnlyList<WorkflowHistoryItem> History);

public sealed record WorkflowUser(Guid Id, string Name);

internal sealed record WorkflowAssignable(IReadOnlyList<WorkflowUser> Items, bool HasMore);

// ReadLocale is the locale to open the entry with; Locale is empty for a type that is not localized.
internal sealed record WorkflowQueueItem(
    string Type,
    Guid EntryId,
    string Locale,
    string ReadLocale,
    int Version,
    string Label,
    string Workflow,
    WorkflowStageInfo Stage,
    DateTimeOffset EnteredAt,
    WorkflowActor? EnteredBy,
    IReadOnlyList<WorkflowAssignee> Assignees);

// A page may hold fewer entries than asked for, or none, and still have a next one.
internal sealed record WorkflowQueuePage(IReadOnlyList<WorkflowQueueItem> Items, string? NextCursor);

internal sealed record WorkflowNotificationItem(
    Guid Id,
    string Kind,
    string Type,
    Guid EntryId,
    string Locale,
    string ReadLocale,
    string Label,
    string? Transition,
    string? From,
    string? To,
    WorkflowActor? Actor,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt)
{
    public const string Assigned = "assigned";
    public const string Moved = "moved";
    public const string Rejected = "rejected";
    public const string Waiting = "waiting";
}

internal sealed record WorkflowNotificationPage(IReadOnlyList<WorkflowNotificationItem> Items, string? NextCursor);

internal sealed record WorkflowPreferences(bool? Email);

// The area workflows as core's settings routes answer it; Value has the members types and email.
internal sealed record WorkflowSettingsRead(string Source, int Version, JsonObject Value);

// Assignee is me, none or the id of a user. What is null does not narrow the queue.
internal sealed record QueueFilter(string? Assignee = null, string? Stage = null, string? Type = null, string? Locale = null)
{
    public const string Me = "me";
    public const string Nobody = "none";
}

// The calls of the half (spec 5.8). Those about an entry go in the locale it is shown in; the others are about no content and
// send none, so that the locale of the view neither fails nor narrows them.
internal static class WorkflowsApi
{
    private static WorkflowsJsonContext Json => WorkflowsJsonContext.Default;

    public static async Task<WorkflowList> GetWorkflowsAsync(this IManagementApi api, CancellationToken cancellationToken) =>
        (await api.SendAsync(Request(HttpMethod.Get, "workflows"), Json.WorkflowList, cancellationToken)).Value;

    public static async Task<IReadOnlyList<WorkflowDefinition>> GetWorkflowDefinitionsAsync(this IManagementApi api, CancellationToken cancellationToken) =>
        (await api.SendAsync(Request(HttpMethod.Get, "workflows/definitions"), Json.ItemListWorkflowDefinition, cancellationToken)).Value.Items;

    public static async Task<EntryWorkflow> GetEntryWorkflowAsync(this IManagementApi api, EntryAddress entry, CancellationToken cancellationToken) =>
        (await api.SendAsync(entry.Request(HttpMethod.Get), Json.EntryWorkflow, cancellationToken)).Value;

    public static async Task<EntryWorkflow> TakeStepAsync(this IManagementApi api, EntryAddress entry, string transition, int version, string? comment, IEnumerable<Guid> assignees, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["expectedVersion"] = version,
            ["comment"] = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
            ["assignees"] = Ids(assignees),
        };
        return (await api.SendAsync(entry.Request(HttpMethod.Post, $"/transitions/{Uri.EscapeDataString(transition)}", body), Json.EntryWorkflow, cancellationToken)).Value;
    }

    public static async Task<EntryWorkflow> AssignAsync(this IManagementApi api, EntryAddress entry, IEnumerable<Guid> assignees, CancellationToken cancellationToken) =>
        (await api.SendAsync(entry.Request(HttpMethod.Put, "/assignees", new JsonObject { ["assignees"] = Ids(assignees) }), Json.EntryWorkflow, cancellationToken)).Value;

    // Who may be assigned at the stage the entry is at, or at the one a transition leads to.
    public static async Task<WorkflowAssignable> GetAssignableAsync(this IManagementApi api, EntryAddress entry, string? transition, string? search, CancellationToken cancellationToken) =>
        (await api.SendAsync(entry.Request(HttpMethod.Get, "/assignable" + Query(("transition", transition), ("search", search))), Json.WorkflowAssignable, cancellationToken)).Value;

    public static async Task<WorkflowQueuePage> GetQueueAsync(this IManagementApi api, QueueFilter filter, string? cursor, CancellationToken cancellationToken) =>
        (await api.SendAsync(Request(HttpMethod.Get, "workflows/queue" + Query(("stage", filter.Stage), ("type", filter.Type), ("assignee", filter.Assignee), ("locale", filter.Locale), ("cursor", cursor))), Json.WorkflowQueuePage, cancellationToken)).Value;

    public static async Task<WorkflowNotificationPage> GetNotificationsAsync(this IManagementApi api, string? cursor, CancellationToken cancellationToken) =>
        (await api.SendAsync(Request(HttpMethod.Get, "workflows/notifications" + Query(("cursor", cursor))), Json.WorkflowNotificationPage, cancellationToken)).Value;

    public static Task MarkReadAsync(this IManagementApi api, Guid id, CancellationToken cancellationToken) =>
        api.SendAsync(Request(HttpMethod.Post, "workflows/notifications/read", new JsonObject { ["ids"] = Ids([id]) }), cancellationToken);

    public static Task MarkAllReadAsync(this IManagementApi api, CancellationToken cancellationToken) =>
        api.SendAsync(Request(HttpMethod.Post, "workflows/notifications/read", new JsonObject { ["all"] = true }), cancellationToken);

    public static async Task<WorkflowPreferences> GetPreferencesAsync(this IManagementApi api, CancellationToken cancellationToken) =>
        (await api.SendAsync(Request(HttpMethod.Get, "workflows/me/preferences"), Json.WorkflowPreferences, cancellationToken)).Value;

    public static async Task<WorkflowPreferences> SetPreferencesAsync(this IManagementApi api, bool email, CancellationToken cancellationToken) =>
        (await api.SendAsync(Request(HttpMethod.Put, "workflows/me/preferences", new JsonObject { ["email"] = email }), Json.WorkflowPreferences, cancellationToken)).Value;

    public static async Task<WorkflowSettingsRead> GetSettingsAsync(this IManagementApi api, bool defaults, CancellationToken cancellationToken) =>
        (await api.SendAsync(Request(HttpMethod.Get, Settings(defaults)), Json.WorkflowSettingsRead, cancellationToken)).Value;

    public static async Task<WorkflowSettingsRead> SaveSettingsAsync(this IManagementApi api, bool defaults, JsonObject value, int version, CancellationToken cancellationToken) =>
        (await api.SendAsync(Request(HttpMethod.Put, Settings(defaults), value, version), Json.WorkflowSettingsRead, cancellationToken)).Value;

    public static Task ResetSettingsAsync(this IManagementApi api, bool defaults, int version, CancellationToken cancellationToken) =>
        api.SendAsync(Request(HttpMethod.Delete, Settings(defaults), version: version), cancellationToken);

    // The name of the entry in the locale shown, from the fields that may hold it; null when it has none.
    public static async Task<string?> GetEntryTitleAsync(this IManagementApi api, SchemaTypeDescription type, EntryAddress entry, CancellationToken cancellationToken)
    {
        string?[] candidates = [type.TitleField, "title", "name"];
        if (candidates.FirstOrDefault(name => type.Fields.Any(field => field.Name == name && !field.Hidden)) is not { } titled)
        {
            return null;
        }

        var path = $"content/{Uri.EscapeDataString(entry.Type)}/{entry.Id:D}?fields={Uri.EscapeDataString(titled)}";
        var read = (await api.SendAsync(new ApiRequest(HttpMethod.Get, path) { Locale = entry.Locale }, Json.ContentEntry, cancellationToken)).Value;
        return read.Fields[titled] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
    }

    private static string Settings(bool defaults) => defaults ? "settings/workflows/defaults" : "settings/workflows";

    private static JsonArray Ids(IEnumerable<Guid> ids) => new([.. ids.Select(id => JsonValue.Create(id.ToString("D")))]);

    private static string Query(params ReadOnlySpan<(string Name, string? Value)> members)
    {
        var query = new StringBuilder();
        foreach (var (name, value) in members)
        {
            if (!string.IsNullOrEmpty(value))
            {
                query.Append(query.Length == 0 ? '?' : '&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
            }
        }

        return query.ToString();
    }

    private static ApiRequest Request(HttpMethod method, string path, JsonNode? body = null, int? version = null) =>
        new(method, path) { Body = body, NoLocale = true, IfMatch = version?.ToString(CultureInfo.InvariantCulture) };
}

// An entry in the content locale it is shown in, or in none for a type that is not localized, whose read goes in the locale
// of the view, the one the entry was opened with.
public sealed record EntryAddress(string Type, Guid Id, string? Locale)
{
    public ApiRequest Request(HttpMethod method, string rest = "", JsonNode? body = null) =>
        new(method, $"workflows/entries/{Uri.EscapeDataString(Type)}/{Id:D}{rest}") { Body = body, Locale = Locale };
}

// The answers of the routes the half tells apart, by status, code and path only (spec 2.7).
internal static class WorkflowProblems
{
    public const string NoWorkflow = "FCMS1821";
    public const string TransitionNotFound = "FCMS1822";
    public const string OtherStage = "FCMS1823";
    public const string DraftMoved = "FCMS1824";
    public const string CommentRequired = "FCMS1825";
    public const string InvalidComment = "FCMS1826";
    public const string FourEyes = "FCMS1827";
    public const string Busy = "FCMS1828";
    public const string UnknownWorkflow = "FCMS1829";
    public const string InvalidAssignee = "FCMS1832";

    // The caller lacks the permission of the call, among the reasons for a 403.
    public const string Forbidden = "FCMS3103";

    // What a call may throw: a problem, or a server that did not answer or answered nonsense.
    public static bool IsFailure(Exception exception) =>
        exception is ApiProblemException or HttpRequestException or TaskCanceledException or JsonException;

    public static bool Has(Exception exception, string code) =>
        exception is ApiProblemException { Problem: var problem } && (problem.Code == code || problem.Errors.Any(error => error.Code == code));

    // The settings are of an earlier version than the one stored, so nothing was written.
    public static bool IsChanged(Exception exception) => exception is ApiProblemException { Problem.Status: 412 };

    public static bool IsForbidden(Exception exception) => exception is ApiProblemException { Problem.Status: 403 };

    // The places in the list sent of the users the server refused, as in assignees[1].
    public static IReadOnlyList<int> RefusedAssignees(Exception exception) =>
        exception is not ApiProblemException { Problem: var problem } ? [] :
        [.. problem.Errors
            .Where(error => error.Code == InvalidAssignee && error.Path is { } path && path.StartsWith("assignees[", StringComparison.Ordinal) && path.EndsWith(']'))
            .Select(error => int.TryParse(error.Path!["assignees[".Length..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : -1)
            .Where(at => at >= 0)];
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WorkflowList))]
[JsonSerializable(typeof(ItemList<WorkflowDefinition>))]
[JsonSerializable(typeof(EntryWorkflow))]
[JsonSerializable(typeof(WorkflowAssignable))]
[JsonSerializable(typeof(WorkflowQueuePage))]
[JsonSerializable(typeof(WorkflowNotificationPage))]
[JsonSerializable(typeof(WorkflowPreferences))]
[JsonSerializable(typeof(WorkflowSettingsRead))]
[JsonSerializable(typeof(ContentEntry))]
internal sealed partial class WorkflowsJsonContext : JsonSerializerContext;
