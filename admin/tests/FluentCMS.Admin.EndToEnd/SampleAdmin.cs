using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace FluentCMS.Admin.EndToEnd;

// The admin with the sample half (FluentCMS.Admin.SampleApp), which the reference host does not ship: its files are published
// with no build and given to pages in place of the host's, and GET /plugins names the half's plugin. The pages, their policy, the
// sign-in and the API stay the host's, which does not know the permission of the half, so its manifest asks for one it knows.
internal static class SampleAdmin
{
    // Stands in the manifest for the half's own permission.
    public const string Permission = "plugins.manage";

    private static readonly TimeSpan PublishTimeout = TimeSpan.FromMinutes(10);

    public static async Task ServeAsync(EndToEndHost host, IReadOnlyList<IPage> pages, CancellationToken cancellationToken)
    {
        var files = Path.Combine(await PublishAsync(host, cancellationToken), "wwwroot");
        const string Manifests = "fluentcms-admin.plugins.json";
        var manifests = (await File.ReadAllTextAsync(Path.Combine(files, Manifests), cancellationToken)).Replace("reviews.notes.manage", Permission, StringComparison.Ordinal);

        using var api = await host.ManagementClientAsync();
        var plugins = (await api.GetFromJsonAsync<JsonObject>("api/management/v1/plugins", cancellationToken))!;
        var reviews = plugins["items"]!.AsArray().First(plugin => (bool)plugin!["enabled"]!)!.DeepClone();
        reviews["name"] = "reviews";
        plugins["items"]!.AsArray().Add(reviews);
        foreach (var page in pages)
        {
            await page.RouteAsync(new Regex("^" + Regex.Escape(host.Admin.AbsoluteUri) + "(_framework/|_content/)"), async route =>
            {
                var path = Path.Combine(files, Uri.UnescapeDataString(route.Request.Url[host.Admin.AbsoluteUri.Length..].Split('?')[0]));
                await (File.Exists(path) ? route.FulfillAsync(new RouteFulfillOptions { Path = path, ContentType = ContentType(path) }) : route.FulfillAsync(new RouteFulfillOptions { Status = 404 }));
            });
            await page.RouteAsync(new Uri(host.Admin, Manifests).AbsoluteUri, route => route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = manifests }));
            await page.RouteAsync(new Regex("/api/management/v1/plugins(\\?.*)?$"), route => route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = plugins.ToJsonString() }));
        }
    }

    private static async Task<string> PublishAsync(EndToEndHost host, CancellationToken cancellationToken)
    {
        var directory = host.NewDirectory().FullName;
        string[] properties = ["-p:UseAppHost=false", "-p:WasmBuildNative=false", .. Repository.PseudoCultures ? ["-p:FluentCmsAdminPseudoCultures=true"] : Array.Empty<string>()];
        var (exitCode, _, tail) = await ChildProcess.RunAsync(
            "dotnet",
            ["publish", Repository.SampleAppProject, "-c", Repository.Configuration, "--no-build", "-o", directory, .. properties, "-nologo", "-nodeReuse:false"],
            Repository.Root,
            new Dictionary<string, string?> { ["MSBUILDDISABLENODEREUSE"] = "1" },
            PublishTimeout,
            input: null,
            cancellationToken);
        return exitCode == 0 ? directory : throw new InvalidOperationException($"Publishing the sample admin ({Repository.Configuration}, with no build) exited with {exitCode}.{Environment.NewLine}{tail}");
    }

    private static string ContentType(string path) => Path.GetExtension(path) switch
    {
        ".js" => "text/javascript",
        ".css" => "text/css",
        ".json" => "application/json",
        ".wasm" => "application/wasm",
        ".svg" => "image/svg+xml",
        _ => "application/octet-stream",
    };
}
