using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Core.Commands;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Providers;
using FluentCMS.Schema;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Host.Tests;

public sealed class ReferenceHostTests : IAsyncDisposable
{
    private const string RingSecret = "ring-payload-6203-value";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly HostUnderTest _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task WithNothingSetProductionRefusesBeforeTouchingTheDatabaseAndNamesWhatToSet()
    {
        var app = _host.Build(optIns: false);

        var exception = await Should.ThrowAsync<AggregateException>(() => app.StartAsync(Token));

        var refusals = exception.InnerExceptions.Cast<FluentCmsConfigurationException>().ToDictionary(refusal => refusal.Code, refusal => refusal.Message);
        refusals.Keys.ShouldBe(["FCMS1102", "FCMS1105", "FCMS1106"], ignoreOrder: true);
        refusals["FCMS1102"].ShouldContain("FluentCms:Security:AllowGeneratedSigningKey");
        refusals["FCMS1105"].ShouldContain("FluentCms:PublicOrigin");
        refusals["FCMS1105"].ShouldContain("FluentCms:Security:AllowRequestOrigin");
        refusals["FCMS1106"].ShouldContain("FluentCms:Security:AllowUnencryptedKeyRing");
        File.Exists(Path.Combine(_host.Root, "fluentcms.db")).ShouldBeFalse();
    }

    // As "docker run <image> fluentcms migrate" with nothing set: the admin, on by default, needs no public origin there.
    [Fact]
    public async Task WithNothingSetACommandRunsWithTheAdminOn()
    {
        var app = _host.Build(optIns: false);

        (await app.RunFluentCmsCommandAsync(["fluentcms", "migrate", "--check"], Token)).ShouldBe(1);
    }

    // The hidden command of `fluentcms generate openapi` in project mode, on a host that is built and never started.
    [Fact]
    public async Task TheOpenApiDocumentOfAHostNotStartedHasThePathsOfTheApis()
    {
        var app = _host.Build(optIns: false);
        var file = Path.Combine(_host.Root, "openapi.json");

        (await app.RunFluentCmsCommandAsync(["fluentcms", "openapi", "document", "--output", file], Token)).ShouldBe(0);

        var paths = JsonNode.Parse(File.ReadAllText(file))!["paths"]!.AsObject().Select(path => path.Key).ToList();
        paths.ShouldContain("/api/management/v1/schema/snapshot");
        File.Exists(Path.Combine(_host.Root, "fluentcms.db")).ShouldBeFalse();
    }

    [Fact]
    public async Task WithTheEvaluationOptInsItStartsOnSqliteInTheContentRootAndIsReady()
    {
        await _host.StartAsync(Operator.Settings());

        using var client = _host.Client();
        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Token);
        ready.StatusCode.ShouldBe(HttpStatusCode.OK);
        File.Exists(Path.Combine(_host.Root, "fluentcms.db")).ShouldBeTrue();

