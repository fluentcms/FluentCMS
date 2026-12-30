using System.IO.Compression;
using System.Net;
using System.Text;
using FluentCMS.Admin.Hosting;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Identity;
using FluentCMS.Data.Sqlite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.ApiTests;

// What FluentCMS.Admin.Hosting does with a host beside config.json (admin spec 6.1): the admin client's row as the admin is
// turned off or kept on, a path base it refuses at start, the page's opener policy with preview on, the package's build under
// its base path beside the host's own files, and a file of the admin missing at start. One database across
// the starts of a test, as an instance restarted with other settings.
public sealed class HostingStartTests : IAsyncDisposable
{
    private const string AdminClientId = "fluentcms-admin";

    private const string Package = "_content/FluentCMS.Admin.Hosting/";

    private const string OtherClientId = "website";

    private const string ThirdClientId = "kiosk";

    // Core's log events of the clients the options no longer list: deleted, and kept for a list of none.
    private const int ClientDeleted = 9002;
    private const int ClientsKept = 9003;

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluentcms-admin-hosting-start-");

    private WebApplication? _app;

    [Fact]
    public async Task TurningTheAdminOffDeletesTheClientItRegistered()
    {
        await StartAsync(Settings(enabled: true));
        (await AdminClientAsync()).ShouldNotBeNull();

        await StartAsync(Settings(enabled: false));

        (await AdminClientAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task KeepingTheAdminOnKeepsItsClient()
    {
        await StartAsync(Settings(enabled: true));
        var client = (await AdminClientAsync()).ShouldNotBeNull();

        await StartAsync(Settings(enabled: true));

        (await AdminClientAsync()).ShouldBe(client);
    }

    // With no client listed the host keeps those it registered, and one the operator configured is not the admin's own.
    [Fact]
    public async Task AnAdminClientTheOperatorConfiguredIsKeptWhenTheAdminIsTurnedOff()
    {
        var configured = Settings(enabled: true);
        configured[$"FluentCms:Clients:Applications:{AdminClientId}:RedirectUris:0"] = "https://admin.example.com/authentication/login-callback";
        configured[$"FluentCms:Clients:Applications:{AdminClientId}:Scopes:0"] = "openid";
        await StartAsync(configured);
        var client = (await AdminClientAsync()).ShouldNotBeNull();

        await StartAsync(Settings(enabled: false));

        (await AdminClientAsync()).ShouldBe(client);
    }

    // An admin of the operator's own, served under the id and the display name of the package's client, which the options list.
    [Fact]
    public async Task AListedAdminClientWithTheRegistrationsDisplayNameIsKeptWhileTheAdminIsOff()
    {
        var own = Settings(enabled: false);
        own[$"FluentCms:Clients:Applications:{AdminClientId}:DisplayName"] = "FluentCMS admin";
        own[$"FluentCms:Clients:Applications:{AdminClientId}:RedirectUris:0"] = "https://admin.example.com/authentication/login-callback";
        own[$"FluentCms:Clients:Applications:{AdminClientId}:Scopes:0"] = "openid";
        await StartAsync(own);
        var client = (await AdminClientAsync()).ShouldNotBeNull();

        await StartAsync(own);

        (await AdminClientAsync()).ShouldBe(client);
    }

    // A client registered some other way than from the options is not the package's, whatever its name.
    [Fact]
    public async Task AnAdminClientNotFromTheOptionsIsKeptWhenTheAdminIsOff()
    {
        await StartAsync(Settings(enabled: false));
        await using (var scope = _app!.Services.CreateAsyncScope())
        {
            var descriptor = new OpenIddictApplicationDescriptor
            {
                ClientId = AdminClientId,
                DisplayName = "FluentCMS admin",
                ClientType = OpenIddictConstants.ClientTypes.Public,
            };
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Token);
            await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(descriptor, AdminHost.Token);
        }

        var client = (await AdminClientAsync()).ShouldNotBeNull();

        await StartAsync(Settings(enabled: false));

        (await AdminClientAsync()).ShouldBe(client);
    }

    // A delete the database refuses, as a token arriving meanwhile makes it, leaves the row and lets the host start.
    [Fact]
    public async Task ADeleteTheDatabaseRefusesLeavesTheClientAndTheHostStarts()
    {
        await StartAsync(Settings(enabled: true));
        var client = (await AdminClientAsync()).ShouldNotBeNull();
        await StopAsync();
        await using (var connection = new SqliteConnection(ConnectionString))
        {
            await connection.OpenAsync(AdminHost.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER refuse BEFORE DELETE ON cms_oidc_application BEGIN SELECT RAISE(ABORT, 'refused'); END;";
            await command.ExecuteNonQueryAsync(AdminHost.Token);
        }

        var logs = new LogCapture();
        await StartAsync(Settings(enabled: false), logs);

        (await AdminClientAsync()).ShouldBe(client);
        logs.Entries.ShouldContain(entry => entry.Id == 40 && entry.Level == LogLevel.Warning);
    }

    // With another client listed the host deletes the admin's itself, and keeps the one listed.
    [Fact]
    public async Task TurningTheAdminOffBesideAnotherClientDeletesOnlyTheAdminsClient()
    {
        var on = WithAnotherClient(Settings(enabled: true));
        await StartAsync(on);
        (await AdminClientAsync()).ShouldNotBeNull();
        var other = (await ClientAsync(OtherClientId)).ShouldNotBeNull();

        await StartAsync(WithAnotherClient(Settings(enabled: false)));

        (await AdminClientAsync()).ShouldBeNull();
        (await ClientAsync(OtherClientId)).ShouldBe(other);
    }

    // A start that lost FluentCms:Clients, with the admin on by default: the client the admin adds does not make the list one
    // of the operator's, so the host keeps the clients it registered, with their sessions and tokens, as it did without it.
    [Fact]
    public async Task LosingTheClientsSectionKeepsTheConfiguredClientsWithTheAdminOnByDefault()
    {
        await StartAsync(WithAnotherClient(Unset()));
        var other = (await ClientAsync(OtherClientId)).ShouldNotBeNull();
        var (authorization, token) = await GrantAsync(OtherClientId);

        var logs = new LogCapture();
        await StartAsync(Unset(), logs);

        (await ClientAsync(OtherClientId)).ShouldBe(other);
        (await AdminClientAsync()).ShouldNotBeNull();
        (await ExistsAsync(authorization, token)).ShouldBe((true, true));
        logs.Entries.ShouldContain((ClientsKept, LogLevel.Warning));
        logs.Entries.ShouldNotContain(entry => entry.Id == ClientDeleted);
    }

    // The control: while the operator still lists a client, one it no longer lists goes, with the admin on as with it off.
    [Fact]
    public async Task WithAClientStillListedOneNoLongerListedIsDeletedWithTheAdminOn()
    {
        var both = WithAnotherClient(Unset());
        both[$"FluentCms:Clients:Applications:{ThirdClientId}:RedirectUris:0"] = "https://kiosk.example.com/callback";
        both[$"FluentCms:Clients:Applications:{ThirdClientId}:Scopes:0"] = "openid";
        await StartAsync(both);
        var other = (await ClientAsync(OtherClientId)).ShouldNotBeNull();
        (await ClientAsync(ThirdClientId)).ShouldNotBeNull();
        var (authorization, token) = await GrantAsync(ThirdClientId);

        await StartAsync(WithAnotherClient(Unset()));

        (await ClientAsync(OtherClientId)).ShouldBe(other);
        (await ClientAsync(ThirdClientId)).ShouldBeNull();
        (await ExistsAsync(authorization, token)).ShouldBe((false, false));
    }

    // A deployment that lived with a list of none before the upgrade, the admin off as it was by default, keeps its clients
    // at the first start with the admin on.
    [Fact]
    public async Task AListOfNoneBeforeTheUpgradeKeepsItsClientsWithTheAdminOn()
    {
        await StartAsync(WithAnotherClient(Settings(enabled: false)));
        var other = (await ClientAsync(OtherClientId)).ShouldNotBeNull();
        await StartAsync(Settings(enabled: false));
        (await ClientAsync(OtherClientId)).ShouldBe(other);

        await StartAsync(Unset());

        (await ClientAsync(OtherClientId)).ShouldBe(other);
        (await AdminClientAsync()).ShouldNotBeNull();
    }

    // A client the host lists in code with Configure<ClientOptions>, after the binding of the section, counts as listed.
    [Fact]
    public async Task AClientTheHostListsWithConfigureCountsAsListed()
    {
        await StartAsync(WithAnotherClient(Unset()));
        (await ClientAsync(OtherClientId)).ShouldNotBeNull();

        await StartAsync(Unset(), services: services => services.Configure<ClientOptions>(options => options.Applications[ThirdClientId] = Public(ThirdClientId)));

        (await ClientAsync(ThirdClientId)).ShouldNotBeNull();
        (await ClientAsync(OtherClientId)).ShouldBeNull();
    }

    // Clients the host lists in a post-configure of its own are the operator's too, whatever order it runs in: one it drops
    // goes, with its session, as one dropped from the configuration does.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClientDroppedFromTheHostsPostConfigureIsDeleted(bool adminOn)
    {
        var settings = adminOn ? Unset() : Settings(enabled: false);
        await StartAsync(settings, services: PostConfigured(OtherClientId, ThirdClientId));
        var other = (await ClientAsync(OtherClientId)).ShouldNotBeNull();
        var (authorization, token) = await GrantAsync(ThirdClientId);

        var logs = new LogCapture();
        await StartAsync(settings, logs, PostConfigured(OtherClientId));

        (await ClientAsync(OtherClientId)).ShouldBe(other);
        (await ClientAsync(ThirdClientId)).ShouldBeNull();
        (await ExistsAsync(authorization, token)).ShouldBe((false, false));
        logs.Entries.ShouldContain((ClientDeleted, LogLevel.Warning));
        logs.Entries.ShouldNotContain(entry => entry.Id == ClientsKept);
    }

    // A container built over the same services before the host's own, as a host's code may build one, runs the admin's
    // post-configure on the same options first; a lost section still keeps the clients.
    [Fact]
    public async Task ASecondContainerBeforeTheHostsKeepsTheClientsOfALostSection()
    {
        await StartAsync(WithAnotherClient(Unset()));
        var other = (await ClientAsync(OtherClientId)).ShouldNotBeNull();
        var (authorization, token) = await GrantAsync(OtherClientId);

        var logs = new LogCapture();
        await StartAsync(Unset(), logs, services =>
        {
            using var early = services.BuildServiceProvider();
            early.GetRequiredService<ClientOptions>().Applications.ShouldContainKey(AdminClientId);
        });

        (await ClientAsync(OtherClientId)).ShouldBe(other);
        (await ExistsAsync(authorization, token)).ShouldBe((true, true));
        logs.Entries.ShouldContain((ClientsKept, LogLevel.Warning));
        logs.Entries.ShouldNotContain(entry => entry.Id == ClientDeleted);
    }

    // The admin's client under a new id is the package's only client, so the options list none of the operator's and the row
    // under the old id is kept, a public client whose addresses are the host's own, as for a lost section.
    [Fact]
    public async Task AChangedAdminClientIdKeepsTheRowOfTheOldOne()
    {
        await StartAsync(Unset());
        var old = (await AdminClientAsync()).ShouldNotBeNull();

        var renamed = Unset();
        renamed["FluentCms:Clients:AdminClientId"] = "team-admin";
        var logs = new LogCapture();
        await StartAsync(renamed, logs);

        (await AdminClientAsync()).ShouldBe(old);
        (await ClientAsync("team-admin")).ShouldNotBeNull();
        logs.Entries.ShouldContain((ClientsKept, LogLevel.Warning));
    }

    [Theory]
    [InlineData("/..")]
    [InlineData("/.")]
    [InlineData("/a/../b")]
    public async Task APathBaseWithASegmentOfDotsOnlyStopsTheHost(string pathBase)
    {
        var settings = Settings(enabled: true);
        settings["FluentCms:ReverseProxy:PathBase"] = pathBase;

        var exception = await Should.ThrowAsync<Exception>(() => StartAsync(settings));

        var refusal = Refusals(exception).ShouldHaveSingleItem();
        refusal.Code.ShouldBe("FCMS1101");
        refusal.Message.ShouldContain($"FluentCms:ReverseProxy:PathBase is '{pathBase}'");
    }

    [Fact]
    public async Task APathBaseWithADotInASegmentServesTheAdminThere()
    {
        var settings = Settings(enabled: true);
        settings["FluentCms:ReverseProxy:PathBase"] = "/a.b";
        var client = await StartAsync(settings);

        using var page = await client.GetAsync(new Uri("/a.b/admin/", UriKind.Relative), AdminHost.Token);

        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await page.Content.ReadAsStringAsync(AdminHost.Token)).ShouldContain("<base href=\"/a.b/admin/\" />");
    }

    // Preview loads in a frame, which the policy leaves alone, and nothing of the admin needs the opener of a window of
    // another origin, so the page keeps same-origin with preview on.
    [Fact]
    public async Task ThePageKeepsTheSameOriginOpenerPolicyWithPreviewOn()
    {
        var settings = Settings(enabled: true);
        settings["FluentCms:Admin:PreviewOrigins:0"] = "https://www.example.com";
        var client = await StartAsync(settings);

        foreach (var path in new[] { "/admin/", "/admin/content/article/1" })
        {
            using var page = await client.GetAsync(new Uri(path, UriKind.Relative), AdminHost.Token);
            page.StatusCode.ShouldBe(HttpStatusCode.OK, path);
            page.Headers.GetValues("Cross-Origin-Opener-Policy").ShouldHaveSingleItem().ShouldBe("same-origin", path);
            page.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem().ShouldContain("frame-src https://www.example.com; base-uri 'self'; form-action 'self' https://www.example.com;", Case.Sensitive, path);
        }
    }

    // #3459: the package's build is under a base path of its own, so a host's own index.html neither conflicts with it nor is
    // served at /admin, and no raw file of the build is served there, whether the host maps the same static web assets itself
    // or serves its web root with UseStaticFiles() before UseFluentCms().
    [Theory]
    [InlineData(HostsOwnFiles.MapStaticAssets)]
    [InlineData(HostsOwnFiles.UseStaticFiles)]
    public async Task ThePackagesBuildUnderItsBasePathIsServedBesideTheHostsOwnPage(HostsOwnFiles hostsOwn)
    {
        const string HostsPage = "<html><body>The host's own page</body></html>";
        var client = await StartAsync(Settings(enabled: true), endpoints: [Endpoint(Package + "index.html"), Endpoint(Package + "config.json"), Endpoint("index.html", HostsPage.Length)], files: new()
        {
            [Package + "index.html"] = """<html><head><base href="/" /></head><body>The admin</body></html>""",
            [Package + "config.json"] = """{ "authority": "https://sample.example.com/" }""",
            ["index.html"] = HostsPage,
        }, hostsOwn: hostsOwn);

        using var page = await client.GetAsync(new Uri("/admin/", UriKind.Relative), AdminHost.Token);
        using var file = await client.GetAsync(new Uri("/admin/index.html", UriKind.Relative), AdminHost.Token);
        using var configuration = await client.GetAsync(new Uri("/admin/config.json", UriKind.Relative), AdminHost.Token);
        using var own = await client.GetAsync(new Uri("/index.html", UriKind.Relative), AdminHost.Token);

        var html = await page.Content.ReadAsStringAsync(AdminHost.Token);
        html.ShouldContain("The admin");
        html.ShouldContain("<base href=\"/admin/\" />");
        (await file.Content.ReadAsStringAsync(AdminHost.Token)).ShouldBe(html);
        file.Headers.CacheControl?.NoStore.ShouldBe(true);
        configuration.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await configuration.Content.ReadAsStringAsync(AdminHost.Token)).ShouldNotContain("sample.example.com");
        (await own.Content.ReadAsStringAsync(AdminHost.Token)).ShouldContain("The host's own page");
    }

