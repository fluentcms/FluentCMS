using FluentCMS.Core.Authorization;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Plugins;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace FluentCMS.Core.Api.OpenApi;

// Every route but the content ones, which the document transformer writes per type: a tag from its group, an operation
// id from its method and path, who may call it, its query parameters, and the problem body of its errors.
internal sealed class FluentCmsOperationTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        var description = context.Description;
        if (description.ActionDescriptor.EndpointMetadata.OfType<ContentOperation>().Any() || context.Document is not { } document)
        {
            return Task.CompletedTask;
        }

        var surface = OpenApiRegistration.SurfaceOf(description);
        var path = (description.RelativePath ?? "").Trim('/');
        var segments = Local(path, surface);

        operation.Tags = new HashSet<OpenApiTagReference> { new(Tag(segments), document) };
        // A plugin's Delivery route may share its path with a Management one, as /media/{id} does, so it is named as the
        // Delivery content routes are, deliveryListArticle.
        var method = (description.HttpMethod ?? "get").ToLowerInvariant();
        operation.OperationId ??= (surface == ContentPaths.Delivery ? "delivery" + ContentPaths.Pascal(method) : method) + string.Concat(segments.Select(Name));
        operation.Security = Security(surface, document);

        // The bridge reads the site and the locale on every route; beside content only the site changes the answer.
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameterReference("site", document));
        operation.Parameters.Add(new OpenApiParameterReference(SharedComponents.BridgeLocale, document));
        foreach (var parameter in description.ActionDescriptor.EndpointMetadata.OfType<QueryParameter>())
        {
            operation.Parameters.Add(OpenApiFragments.Read<OpenApiParameter>(parameter.ToJson(), document, $"the parameter {parameter.Name}"));
        }

        foreach (var shared in description.ActionDescriptor.EndpointMetadata.OfType<SharedParameter>())
        {
            operation.Parameters.Add(new OpenApiParameterReference(shared.Component, document));
        }

        var versions = description.ActionDescriptor.EndpointMetadata.OfType<VersionMetadata>().ToList();
        if (versions.Any(version => version.IfMatch))
        {
            operation.Parameters.Add(new OpenApiParameterReference(versions.Any(version => version.Required) ? SharedComponents.VersionIfMatch : "if-match-optional", document));
        }

        operation.Responses ??= [];
        if (versions.Any(version => !version.IfMatch))
        {
            foreach (var (status, response) in operation.Responses)
            {
                if (status.StartsWith('2') && response is OpenApiResponse success)
                {
                    success.Headers ??= new Dictionary<string, IOpenApiHeader>();
                    success.Headers["ETag"] = new OpenApiHeader
                    {
                        Description = "The version, to send back as If-Match.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                    };
                }
            }
        }

        operation.Responses["default"] = new OpenApiResponseReference(SharedComponents.ProblemResponse, document);
        if (operation.RequestBody is OpenApiRequestBody requestBody && description.ActionDescriptor.EndpointMetadata.OfType<RequestBodyMetadata>().LastOrDefault() is { } body)
        {
            requestBody.Description = body.Description ?? requestBody.Description;
            MediaType(requestBody, body.MediaType);
        }

        return Task.CompletedTask;
    }

    // The API explorer names application/json for a body routing is not told the type of, so a form takes its place here.
    private static void MediaType(OpenApiRequestBody requestBody, string? mediaType)
    {
        if (mediaType is null || requestBody.Content is not { Count: 1 } content || content.ContainsKey(mediaType))
        {
            return;
        }

        var (_, described) = content.First();
        content.Clear();
        content[mediaType] = described;
    }

    // Delivery answers anyone as the Public role, and a key or a token as itself; the Management API needs a token or a
    // key with the management scope.
    public static List<OpenApiSecurityRequirement> Security(string? surface, OpenApiDocument document)
    {
        var oauth = new OpenApiSecuritySchemeReference(FluentCmsDocumentTransformer.OAuth, document);
        var key = new OpenApiSecuritySchemeReference(FluentCmsDocumentTransformer.ApiKey, document);
        return surface == ContentPaths.Delivery
            ? [[], new() { [oauth] = [] }, new() { [key] = [] }]
            : [new() { [oauth] = [TokenScopes.Management] }, new() { [key] = [] }];
    }

    // The path below its group's prefix, such as users/{id}/sessions under /api/management/v1.
    private static string[] Local(string path, string? surface)
    {
        var prefix = FluentCmsEndpointGroups.Prefixes
            .Where(entry => entry.Group.ToString().Equals(surface, StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Prefix.Trim('/'))
            .FirstOrDefault();
        var start = prefix is null ? -1 : path.IndexOf(prefix, StringComparison.Ordinal);
        var local = start < 0 ? path : path[(start + prefix!.Length)..];
        return local.Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string Tag(string[] segments)
    {
        var first = segments.FirstOrDefault(segment => !segment.StartsWith('{')) ?? "api";
        var words = first.Replace('-', ' ');
        return char.ToUpperInvariant(words[0]) + words[1..];
    }

    // A parameter is named without its constraint, so {id:guid} is ById.
    private static string Name(string segment) =>
        segment.StartsWith('{') ? "By" + ContentPaths.Pascal(segment.Trim('{', '}', '*').Split(':', '=')[0].TrimEnd('?')) : ContentPaths.Pascal(segment);
}
