using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Schema;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Http;

namespace FluentCMS.Core.Api.Management;

// Set when the response starts, so that a refusal has it too and a request that changed the schema tells of its own change.
internal sealed class SchemaHeaderMiddleware(RequestDelegate next, ISchemaAccessor schemas)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (FluentCmsSurfaceMetadata.IsManagement(context.GetEndpoint()))
        {
            context.Response.OnStarting(static state =>
            {
                var (context, schemas) = ((HttpContext, ISchemaAccessor))state;
                if (!context.Response.Headers.ContainsKey(SchemaHeader.Name))
                {
                    context.Response.Headers[SchemaHeader.Name] = SchemaHeader.ValueOf(schemas.Current);
                }

                return Task.CompletedTask;
            }, (context, schemas));
        }

        return next(context);
    }
}
