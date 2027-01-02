using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.Api.Common;

// The type named by a route, asked about before the engine runs, so that the answer does not depend on the error it
// happens to give first.
internal static class TypeAccess
{
    // For a write. A type that another build of the host defined is not one that does not exist.
    public static async Task EnsureKnownAsync(HttpContext httpContext, string type)
    {
        var schema = httpContext.RequestServices.GetRequiredService<SchemaModel>();
        if (schema.FindContentType(type) is null)
        {
            await httpContext.RequestServices.GetRequiredService<RuntimeTypeWrites>().EnsureAsync(schema, httpContext.RequestAborted);
            throw RequestErrors.TypeNotFound(type);
        }
    }

    // The engine refuses an unreadable type as it refuses an unknown one; asking first makes both the same 404.
    public static async Task<SchemaType> EnsureReadableAsync(HttpContext httpContext, string type) =>
        (await ReadableAsync(httpContext, type)).Type;

    // The type and what the principal may read of it, for a route that asks about a field before the engine runs.
    public static async Task<(SchemaType Type, IContentQueryAccess Access)> ReadableAsync(HttpContext httpContext, string type) =>
        await ReadableOrNullAsync(httpContext, type) is ({ } found, { } access) ? (found, access) : throw RequestErrors.TypeNotFound(type);

    public static async Task<(SchemaType? Type, IContentQueryAccess? Access)> ReadableOrNullAsync(HttpContext httpContext, string type)
    {
        var services = httpContext.RequestServices;
        var operation = ApiRequest.Of(httpContext).Operation;
        var access = await services.GetRequiredService<IContentQueryAccess>().ForQueryAsync(operation.Site, operation.Locale, httpContext.RequestAborted);
        return services.GetRequiredService<SchemaModel>().FindContentType(type) is { } found && access.CanReadType(found)
            ? (found, access)
            : (null, null);
    }
}
