using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentCMS.Core.Authorization;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Mcp.Tests.McpSiteTesting;
using static FluentCMS.Plugins.Mcp.Tests.McpTesting;

namespace FluentCMS.Plugins.Mcp.Tests;

// The documentation as resources (spec 11.8, #3980), from pages of the shape eng/docs-llms.cs writes.
public sealed class McpDocumentationTests
{
    private static readonly McpDocumentationPage[] Pages =
    [
        new("llms.txt", "FluentCMS documentation", "The index.", "# FluentCMS\n\n- [Run with Docker](docker.md): The reference host.\n"),
        new("docker.md", "Run with Docker", "The reference host.", "# Run with Docker\n\nThe reference host.\n"),
        new("templates/README.md", "The templates", "The templates.", "# FluentCMS.Templates\n"),
    ];

    [Fact]
    public async Task ThePagesAreListedAsMarkdownInTheirOrderAndReadByPage()
    {
        await using var host = Host(Pages);
        using var http = await KeyAsync(host, ApiKeyClass.Delivery, BuiltInRoles.PublicName);
        await using var client = await ConnectAsync(http, protocolVersion: InitializeProtocol);

        var listed = (await client.ListResourcesAsync(cancellationToken: Token)).Where(resource => resource.Uri.StartsWith(McpDocumentationResources.Prefix, StringComparison.Ordinal)).ToList();
        var docker = await client.ReadResourceAsync("fluentcms://docs/docker.md", cancellationToken: Token);
        var templates = await ReadAsync(client, "fluentcms://docs/templates/README.md");
        var unknown = await RefusalAsync(client, "fluentcms://docs/nothing.md");

        listed.Select(resource => resource.Uri).ShouldBe(["fluentcms://docs/llms.txt", "fluentcms://docs/docker.md", "fluentcms://docs/templates/README.md"]);
        listed.ShouldAllBe(resource => resource.MimeType == "text/markdown");
        listed[1].Name.ShouldBe("docker.md");
        listed[1].Title.ShouldBe("Run with Docker");
        listed[1].Description.ShouldBe("The reference host.");
        var content = docker.Contents.ShouldHaveSingleItem().ShouldBeOfType<ModelContextProtocol.Protocol.TextResourceContents>();
        content.MimeType.ShouldBe("text/markdown");
        content.Text.ShouldBe(Pages[1].Text);
        templates.ShouldBe(Pages[2].Text);
        unknown.ShouldContain(McpErrorCodes.UnknownResource);
    }

    [Fact]
    public async Task ACallerWithoutCredentialsGetsTheUsualRefusal()
    {
        await using var host = Host(Pages);
        using var anonymous = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp", UriKind.Relative))
        {
            Content = new StringContent("""{ "jsonrpc": "2.0", "id": 1, "method": "resources/read", "params": { "uri": "fluentcms://docs/docker.md" } }""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await anonymous.SendAsync(request, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await response.Content.ReadAsStringAsync(Token)).ShouldNotContain("reference host");
    }

    [Fact]
    public async Task TheSettingTurnsThemOff()
    {
        await using var host = Host(Pages).WithServices(services => services.Configure<McpOptions>(options => options.Documentation = false));
        using var http = await KeyAsync(host);
        await using var client = await ConnectAsync(http, protocolVersion: InitializeProtocol);

        var listed = await client.ListResourcesAsync(cancellationToken: Token);
        var refused = await RefusalAsync(client, "fluentcms://docs/docker.md");

        listed.ShouldAllBe(resource => !resource.Uri.StartsWith(McpDocumentationResources.Prefix, StringComparison.Ordinal));
        refused.ShouldContain(McpErrorCodes.UnknownResource);
    }

    [Fact]
    public async Task ABuildWithoutThePagesListsNoneAndSaysSoOnce()
    {
        var logs = new LogCapture();
        await using var host = McpTesting.Host().WithServices(services =>
        {
            services.AddSingleton(new McpDocumentation(null));
            services.AddLogging(logging => logging.AddProvider(logs));
        });
        using var http = await KeyAsync(host);
        await using var client = await ConnectAsync(http, protocolVersion: InitializeProtocol);

        var listed = await client.ListResourcesAsync(cancellationToken: Token);

        listed.ShouldAllBe(resource => !resource.Uri.StartsWith(McpDocumentationResources.Prefix, StringComparison.Ordinal));
        logs.Lines.Count(line => line.Id == 9290).ShouldBe(1);
    }

    private static FluentCmsTestHost Host(McpDocumentationPage[] pages) =>
        McpTesting.Host().WithServices(services => services.AddSingleton(new McpDocumentation(Gzip(pages))));

    private static MemoryStream Gzip(McpDocumentationPage[] pages)
    {
        var stream = new MemoryStream();
        using (var zip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        {
            JsonSerializer.Serialize(zip, pages, JsonSerializerOptions.Web);
        }

        stream.Position = 0;
        return stream;
    }
}
