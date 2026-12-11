using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace FluentCMS.Plugins;

/// <summary>The endpoints a plugin maps in <see cref="IPlugin.Configure"/>.</summary>
public static class PluginAppBuilderExtensions
{
    /// <summary>
    /// A group under the route group of FluentCMS, such as <c>/media</c>, behind the path base. Its endpoints run inside the
    /// operation of their request, with the principal of the FluentCMS authentication scheme, the Delivery rate limit and
    /// CORS policy, and no output cache unless an endpoint adds one. They need a signed-in caller, a bearer token or an API
    /// key, and answer 401 to any other; an endpoint that is public on purpose opts out with <c>AllowAnonymous()</c>.
    /// What the caller may do is still the plugin's to check, with <c>IPermissionChecker</c>. A prefix under a group of
    /// core, such as <c>/api/management/v1</c>, stops the host; <see cref="MapManagement"/> is for the Management API and
    /// <see cref="MapDelivery"/> for the Delivery API.
    /// </summary>
    /// <param name="app">The builder of the plugin.</param>
    /// <param name="prefix">The prefix, starting with a slash.</param>
    /// <returns>The group.</returns>
    public static RouteGroupBuilder MapGroup(this IPluginAppBuilder app, string prefix) => Endpoints(app).MapGroup(prefix);

    /// <summary>
    /// A group under <c>/api/management/v1</c>, such as <c>/media</c> for <c>/api/management/v1/media</c>. Its endpoints get
    /// what the Management API has: the operation of their request, a principal with the <c>management</c> scope, the
    /// Management rate limit and CORS policy, and a place in the OpenAPI document.
    /// </summary>
    /// <param name="app">The builder of the plugin.</param>
    /// <param name="prefix">The prefix, starting with a slash.</param>
    /// <returns>The group.</returns>
    public static RouteGroupBuilder MapManagement(this IPluginAppBuilder app, string prefix) => Endpoints(app).MapManagement(prefix);

    /// <summary>
    /// A group under <c>/api/delivery/v1</c>, such as <c>/media</c> for <c>/api/delivery/v1/media</c>. Its endpoints get
    /// what the Delivery API has: the operation of their request, with the site and locale it names, an anonymous caller
    /// read as the Public role of its site, the Delivery rate limit, CORS policy (GET and HEAD) and output cache, and a place
    /// in the OpenAPI document. The output cache keeps a 200 answer to a GET or HEAD without credentials, or with an API key,
    /// by path, query, site and locale header and caller, and lets it go when its site is updated or a role changes; an
    /// endpoint whose answer depends on anything else opts out with <c>CacheOutput(policy =&gt; policy.NoCache())</c>. The
    /// endpoint sets its own <c>Cache-Control</c>. What the caller may read is the plugin's to check, with
    /// <c>IPermissionChecker</c>. A first segment that is a route parameter or the name of a content type stops the host.
    /// </summary>
    /// <param name="app">The builder of the plugin.</param>
    /// <param name="prefix">The prefix, starting with a slash.</param>
    /// <returns>The group.</returns>
    public static RouteGroupBuilder MapDelivery(this IPluginAppBuilder app, string prefix) => Endpoints(app).MapDelivery(prefix);

    /// <summary>
    /// Limits the endpoints by the class of the caller, in place of the Delivery limit of <see cref="MapGroup"/>: a caller
    /// with the <c>management</c> scope is counted per principal at the Management rate, and any other per API key or
    /// client address at the Delivery rate. It is for an endpoint that serves both, such as a GraphQL endpoint. The
    /// endpoints count apart from the REST APIs.
    /// </summary>
    /// <typeparam name="TBuilder">The type of the endpoint or group builder.</typeparam>
    /// <param name="builder">An endpoint or a group of a plugin.</param>
    /// <returns>The builder.</returns>
    public static TBuilder RequireCallerRateLimit<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder => builder.RequireRateLimiting(PluginRateLimits.CallerPolicy);