    // #3459: a file of the package's build a restore could not write, such as one whose path is over 260 characters on Windows,
    // stops the host.
    [Fact]
    public async Task AFileOfThePackagesBuildMissingAtStartStopsTheHost()
    {
        var exception = await Should.ThrowAsync<Exception>(() => StartAsync(Settings(enabled: true), endpoints: [Endpoint(Package + "index.html"), Endpoint(Package + "_framework/missing.wasm")], files: new()
        {
            [Package + "index.html"] = """<html><head><base href="/" /></head></html>""",
        }));

        var refusal = Refusals(exception).ShouldHaveSingleItem();
        refusal.Message.ShouldContain($"no file for 1 of the admin's static web assets, such as {Package}_framework/missing.wasm");
    }

    // An app's project lists files its build links from elsewhere, such as LICENSE, which only its publish holds.
    [Fact]
    public async Task AFileAnAppsBuildDoesNotHoldDoesNotStopTheHost()
    {
        var client = await StartAsync(Settings(enabled: true), endpoints: [Endpoint("index.html"), Endpoint("LICENSE")]);

        using var page = await client.GetAsync(new Uri("/admin/", UriKind.Relative), AdminHost.Token);
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // #3941: a restore writes the package's files later than the times its manifest holds, which the development-time handling
    // of a build's manifest takes for files changed at run time: it sent stored gzip under the Brotli copy's Content-Encoding.
    [Fact]
    public async Task TheBrotliCopyOfAFileOfThePackagesBuildIsServedAsBrotli()
    {
        const string Script = "console.log('The admin');";
        var compressed = Compress(Script);
        var path = Path.Combine(_directory.FullName, "wwwroot", Package, "app.js.br");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, compressed, AdminHost.Token);
        var client = await StartAsync(Settings(enabled: true), endpoints: [Endpoint(Package + "index.html"), Endpoint(Package + "app.js", Script.Length), BrotliEndpoint(Package + "app.js", compressed.Length)], files: new()
        {
            [Package + "index.html"] = """<html><head><base href="/" /></head></html>""",
            [Package + "app.js"] = Script,
        });

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/admin/app.js", UriKind.Relative));
        request.Headers.AcceptEncoding.ParseAdd("br");
        using var response = await client.SendAsync(request, AdminHost.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.ShouldBe(["br"]);
        await using var body = new BrotliStream(await response.Content.ReadAsStreamAsync(AdminHost.Token), CompressionMode.Decompress);
        using var reader = new StreamReader(body, Encoding.UTF8);
        (await reader.ReadToEndAsync(AdminHost.Token)).ShouldBe(Script);
    }

    // In Development with the reload at run time on, as dotnet watch runs a host, a host that maps its static web assets itself
    // serves the package's files under their base path with the framework's reload, which can label gzip as br there; /admin
    // maps them without it.
    [Fact]
    public async Task TheBrotliCopyIsServedAsBrotliAtAdminWhileTheHostReloadsItsOwnAssetsInDevelopment()
    {
        const string Script = "console.log('The admin');";
        var compressed = Compress(Script);
        await WriteAsync(Package + "app.js.br", compressed);
        var settings = Settings(enabled: true);
        settings["ReloadStaticAssetsAtRuntime"] = "true";
        var client = await StartAsync(settings, endpoints: [Endpoint(Package + "index.html"), Endpoint(Package + "app.js", Script.Length), BrotliEndpoint(Package + "app.js", compressed.Length)], files: new()
        {
            [Package + "index.html"] = """<html><head><base href="/" /></head></html>""",
            [Package + "app.js"] = Script,
        }, hostsOwn: HostsOwnFiles.MapStaticAssets, environment: "Development");

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/admin/app.js", UriKind.Relative));
        request.Headers.AcceptEncoding.ParseAdd("br");
        using var response = await client.SendAsync(request, AdminHost.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.ShouldBe(["br"]);
        (await response.Content.ReadAsByteArrayAsync(AdminHost.Token)).ShouldBe(compressed);
    }

    // A file of the package's build with no compressed copy is served as it is, whatever encodings the request accepts.
    [Fact]
    public async Task APlainFileOfThePackagesBuildIsServedAsItIs()
    {
        const string Script = "console.log('The admin');";
        var client = await StartAsync(Settings(enabled: true), endpoints: [Endpoint(Package + "index.html"), Asset(Package + "app.js", Package + "app.js", Script.Length)], files: new()
        {
            [Package + "index.html"] = """<html><head><base href="/" /></head></html>""",
            [Package + "app.js"] = Script,
        });

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/admin/app.js", UriKind.Relative));
        request.Headers.AcceptEncoding.ParseAdd("gzip, br");
        using var response = await client.SendAsync(request, AdminHost.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.ShouldBeEmpty();
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/javascript");
        response.Headers.GetValues("X-Content-Type-Options").ShouldHaveSingleItem().ShouldBe("nosniff");
        response.Headers.Contains("Content-Security-Policy").ShouldBeFalse();
        (await response.Content.ReadAsStringAsync(AdminHost.Token)).ShouldBe(Script);
    }

    // A compressed copy requested by its own name, as a build's manifest lists it beside the original, is sent as stored under
    // its encoding and the original's type, and the original without Accept-Encoding is sent plain.
    [Fact]
    public async Task ACompressedCopyOfAFileOfThePackagesBuildRequestedByItsNameIsServedAsStored()
    {
        const string Script = "console.log('The admin');";
        var brotli = Compress(Script);
        var gzip = Gzip(Script);
        await WriteAsync(Package + "app.js.br", brotli);
        await WriteAsync(Package + "app.js.gz", gzip);
        var client = await StartAsync(Settings(enabled: true), endpoints:
        [
            Endpoint(Package + "index.html"),
            Asset(Package + "app.js", Package + "app.js", Script.Length),
            Asset(Package + "app.js", Package + "app.js.br", brotli.Length, "br"),
            Asset(Package + "app.js", Package + "app.js.gz", gzip.Length, "gzip"),
            Asset(Package + "app.js.br", Package + "app.js.br", brotli.Length, "br"),
            Asset(Package + "app.js.gz", Package + "app.js.gz", gzip.Length, "gzip"),
        ], files: new()
        {
            [Package + "index.html"] = """<html><head><base href="/" /></head></html>""",
            [Package + "app.js"] = Script,
        });

        using var plain = await client.GetAsync(new Uri("/admin/app.js", UriKind.Relative), AdminHost.Token);
        plain.StatusCode.ShouldBe(HttpStatusCode.OK);
        plain.Content.Headers.ContentEncoding.ShouldBeEmpty();
        (await plain.Content.ReadAsStringAsync(AdminHost.Token)).ShouldBe(Script);

        foreach (var (path, encoding, stored) in new[] { ("/admin/app.js.br", "br", brotli), ("/admin/app.js.gz", "gzip", gzip) })
        {
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), AdminHost.Token);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, path);
            response.Content.Headers.ContentEncoding.ShouldBe([encoding], path);
            response.Content.Headers.ContentType!.MediaType.ShouldBe("text/javascript", path);
            response.Headers.Contains("Content-Security-Policy").ShouldBeFalse(path);
            (await response.Content.ReadAsByteArrayAsync(AdminHost.Token)).ShouldBe(stored, path);
        }
    }

