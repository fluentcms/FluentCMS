using System.Text;
using System.Text.Json;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Identity;
using FluentCMS.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace FluentCMS.Admin.Hosting;

public static class AdminHostingExtensions
{
    private const int BeforeStaticAssets = -1_000;

    // MapStaticAssets gives its endpoints the order -100: where a host's own mapping has a file of its wwwroot/admin/ at a path
    // of the admin's, the admin's wins, from the package's build or from an admin app's project alike.
    private const int BeforeHostAssets = -101;

    private const string Surface = "admin";

    // The admin of admin spec 6.1, with FluentCms:Admin from configuration winning over what configure sets. While
    // FluentCms:Admin:Enabled is true, its default, it registers the admin's client under cms.Clients.AdminClientId, unless the
    // host or FluentCms:Clients lists one there, which then wins whole and which the startup report names when the admin cannot
    // sign in with it. While it is false and the options list no client, it deletes
    // the client it registered before; while they list any, the host deletes it, as any client they no longer list.
    public static FluentCmsBuilder AddAdmin(this FluentCmsBuilder cms, Action<AdminOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(cms);

        if (cms.Services.Any(service => service.ServiceType == typeof(AdminSite)))
        {
            return cms;
        }

        var options = new AdminOptions();
        configure?.Invoke(options);
        cms.Services.AddFluentCmsOptions(AdminOptions.Section, options, admin => admin.Validate());
        cms.Services.AddSingleton<AdminClientRegistration>();
        cms.Services.AddSingleton<IPostConfigureOptions<ClientOptions>>(services => services.GetRequiredService<AdminClientRegistration>());
        cms.Services.AddSingleton<IInsecureDefaultSource, AdminClientReport>();
        cms.Services.AddHostedService<AdminClientRemoval>();
        cms.Services.AddSingleton<AdminSite>();
        return cms;
    }

