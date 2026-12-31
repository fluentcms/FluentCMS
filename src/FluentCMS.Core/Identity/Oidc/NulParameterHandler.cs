using System.Text.Json.Nodes;
using FluentCMS.Core.Content;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace FluentCMS.Core.Identity.Oidc;

// A parameter that holds a U+0000 names no client, token or user, and PostgreSQL fails on the query that looks for it, so the
// request is refused before any does (#4356).
internal sealed class NulParameterHandler<TContext> : IOpenIddictServerHandler<TContext>
    where TContext : BaseValidatingContext
{
    // After the handlers that read the request, the credentials of its Authorization header included.
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<TContext>()
            .UseSingletonHandler<NulParameterHandler<TContext>>()
            .SetOrder(int.MaxValue - 1_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(TContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Transaction.Request?.GetParameters().Any(parameter => NulText.PathIn((JsonNode?)parameter.Value) is not null) == true)
        {
            context.Reject(Errors.InvalidRequest, $"A parameter {NulText.Problem}.");
        }

        return ValueTask.CompletedTask;
    }
}
