using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Core.Identity;

// The handler of an OpenID Connect provider of either pool. The form reader of ASP.NET Core throws for a form it cannot read,
// one with an encoded U+0000 among them. The handler catches that at the callback, but not at the provider's sign-out (#4362).
internal sealed class ProviderOpenIdConnectHandler(IOptionsMonitor<OpenIdConnectOptions> options, ILoggerFactory logger, HtmlEncoder htmlEncoder, UrlEncoder encoder)
    : OpenIdConnectHandler(options, logger, htmlEncoder, encoder)
{
    protected override async Task<bool> HandleRemoteSignOutAsync()
    {
        try
        {
            return await base.HandleRemoteSignOutAsync();
        }
        catch (InvalidDataException exception)
        {
            throw new BadHttpRequestException("The form of the request cannot be read.", exception);
        }
    }
}
