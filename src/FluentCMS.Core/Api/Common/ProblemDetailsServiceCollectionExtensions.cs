using FluentCMS.Core.Content;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FluentCMS.Core.Api.Common;

internal static class ProblemDetailsServiceCollectionExtensions
{
    // The host puts app.UseExceptionHandler() in the pipeline; this is the handler it finds.
    public static IServiceCollection AddFluentCmsProblemDetails(this IServiceCollection services)
    {
        services.AddProblemDetails();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionHandler, ProblemDetailsExceptionHandler>());

        // Results.Json, the Delivery response and a problem's current entry write with the host's options, whose default
        // depth of 64 is below what an entry is stored at.
        services.PostConfigure<JsonOptions>(json =>
        {
            if (!json.SerializerOptions.IsReadOnly && json.SerializerOptions.MaxDepth < JsonDepth.Written)
            {
                json.SerializerOptions.MaxDepth = JsonDepth.Written;
            }
        });
        return services;
    }
}