        var report = await Operator.ReportAsync(_host);
        report["environment"]!.GetValue<string>().ShouldBe("Production");
        report["dataProvider"]!["provider"]!.GetValue<string>().ShouldBe("SQLite");
        var insecure = Operator.InsecureDefaults(report);
        insecure.ShouldContain("allowed-hosts-any");
        insecure.ShouldContain("public-origin-unset");
        insecure.ShouldContain("generated-signing-key");
        insecure.ShouldContain("signing-key-rotation-off");
        insecure.ShouldContain("data-protection-keys-unencrypted");
        insecure.ShouldNotContain("development-email-sender");
        insecure.ShouldNotContain("schema-sync-outside-development");
        insecure.ShouldNotContain("webhooks-private-networks");
    }

    [Fact]
    public async Task TheHostRunsTheWebhooksPluginAndReportsPrivateNetworksInProduction()
    {
        var settings = Operator.Settings();
        settings["FluentCms:Webhooks:AllowPrivateNetworks"] = "true";
        await _host.StartAsync(settings);

        using var api = await Operator.SignInAsync(_host);
        using var webhooks = await api.GetAsync(new Uri("/api/management/v1/webhooks", UriKind.Relative), Token);
        var report = await Operator.ReportAsync(_host);

        webhooks.StatusCode.ShouldBe(HttpStatusCode.OK);
        report["plugins"]!.AsArray().Select(plugin => plugin!["name"]!.GetValue<string>()).ShouldContain("webhooks");
        Operator.InsecureDefaults(report).ShouldContain("webhooks-private-networks");
    }

    // A service account whose client may ask for the mcp scope reaches /mcp, and anyone else is led to the metadata.
    [Fact]
    public async Task TheHostRunsTheMcpPluginAndNamesItsResourceMetadata()
    {
        var settings = Operator.Settings();
        settings[$"FluentCms:Clients:Applications:{Operator.ClientId}:Scopes:1"] = "mcp";
        await _host.StartAsync(settings);

        using var anonymous = _host.Client();
        using var refused = await anonymous.SendAsync(McpPing(), Token);
        using var metadata = await anonymous.GetAsync(new Uri("/.well-known/oauth-protected-resource", UriKind.Relative), Token);
        using var agent = await Operator.BearerAsync(_host, new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = Operator.ClientId,
            ["client_secret"] = Operator.Secret,
            ["scope"] = "mcp",
        });
        using var served = await agent.SendAsync(McpPing(), Token);
        var report = await Operator.ReportAsync(_host);

        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        refused.Headers.WwwAuthenticate.ShouldHaveSingleItem().Parameter!.ShouldContain("resource_metadata=\"https://localhost/.well-known/oauth-protected-resource/mcp\"");
        var (status, body) = await HostUnderTest.ReadAsync(metadata);
        status.ShouldBe(HttpStatusCode.OK);
        body!["resource"]!.GetValue<string>().ShouldBe("https://localhost/mcp");
        served.StatusCode.ShouldBe(HttpStatusCode.OK, await served.Content.ReadAsStringAsync(Token));
        report["plugins"]!.AsArray().Select(plugin => plugin!["name"]!.GetValue<string>()).ShouldContain("mcp");
    }

    // The operator creates a second site and gives it a host name, and a request on that name is one of that site.
    [Fact]
    public async Task TheHostRunsTheMultiSitePluginAndResolvesASiteByItsHostName()
    {
        var settings = Operator.Settings();
        settings["FluentCms:PublicOrigin"] = "https://localhost";
        await _host.StartAsync(settings);

        using var api = await Operator.SignInAsync(_host);
        var report = await Operator.ReportAsync(_host);
        report["plugins"]!.AsArray().Select(plugin => plugin!["name"]!.GetValue<string>()).ShouldContain("multi-site");

        using var created = await Operator.PostJsonAsync(api, "/api/management/v1/sites", new JsonObject { ["name"] = "Docs", ["slug"] = "docs", ["defaultLocale"] = "en" });
        var (status, site) = await HostUnderTest.ReadAsync(created);
        status.ShouldBe(HttpStatusCode.Created, site?.ToJsonString());
        var id = site!["id"]!.GetValue<string>();

        using var added = await Operator.PostJsonAsync(api, $"/api/management/v1/sites/{id}/hosts", new JsonObject { ["hostname"] = "docs.example.com" });
        added.StatusCode.ShouldBe(HttpStatusCode.Created, await added.Content.ReadAsStringAsync(Token));

        // A settings read answers the site it read for. The token is the one issuer's, whatever host name carries it.
        using var onHost = await api.GetAsync(new Uri("https://docs.example.com/api/management/v1/settings/media"), Token);
        using var onOrigin = await api.GetAsync(new Uri("/api/management/v1/settings/media", UriKind.Relative), Token);
        var (hostStatus, hostSettings) = await HostUnderTest.ReadAsync(onHost);
        var (_, originSettings) = await HostUnderTest.ReadAsync(onOrigin);

        hostStatus.ShouldBe(HttpStatusCode.OK, hostSettings?.ToJsonString());
        hostSettings!["siteId"]!.GetValue<string>().ShouldBe(id);
        originSettings!["siteId"]!.GetValue<string>().ShouldNotBe(id);
    }

    // In Production the options leave introspection closed: it needs a signed-in caller with schema.read.
    [Fact]
    public async Task TheHostRunsTheGraphQLPluginAndKeepsIntrospectionForSchemaReadersInProduction()
    {
        var settings = Operator.Settings();
        settings[ReferenceHost.SampleVariable] = "blog";
        await _host.StartAsync(settings);

        using var api = await Operator.SignInAsync(_host);
        using var anonymous = _host.Client();
        var report = await Operator.ReportAsync(_host);
        report["plugins"]!.AsArray().Select(plugin => plugin!["name"]!.GetValue<string>()).ShouldContain("graphql");

        var introspection = new JsonObject { ["query"] = "{ __schema { queryType { name } } }" };
        using var refused = await Operator.PostJsonAsync(anonymous, "/graphql", introspection);
        var (_, refusedBody) = await HostUnderTest.ReadAsync(refused);
        refusedBody!["data"].ShouldBeNull();
        refusedBody["errors"]![0]!["extensions"]!["code"]!.GetValue<string>().ShouldBe("FCMS1643");

        using var answered = await Operator.PostJsonAsync(api, "/graphql", introspection);
        var (status, schema) = await HostUnderTest.ReadAsync(answered);
        status.ShouldBe(HttpStatusCode.OK, schema?.ToJsonString());
        schema!["data"]!["__schema"]!["queryType"]!["name"]!.GetValue<string>().ShouldBe("Query");

        using var articles = await Operator.PostJsonAsync(api, "/graphql", new JsonObject { ["query"] = "{ articleList { items { slug author { name } } } }" });
        var (_, list) = await HostUnderTest.ReadAsync(articles);
        list!["errors"].ShouldBeNull(list.ToJsonString());
        list["data"]!["articleList"]!["items"]!.AsArray().Select(item => item!["slug"]!.GetValue<string>()).ShouldContain("welcome-to-fluentcms");
    }

    [Fact]
    public async Task TheHostRunsTheMediaPluginOnTheLocalDiskAndListsItInProduction()
    {
        await _host.StartAsync(Operator.Settings());

        using var api = await Operator.SignInAsync(_host);
        using var media = await api.GetAsync(new Uri("/api/management/v1/media", UriKind.Relative), Token);
        var report = await Operator.ReportAsync(_host);

        media.StatusCode.ShouldBe(HttpStatusCode.OK);
        report["plugins"]!.AsArray().Select(plugin => plugin!["name"]!.GetValue<string>()).ShouldContain("media");
        var storage = report["providerSlots"]!.AsArray().Single(slot => slot!["slot"]!.GetValue<string>() == "FluentCMS.Media.IFileStorage")!;
        (storage["implementation"]!.GetValue<string>(), storage["source"]!.GetValue<string>(), storage["plugin"]!.GetValue<string>()).ShouldBe(("FluentCMS.Plugins.Media.LocalFileStorage", "default", "media"));
        Operator.InsecureDefaults(report).ShouldContain("media-local-storage");
    }

    // A type of a schema file has no class, so its media values reach the validator as ids, not as MediaRef.
    [Fact]
    public async Task AMediaFieldOfASchemaFileTakesOnlyTheTypesOfItsAccept()
    {
        var settings = Operator.Settings();
        settings[ReferenceHost.SchemaVariable] = _host.WriteFile("schema.json", """
            { "collections": [ { "name": "poster", "fields": [ { "name": "title", "type": "text" }, { "name": "cover", "type": "media", "accept": ["image/*"] } ] } ] }
            """);
        await _host.StartAsync(settings);
        using var api = await Operator.SignInAsync(_host);
        var png = await UploadAsync(api, "cover.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. "IEND"u8, 0xAE, 0x42, 0x60, 0x82]);
        var pdf = await UploadAsync(api, "terms.pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << /Type /Catalog >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n"));

        using var refused = await Operator.PostJsonAsync(api, "/api/management/v1/content/poster", new JsonObject { ["title"] = "Terms", ["cover"] = pdf.ToString("D") });
        using var saved = await Operator.PostJsonAsync(api, "/api/management/v1/content/poster", new JsonObject { ["title"] = "Cover", ["cover"] = png.ToString("D") });

        var (refusedStatus, problem) = await HostUnderTest.ReadAsync(refused);
        refusedStatus.ShouldBe(HttpStatusCode.UnprocessableEntity, problem?.ToJsonString());
        var error = problem!["errors"]!.AsArray().ShouldHaveSingleItem()!;
        (error["path"]!.GetValue<string>(), error["code"]!.GetValue<string>()).ShouldBe(("cover", "FCMS1597"));
        var (savedStatus, body) = await HostUnderTest.ReadAsync(saved);
        savedStatus.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
    }

    private static async Task<Guid> UploadAsync(HttpClient api, string name, byte[] bytes)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "files", name);
        using var response = await api.PostAsync(new Uri("/api/management/v1/media", UriKind.Relative), form, Token);
        var (status, body) = await HostUnderTest.ReadAsync(response);
        status.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
        return body!["items"]![0]!["id"]!.GetValue<Guid>();
    }

    // As the compose file sets it up against MinIO. Nothing answers at the endpoint, which only the ready check asks.
    [Fact]
    public async Task TheMediaS3SectionPutsNewUploadsInTheBucket()
    {
        var settings = Operator.Settings();
        settings[$"{ReferenceHost.MediaS3Section}:Endpoint"] = "http://127.0.0.1:9";
        settings[$"{ReferenceHost.MediaS3Section}:Bucket"] = "fluentcms-media";
        settings[$"{ReferenceHost.MediaS3Section}:ForcePathStyle"] = "true";
        settings[$"{ReferenceHost.MediaS3Section}:AccessKeyId"] = "media-user";
        settings[$"{ReferenceHost.MediaS3Section}:SecretAccessKey"] = "media-secret-for-tests";
        await _host.StartAsync(settings);

        var report = await Operator.ReportAsync(_host);

        var storage = report["providerSlots"]!.AsArray().Single(slot => slot!["slot"]!.GetValue<string>() == "FluentCMS.Media.IFileStorage")!;
        (storage["implementation"]!.GetValue<string>(), storage["plugin"]!.GetValue<string>()).ShouldBe(("FluentCMS.Plugins.Media.S3.S3FileStorage", "media"));
        Operator.InsecureDefaults(report).ShouldNotContain("media-local-storage");
    }

    [Fact]
    public async Task AMediaS3SectionWithoutABucketStopsTheHostAtStart()
    {
        var settings = Operator.Settings();
        settings[$"{ReferenceHost.MediaS3Section}:Endpoint"] = "http://127.0.0.1:9";
        var app = _host.Build(settings);

        var error = await Should.ThrowAsync<OptionsValidationException>(() => app.StartAsync(Token));

        error.Message.ShouldContain("Bucket");
    }

    // AI assist is off until a site names a provider and opts fields in, so the host runs the plugin and calls no provider.
    [Fact]
    public async Task TheHostRunsTheAiAssistPluginWhichIsOffUntilASiteOptsIn()
    {
        await _host.StartAsync(Operator.Settings());

        using var api = await Operator.SignInAsync(_host);
        using var usage = await api.GetAsync(new Uri("/api/management/v1/ai/usage", UriKind.Relative), Token);
        using var action = await Operator.PostJsonAsync(api, "/api/management/v1/ai/actions/rewrite", new JsonObject { ["type"] = "article", ["field"] = "title", ["text"] = "Ships are big boats." });
        var report = await Operator.ReportAsync(_host);

        var (usageStatus, rows) = await HostUnderTest.ReadAsync(usage);
        usageStatus.ShouldBe(HttpStatusCode.OK, rows?.ToJsonString());
        rows!["total"]!.GetValue<long>().ShouldBe(0);
        var (actionStatus, refusal) = await HostUnderTest.ReadAsync(action);
        actionStatus.ShouldBe(HttpStatusCode.Forbidden, refusal?.ToJsonString());
        refusal!["code"]!.GetValue<string>().ShouldBe("FCMS1683");
        report["plugins"]!.AsArray().Select(plugin => plugin!["name"]!.GetValue<string>()).ShouldContain("ai");
        var factory = report["providerSlots"]!.AsArray().Single(slot => slot!["slot"]!.GetValue<string>() == "FluentCMS.Plugins.AiAssist.IAiClientFactory")!;
        (factory["implementation"]!.GetValue<string>(), factory["source"]!.GetValue<string>(), factory["plugin"]!.GetValue<string>()).ShouldBe(("FluentCMS.Plugins.AiAssist.AiClientFactory", "default", "ai"));
    }

    [Fact]
    public async Task TheBlogSampleServesItsSeededContentThroughTheDeliveryApi()
    {
        var settings = Operator.Settings();
        settings[ReferenceHost.SampleVariable] = "blog";
        await _host.StartAsync(settings);

        using var api = await Operator.SignInAsync(_host);
        using var delivery = await Operator.DeliveryClientAsync(_host, api, "article", "author", "tag");

        using var welcome = await delivery.GetAsync(new Uri("/api/delivery/v1/article/by/slug/welcome-to-fluentcms", UriKind.Relative), Token);
        var (status, body) = await HostUnderTest.ReadAsync(welcome);
        status.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
        var english = body!["title"]!.GetValue<string>();
        english.ShouldNotBeNullOrWhiteSpace();

        using var french = await delivery.GetAsync(new Uri($"/api/delivery/v1/article/{body["id"]}?locale=fr&fallback=none", UriKind.Relative), Token);
        var (frenchStatus, frenchBody) = await HostUnderTest.ReadAsync(french);
        frenchStatus.ShouldBe(HttpStatusCode.OK, frenchBody?.ToJsonString());
        frenchBody!["slug"]!.GetValue<string>().ShouldBe("bienvenue-dans-fluentcms");
        frenchBody["title"]!.GetValue<string>().ShouldNotBe(english);

        using var tags = await delivery.GetAsync(new Uri("/api/delivery/v1/tag", UriKind.Relative), Token);
        var (tagStatus, tagBody) = await HostUnderTest.ReadAsync(tags);
        tagStatus.ShouldBe(HttpStatusCode.OK, tagBody?.ToJsonString());
        tagBody!["items"]!.AsArray().Count.ShouldBe(3);
    }

    // The blog sample marks the titles of its articles and the names of its authors Searchable, and its seed is indexed
    // through the outbox like any write, so q= finds it once the outbox has run.
    [Fact]
    public async Task TheHostRunsTheSearchPluginAndFindsTheSeededBlogContent()
    {
        var settings = Operator.Settings();
        settings[ReferenceHost.SampleVariable] = "blog";
        await _host.StartAsync(settings);

        using var api = await Operator.SignInAsync(_host);
        using var delivery = await Operator.DeliveryClientAsync(_host, api, "article", "author", "tag");
        var report = await Operator.ReportAsync(_host);
        report["plugins"]!.AsArray().Select(plugin => plugin!["name"]!.GetValue<string>()).ShouldContain("search");
        var index = report["providerSlots"]!.AsArray().Single(slot => slot!["slot"]!.GetValue<string>() == "FluentCMS.Providers.ISearchIndex")!;
        (index["implementation"]!.GetValue<string>(), index["source"]!.GetValue<string>(), index["plugin"]!.GetValue<string>()).ShouldBe(("FluentCMS.Plugins.Search.SearchIndex", "plugin", "search"));

        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        JsonNode? found;
        do
        {
            using var response = await delivery.GetAsync(new Uri("/api/delivery/v1/article?q=welc", UriKind.Relative), Token);
            var (status, body) = await HostUnderTest.ReadAsync(response);
            status.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
            found = body!["items"]!.AsArray().FirstOrDefault();
            if (found is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), Token);
            }
        }
        while (found is null && DateTimeOffset.UtcNow < deadline);

        found.ShouldNotBeNull("the seeded welcome article is found once the outbox has indexed it")["slug"]!.GetValue<string>().ShouldBe("welcome-to-fluentcms");
    }

    // The host defines the editorial workflow and gives it to no type, so an upgrade or the sample blocks no publish until an
    // administrator gives it to one in the settings.
    [Fact]
    public async Task TheHostRunsTheWorkflowsPluginAndGatesNoTypeUntilTheSettingsSaySo()
    {
        var settings = Operator.Settings();
        settings[ReferenceHost.SampleVariable] = "blog";
        await _host.StartAsync(settings);

        using var api = await Operator.SignInAsync(_host);
        var report = await Operator.ReportAsync(_host);
        report["plugins"]!.AsArray().Select(plugin => plugin!["name"]!.GetValue<string>()).ShouldContain("workflows");

        var defined = (await GetAsync("workflows/definitions"))["items"]!.AsArray().ShouldHaveSingleItem()!;
        (defined["name"]!.GetValue<string>(), defined["displayName"]!.GetValue<string>(), defined["agentDraftStage"]!.GetValue<string>()).ShouldBe(("editorial", "Editorial review", "review"));
        defined["stages"]!.AsArray().Select(stage => (stage!["displayName"]!.GetValue<string>(), stage["requiredForPublish"]!.GetValue<bool>()))
            .ShouldBe([("Draft", false), ("In review", false), ("Approved", true)]);
        defined["transitions"]!.AsArray().Select(step => (step!["name"]!.GetValue<string>(), step["commentRequired"]!.GetValue<bool>(), step["allowAgents"]!.GetValue<bool>()))
            .ShouldBe([("submit", false, true), ("approve", false, false), ("reject", true, false)]);
        defined["types"]!.AsArray().ShouldBeEmpty();
        (await GetAsync("workflows"))["items"]!.AsArray().ShouldBeEmpty();

        (await PublishAsync(await CreateAsync("Before"))).Status.ShouldBe(HttpStatusCode.OK);

        using (var attach = new HttpRequestMessage(HttpMethod.Put, "/api/management/v1/settings/workflows"))
        {
            attach.Headers.TryAddWithoutValidation("If-Match", "\"0\"");
            attach.Content = new StringContent("""{"types":{"article":"editorial"}}""", Encoding.UTF8, "application/json");
            using var attached = await api.SendAsync(attach, Token);
            attached.StatusCode.ShouldBe(HttpStatusCode.OK, await attached.Content.ReadAsStringAsync(Token));
        }

        var (status, refusal) = await PublishAsync(await CreateAsync("After"));
        status.ShouldBe(HttpStatusCode.Conflict, refusal?.ToJsonString());
        refusal!["code"]!.GetValue<string>().ShouldBe("FCMS2413");

        async Task<JsonNode> GetAsync(string path)
        {
            using var response = await api.GetAsync(new Uri($"/api/management/v1/{path}", UriKind.Relative), Token);
            var (code, body) = await HostUnderTest.ReadAsync(response);
            code.ShouldBe(HttpStatusCode.OK, body?.ToJsonString());
            return body!;
        }

        async Task<Guid> CreateAsync(string title)
        {
            using var response = await Operator.PostJsonAsync(api, "/api/management/v1/content/article", new JsonObject { ["title"] = title, ["category"] = "news" });
            var (code, body) = await HostUnderTest.ReadAsync(response);
            code.ShouldBe(HttpStatusCode.Created, body?.ToJsonString());
            return body!["id"]!.GetValue<Guid>();
        }

        async Task<(HttpStatusCode Status, JsonNode? Body)> PublishAsync(Guid id)
        {
            using var response = await api.PostAsync(new Uri($"/api/management/v1/content/article/{id}/publish", UriKind.Relative), null, Token);
            return await HostUnderTest.ReadAsync(response);
        }
    }

    // The example of docs/docker.md.
    [Fact]
    public async Task TheSchemaFileDefinesTheContentTypes()
    {
        var file = _host.WriteFile("schema.json", """
            {
              "collections": [
                {
                  "name": "post",
                  "localized": true,
                  "fields": [
                    { "name": "title", "type": "text", "required": true, "maxLength": 200, "localizable": true },
                    { "name": "body", "type": "richText", "localizable": true },
                    { "name": "publishedOn", "type": "dateTime", "indexed": true }
                  ]
                }
              ],
              "singletons": [
                { "name": "site-settings", "fields": [ { "name": "tagline", "type": "text" } ] }
              ]
            }
            """);

        var settings = Operator.Settings();
        settings[ReferenceHost.SchemaVariable] = file;
        var app = await _host.StartAsync(settings);

        var schema = app.Services.GetRequiredService<SchemaModel>();
        schema.FindContentType("post").ShouldNotBeNull().Kind.ShouldBe(SchemaTypeKind.Collection);
        schema.FindContentType("site-settings").ShouldNotBeNull().Kind.ShouldBe(SchemaTypeKind.Singleton);
        Operator.InsecureDefaults(await Operator.ReportAsync(_host)).ShouldContain("schema-sync-outside-development");
    }

    // The schema is built with the field types of the container, so the plugins' are known.
    [Fact]
    public void ASchemaFileCanUseTheMediaFieldTypeOfThePlugin()
    {
        var file = _host.WriteFile("schema.json", """
            {
              "collections": [
                {
                  "name": "page",
                  "fields": [
                    { "name": "hero", "type": "media" },
                    { "name": "gallery", "type": "media", "multiple": true }
                  ]
                }
              ]
            }
            """);

        var app = _host.Build(new() { [ReferenceHost.SchemaVariable] = file });

        var page = app.Services.GetRequiredService<SchemaModel>().FindContentType("page").ShouldNotBeNull();
        (page.FindField("hero")!.FieldType, page.FindField("hero")!.Multiple).ShouldBe(("media", false));
        (page.FindField("gallery")!.FieldType, page.FindField("gallery")!.Multiple).ShouldBe(("media", true));
    }

    [Theory]
    [InlineData("{ \"collections\": [ ", "FCMS1213")]
    [InlineData("{ \"pages\": [] }", "FCMS1213")]
    [InlineData("{ \"collections\": [ { \"name\": \"page\", \"fields\": [ { \"name\": \"hero\", \"type\": \"colour\" } ] } ] }", "FCMS1203")]
    [InlineData("{ \"collections\": [ { \"name\": \"page\", \"fields\": [ { \"name\": \"author\", \"type\": \"relation\", \"target\": \"person\" } ] } ] }", "FCMS1204")]
    public void AnInvalidSchemaFileStopsTheHostWithItsCode(string json, string code)
    {
        var file = _host.WriteFile("schema.json", json);

        var error = Should.Throw<SchemaValidationException>(() => _host.Build(new() { [ReferenceHost.SchemaVariable] = file }));

        error.Errors.Select(item => item.Code).ShouldContain(code);
        error.Message.ShouldContain(code);
    }

    // Nothing changes a server database at start (decision 55): `fluentcms schema apply` brings its content tables up to
    // the schema, which the data tests run on each provider.
    [Theory]
    [InlineData("PostgreSql", "Host=db;Database=cms;Username=cms;Password=secret")]
    [InlineData("SqlServer", "Server=db;Database=cms;User Id=cms;Password=secret;TrustServerCertificate=true")]
    public void ASchemaFileAndTheSampleOnAServerProviderLeaveTheTablesToSchemaApply(string provider, string connectionString)
    {
        var file = _host.WriteFile("schema.json", """{ "collections": [ { "name": "post", "fields": [ { "name": "title", "type": "text" } ] } ] }""");

        var app = _host.Build(new()
        {
            [ReferenceHost.SchemaVariable] = file,
            [ReferenceHost.SampleVariable] = ReferenceHost.BlogSampleName,
            [ReferenceHost.ProviderKey] = provider,
            [$"ConnectionStrings:{ReferenceHost.ConnectionStringName}"] = connectionString,
        });

        app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value.SchemaSyncOutsideDevelopment.ShouldBeFalse();
        app.Services.GetRequiredService<SchemaModel>().FindContentType("post").ShouldNotBeNull();
    }

    [Fact]
    public void AMissingSchemaFileStopsTheHost()
    {
        var error = Should.Throw<ReferenceHostException>(() => _host.Build(new() { [ReferenceHost.SchemaVariable] = Path.Combine(_host.Root, "absent.json") }));

        error.Code.ShouldBe("FCMS3153");
        error.Message.ShouldContain("absent.json");
    }

    [Theory]
    [InlineData(" ", false)]
    [InlineData(" Blog ", true)]
    public void ABlankSampleIsUnsetAndTheNameIgnoresSpacesAndCase(string sample, bool loaded)
    {
        var app = _host.Build(new() { [ReferenceHost.SampleVariable] = sample });

        (app.Services.GetRequiredService<SchemaModel>().FindContentType("article") is not null).ShouldBe(loaded);
    }

    [Fact]
    public void AnUnknownSampleStopsTheHost()
    {
        var error = Should.Throw<ReferenceHostException>(() => _host.Build(new() { [ReferenceHost.SampleVariable] = "shop" }));

        error.Code.ShouldBe("FCMS3152");
    }

    [Fact]
    public void AnUnknownDataProviderStopsTheHost()
    {
        var error = Should.Throw<ReferenceHostException>(() => _host.Build(new() { [ReferenceHost.ProviderKey] = "Oracle" }));

        error.Code.ShouldBe("FCMS3150");
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void AServerProviderNeedsAConnectionString(string provider)
    {
        var error = Should.Throw<ReferenceHostException>(() => _host.Build(new() { [ReferenceHost.ProviderKey] = provider }));

        error.Code.ShouldBe("FCMS3151");
        error.Message.ShouldContain("ConnectionStrings:FluentCms");
    }

    [Theory]
    [InlineData("postgresql", "Host=db;Database=cms;Username=cms;Password=secret", "PostgreSQL")]
    [InlineData("SqlServer", "Server=db;Database=cms;User Id=cms;Password=secret;TrustServerCertificate=true", "SQL Server")]
    [InlineData("SQLITE", "Data Source=elsewhere.db", "SQLite")]
    public void TheProviderIsChosenByConfiguration(string provider, string connectionString, string name)
    {
        var app = _host.Build(new() { [ReferenceHost.ProviderKey] = provider, [$"ConnectionStrings:{ReferenceHost.ConnectionStringName}"] = connectionString });

        app.Services.GetRequiredService<IDataProvider>().Name.ShouldBe(name);
    }

    // The webhooks, media, MCP, multi-site, AI assist, search and workflows plugins hold a migration set per provider, which the check before any migration takes (#2711).
    [Theory]
    [InlineData("PostgreSql", "Host=db;Database=cms;Username=cms;Password=secret")]
    [InlineData("SqlServer", "Server=db;Database=cms;User Id=cms;Password=secret;TrustServerCertificate=true")]
    public async Task OnAServerProviderThePluginsTakeTheMigrationSetsOfThatProvider(string provider, string connectionString)
    {
        var app = _host.Build(new() { [ReferenceHost.ProviderKey] = provider, [$"ConnectionStrings:{ReferenceHost.ConnectionStringName}"] = connectionString });

        app.Services.GetServices<IPluginMigrations>().Select(stream => stream.Name).ShouldBe(["media", "webhooks", "mcp", "multi-site", "ai", "search", "workflows"], ignoreOrder: true);
        await app.Services.GetRequiredService<MigrationRunner>().RefuseForeignMigrationsAsync(Token);
    }

    [Fact]
    public async Task TheImageDefaultsServeNoOpenApiDocumentOrScalarUi()
    {
        await _host.StartAsync();

        using var client = _host.Client();
        (await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetAsync(new Uri("/scalar", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetAsync(new Uri("/scalar/", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task OpenApiEnabledServesTheDocumentOfTheLoadedTypes()
    {
        var file = _host.WriteFile("schema.json", """{ "collections": [ { "name": "post", "fields": [ { "name": "title", "type": "text" } ] } ] }""");
        await _host.StartAsync(new() { [ReferenceHost.SchemaVariable] = file, ["FluentCms:OpenApi:Enabled"] = "true" });

        using var client = _host.Client();
        using var document = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Token);
        var (status, body) = await HostUnderTest.ReadAsync(document);
        status.ShouldBe(HttpStatusCode.OK);
        body!["paths"]!.AsObject().Select(path => path.Key).ShouldContain("/api/delivery/v1/post");
        (await client.GetAsync(new Uri("/scalar/", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AllowedHostsTurnsAwayAForgedHostHeader()
    {
        await _host.StartAsync(new() { ["AllowedHosts"] = "cms.example.com" });

        using var allowed = _host.Client(new Uri("https://cms.example.com/"));
        using var forged = _host.Client(new Uri("https://evil.example/"));

        (await allowed.GetAsync(new Uri("/health/live", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await forged.GetAsync(new Uri("/health/live", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await forged.GetAsync(new Uri("/account/forgot-password", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task APublicOriginNamesTheIssuerWhateverHostTheRequestNames()
    {
        var settings = Operator.Settings();
        settings["FluentCms:PublicOrigin"] = "https://cms.example.com";
        await _host.StartAsync(settings);

        using var forged = _host.Client(new Uri("https://evil.example/"));
        using var discovery = await forged.GetAsync(new Uri("/.well-known/openid-configuration", UriKind.Relative), Token);
        var (status, body) = await HostUnderTest.ReadAsync(discovery);

        status.ShouldBe(HttpStatusCode.OK);
        body!["issuer"]!.GetValue<string>().ShouldBe("https://cms.example.com/");
        Operator.InsecureDefaults(await Operator.ReportAsync(_host)).ShouldNotContain("public-origin-unset");
    }

    [Fact]
    public async Task AKeyRingCertificateEncryptsTheRingSoProductionNeedsNoOptInForIt()
    {
        var settings = Operator.Settings();
        settings[ReferenceHost.KeyRingCertificatePathKey] = WriteCertificate("ring.pfx", "ring-password");
        settings[ReferenceHost.KeyRingCertificatePasswordKey] = "ring-password";
        settings["FluentCms:Security:AllowUnencryptedKeyRing"] = "false";
        var app = await _host.StartAsync(settings);

        // The token is signed with the generated key, which is kept protected with a key of the ring.
        var report = await Operator.ReportAsync(_host);

        app.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlEncryptor.ShouldBeOfType<CertificateXmlEncryptor>();
        app.Services.GetServices<IHostedService>().Select(service => service.GetType().Name).ShouldNotContain("DataProtectionHostedService");
        Operator.InsecureDefaults(report).ShouldNotContain("data-protection-keys-unencrypted");
        var ring = RingXml();
        ring.ShouldNotBeEmpty();
        ring.ShouldAllBe(xml => xml.Contains("encryptedSecret", StringComparison.Ordinal));
    }

    // The ring is written with one provider and read back by another, which needs the certificate's private key.
    [Fact]
    public void TheKeyRingCertificateDecryptsTheRingAndOnWindowsKeepsItsKeyOutOfTheProfile()
    {
        var path = WriteCertificate("ring.pfx", "ring-password");
        var keys = Directory.CreateDirectory(Path.Combine(_host.Root, "keys"));

        using var writer = ReferenceHost.LoadKeyRingCertificate(path, "ring-password");
        using var reader = ReferenceHost.LoadKeyRingCertificate(path, "ring-password");
        var protectedText = Ring(keys, writer).CreateProtector("test").Protect("secret");

        Ring(keys, reader).CreateProtector("test").Unprotect(protectedText).ShouldBe("secret");
        File.ReadAllText(keys.GetFiles("key-*.xml").ShouldHaveSingleItem().FullName).ShouldContain("encryptedSecret");
        if (OperatingSystem.IsWindows())
        {
            using var rsa = reader.GetRSAPrivateKey();
            (rsa is RSACng { Key.IsEphemeral: true }).ShouldBeTrue();
        }
    }

    [Theory]
    [InlineData("missing.pfx", null)]
    [InlineData("ring.pfx", "wrong-password")]
    public void AKeyRingCertificateThatCannotBeReadStopsTheHost(string file, string? password)
    {
        WriteCertificate("ring.pfx", "ring-password");

        var error = Should.Throw<ReferenceHostException>(() => _host.Build(new()
        {
            [ReferenceHost.KeyRingCertificatePathKey] = Path.Combine(_host.Root, file),
            [ReferenceHost.KeyRingCertificatePasswordKey] = password,
        }));

        error.Code.ShouldBe("FCMS3155");
        error.Message.ShouldContain(ReferenceHost.KeyRingCertificatePathKey);
    }

    [Fact]
    public void AKeyRingCertificateWithoutAnRsaKeyStopsTheHost()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=FluentCMS test key ring", ecdsa, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var path = Path.Combine(_host.Root, "ring.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, "ring-password"));

        var error = Should.Throw<ReferenceHostException>(() => _host.Build(new()
        {
            [ReferenceHost.KeyRingCertificatePathKey] = path,
            [ReferenceHost.KeyRingCertificatePasswordKey] = "ring-password",
        }));

        error.Code.ShouldBe("FCMS3155");
    }

    // The replacement of docs/docker.md: the new certificate with the old one as previous reads the keys the old one protected,
    // and a key made from then on is encrypted for the new certificate alone. The old one has often expired by then, and is
    // listed twice here, as two configuration sources can name it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APreviousCertificateReadsTheKeysItProtectedAndNewKeysAreProtectedWithTheCurrentOneOnly(bool expired)
    {
        var old = WriteRingCertificate("old.pfx", "old-ring-password", expired);
        var current = WriteRingCertificate("current.pfx", "current-ring-password");
        var logs = new RingLogs();
        var settings = Operator.Settings();
        settings["Logging:LogLevel:Default"] = "Trace";
        settings[ReferenceHost.KeyRingCertificatePathKey] = old.Path;
        settings[ReferenceHost.KeyRingCertificatePasswordKey] = old.Password;
        settings["FluentCms:Security:AllowUnencryptedKeyRing"] = "false";
        string payload;
        await using (var first = await _host.StartAsync(settings, services => services.AddSingleton<ILoggerProvider>(logs)))
        {
            payload = first.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect(RingSecret);
            await first.StopAsync(Token);
        }

        var written = RingXml();
        written.ShouldNotBeEmpty();
        written.ShouldAllBe(xml => xml.Contains(old.Certificate, StringComparison.Ordinal));

        // Without the previous certificate the older keys cannot be read, which is what a replacement used to come to.
        settings[ReferenceHost.KeyRingCertificatePathKey] = current.Path;
        settings[ReferenceHost.KeyRingCertificatePasswordKey] = current.Password;
        await using (var alone = _host.Build(settings, services => services.AddSingleton<ILoggerProvider>(logs)))
        {
            Should.Throw<CryptographicException>(() => alone.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Unprotect(payload));
        }

        settings[$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Path"] = old.Path;
        settings[$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Password"] = old.Password;
        settings[$"{ReferenceHost.PreviousKeyRingCertificatesSection}:1:Path"] = old.Path;
        settings[$"{ReferenceHost.PreviousKeyRingCertificatesSection}:1:Password"] = old.Password;
        var app = await _host.StartAsync(settings, services => services.AddSingleton<ILoggerProvider>(logs));
        var before = RingXml();

        app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Unprotect(payload).ShouldBe(RingSecret);
        // Activated once every key so far has expired, so the key manager's lock finds no key just made to use instead.
        app.Services.GetRequiredService<IKeyManager>().CreateNewKey(DateTimeOffset.UtcNow.AddDays(200), DateTimeOffset.UtcNow.AddDays(290));
        RingXml().Except(before).ShouldHaveSingleItem();
        var made = RingXml().Except(written).ToList();
        made.ShouldNotBeEmpty();
        made.ShouldAllBe(xml => xml.Contains(current.Certificate, StringComparison.Ordinal) && !xml.Contains(old.Certificate, StringComparison.Ordinal));
        app.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlEncryptor.ShouldBeOfType<CertificateXmlEncryptor>();

        var report = await Operator.ReportAsync(_host);
        var line = report["insecureDefaults"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == "data-protection-previous-certificates")!["message"]!.GetValue<string>();
        line.ShouldContain($"1 previous certificate of {ReferenceHost.PreviousKeyRingCertificatesSection} (thumbprint {old.Thumbprint})");
        line.Split(old.Thumbprint).Length.ShouldBe(2);
        line.ShouldNotContain(current.Thumbprint);
        Operator.InsecureDefaults(report).ShouldNotContain("data-protection-keys-unencrypted");
        Operator.InsecureDefaults(report).ShouldNotContain("data-protection-stored-keys-unencrypted");

        // The capture holds Data Protection's own Debug and Trace lines, so the assertions below cover them too.
        logs.Lines.ShouldContain(entry => entry.Category.StartsWith("Microsoft.AspNetCore.DataProtection", StringComparison.Ordinal) && entry.Level <= LogLevel.Debug);
        foreach (var text in new[] { logs.All, report.ToJsonString() })
        {
            text.ShouldNotContain(RingSecret);
            text.ShouldNotContain(payload);
            foreach (var certificate in new[] { old, current })
            {
                text.ShouldNotContain(certificate.Password);
                text.ShouldNotContain(certificate.PrivateKey);
                text.ShouldNotContain(certificate.File);
            }
        }
    }

    [Fact]
    public async Task APreviousCertificateIsNotReportedInDevelopment()
    {
        var old = WriteRingCertificate("old.pfx", "old-ring-password");
        var current = WriteRingCertificate("current.pfx", "current-ring-password");
        var settings = Operator.Settings();
        settings[ReferenceHost.KeyRingCertificatePathKey] = current.Path;
        settings[ReferenceHost.KeyRingCertificatePasswordKey] = current.Password;
        settings[$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Path"] = old.Path;
        settings[$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Password"] = old.Password;
        await _host.StartAsync(settings, environment: "Development");

        Operator.InsecureDefaults(await Operator.ReportAsync(_host)).ShouldNotContain("data-protection-previous-certificates");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong-password")]
    [InlineData("no-private-key")]
    public void APreviousCertificateThatCannotBeUsedStopsTheHost(string fault)
    {
        var current = WriteRingCertificate("current.pfx", "current-ring-password");
        var old = WriteRingCertificate("old.pfx", "old-ring-password");
        var path = old.Path;
        var password = old.Password;
        switch (fault)
        {
            case "missing":
                path = Path.Combine(_host.Root, "absent.pfx");
                break;
            case "wrong-password":
                password = "not-the-old-ring-password";
                break;
            default:
                using (var full = X509CertificateLoader.LoadPkcs12FromFile(old.Path, old.Password))
                using (var publicOnly = X509CertificateLoader.LoadCertificate(full.RawData))
                {
                    File.WriteAllBytes(old.Path, publicOnly.Export(X509ContentType.Pkcs12, old.Password));
                }

                break;
        }

        var error = Should.Throw<ReferenceHostException>(() => _host.Build(new()
        {
            [ReferenceHost.KeyRingCertificatePathKey] = current.Path,
            [ReferenceHost.KeyRingCertificatePasswordKey] = current.Password,
            [$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Path"] = path,
            [$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Password"] = password,
        }));

        error.Code.ShouldBe("FCMS3155");
        error.Message.ShouldContain($"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Path");
        error.Message.ShouldNotContain(password);
        error.Message.ShouldNotContain(current.Password);
    }

    [Fact]
    public void APreviousCertificateWithoutAPathStopsTheHost()
    {
        var current = WriteRingCertificate("current.pfx", "current-ring-password");

        var error = Should.Throw<ReferenceHostException>(() => _host.Build(new()
        {
            [ReferenceHost.KeyRingCertificatePathKey] = current.Path,
            [ReferenceHost.KeyRingCertificatePasswordKey] = current.Password,
            [$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Password"] = "old-ring-password",
        }));

        error.Code.ShouldBe("FCMS3155");
        error.Message.ShouldContain($"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Path is not set");
        error.Message.ShouldNotContain("old-ring-password");
    }

    // As a compose file passes `${OLD_RING_CERTIFICATE:-}`, or an operator blanks an entry of appsettings.json from the
    // environment: an entry whose every member is empty is absent, as an empty current Path is.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APreviousCertificateEntryWithEveryMemberEmptyIsAbsent(bool withCurrent)
    {
        Dictionary<string, string?> settings = new()
        {
            [$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Path"] = "",
            [$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Password"] = " ",
        };
        if (withCurrent)
        {
            var current = WriteRingCertificate("current.pfx", "current-ring-password");
            settings[ReferenceHost.KeyRingCertificatePathKey] = current.Path;
            settings[ReferenceHost.KeyRingCertificatePasswordKey] = current.Password;
        }

        var app = _host.Build(settings);

        app.Services.GetServices<FluentCMS.Diagnostics.IInsecureDefaultSource>().OfType<PreviousKeyRingCertificatesReport>().ShouldBeEmpty();
    }

    // Previous certificates alone would leave nothing to protect a new key with.
    [Fact]
    public void APreviousCertificateWithoutACurrentOneStopsTheHost()
    {
        var old = WriteRingCertificate("old.pfx", "old-ring-password");

        var error = Should.Throw<ReferenceHostException>(() => _host.Build(new()
        {
            [$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Path"] = old.Path,
            [$"{ReferenceHost.PreviousKeyRingCertificatesSection}:0:Password"] = old.Password,
        }));

        error.Code.ShouldBe("FCMS3155");
        error.Message.ShouldContain(ReferenceHost.KeyRingCertificatePathKey);
        error.Message.ShouldNotContain(old.Password);
    }

    [Fact]
    public async Task EmailGoesThroughTheConfiguredSmtpServerWithItsCredentials()
    {
        await using var smtp = new FakeSmtpServer();
        var app = await _host.StartAsync(new()
        {
            ["FluentCms:Email:Smtp:Host"] = "127.0.0.1",
            ["FluentCms:Email:Smtp:Port"] = smtp.Port.ToString(CultureInfo.InvariantCulture),
            ["FluentCms:Email:Smtp:Security"] = "None",
            ["FluentCms:Email:Smtp:UserName"] = "mailer",
            ["FluentCms:Email:Smtp:Password"] = "mail-password",
            ["FluentCms:Email:Smtp:From"] = "FluentCMS <cms@example.com>",
        }, environment: "Development");

        await app.Services.GetRequiredService<IEmailSender>().SendAsync(new EmailMessage("ada@example.com", "Hello", "Plain words.") { HtmlBody = "<p>Rich words.</p>" }, Token);

        smtp.Logins.ShouldBe(["mailer:mail-password"]);
        using var message = FakeSmtpServer.Parse(smtp.Messages.ShouldHaveSingleItem());
        message.From.Mailboxes.ShouldHaveSingleItem().Address.ShouldBe("cms@example.com");
        message.To.Mailboxes.ShouldHaveSingleItem().Address.ShouldBe("ada@example.com");
        message.Subject.ShouldBe("Hello");
        message.TextBody.ShouldNotBeNull().Trim().ShouldBe("Plain words.");
        message.HtmlBody.ShouldNotBeNull().Trim().ShouldBe("<p>Rich words.</p>");
    }

    private static HttpRequestMessage McpPing()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp", UriKind.Relative))
        {
            Content = new StringContent("""{ "jsonrpc": "2.0", "id": 1, "method": "ping" }""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        return request;
    }

    private static IDataProtectionProvider Ring(DirectoryInfo keys, X509Certificate2 certificate) =>
        new ServiceCollection()
            .AddDataProtection()
            .SetApplicationName("FluentCMS")
            .PersistKeysToFileSystem(keys)
            .ProtectKeysWithCertificate(certificate)
            .Services.BuildServiceProvider()
            .GetRequiredService<IDataProtectionProvider>();

    private string WriteCertificate(string name, string password)
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=FluentCMS test key ring", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var path = Path.Combine(_host.Root, name);
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, password));
        return path;
    }

    private RingCertificate WriteRingCertificate(string name, string password, bool expired = false)
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest($"CN=FluentCMS test key ring {name}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(expired ? -60 : -1), DateTimeOffset.UtcNow.AddDays(expired ? -1 : 30));
        var path = Path.Combine(_host.Root, name);
        var file = certificate.Export(X509ContentType.Pkcs12, password);
        File.WriteAllBytes(path, file);
        return new RingCertificate(path, password, certificate.Thumbprint, Convert.ToBase64String(certificate.RawData), Convert.ToBase64String(rsa.ExportPkcs8PrivateKey()), Convert.ToBase64String(file));
    }

    // Certificate is the public certificate as the ring embeds it; PrivateKey and File are what must never be logged.
    private sealed record RingCertificate(string Path, string Password, string Thumbprint, string Certificate, string PrivateKey, string File);

    private sealed record RingLogLine(string Category, LogLevel Level, string Text);

    private sealed class RingLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<RingLogLine> _lines = new();

        public IReadOnlyList<RingLogLine> Lines => [.. _lines];

        public string All => string.Join('\n', _lines.Select(line => line.Text));

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<RingLogLine> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue(new RingLogLine(category, logLevel, $"{eventId.Id} {formatter(state, exception)} {exception}"));
        }
    }

    private List<string> RingXml()
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(_host.Root, "fluentcms.db")};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT xml FROM cms_data_protection_key";
        using var reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
