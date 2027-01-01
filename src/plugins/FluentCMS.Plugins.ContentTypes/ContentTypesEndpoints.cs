using System.Text.Json.Nodes;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FluentCMS.Plugins.ContentTypes;

// /api/management/v1/types. The service checks the permissions of each call. A name may be that of a content type, a component
// and a block at once, so kind says which is meant.
internal static class ContentTypesEndpoints
{
    public static RouteGroupBuilder MapContentTypesEndpoints(this RouteGroupBuilder group)
    {
        async Task<IResult> ReadAsync(string name, string? kind, bool? retired, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.GetAsync(name, KindOf(kind), retired ?? false, cancellationToken));

        group.MapGet("", async (bool? retired, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.ListAsync(retired ?? false, cancellationToken))).Produces<TypeList>();

        group.MapPost("", async (TypeRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
        {
            var created = await types.CreateAsync(request, cancellationToken);
            return Results.Created($"types/{created.Type.Name}", created);
        }).Produces<TypeChanged>(StatusCodes.Status201Created);

        group.MapPost("/plan", async (PlanRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.PlanAsync(request, cancellationToken))).Produces<TypePlan>();

        group.MapGet("/export", async (ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.ExportAsync(cancellationToken))).Produces<JsonObject>();

        group.MapPost("/import", async (TypeRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.ImportAsync(request, cancellationToken))).Produces<TypesImported>();

        group.MapGet("/deletions", async (ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.DeletionsAsync(cancellationToken))).Produces<DeletionList>();

        group.MapGet("/{name}", ReadAsync).Produces<TypeDetail>();

        // The same for every name: /export and /deletions stand before a type of the host's code that has their name.
        group.MapGet("/{name}/detail", ReadAsync).Produces<TypeDetail>();

        group.MapPatch("/{name}", async (string name, string? kind, TypeRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.UpdateAsync(name, KindOf(kind), request, cancellationToken))).Produces<TypeChanged>();

        group.MapDelete("/{name}", async (string name, string? kind, long? version, string? confirm, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Accepted(value: await types.DeleteTypeAsync(name, KindOf(kind), version, confirm, cancellationToken))).Produces<DeletionQueued>(StatusCodes.Status202Accepted);

        group.MapGet("/{name}/entries", async (string name, string? kind, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.CountAsync(name, KindOf(kind), null, cancellationToken))).Produces<EntryCount>();

        group.MapPost("/{name}/retire", async (string name, string? kind, VersionRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.SetRetiredAsync(name, KindOf(kind), null, retired: true, request.Version, cancellationToken))).Produces<TypeChanged>();

        group.MapPost("/{name}/restore", async (string name, string? kind, VersionRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.SetRetiredAsync(name, KindOf(kind), null, retired: false, request.Version, cancellationToken))).Produces<TypeChanged>();

        group.MapPost("/{name}/fields", async (string name, string? kind, FieldRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.AddFieldAsync(name, KindOf(kind), request, cancellationToken))).Produces<TypeChanged>();

        group.MapPatch("/{name}/fields/{id}", async (string name, string id, string? kind, FieldRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.UpdateFieldAsync(name, KindOf(kind), id, request, cancellationToken))).Produces<TypeChanged>();

        group.MapDelete("/{name}/fields/{id}", async (string name, string id, string? kind, long? version, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Accepted(value: await types.DeleteFieldAsync(name, KindOf(kind), id, version, cancellationToken))).Produces<DeletionQueued>(StatusCodes.Status202Accepted);

        group.MapGet("/{name}/fields/{id}/entries", async (string name, string id, string? kind, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.CountAsync(name, KindOf(kind), id, cancellationToken))).Produces<EntryCount>();

        group.MapPost("/{name}/fields/{id}/retire", async (string name, string id, string? kind, VersionRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.SetRetiredAsync(name, KindOf(kind), id, retired: true, request.Version, cancellationToken))).Produces<TypeChanged>();

        group.MapPost("/{name}/fields/{id}/restore", async (string name, string id, string? kind, VersionRequest request, ContentTypesService types, CancellationToken cancellationToken) =>
            Results.Ok(await types.SetRetiredAsync(name, KindOf(kind), id, retired: false, request.Version, cancellationToken))).Produces<TypeChanged>();

        return group;
    }

    private static SchemaTypeKind? KindOf(string? kind) => kind switch
    {
        null or "" => null,
        "collection" => SchemaTypeKind.Collection,
        "singleton" => SchemaTypeKind.Singleton,
        "component" => SchemaTypeKind.Component,
        "block" => SchemaTypeKind.Block,
        _ => throw new PluginException(ContentTypesErrorCodes.UnknownKind, "kind is collection, singleton, component or block."),
    };
}
