using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.DependencyInjection;

// The route groups of Appendix B that MapFluentCms creates.
internal enum FluentCmsEndpointGroup
{
    Delivery,
    Management,
    Members,
    Connect,
    Account,
    Health,
    WellKnown,
}

internal sealed record FluentCmsEndpoints(FluentCmsEndpointGroup Group, Action<RouteGroupBuilder> Map);

internal static class FluentCmsEndpointGroups
{
    public static readonly IReadOnlyList<(FluentCmsEndpointGroup Group, string Prefix)> Prefixes =
    [
        (FluentCmsEndpointGroup.Delivery, "/api/delivery/v1"),
        (FluentCmsEndpointGroup.Management, "/api/management/v1"),
        (FluentCmsEndpointGroup.Members, "/api/members/v1"),
        (FluentCmsEndpointGroup.Connect, "/connect"),
        (FluentCmsEndpointGroup.Account, "/account"),
        (FluentCmsEndpointGroup.Health, "/health"),
        (FluentCmsEndpointGroup.WellKnown, "/.well-known"),
    ];

    public static string PrefixOf(FluentCmsEndpointGroup group) => Prefixes.Single(item => item.Group == group).Prefix;

    // The surface a group's endpoints count under. Discovery and the key set belong to the authorization server.
    public static string SurfaceOf(FluentCmsEndpointGroup group) =>
        (group == FluentCmsEndpointGroup.WellKnown ? FluentCmsEndpointGroup.Connect : group).ToString().ToLowerInvariant();

    // How an area's registration puts its endpoints in a group; MapFluentCms maps them in the order they were added.
    public static IServiceCollection AddFluentCmsEndpoints(this IServiceCollection services, FluentCmsEndpointGroup group, Action<RouteGroupBuilder> map)
    {
        ArgumentNullException.ThrowIfNull(map);

        return services.AddSingleton(new FluentCmsEndpoints(group, map));
    }
}
