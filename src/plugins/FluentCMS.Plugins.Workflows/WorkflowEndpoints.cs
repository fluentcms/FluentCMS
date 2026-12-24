using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FluentCMS.Plugins.Workflows;

// Unknown holds the types whose setting names a workflow the host does not have. Their entries cannot be published.
internal sealed record WorkflowList(IReadOnlyList<WorkflowInfo> Items, IReadOnlyList<UnknownWorkflow> Unknown);

internal sealed record UnknownWorkflow(string Type, string Workflow);

internal sealed record WorkflowDefinitionList(IReadOnlyList<WorkflowDefinitionInfo> Items);

// /api/management/v1/workflows. The services check every permission, for the site of the request.
internal static class WorkflowEndpoints
{
    // Enum values have the names the core endpoints give them.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    // Results.Json sets the resolver of options that are not read-only yet, which throws if another request locks them in
    // between, so they are locked before any request has them.
    static WorkflowEndpoints() => Json.MakeReadOnly(populateMissingResolver: true);

    public static RouteGroupBuilder MapWorkflowEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("", async (WorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Ok(await workflows.OfSiteAsync(cancellationToken))).Produces<WorkflowList>();

        group.MapGet("/definitions", async (IWorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Json(new WorkflowDefinitionList(await workflows.DefinitionsAsync(cancellationToken)), Json)).Produces<WorkflowDefinitionList>();

        group.MapGet("/entries/{type}/{id:guid}", async (string type, Guid id, string? locale, IWorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Json(await workflows.GetAsync(type, id, locale, cancellationToken), Json)).Produces<EntryWorkflow>();

        group.MapPost("/entries/{type}/{id:guid}/transitions/{transition}", async (string type, Guid id, string transition, string? locale, WorkflowTransitionRequest request, IWorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Json(await workflows.TransitionAsync(type, id, transition, request, locale, cancellationToken), Json)).Produces<EntryWorkflow>();

        group.MapPut("/entries/{type}/{id:guid}/assignees", async (string type, Guid id, string? locale, WorkflowAssignRequest request, IWorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Json(await workflows.AssignAsync(type, id, request, locale, cancellationToken), Json)).Produces<EntryWorkflow>();

        group.MapGet("/entries/{type}/{id:guid}/assignable", async (string type, Guid id, string? locale, string? transition, string? search, IWorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Ok(await workflows.AssignableAsync(type, id, new WorkflowAssignableQuery { Transition = transition, Search = search }, locale, cancellationToken))).Produces<WorkflowAssignable>();

        group.MapGet("/queue", async (string? stage, string? type, string? assignee, string? locale, int? pageSize, string? cursor, IWorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Json(await workflows.QueueAsync(new WorkflowQueueQuery { Stage = stage, Type = type, Assignee = assignee, Locale = locale, PageSize = pageSize, Cursor = cursor }, cancellationToken), Json)).Produces<WorkflowQueuePage>();

        group.MapGet("/notifications", async (int? pageSize, string? cursor, WorkflowInbox inbox, CancellationToken cancellationToken) =>
            Results.Json(await inbox.ListAsync(pageSize, cursor, cancellationToken), Json)).Produces<WorkflowNotificationPage>();

        group.MapPost("/notifications/read", async (WorkflowReadRequest request, WorkflowInbox inbox, CancellationToken cancellationToken) =>
        {
            await inbox.MarkReadAsync(request, cancellationToken);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent);

        group.MapGet("/me/preferences", async (WorkflowInbox inbox, CancellationToken cancellationToken) =>
            Results.Ok(await inbox.PreferencesAsync(cancellationToken))).Produces<WorkflowPreferences>();

        group.MapPut("/me/preferences", async (WorkflowPreferences preferences, WorkflowInbox inbox, CancellationToken cancellationToken) =>
            Results.Ok(await inbox.SetPreferencesAsync(preferences, cancellationToken))).Produces<WorkflowPreferences>();

        return group;
    }
}
