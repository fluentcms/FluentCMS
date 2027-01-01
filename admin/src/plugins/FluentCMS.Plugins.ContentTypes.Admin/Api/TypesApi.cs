using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using FluentCMS.Admin.Api;

namespace FluentCMS.Plugins.ContentTypes.Admin.Api;

// The calls of the half. Kind tells types that share a name apart, a component and a block above all. A read of one type sends
// the site and no locale, so that its counts are those of the site the shell shows.
internal static class TypesApi
{
    public static Task<TypeList> GetTypesAsync(this IManagementApi api, bool retired, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Get, retired ? "types?retired=true" : "types", null, TypesJsonContext.Default.TypeList, cancellationToken);

    // Retired types and retired fields are in the answer too. "types/export" is the export, whatever a type in code is named.
    public static Task<TypeDetail> GetTypeAsync(this IManagementApi api, string name, string? kind, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Get, Path(name, kind, "/detail", "retired=true"), null, TypesJsonContext.Default.TypeDetail, cancellationToken);

    // The type as it is now, under the name it has now, or null when it is gone.
    public static async Task<TypeDetail?> FindTypeAsync(this IManagementApi api, TypeDetail known, CancellationToken cancellationToken) =>
        (await api.GetTypesAsync(retired: true, cancellationToken)).Items.FirstOrDefault(type => known.Id is null ? type.Name == known.Name && type.Kind == known.Kind : type.Id == known.Id) is { } found
            ? await api.GetTypeAsync(found.Name, found.Kind, cancellationToken)
            : null;

    public static async Task<long> CountEntriesAsync(this IManagementApi api, string name, string kind, string? fieldId, CancellationToken cancellationToken) =>
        (await Send(api, HttpMethod.Get, Path(name, kind, fieldId is null ? "/entries" : $"/fields/{Escape(fieldId)}/entries"), null, TypesJsonContext.Default.EntryCount, cancellationToken)).Entries;

    public static async Task<IReadOnlyList<FieldTypeItem>> GetFieldTypesAsync(this IManagementApi api, CancellationToken cancellationToken) =>
        (await Send(api, HttpMethod.Get, "schema/field-types", null, TypesJsonContext.Default.ItemListFieldTypeItem, cancellationToken)).Items;

    // The plan of a create, or with the name of a type the plan of a change of it.
    public static Task<TypePlan> PlanAsync(this IManagementApi api, JsonObject definitions, string? name, string? kind, IReadOnlyList<string> reuseNames, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["definitions"] = definitions };
        if (name is not null)
        {
            body["name"] = name;
            body["kind"] = kind;
        }

