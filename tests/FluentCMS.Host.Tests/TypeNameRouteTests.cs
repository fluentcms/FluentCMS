using FluentCMS.Analyzers;
using FluentCMS.Core.Schema;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Host.Tests;

// A route with a fixed segment where another has the name of a type wins over it, so a type of that name is out of its reach.
// A type in code may have any name, so there is such a route only beside GET /types/{name}, and GET /types/{name}/detail reads
// that type.
public sealed class TypeNameRouteTests : IAsyncDisposable
{
    private const string Delivery = "/api/delivery/v1/";

    private readonly HostUnderTest _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    // A new route beside GET /types/{name} fails this until the analyzer warns of its name, and one anywhere else has to move. Under
    // the Delivery API the routes of plugins are held to the types at start instead, each by its first segment.
    [Fact]
    public async Task ATypeOfAnyNameIsReachedButAtOneAddressWhoseNamesTheAnalyzerKnows()
    {
        var app = await _host.StartAsync();
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(route => (Path: route.RoutePattern.RawText!, Segments: route.RoutePattern.RawText!.Trim('/').Split('/'), route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods))
            .ToList();
        List<(string Path, string Name)> taken = [];
        foreach (var ofType in routes)
        {
            for (var at = 0; at < ofType.Segments.Length; at++)
            {
                if (IsTypeName(ofType.Segments, at))
                {
                    taken.AddRange(routes.Where(other => Takes(other, ofType, at)).Select(other => (ofType.Path, other.Segments[at])));
                }
            }
        }

        var inDelivery = taken.Where(one => one.Path.StartsWith(Delivery, StringComparison.Ordinal)).Select(one => one.Name).ToHashSet();
        var plugins = app.Services.GetRequiredService<PluginDeliveryNames>();
        inDelivery.ShouldNotBeEmpty();
        inDelivery.ShouldAllBe(name => plugins.PluginOf(name) != null);
        taken.Where(one => !one.Path.StartsWith(Delivery, StringComparison.Ordinal)).ShouldBe(StorageNames.TypeAddresses.Select(name => ("/api/management/v1/types/{name}", name)), ignoreOrder: true);
        routes.ShouldContain(route => route.Path == "/api/management/v1/types/{name}/detail");
    }

    private static bool IsTypeName(string[] segments, int at) => segments[at] == "{type}" || (segments[at] == "{name}" && segments[at - 1] == "types");

    private static bool Takes((string Path, string[] Segments, IReadOnlyList<string>? Methods) other, (string Path, string[] Segments, IReadOnlyList<string>? Methods) ofType, int at) =>
        other.Segments.Length == ofType.Segments.Length
        && !IsParameter(other.Segments[at])
        && other.Segments.Zip(ofType.Segments).Where((_, index) => index != at).All(pair => IsParameter(pair.First) || IsParameter(pair.Second) || string.Equals(pair.First, pair.Second, StringComparison.OrdinalIgnoreCase))
        && (other.Methods is null || ofType.Methods is null || other.Methods.Intersect(ofType.Methods, StringComparer.OrdinalIgnoreCase).Any());

    private static bool IsParameter(string segment) => segment.StartsWith('{');
}
