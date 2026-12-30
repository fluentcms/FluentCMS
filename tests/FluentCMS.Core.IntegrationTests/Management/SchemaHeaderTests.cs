using System.Net;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Api.Management;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.IntegrationTests.Delivery;
using FluentCMS.Core.Schema;
using FluentCMS.Samples.Blog;
using FluentCMS.Schema;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Management;

// X-Cms-Schema, by which a client that holds /schema knows that it changed (#4312).
public class SchemaHeaderTests
{
    private const string Event = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "display": { "help": "Shown in lists." } }] }] }""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The refusals too: a key without the permission, no key, an unknown type and one request over the limit.
    [Fact]
    public async Task EveryManagementResponseCarriesTheValueThatSchemaAnswers()
    {
        await using var host = new FluentCmsTestHost()
            .WithContentTypes([.. BlogSample.ContentTypes])
            .Configure(cms => cms.AddBlogSample())
            .WithServices(services => services.PostConfigure<RateLimitOptions>(limits => limits.Management.PermitLimit = 8));
        await host.CreateRoleAsync("reader", ["schema.read", "content.*.read"], Token);
        using var reader = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "reader", cancellationToken: Token));
        using var anonymous = host.CreateClient();

        var schema = await AnswerAsync(reader, "schema", HttpStatusCode.OK);

        schema.ShouldNotBeNull().Length.ShouldBe(64);
        (await AnswerAsync(reader, "content/article", HttpStatusCode.OK)).ShouldBe(schema);
        (await AnswerAsync(reader, "content/missing", HttpStatusCode.NotFound)).ShouldBe(schema);
        (await AnswerAsync(reader, "users", HttpStatusCode.Forbidden)).ShouldBe(schema);
        (await AnswerAsync(anonymous, "schema", HttpStatusCode.Unauthorized)).ShouldBe(schema);
        var statuses = new List<HttpStatusCode>();
        for (var request = 0; request < 9; request++)
        {
            using var response = await reader.GetAsync(Management("me"), Token);
            statuses.Add(response.StatusCode);
            HeaderOf(response).ShouldBe(schema);
        }

        statuses.ShouldContain(HttpStatusCode.TooManyRequests);
        using var delivery = await anonymous.GetAsync(new Uri("/api/delivery/v1/article", UriKind.Relative), Token);
        HeaderOf(delivery).ShouldBeNull();
    }

    [Fact]
    public async Task ARouteOfAPluginCarriesIt()
    {
        await using var host = new FluentCmsTestHost().WithContentTypes([.. BlogSample.ContentTypes]).Configure(cms => cms.AddBlogSample());
        using var admin = await host.AsUserAsync(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));

        (await AnswerAsync(admin, "media", HttpStatusCode.OK)).ShouldBe(await AnswerAsync(admin, "schema", HttpStatusCode.OK));
    }

    // A caller that sees less of the schema holds less of it, and compares the same value.
    [Fact]
    public async Task TwoHostsAndTwoCallersOfOneSchemaGetOneValue()
    {
        await using var first = Host();
        await using var second = Host();

        var value = await ValueAsync(first, "content.*.*");

        (await ValueAsync(second, "content.*.*")).ShouldBe(value);
        (await ValueAsync(second, "content.note.read")).ShouldBe(value);
    }

    [Theory]
    [InlineData("""{ "collections": [{ "name": "event", "displayName": "Events", "fields": [{ "name": "title", "type": "text", "display": { "help": "Shown in lists." } }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "display": { "help": "Shown everywhere." } }] }] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "display": { "help": "Shown in lists.", "label": "Name" } }] }] }""")]
    public async Task AChangeOfATextAloneChangesItAndTheWayBackRestoresIt(string changed)
    {
        await using var host = Host();
        using var client = await ClientAsync(host, "content.*.*");
        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        var before = await AnswerAsync(client, "me", HttpStatusCode.OK);

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(changed), Token);

        var after = await AnswerAsync(client, "me", HttpStatusCode.OK);
        after.ShouldNotBe(before);
        (await AnswerAsync(client, "schema", HttpStatusCode.OK)).ShouldBe(after);
        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        (await AnswerAsync(client, "me", HttpStatusCode.OK)).ShouldBe(before);
    }

    // The canonical snapshot has no origin, so its hash would not tell these two apart.
    [Fact]
    public void TheOriginOfATypeIsInTheValue()
    {
        const string definition = """{ "collections": [{ "name": "event", "id": "tevent01", "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";
        var runtime = new SchemaBuilder().AddRuntimeDefinitions(definition).Build();
        var described = SchemaDescriber.Describe(runtime);
        described.Types.ShouldHaveSingleItem().Origin.ShouldBe(SchemaOrigin.Runtime);

        SchemaHeader.ValueOf(runtime).ShouldNotBe(SchemaHeader.ValueOf(new SchemaBuilder().AddSchemaJson("""{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }] }""").Build()));
        SchemaHeader.ValueOf(new SchemaBuilder().AddRuntimeDefinitions(definition).Build()).ShouldBe(SchemaHeader.ValueOf(runtime));
    }

    [Fact]
    public async Task ABrowserOfAnotherOriginMayReadIt()
    {
        const string admin = "https://admin.example.com";
        await using var host = Host().WithServices(services => services.PostConfigure<SecurityOptions>(security => security.Cors.Management.AllowedOrigins.Add(admin)));
        using var client = await ClientAsync(host, "content.*.*");
        client.DefaultRequestHeaders.Add("Origin", admin);

        using var response = await client.GetAsync(Management("me"), Token);

        response.Headers.GetValues("Access-Control-Expose-Headers").Single().Split(',').Select(name => name.Trim()).ShouldContain(SchemaHeader.Name);
    }

    private static FluentCmsTestHost Host() => new FluentCmsTestHost().WithContentTypes<Note, Topic>();

    private static async Task<HttpClient> ClientAsync(FluentCmsTestHost host, string content)
    {
        var role = $"role-{Guid.NewGuid():N}";
        await host.CreateRoleAsync(role, ["schema.read", content], Token);
        return host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, role, cancellationToken: Token));
    }

    private static async Task<string?> ValueAsync(FluentCmsTestHost host, string content)
    {
        using var client = await ClientAsync(host, content);
        return await AnswerAsync(client, "schema", HttpStatusCode.OK);
    }

    private static async Task<string?> AnswerAsync(HttpClient client, string path, HttpStatusCode status)
    {
        using var response = await client.GetAsync(Management(path), Token);
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Token));
        return HeaderOf(response);
    }

    private static string? HeaderOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues(SchemaHeader.Name, out var values) ? values.ShouldHaveSingleItem() : null;

    private static Uri Management(string path) => new($"/api/management/v1/{path}", UriKind.Relative);
}