    // Serves the admin at /admin, under FluentCms:ReverseProxy:PathBase: the host's static web assets, which are the admin
    // app's when the host references its project and the package's first-party build otherwise, which is under a base path of
    // its own, so that the host's own files are not served there, through MapStaticAssets (fingerprinted files cached for good, compressed
    // copies by Accept-Encoding); index.html with its <base href> set, for /admin/ and every client route; and config.json
    // built from FluentCms:Admin. index.html and config.json are never cached. With FluentCms:Admin:Enabled false nothing is
    // mapped, and /admin is a 404 like any unknown path. staticAssetsManifestPath is that of MapStaticAssets.
    public static IEndpointConventionBuilder MapFluentCmsAdmin(this IEndpointRouteBuilder endpoints, string? staticAssetsManifestPath = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var services = endpoints.ServiceProvider;
        if (services.GetService<AdminSite>() is not { } site)
        {
            throw FluentCmsConfigurationException.NotRegistered(
                "MapFluentCmsAdmin found no admin services. Call cms.AddAdmin() inside AddFluentCms(...).");
        }

        endpoints.EnsureFluentCmsPipeline(nameof(MapFluentCmsAdmin));

        if (!services.GetRequiredService<AdminOptions>().Enabled)
        {
            return new Conventions();
        }

        // At start, so that a host without the app, or an app whose index.html the host cannot set the base of, does not start.
        var manifest = Path.Combine(AppContext.BaseDirectory, staticAssetsManifestPath ?? $"{services.GetRequiredService<IWebHostEnvironment>().ApplicationName}.staticwebassets.endpoints.json");
        if (!File.Exists(manifest))
        {
            throw FluentCmsConfigurationException.NotRegistered(
                $"MapFluentCmsAdmin found no manifest of static web assets at {manifest}. A host that references FluentCMS.Admin.Hosting as a package gets the first-party build as its static web assets; one that references an admin app's project, such as FluentCMS.Admin.App, gets that app's files.");
        }

        var (assetBase, files) = AdminAssets(manifest);
        var admin = endpoints.MapGroup(AdminSite.Path).WithFluentCmsSurface(Surface);

        // The app's index.html and its sample config.json are answered as the endpoints below answer them, also where the
        // content negotiation of MapStaticAssets picks a compressed copy; their fingerprinted and compressed paths are not.
        // The app's other files read nothing of the instance, so they count under the static files limit, and the documents,
        // the endpoints below and the fallback under the coarse one.
        Func<HttpContext, string> policy = site.ContentSecurityPolicy;
        string[] methods = [HttpMethods.Get, HttpMethods.Head];
        // Under the group, the package's files are routed without their base path, and the host's own files beside them are not
        // the admin's to serve; those of an app's project the host references are at the root already.
        // The package's files never change while the host runs, so they are mapped without the reload at run time that
        // MapStaticAssets gives a build's manifest: a restore writes them later than the times the manifest holds, which that
        // reload takes for a change, and it then sends stored gzip under the Content-Encoding of the Brotli copy (#3941).
        var assets = (assetBase.Length == 0 ? (IEndpointRouteBuilder)admin : new WithoutRuntimeReload(admin)).MapStaticAssets(manifest);
        assets.Add(endpoint =>
        {
            var route = (RouteEndpointBuilder)endpoint;
            var path = route.RoutePattern.RawText?.TrimStart('/') ?? "";
            if (!path.StartsWith(assetBase, StringComparison.Ordinal))
            {
                endpoint.Metadata.Add(new SuppressMatchingMetadata());
                return;
            }

            route.RoutePattern = RoutePatternFactory.Parse(path[assetBase.Length..]);
            route.Order = BeforeHostAssets;

            if (!endpoint.Metadata.OfType<StaticAssetDescriptor>().Any(asset => IsDocument(asset.AssetPath, assetBase)))
            {
                endpoint.WithFluentCmsStaticFiles();
                return;
            }

            path = route.RoutePattern.RawText ?? "";
            if (path.EndsWith("/" + AdminSite.ConfigurationFile, StringComparison.Ordinal) || path == AdminSite.ConfigurationFile)
            {
                endpoint.RequestDelegate = context => ConfigurationAsync(context, site);
            }
            else if (path.EndsWith("/" + AdminSite.IndexFile, StringComparison.Ordinal) || path == AdminSite.IndexFile)
            {
                endpoint.RequestDelegate = context => PageAsync(context, site);
                endpoint.WithContentSecurityPolicy(policy);
            }
            else
            {
                endpoint.RequestDelegate = NotFound;
            }
        });

        var root = admin.MapMethods("/", methods, (HttpContext context) => PageAsync(context, site));
        var index = admin.MapMethods("/" + AdminSite.IndexFile, methods, (HttpContext context) => PageAsync(context, site));
        var configuration = admin.MapMethods("/" + AdminSite.ConfigurationFile, methods, (HttpContext context) => ConfigurationAsync(context, site));
        var routes = admin.MapFallback("{**path:nonfile}", (HttpContext context, string path) =>
            path.StartsWith("_framework/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("_content/", StringComparison.OrdinalIgnoreCase)
                ? NotFound(context)
                : PageAsync(context, site))
            .WithMetadata(new HttpMethodMetadata(methods));

        // Before the app's own copies of the same paths, whose endpoints MapStaticAssets gives the order -100.
        foreach (var builder in new[] { root, index, configuration })
        {
            builder.Add(endpoint => ((RouteEndpointBuilder)endpoint).Order = BeforeStaticAssets);
        }

        foreach (var builder in new[] { root, index, routes })
        {
            builder.WithContentSecurityPolicy(policy);
        }

        // A publish holds the files in its wwwroot; a host run from its build in Development finds them through the static web
        // assets the builder adds to the web root, and in another environment finds none.
        site.Load(assetBase, files);

        return new Conventions(assets, root, index, configuration, routes);
    }

    private static bool IsDocument(string assetPath, string assetBase)
    {
        var path = assetPath.EndsWith(".gz", StringComparison.Ordinal) ? assetPath[..^3]
            : assetPath.EndsWith(".br", StringComparison.Ordinal) ? assetPath[..^3]
            : assetPath;
        return path == assetBase + AdminSite.IndexFile || path == assetBase + AdminSite.ConfigurationFile;
    }

    // Where the admin's files are among the host's static web assets: under AdminSite.PackageBase, with the files to check,
    // when the package's build is among them, else at the root, as an app's the host references, with none to check.
    private static (string Base, List<string> Files) AdminAssets(string manifest)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var endpoints = document.RootElement.TryGetProperty("Endpoints", out var list)
            ? list.EnumerateArray().Select(endpoint => (Route: endpoint.GetProperty("Route").GetString() ?? "", File: endpoint.GetProperty("AssetFile").GetString() ?? "")).ToList()
            : [];
        var assetBase = endpoints.Any(endpoint => endpoint.Route == AdminSite.PackageBase + AdminSite.IndexFile) ? AdminSite.PackageBase : "";
        return assetBase.Length == 0 ? (assetBase, [])
            : (assetBase, [.. endpoints.Where(endpoint => endpoint.Route.StartsWith(assetBase, StringComparison.Ordinal)).Select(endpoint => endpoint.File).Distinct(StringComparer.Ordinal)]);
    }