    /// <summary>
    /// Describes the body an endpoint reads by itself, from the request rather than a parameter, in the OpenAPI document.
    /// Routing is not told the media type, so a request of another type still reaches the endpoint, which answers it with
    /// its own problem rather than a bare 415.
    /// </summary>
    /// <typeparam name="T">The type whose schema describes the body.</typeparam>
    /// <param name="builder">An endpoint of a plugin.</param>
    /// <param name="optional">Whether a request may leave the body out.</param>
    /// <param name="description">What the document says of the body.</param>
    /// <param name="mediaType">The media type the document names, such as <c>multipart/form-data</c>; <c>application/json</c> when null.</param>
    /// <returns>The builder.</returns>
    public static RouteHandlerBuilder Takes<T>(this RouteHandlerBuilder builder, bool optional = false, string? description = null, string? mediaType = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new RequestBodyMetadata(typeof(T), optional, description, mediaType));
    }

    /// <summary>
    /// Describes, in the OpenAPI document, the optional <c>If-Match</c> an endpoint reads with
    /// <see cref="EntityVersions.IfMatch"/>, and its 412 when the record is at another version.
    /// </summary>
    /// <param name="builder">An endpoint of a plugin.</param>
    /// <returns>The builder.</returns>
    public static RouteHandlerBuilder TakesIfMatch(this RouteHandlerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new VersionMetadata(IfMatch: true));
    }

    /// <summary>
    /// Describes, in the OpenAPI document, the required <c>If-Match</c> an endpoint reads with
    /// <see cref="EntityVersions.RequiredIfMatch"/>: a 428 without it, and a 412 when the record is at another version.
    /// </summary>
    /// <param name="builder">An endpoint of a plugin.</param>
    /// <returns>The builder.</returns>
    public static RouteHandlerBuilder RequiresIfMatch(this RouteHandlerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new VersionMetadata(IfMatch: true, Required: true));
    }

    /// <summary>Describes, in the OpenAPI document, the <c>ETag</c> an endpoint's success gives with <see cref="EntityVersions.SetETag"/>.</summary>
    /// <param name="builder">An endpoint of a plugin.</param>
    /// <returns>The builder.</returns>
    public static RouteHandlerBuilder GivesETag(this RouteHandlerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new VersionMetadata(IfMatch: false));
    }

    /// <summary>
    /// A group under the route group of FluentCMS that is an OAuth protected resource of its own (RFC 9728), as <c>/mcp</c>
    /// is. Its endpoints run inside the operation of their request with the origin of <paramref name="resource"/>, the
    /// Management rate limit and CORS policy, and no output cache. They need a caller the FluentCMS authentication scheme
    /// signed in, and no endpoint opts out: a request without credentials is answered 401 with a <c>WWW-Authenticate</c>
    /// header that names the metadata of the resource, and a bearer token without the scope of the resource 403 with
    /// <c>insufficient_scope</c>. An API key holds no OAuth scope and is taken by its class. Core serves the metadata at
    /// <c>/.well-known/oauth-protected-resource{prefix}</c>, and at <c>/.well-known/oauth-protected-resource</c> while the
    /// host has one protected resource, and the authorization server accepts the public URL of the group as the
    /// <c>resource</c> parameter of a request (RFC 8707). What the caller may do is still the plugin's to check, through the
    /// services. A prefix under a group of core or with a route parameter stops the host.
    /// </summary>
    /// <param name="app">The builder of the plugin.</param>
    /// <param name="prefix">The prefix, starting with a slash, such as <c>/mcp</c>.</param>
    /// <param name="resource">The scope a bearer token needs, and the origin of the operations.</param>
    /// <returns>The group.</returns>
    public static RouteGroupBuilder MapProtectedResource(this IPluginAppBuilder app, string prefix, ProtectedResourceOptions resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        return Endpoints(app).MapProtectedResource(prefix, resource);
    }

    private static IPluginEndpointBuilder Endpoints(IPluginAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app as IPluginEndpointBuilder
            ?? throw new InvalidOperationException($"{app.GetType().FullName} is not the plugin builder of a FluentCMS host, which is the only one that maps endpoints.");
    }
}
