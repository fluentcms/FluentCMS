using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Agents;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Events;
using FluentCMS.Core.Jobs;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Mcp.Tests.McpClientTesting;
using static FluentCMS.Plugins.Mcp.Tests.McpSiteTesting;
using static FluentCMS.Plugins.Mcp.Tests.McpTesting;
using static FluentCMS.Plugins.Mcp.Tests.McpToolsTesting;
using McpClient = ModelContextProtocol.Client.McpClient;

namespace FluentCMS.Plugins.Mcp.Tests;

// A Super Admin held to the role of the MCP client it came through, a role that reads and updates the title of a page
// alone (#3997): the narrowed schema lists the fields the query engine lets it select, filter and sort by, and it reads
// and writes nothing beyond the role, as a user of that role alone.
public sealed class McpClientRoleLimitTests : IAsyncLifetime
{
    private readonly FluentCmsTestHost host = new FluentCmsTestHost()
        .WithContentTypes<Article, Page>()
        .WithServices(services => services.PostConfigure<RateLimitOptions>(limits => limits.Auth.PermitLimit = 10_000))
        .Configure(cms =>
        {
            cms.Jobs.Options.Queues[JobRunnerOptions.DefaultQueue] = 0;
            cms.Jobs.Options.Queues[OutboxDrainJob.Queue] = 0;
        });

    private McpAgent agent = null!;
    private HttpClient throughClient = null!;
    private HttpClient asRole = null!;
    private McpClient limited = null!;
    private McpClient ofRole = null!;
    private Guid page;
    private Guid article;
    private TestUser superAdmin = null!;

    public async ValueTask InitializeAsync()
    {
        await SetPolicyAsync(host, McpClientRegistrationMode.Approval);
        agent = new McpAgent(host, "10.2.0.40");
        using var admin = await KeyAsync(host);
        var name = "Title only " + Guid.NewGuid().ToString("N")[..6];
        using var role = await admin.PostAsJsonAsync(
            new Uri(Roles, UriKind.Relative),
            new { name, grants = new[] { Grant("schema.read"), Grant("content.page.read", "title"), Grant("content.page.update", "title") } },
            Token);
        role.StatusCode.ShouldBe(HttpStatusCode.Created, await role.Content.ReadAsStringAsync(Token));

        superAdmin = await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token);
        page = (await host.As(superAdmin).Content<Page>().CreateAsync(new Page { Title = "Held page", Notes = "Hidden note" }, Token)).Id;
        article = (await host.As(superAdmin).Content<Article>().CreateAsync(new Article { Title = "Out of reach" }, Token)).Id;

        var (clientId, _) = await ApprovedAsync(agent, admin, name, "Title agent");
        var tokens = await agent.TokensAsync(clientId, superAdmin);
        throughClient = agent.Bearer(tokens["access_token"]!.GetValue<string>());
        asRole = await host.AsUserAsync(await host.CreateUserAsync(name, cancellationToken: Token), "openid", McpScope);
        limited = await ConnectAsync(throughClient, protocolVersion: InitializeProtocol);
        ofRole = await ConnectAsync(asRole, protocolVersion: InitializeProtocol);
    }

    public async ValueTask DisposeAsync()
    {
        await limited.DisposeAsync();
        await ofRole.DisposeAsync();
        throughClient.Dispose();
        asRole.Dispose();
        agent.Dispose();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task TheNarrowedSchemaListsExactlyTheFieldsTheQueryEngineLetsTheCallerSelect()
    {
        var schema = JsonNode.Parse(await ReadAsync(limited, McpSiteResources.Schema))!;
        var listed = Names(JsonNode.Parse(await ReadAsync(limited, "fluentcms://schema/page"))!["fields"]!);

        Names(schema["types"]!).ShouldBe(["page"]);
        listed.ShouldBe(["title"]);
        (await RefusalAsync(limited, "fluentcms://schema/article")).ShouldContain(McpErrorCodes.UnknownResource);
        (await ReadAsync(limited, McpSiteResources.Schema)).ShouldBe(await ReadAsync(ofRole, McpSiteResources.Schema));

        foreach (var field in new[] { "title", "notes" })
        {
            var readable = listed.Contains(field);
            foreach (var arguments in Queries(field))
            {
                var result = await CallAsync(limited, McpContentTools.Query, arguments);
                var alone = await CallAsync(ofRole, McpContentTools.Query, arguments);

                result.IsError.ShouldBe(!readable, $"{field}: {Text(result)}");
                Code(result).ShouldBe(Code(alone));
            }
        }
    }

    [Fact]
    public async Task TheCallerReadsAndWritesNothingBeyondTheRoleOfItsClient()
    {
        var listed = await OkAsync(limited, McpContentTools.Query, new { type = "page" });
        var read = await OkAsync(limited, "page_get", new { id = page });
        var notes = await CallAsync(limited, "page_update_draft", new { id = page, expectedVersion = 1, fields = new { notes = "Written anyway" } });
        var articles = await CallAsync(limited, McpContentTools.Query, new { type = "article" });
        var articleRead = await Should.ThrowAsync<ModelContextProtocol.McpProtocolException>(() => CallAsync(limited, "article_get", new { id = article }));
        var created = await CallAsync(limited, "page_create_draft", new { fields = new { title = "New" } });

        var entry = listed.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == page);
        entry.GetProperty("title").GetString().ShouldBe("Held page");
        entry.TryGetProperty("notes", out _).ShouldBeFalse();
        read.TryGetProperty("notes", out _).ShouldBeFalse();
        JsonSerializer.Serialize(listed).ShouldNotContain("Hidden note");
        JsonSerializer.Serialize(read).ShouldNotContain("Hidden note");
        notes.IsError.ShouldBe(true);
        Code(notes).ShouldBe(Code(await CallAsync(ofRole, "page_update_draft", new { id = page, expectedVersion = 1, fields = new { notes = "Written anyway" } })));
        articles.IsError.ShouldBe(true);
        articleRead.Message.ShouldContain(McpErrorCodes.UnknownTool);
        created.IsError.ShouldBe(true, Text(created));
        Code(created).ShouldBe("FCMS3103");

        var title = await OkAsync(limited, "page_update_draft", new { id = page, expectedVersion = 1, fields = new { title = "Retitled" } });
        title.GetProperty("title").GetString().ShouldBe("Retitled");
        (await host.As(superAdmin).Content<Page>().GetAsync(page, new FluentCMS.Content.GetOptions { Status = FluentCMS.Content.QueryStatus.Draft }, Token))!.Notes.ShouldBe("Hidden note");
    }

    private static IEnumerable<Dictionary<string, object?>> Queries(string field) =>
    [
        new() { ["type"] = "page", ["filter"] = new Dictionary<string, object> { [field] = new { eq = "Held page" } } },
        new() { ["type"] = "page", ["sort"] = field },
        new() { ["type"] = "page", ["fields"] = field },
    ];

    private static List<string> Names(JsonNode array) => [.. array.AsArray().Select(item => item!["name"]!.GetValue<string>())];
}