    // index.html and config.json are answered only at their own names, also where a compressed copy is at hand; the copies at
    // their own names are not served, so that neither the sample configuration nor a page without its base gets out.
    [Fact]
    public async Task ACompressedCopyOfTheIndexOrTheConfigurationOfThePackagesBuildRequestedByItsNameIsNotFound()
    {
        const string Index = """<html><head><base href="/" /></head><body>The admin</body></html>""";
        const string Sample = """{ "authority": "https://sample.example.com/" }""";
        List<string> endpoints = [Endpoint(Package + "index.html"), Endpoint(Package + "config.json")];
        foreach (var (file, content) in new[] { ("index.html", Index), ("config.json", Sample) })
        {
            foreach (var (extension, encoding, stored) in new[] { ("br", "br", Compress(content)), ("gz", "gzip", Gzip(content)) })
            {
                await WriteAsync($"{Package}{file}.{extension}", stored);
                endpoints.Add(Asset(Package + file, $"{Package}{file}.{extension}", stored.Length, encoding));
                endpoints.Add(Asset($"{Package}{file}.{extension}", $"{Package}{file}.{extension}", stored.Length, encoding));
            }
        }

        var client = await StartAsync(Settings(enabled: true), endpoints: [.. endpoints], files: new()
        {
            [Package + "index.html"] = Index,
            [Package + "config.json"] = Sample,
        });

        foreach (var path in new[] { "/admin/index.html.br", "/admin/index.html.gz", "/admin/config.json.br", "/admin/config.json.gz" })
        {
            using var missing = await client.GetAsync(new Uri(path, UriKind.Relative), AdminHost.Token);
            missing.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        foreach (var path in new[] { "/admin/index.html", "/admin/config.json" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
            request.Headers.AcceptEncoding.ParseAdd("gzip, br");
            using var response = await client.SendAsync(request, AdminHost.Token);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, path);
            response.Content.Headers.ContentEncoding.ShouldBeEmpty(path);
            response.Headers.CacheControl?.NoStore.ShouldBe(true, path);
            (await response.Content.ReadAsStringAsync(AdminHost.Token)).ShouldNotContain("sample.example.com", Case.Sensitive, path);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            _directory.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // No client but the admin's, so that the host's rule for a list of none applies.
    private static Dictionary<string, string?> Settings(bool enabled) => new()
    {
        ["FluentCms:Security:AllowGeneratedSigningKey"] = "true",
        ["FluentCms:Security:AllowUnencryptedKeyRing"] = "true",
        ["FluentCms:PublicOrigin"] = "https://localhost",
        ["FluentCms:Admin:Enabled"] = enabled ? "true" : "false",
    };

    // Nothing set about the admin, so that it is on by its default.
    private static Dictionary<string, string?> Unset()
    {
        var settings = Settings(enabled: true);
        settings.Remove("FluentCms:Admin:Enabled");
        return settings;
    }

    private static ClientRegistration Public(string clientId)
    {
        var client = new ClientRegistration();
        client.RedirectUris.Add($"https://{clientId}.example.com/callback");
        client.Scopes.Add("openid");
        return client;
    }

    // The host's own post-configure of the clients, which lists these.
    private static Action<IServiceCollection> PostConfigured(params string[] clientIds) => services => services.PostConfigure<ClientOptions>(options =>
    {
        foreach (var clientId in clientIds)
        {
            options.Applications[clientId] = Public(clientId);
        }
    });

    // A session of the client: a permanent authorization and a refresh token under it.
    private async Task<(string Authorization, string Token)> GrantAsync(string clientId)
    {
        await using var scope = _app!.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        var application = (await applications.FindByClientIdAsync(clientId, AdminHost.Token)).ShouldNotBeNull();
        var applicationId = await applications.GetIdAsync(application, AdminHost.Token);
        var now = DateTimeOffset.UtcNow;
        var authorization = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = applicationId,
            Subject = "editor",
            Status = OpenIddictConstants.Statuses.Valid,
            Type = OpenIddictConstants.AuthorizationTypes.Permanent,
            CreationDate = now,
        }, AdminHost.Token);
        var authorizationId = (await authorizations.GetIdAsync(authorization, AdminHost.Token)).ShouldNotBeNull();
        var token = await tokens.CreateAsync(new OpenIddictTokenDescriptor
        {
            ApplicationId = applicationId,
            AuthorizationId = authorizationId,
            Subject = "editor",
            Status = OpenIddictConstants.Statuses.Valid,
            Type = OpenIddictConstants.TokenTypeHints.RefreshToken,
            CreationDate = now,
            ExpirationDate = now.AddDays(1),
        }, AdminHost.Token);
        return (authorizationId, (await tokens.GetIdAsync(token, AdminHost.Token)).ShouldNotBeNull());
    }

    private async Task<(bool Authorization, bool Token)> ExistsAsync(string authorization, string token)
    {
        await using var scope = _app!.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>().FindByIdAsync(authorization, AdminHost.Token) is not null,
            await scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>().FindByIdAsync(token, AdminHost.Token) is not null);
    }

