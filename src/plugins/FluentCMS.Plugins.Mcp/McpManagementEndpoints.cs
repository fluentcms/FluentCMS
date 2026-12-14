using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FluentCMS.Plugins.Mcp;

internal sealed record McpInstructionList(IReadOnlyList<McpInstructionInfo> Items);

internal sealed record McpPromptList(IReadOnlyList<McpPromptInfo> Items);

// /api/management/v1/mcp/instructions and /api/management/v1/mcp/prompts. The services check mcp.manage for the site of
// the request.
internal static class McpManagementEndpoints
{
    public const string InstructionsPrefix = "/mcp/instructions";
    public const string PromptsPrefix = "/mcp/prompts";

    // The group itself is the guidelines of the site, and a type under it the instructions of that type. The list gives each
    // text's version, and a save, which replaces the whole text, requires it back as If-Match: "0" for a text not written yet.
    // A delete takes it optionally.
    public static RouteGroupBuilder MapInstructionEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("", async (McpInstructionService instructions, CancellationToken cancellationToken) =>
            Results.Ok(new McpInstructionList(await instructions.ListAsync(cancellationToken)))).Produces<McpInstructionList>();

        group.MapPut("", async (McpInstructionRequest request, McpInstructionService instructions, HttpContext context, CancellationToken cancellationToken) =>
            Versioned(context.Response, await instructions.SaveAsync(null, request, EntityVersions.RequiredIfMatch(context.Request), cancellationToken)))
            .Produces<McpInstructionInfo>().RequiresIfMatch().GivesETag();

        group.MapDelete("", async (McpInstructionService instructions, HttpRequest request, CancellationToken cancellationToken) =>
        {
            await instructions.DeleteAsync(null, EntityVersions.IfMatch(request), cancellationToken);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).TakesIfMatch();

        group.MapPut("/{type}", async (string type, McpInstructionRequest request, McpInstructionService instructions, HttpContext context, CancellationToken cancellationToken) =>
            Versioned(context.Response, await instructions.SaveAsync(type, request, EntityVersions.RequiredIfMatch(context.Request), cancellationToken)))
            .Produces<McpInstructionInfo>().RequiresIfMatch().GivesETag();

        group.MapDelete("/{type}", async (string type, McpInstructionService instructions, HttpRequest request, CancellationToken cancellationToken) =>
        {
            await instructions.DeleteAsync(type, EntityVersions.IfMatch(request), cancellationToken);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).TakesIfMatch();

        return group;
    }

    public static RouteGroupBuilder MapPromptEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("", async (McpPromptService prompts, CancellationToken cancellationToken) =>
            Results.Ok(new McpPromptList(await prompts.ListAsync(cancellationToken)))).Produces<McpPromptList>();

        group.MapPost("", async (McpPromptRequest request, McpPromptService prompts, HttpResponse response, CancellationToken cancellationToken) =>
        {
            var created = await prompts.CreateAsync(request, cancellationToken);
            EntityVersions.SetETag(response, created.Version);
            return Results.Created($"mcp/prompts/{created.Id:D}", created);
        }).Produces<McpPromptInfo>(StatusCodes.Status201Created).GivesETag();

        group.MapGet("/{id:guid}", async (Guid id, McpPromptService prompts, HttpResponse response, CancellationToken cancellationToken) =>
        {
            var prompt = await prompts.GetAsync(id, cancellationToken);
            EntityVersions.SetETag(response, prompt.Version);
            return Results.Ok(prompt);
        }).Produces<McpPromptInfo>().GivesETag();

        // The whole prompt, based on the version read: without If-Match it is refused, as a save of an entry or of settings.
        group.MapPut("/{id:guid}", async (Guid id, McpPromptRequest request, McpPromptService prompts, HttpContext context, CancellationToken cancellationToken) =>
        {
            var prompt = await prompts.UpdateAsync(id, request, EntityVersions.RequiredIfMatch(context.Request), cancellationToken);
            EntityVersions.SetETag(context.Response, prompt.Version);
            return Results.Ok(prompt);
        }).Produces<McpPromptInfo>().RequiresIfMatch().GivesETag();

        group.MapDelete("/{id:guid}", async (Guid id, McpPromptService prompts, HttpRequest request, CancellationToken cancellationToken) =>
        {
            await prompts.DeleteAsync(id, EntityVersions.IfMatch(request), cancellationToken);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).TakesIfMatch();

        return group;
    }

    // A save answers the text with its version as the ETag.
    private static IResult Versioned(HttpResponse response, McpInstructionInfo instruction)
    {
        EntityVersions.SetETag(response, instruction.Version);
        return Results.Ok(instruction);
    }
}