        return Plan(api, WithNames(body, reuseNames), cancellationToken);
    }

    public static Task<TypePlan> PlanImportAsync(this IManagementApi api, JsonObject definitions, IReadOnlyList<string> reuseNames, CancellationToken cancellationToken) =>
        Plan(api, WithNames(new JsonObject { ["definitions"] = definitions, ["import"] = true }, reuseNames), cancellationToken);

    public static Task<TypePlan> PlanRetiredAsync(this IManagementApi api, string name, string kind, string? fieldId, bool retired, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["name"] = name, ["kind"] = kind, ["retired"] = retired };
        if (fieldId is not null)
        {
            body["fieldId"] = fieldId;
        }

        return Plan(api, body, cancellationToken);
    }

    public static Task<TypeChanged> CreateTypeAsync(this IManagementApi api, long version, JsonObject definitions, IReadOnlyList<string> reuseNames, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Post, "types", WithNames(new JsonObject { ["version"] = version, ["definitions"] = definitions }, reuseNames), TypesJsonContext.Default.TypeChanged, cancellationToken);

    public static Task<TypeChanged> ChangeTypeAsync(this IManagementApi api, string name, string kind, long version, JsonObject definitions, IReadOnlyList<string> reuseNames, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Patch, Path(name, kind), WithNames(new JsonObject { ["version"] = version, ["definitions"] = definitions }, reuseNames), TypesJsonContext.Default.TypeChanged, cancellationToken);

    public static Task<TypeChanged> SetRetiredAsync(this IManagementApi api, string name, string kind, string? fieldId, bool retired, long version, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Post, Path(name, kind, $"{Field(fieldId)}/{(retired ? "retire" : "restore")}"), new JsonObject { ["version"] = version }, TypesJsonContext.Default.TypeChanged, cancellationToken);

    // Confirm is the name of the type, which the server asks for when the type has entries.
    public static Task<DeletionQueued> DeleteTypeAsync(this IManagementApi api, string name, string kind, long version, string? confirm, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Delete, Path(name, kind, "", confirm is null ? $"version={version}" : $"version={version}&confirm={Escape(confirm)}"), null, TypesJsonContext.Default.DeletionQueued, cancellationToken);

    public static Task<DeletionQueued> DeleteFieldAsync(this IManagementApi api, string name, string kind, string fieldId, long version, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Delete, Path(name, kind, Field(fieldId), $"version={version}"), null, TypesJsonContext.Default.DeletionQueued, cancellationToken);

    public static Task<DeletionList> GetDeletionsAsync(this IManagementApi api, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Get, "types/deletions", null, TypesJsonContext.Default.DeletionList, cancellationToken);

    public static Task<JsonObject> ExportAsync(this IManagementApi api, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Get, "types/export", null, TypesJsonContext.Default.JsonObject, cancellationToken);

    public static Task<TypesImported> ImportAsync(this IManagementApi api, long version, JsonObject definitions, IReadOnlyList<string> reuseNames, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Post, "types/import", WithNames(new JsonObject { ["version"] = version, ["definitions"] = definitions }, reuseNames), TypesJsonContext.Default.TypesImported, cancellationToken);

    private static Task<TypePlan> Plan(IManagementApi api, JsonObject body, CancellationToken cancellationToken) =>
        Send(api, HttpMethod.Post, "types/plan", body, TypesJsonContext.Default.TypePlan, cancellationToken);

    private static JsonObject WithNames(JsonObject body, IReadOnlyList<string> reuseNames)
    {
        if (reuseNames.Count > 0)
        {
            body["reuseNames"] = new JsonArray([.. reuseNames.Select(name => JsonValue.Create(name))]);
        }

        return body;
    }

    private static string Field(string? fieldId) => fieldId is null ? "" : $"/fields/{Escape(fieldId)}";

    private static string Path(string name, string? kind, string rest = "", string query = "")
    {
        var asked = kind is null ? query : query.Length == 0 ? $"kind={kind}" : $"kind={kind}&{query}";
        return asked.Length == 0 ? $"types/{Escape(name)}{rest}" : $"types/{Escape(name)}{rest}?{asked}";
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private static async Task<T> Send<T>(IManagementApi api, HttpMethod method, string path, JsonNode? body, JsonTypeInfo<T> type, CancellationToken cancellationToken) =>
        (await api.SendAsync(new ApiRequest(method, path) { Body = body, NoLocale = true }, type, cancellationToken)).Value;
}

// The answers the screens tell apart, by status and code only (spec 2.7).
internal static class TypesProblems
{
    public const string VersionMoved = "FCMS1225";
    public const string RetiredInUse = "FCMS1222";
    public const string UniqueBroken = "FCMS1227";
    public const string AmbiguousName = "FCMS1903";
    public const string TypeNotFound = "FCMS1904";
    public const string FieldNotFound = "FCMS1905";
    public const string TypeRetired = "FCMS1911";
    public const string NameUsedBefore = "FCMS1912";
    public const string ConfirmationMissing = "FCMS1913";
    public const string BeingDeleted = "FCMS1231";

    // What a call may throw: a problem, or a server that did not answer or answered nonsense.
    public static bool IsFailure(Exception exception) =>
        exception is ApiProblemException or HttpRequestException or TaskCanceledException or JsonException;

    public static bool Has(Exception exception, string code) =>
        exception is ApiProblemException { Problem: var problem } && (problem.Code == code || problem.Errors.Any(error => error.Code == code));

    // The type or field is gone or on its way out, so asking again gets the same answer.
    public static bool IsGone(Exception exception) =>
        Has(exception, BeingDeleted) || Has(exception, TypeNotFound) || Has(exception, FieldNotFound);

    // What the server says, each refusal on a line of its own, or null when it said nothing a reader can use.
    public static IReadOnlyList<string> Messages(Exception exception)
    {
        if (exception is not ApiProblemException { Problem: var problem } || problem.Status >= 500)
        {
            return [];
        }

        var said = problem.Errors.Select(error => error.Message).OfType<string>().Where(text => text.Length > 0).Distinct().ToList();
        return said.Count > 0 ? said : (problem.Detail ?? problem.Title) is { Length: > 0 } detail ? [detail] : [];
    }
}