    private static string Endpoint(string file, int length = 0) =>
        $$"""{ "Route": "{{file}}", "AssetFile": "{{file}}", "Selectors": [], "ResponseHeaders": [{ "Name": "ETag", "Value": "\"{{file}}\"" }, { "Name": "Content-Length", "Value": "{{length}}" }, { "Name": "Last-Modified", "Value": "Mon, 07 Dec 2026 00:00:00 GMT" }], "EndpointProperties": [] }""";

    private static string BrotliEndpoint(string file, int length) =>
        $$"""{ "Route": "{{file}}", "AssetFile": "{{file}}.br", "Selectors": [{ "Name": "Content-Encoding", "Value": "br", "Quality": "0.5" }], "ResponseHeaders": [{ "Name": "Content-Encoding", "Value": "br" }, { "Name": "ETag", "Value": "\"{{file}}.br\"" }, { "Name": "Content-Length", "Value": "{{length}}" }, { "Name": "Last-Modified", "Value": "Mon, 07 Dec 2026 00:00:00 GMT" }, { "Name": "Vary", "Value": "Accept-Encoding" }], "EndpointProperties": [{ "Name": "original-resource", "Value": "\"{{file}}\"" }] }""";

    // An endpoint as a build's manifest lists it, with the file's type: the original, a compressed copy content negotiation
    // picks at the original's route, or a compressed copy at a route of its own, which no selector guards.
    private static string Asset(string route, string file, int length, string? encoding = null)
    {
        var negotiated = encoding is not null && route != file;
        var selectors = negotiated ? $$"""[{ "Name": "Content-Encoding", "Value": "{{encoding}}", "Quality": "0.5" }]""" : "[]";
        var contentEncoding = encoding is null ? "" : $$"""{ "Name": "Content-Encoding", "Value": "{{encoding}}" }, """;
        var properties = negotiated ? $$"""[{ "Name": "original-resource", "Value": "\"{{route}}\"" }]""" : "[]";
        return $$"""{ "Route": "{{route}}", "AssetFile": "{{file}}", "Selectors": {{selectors}}, "ResponseHeaders": [{{contentEncoding}}{ "Name": "Content-Length", "Value": "{{length}}" }, { "Name": "Content-Type", "Value": "text/javascript" }, { "Name": "ETag", "Value": "\"{{file}}\"" }, { "Name": "Last-Modified", "Value": "Mon, 07 Dec 2026 00:00:00 GMT" }, { "Name": "Vary", "Value": "Accept-Encoding" }], "EndpointProperties": {{properties}} }""";
    }

