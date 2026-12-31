using Microsoft.AspNetCore;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace FluentCMS.Core.Identity.Oidc;

// The form reader of ASP.NET Core throws for a form it cannot read, one with an encoded U+0000 among them, which OpenIddict
// lets through as a server error. The form that is read here is the one OpenIddict reads next.
internal sealed class UnreadableFormHandler<TContext> : IOpenIddictServerHandler<TContext>
    where TContext : BaseValidatingContext
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<TContext>()
            .UseSingletonHandler<UnreadableFormHandler<TContext>>()
            .SetOrder(int.MinValue)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(TContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Transaction.GetHttpRequest() is not { HasFormContentType: true } request)
        {
            return;
        }

        try
        {
            await request.ReadFormAsync(request.HttpContext.RequestAborted);
        }
        catch (InvalidDataException)
        {
            context.Reject(Errors.InvalidRequest, "The form of the request cannot be read.");
        }
    }
}