    private static Task NotFound(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    private static async Task PageAsync(HttpContext context, AdminSite site)
    {
        // The app's router takes only addresses under its base, which is written as configured: /admin, and /ADMIN/ or a path
        // base in another case, go to the address the base names. The rest is built from the decoded path with each segment
        // escaped again, so that no %2e%2e or // a request carries escaped can lead the browser out of the base, and a dot
        // segment is refused.
        var request = context.Request;
        var path = request.Path.Value ?? "";
        if (!string.Equals(request.PathBase.Value ?? "", site.PathBase, StringComparison.Ordinal) || !path.StartsWith(AdminSite.Path + "/", StringComparison.Ordinal))
        {
            var segments = path.Length > AdminSite.Path.Length ? path[(AdminSite.Path.Length + 1)..].Split('/') : [];
            if (segments.Any(segment => segment is "." or ".."))
            {
                await NotFound(context);
                return;
            }

            context.Response.Redirect(site.BaseHref + string.Join('/', segments.Select(Uri.EscapeDataString)) + request.QueryString.ToUriComponent());
            return;
        }
        var html = await site.IndexAsync(context.RequestAborted);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        // Preview is a frame, which this leaves alone; nothing of the admin needs a window of another origin it opened (spec 6.1).
        context.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
        await context.Response.WriteAsync(html, Encoding.UTF8, context.RequestAborted);
    }

    private static async Task ConfigurationAsync(HttpContext context, AdminSite site)
    {
        var json = site.Configuration(context.Request);
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentLength = json.Length;
        await context.Response.Body.WriteAsync(json, context.RequestAborted);
    }

    // The endpoints with a configuration where ReloadStaticAssetsAtRuntime, the switch MapStaticAssets reads, is false.
    private sealed class WithoutRuntimeReload(IEndpointRouteBuilder endpoints) : IEndpointRouteBuilder, IServiceProvider
    {
        private readonly IConfiguration _configuration = new ReloadOff(endpoints.ServiceProvider.GetRequiredService<IConfiguration>());

        public IServiceProvider ServiceProvider => this;

        public ICollection<EndpointDataSource> DataSources => endpoints.DataSources;

        public IApplicationBuilder CreateApplicationBuilder() => endpoints.CreateApplicationBuilder();

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IConfiguration) ? _configuration : endpoints.ServiceProvider.GetService(serviceType);
    }

    // The host's configuration read through, but for the switch. A configuration built on top of the host's would hold a
    // callback on the host's reload token until disposed, which nothing here could do at the right time.
    private sealed class ReloadOff(IConfiguration host) : IConfiguration
    {
        private const string Switch = "ReloadStaticAssetsAtRuntime";

        private static readonly IConfigurationSection Off = new ConfigurationBuilder()
            .AddInMemoryCollection([new(Switch, "false")])
            .Build()
            .GetSection(Switch);

        public string? this[string key]
        {
            get => IsSwitch(key) ? Off.Value : host[key];
            set => host[key] = value;
        }

        public IConfigurationSection GetSection(string key) => IsSwitch(key) ? Off : host.GetSection(key);

        public IEnumerable<IConfigurationSection> GetChildren() => host.GetChildren().Select(section => IsSwitch(section.Key) ? Off : section);

        public IChangeToken GetReloadToken() => host.GetReloadToken();

        private static bool IsSwitch(string key) => string.Equals(key, Switch, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Conventions(params IEndpointConventionBuilder[] builders) : IEndpointConventionBuilder
    {
        public void Add(Action<EndpointBuilder> convention)
        {
            foreach (var builder in builders)
            {
                builder.Add(convention);
            }
        }

        public void Finally(Action<EndpointBuilder> finallyConvention)
        {
            foreach (var builder in builders)
            {
                builder.Finally(finallyConvention);
            }
        }
    }
}
