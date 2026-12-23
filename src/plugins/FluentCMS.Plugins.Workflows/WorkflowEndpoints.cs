using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FluentCMS.Plugins.Workflows;

internal sealed record WorkflowList(IReadOnlyList<WorkflowInfo> Items);

// /api/management/v1/workflows. WorkflowService checks every permission, for the site of the request.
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
        group.MapGet("", async (IWorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Ok(new WorkflowList(await workflows.ListAsync(cancellationToken)))).Produces<WorkflowList>();

        group.MapGet("/entries/{type}/{id:guid}", async (string type, Guid id, string? locale, IWorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Json(await workflows.GetAsync(type, id, locale, cancellationToken), Json)).Produces<EntryWorkflow>();

        group.MapPost("/entries/{type}/{id:guid}/transitions/{transition}", async (string type, Guid id, string transition, string? locale, WorkflowTransitionRequest request, IWorkflowService workflows, CancellationToken cancellationToken) =>
            Results.Json(await workflows.TransitionAsync(type, id, transition, request, locale, cancellationToken), Json)).Produces<EntryWorkflow>();

        return group;
    }
}
