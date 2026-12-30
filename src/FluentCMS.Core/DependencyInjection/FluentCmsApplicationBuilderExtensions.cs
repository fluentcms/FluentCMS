using FluentCMS.Core.Api.Account;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Api.Management;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.DependencyInjection;

public static class FluentCmsApplicationBuilderExtensions
{
    // The request pipeline of FluentCMS in the order it works in: what FluentCms:ReverseProxy asks for (forwarded headers,
    // the path base, HSTS and the HTTPS redirect), the exception handler, routing, the request counter, security headers,
    // the schema header, CORS, the gate that holds FluentCMS routes to the path base, the refusal of a hosted page over plain http, a coarse
    // limit per client address, the request limits, the read of the token keys when this instance's copy is 30 seconds old,
    // authentication, the rate limiter of the endpoints, authorization, the step that drops the body of a HEAD and the
    // output cache. The proxy part comes first so that everything after it sees the scheme and client address the proxy
    // forwarded, the refusal over http included. The coarse limit and the body cap come before authentication so that a
    // flood or an oversized body is turned away before it reaches a key lookup or the token endpoint, which reads its body
    // there, and the rate limiter after it because a key or principal is what it partitions by. The token keys are read
    // right before authentication, so that a token is checked against the keys of that moment, and after the limits, so
    // that a flood causes no read. Authorization comes before the output cache, so that a policy the host puts on
    // MapFluentCms holds for a cached answer too. The output cache comes last so that a cached answer is still limited, and
    // so that it knows who is asking. The counter sits right after routing so that it counts what the layers after it turn
    // away, the gate's 404 included. A host adds this once, before MapFluentCms; it does not call UsePathBase,
    // UseForwardedHeaders, UseAuthorization or UseOutputCache itself, and one that still calls UseAuthorization after it
    // runs the host's policies twice, which changes nothing but the cost.
    public static IApplicationBuilder UseFluentCms(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var state = app.ApplicationServices.GetService<ApiPipelineState>() ?? throw new FluentCmsConfigurationException(
            HostErrorCodes.NotRegistered,
            "UseFluentCms found no FluentCMS services. Call builder.Services.AddFluentCms(...) before building the app.");
        state.Configured = true;

        var proxy = app.ApplicationServices.GetRequiredService<ReverseProxyOptions>();
        ReverseProxyPipeline.Use(app, proxy);
        app.UseExceptionHandler();
        app.UseRouting();
        app.UseMiddleware<RequestMetricsMiddleware>();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<SchemaHeaderMiddleware>();
        app.UseCors();
        if (!string.IsNullOrEmpty(proxy.PathBase))
        {
            app.UseMiddleware<PathBaseGateMiddleware>();
        }

        app.UseMiddleware<HostedPageHttpsMiddleware>();
        app.UseMiddleware<PreAuthRateLimitMiddleware>();
        app.UseMiddleware<RequestLimitsMiddleware>();
        app.UseMiddleware<SigningKeyRefreshMiddleware>();
        app.UseMiddleware<RuntimeSchemaRefreshMiddleware>();
        app.UseAuthentication();
        app.UseMiddleware<ApiAuthenticationMiddleware>();
        app.UseRateLimiter();
        app.UseAuthorization();
        app.UseMiddleware<HeadRequestMiddleware>();
        app.UseOutputCache();
        return app;
    }
}
