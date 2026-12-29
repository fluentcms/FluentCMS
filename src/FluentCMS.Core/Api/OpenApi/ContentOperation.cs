using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace FluentCMS.Core.Api.OpenApi;

// The query string an operation on a content route takes beyond site and locale.
internal enum ContentParameters
{
    None,
    Single,
    List,
    Filter,

    // How the values of a full update were read.
    ReadFallback,

    // The most items of a list that is not paged.
    Limit,

    // Whether a publish goes past a closed gate.
    BypassGate,
}

// A body of a content route, which the OpenAPI document writes for each content type.
internal enum ContentPayload
{
    None,
    Entry,
    List,
    EntryOrList,
    Published,
    Schedule,
    Versions,
    Diff,
    Bulk,
    PreviewToken,
    Autosave,
}

internal enum ContentPrecondition
{
    None,
    Optional,
    Required,

    // The tag of an autosave, which is not a version.
    Tag,
}

// What a route under {type} reads and answers. The OpenAPI document writes one operation for each content type from it,
// so the route's handler and its description stay side by side. EntryOrList is the Delivery list, which answers a
// singleton's one entry.
internal sealed record ContentOperation(string Name, string Summary)
{
    public ContentParameters Query { get; init; }

    public ContentPayload Request { get; init; }

    public ContentPayload Response { get; init; } = ContentPayload.Entry;

    public int Status { get; init; } = StatusCodes.Status200OK;

    // What a 204 of the route says, for a read that may have nothing to answer.
    public string? Empty { get; init; }

    public ContentPrecondition IfMatch { get; init; }

    // Whether the route takes an Idempotency-Key.
    public bool Idempotent { get; init; }

    // Whether a Management response that holds the draft gives its version as ETag.
    public bool ETag { get; init; } = true;
}

internal static class ContentOperationExtensions
{
    public static RouteHandlerBuilder Describe(this RouteHandlerBuilder builder, ContentOperation operation) => builder.WithMetadata(operation);
}
