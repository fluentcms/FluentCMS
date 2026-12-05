using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace FluentCMS.Core.Identity.Oidc;

// While the active key of a use is one the key ring cannot read, the server issues nothing (ADR 0008): a sign-in is
// refused with temporarily_unavailable before a token it presents is redeemed, so a refresh token works again once the
// operator restores the ring key or revokes the keys.
internal sealed class UnreadableKeyHandler(SigningKeyRing ring, TimeProvider time) : IOpenIddictServerHandler<ProcessSignInContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessSignInContext>()
            .UseSingletonHandler<UnreadableKeyHandler>()
            .SetOrder(OpenIddictServerHandlers.ValidateSignInDemand.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(ProcessSignInContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (ring.UnreadableActive(time.GetUtcNow()) is [var unreadable, ..])
        {
            context.Reject(
                Errors.TemporarilyUnavailable,
                $"The server cannot read its active {(unreadable.Use == SigningKey.Signing ? "signing" : "encryption")} key, so it issues no token. Try again later.");
        }

        return ValueTask.CompletedTask;
    }
}
