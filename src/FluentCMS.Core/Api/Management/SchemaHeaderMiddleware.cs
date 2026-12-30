using FluentCMS.Core.Api.Common;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.Api.Management;

// Set when the response starts, so that a refusal has it too, from the model of the request's scope, which its body was made
// from: a change applied meanwhile is told by the next answer. A caller that is not authenticated gets none, or anyone could
// see when the schema changes and confirm a guess of it.
internal sealed class SchemaHeaderMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (FluentCmsSurfaceMetadata.IsManagement(context.GetEndpoint()))
        {
            context.Response.OnStarting(static state =>
            {
                var context = (HttpContext)state;
                if (context.Response.StatusCode != StatusCodes.Status401Unauthorized && ApiAuthentication.Of(context).Identity?.IsAuthenticated == true)
                {
                    context.Response.Headers[SchemaHeader.Name] = SchemaHeader.ValueOf(context.RequestServices.GetRequiredService<SchemaModel>());
                }

                return Task.CompletedTask;
            }, context);
        }

        return next(context);
    }
}