    private static byte[] Compress(string text)
    {
        using var stream = new MemoryStream();
        using (var brotli = new BrotliStream(stream, CompressionLevel.Optimal))
        {
            brotli.Write(Encoding.UTF8.GetBytes(text));
        }

        return stream.ToArray();
    }

    private static byte[] Gzip(string text)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Optimal))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }

        return stream.ToArray();
    }

    private async Task WriteAsync(string name, byte[] content)
    {
        var path = Path.Combine(_directory.FullName, "wwwroot", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content, AdminHost.Token);
    }

    private static List<FluentCmsConfigurationException> Refusals(Exception exception) => exception switch
    {
        AggregateException aggregate => [.. aggregate.InnerExceptions.SelectMany(Refusals)],
        FluentCmsConfigurationException refusal => [refusal],
        _ => throw new ShouldAssertException($"Not a configuration refusal: {exception}"),
    };

    private static Dictionary<string, string?> WithAnotherClient(Dictionary<string, string?> settings)
    {
        settings[$"FluentCms:Clients:Applications:{OtherClientId}:RedirectUris:0"] = "https://app.example.com/callback";
        settings[$"FluentCms:Clients:Applications:{OtherClientId}:Scopes:0"] = "openid";
        return settings;
    }

    private Task<string?> AdminClientAsync() => ClientAsync(AdminClientId);

    // The id of the client's row, or null when there is none.
    private async Task<string?> ClientAsync(string clientId)
    {
        await using var scope = _app!.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        return await applications.FindByClientIdAsync(clientId, AdminHost.Token) is { } application
            ? await applications.GetIdAsync(application, AdminHost.Token)
            : null;
    }

    private async Task StopAsync()
    {
        if (_app is null)
        {
            return;
        }

        if (_app.Lifetime.ApplicationStarted.IsCancellationRequested)
        {
            await _app.StopAsync();
        }

        await _app.DisposeAsync();
        _app = null;
    }

    private string ConnectionString => $"Data Source={Path.Combine(_directory.FullName, "cms.db")}";

    // Stops the host a test started before, if any, and starts it again on the same database.
    private async Task<HttpClient> StartAsync(
        Dictionary<string, string?> settings, LogCapture? logs = null, Action<IServiceCollection>? services = null, string[]? endpoints = null, Dictionary<string, string>? files = null, HostsOwnFiles hostsOwn = HostsOwnFiles.None, string environment = "Production")
    {
        await StopAsync();

        // The app's files play no part in most cases, so the host maps none but the index.html it checks at start.
        var manifest = Path.Combine(_directory.FullName, "empty.staticwebassets.endpoints.json");
        await File.WriteAllTextAsync(manifest, $$"""{ "Version": 1, "ManifestType": "Build", "Endpoints": [{{string.Join(", ", endpoints ?? [])}}] }""", AdminHost.Token);
        files ??= new() { ["index.html"] = """<html><head><base href="/" /></head></html>""" };
        foreach (var (name, content) in files)
        {
            var path = Path.Combine(_directory.FullName, "wwwroot", name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content, AdminHost.Token);
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment, ContentRootPath = _directory.FullName });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(settings);
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        builder.Services.AddFluentCms(cms => cms.UseSqlite(ConnectionString).AddAdmin());
        services?.Invoke(builder.Services);

        _app = builder.Build();
        if (hostsOwn == HostsOwnFiles.UseStaticFiles)
        {
            _app.UseStaticFiles();
        }

        _app.UseFluentCms();
        _app.MapFluentCms();
        if (hostsOwn == HostsOwnFiles.MapStaticAssets)
        {
            _app.MapStaticAssets(manifest);
        }

        _app.MapFluentCmsAdmin(manifest);
        await _app.StartAsync(AdminHost.Token);

        var client = _app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        return client;
    }

    public enum HostsOwnFiles
    {
        None,
        MapStaticAssets,
        UseStaticFiles,
    }
}
