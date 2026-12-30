using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.IntegrationTests.Delivery;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Schema;
using FluentCMS.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Schema;

// The schema of a running host replaced by one with another type, as a change of the runtime types will do.
public class SchemaSwapTests
{
    private const string Event = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "required": true }] }] }""";

    private const string EventWithPlace = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text", "required": true }, { "name": "place", "type": "text" }] }] }""";

    private const string RuntimeEvent = """{ "collections": [{ "name": "event", "id": "tevent01", "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }, { "name": "place", "type": "text", "id": "fplace01", "retired": true }] }] }""";

    private const string RetiredEvent = """{ "collections": [{ "name": "event", "id": "tevent01", "retired": true, "fields": [{ "name": "title", "type": "text", "id": "ftitle01" }] }] }""";

    private static readonly string RuntimeEventWithPlace = RuntimeEvent.Replace(", \"retired\": true", "", StringComparison.Ordinal);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ATypeAddedByASwapIsServedByBothApis()
    {
        await using var host = Host();
        await host.CreateRoleAsync("all", ["content.*.*"], Token);
        using var management = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "all", cancellationToken: Token));
        using var delivery = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Delivery, "all", cancellationToken: Token));
        (await management.GetAsync(Management("event"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await delivery.GetAsync(Delivery("event"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var note = await CreateAsync(management, "note", new JsonObject { ["title"] = "Before" });

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);

        var id = await CreateAsync(management, "event", new JsonObject { ["title"] = "Launch" });
        (await ReadAsync(management, Management($"event/{id}")))["title"]!.GetValue<string>().ShouldBe("Launch");
        (await delivery.GetAsync(Delivery($"event/{id}"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await management.PostAsync(Management($"event/{id}/publish"), null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadAsync(delivery, Delivery($"event/{id}")))["title"]!.GetValue<string>().ShouldBe("Launch");
        (await ReadAsync(management, Management($"note/{note}")))["title"]!.GetValue<string>().ShouldBe("Before");

        await host.SwapSchemaAsync(_ => { }, Token);

        (await management.GetAsync(Management("event"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await delivery.GetAsync(Delivery($"event/{id}"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AWriteThatASwapFallsIntoEndsOnItsModel()
    {
        var during = new DuringRequest();
        await using var host = Host().WithServices(services => services.AddSingleton<IStartupFilter>(during));
        await host.CreateRoleAsync("all", ["content.*.*"], Token);
        using var management = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "all", cancellationToken: Token));
        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);

        during.Next = () => host.SwapSchemaAsync(_ => { }, Token);
        using var response = await management.PostAsJsonAsync(Management("event"), new JsonObject { ["title"] = "Launch" }, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var created = response.Headers.Location.ShouldNotBeNull();
        (await management.GetAsync(created, Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        (await ReadAsync(management, created))["title"]!.GetValue<string>().ShouldBe("Launch");
    }

    [Fact]
    public async Task ACachedReadThatASwapFallsIntoIsServedUnderItsOwnSchemaOnly()
    {
        var during = new DuringRequest();
        await using var host = Host().WithServices(services => services.AddSingleton<IStartupFilter>(during));
        await host.CreateRoleAsync("all", ["content.*.*"], Token);
        using var management = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "all", cancellationToken: Token));
        using var delivery = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Delivery, "all", cancellationToken: Token));
        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        var id = await CreateAsync(management, "event", new JsonObject { ["title"] = "Launch" });
        (await management.PostAsync(Management($"event/{id}/publish"), null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        during.Next = () => host.SwapSchemaAsync(schema => schema.AddSchemaJson(EventWithPlace), Token);
        (await ReadAsync(delivery, Delivery($"event/{id}"))).ContainsKey("place").ShouldBeFalse();

        (await ReadAsync(delivery, Delivery($"event/{id}"))).ContainsKey("place").ShouldBeTrue();
        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        (await ReadAsync(delivery, Delivery($"event/{id}"))).ContainsKey("place").ShouldBeFalse();
    }

    [Fact]
    public async Task ThePermissionCatalogueHoldsThePermissionsOfTheTypeAdded()
    {
        await using var host = Host();
        host.Services.GetRequiredService<PermissionCatalogue>().Contains("content.event.publish").ShouldBeFalse();

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);

        var catalogue = host.Services.GetRequiredService<PermissionCatalogue>();
        catalogue.Contains("content.event.publish").ShouldBeTrue();
        catalogue.Contains("content.note.publish").ShouldBeTrue();
        host.Services.GetRequiredService<PermissionCatalogue>().ShouldBeSameAs(catalogue);
        host.Services.GetRequiredService<RowRuleRegistry>().TypesWithout("own", "content.*.read")!.ShouldContain("event");
    }

    [Fact]
    public async Task TheOpenApiDocumentFollowsTheSchema()
    {
        await using var host = Host().WithServices(services => services.AddSingleton<IStartupFilter, OpenApiRoute>());
        using var client = host.CreateClient();
        var address = new Uri("/openapi/v1.json", UriKind.Relative);
        var before = await ReadAsync(client, address);
        Paths(before).ShouldNotContain(path => path.EndsWith("/content/event", StringComparison.Ordinal));

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);

        var after = await ReadAsync(client, address);
        Paths(after).ShouldContain(path => path.EndsWith("/content/event", StringComparison.Ordinal));
        Paths(before).ShouldBeSubsetOf(Paths(after));

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RuntimeEvent), Token);
        Paths(await ReadAsync(client, address)).ShouldBe(Paths(after), ignoreOrder: true);
        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RetiredEvent), Token);
        Paths(await ReadAsync(client, address)).ShouldBe(Paths(before), ignoreOrder: true);
    }

    [Fact]
    public async Task ADocumentThatASwapFallsIntoIsServedUnderItsOwnSchemaOnly()
    {
        var during = new DuringRequest();
        await using var host = Host().WithServices(services => services.AddSingleton<IStartupFilter, OpenApiRoute>().AddSingleton<IStartupFilter>(during));
        using var client = host.CreateClient();
        var address = new Uri("/openapi/v1.json", UriKind.Relative);

        during.Next = () => host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        Paths(await ReadAsync(client, address)).ShouldNotContain(path => path.EndsWith("/content/event", StringComparison.Ordinal));

        Paths(await ReadAsync(client, address)).ShouldContain(path => path.EndsWith("/content/event", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AListenerIsCalledOnceForEachSwapWithTheVersionRaised()
    {
        await using var host = Host();
        var accessor = host.Services.GetRequiredService<ISchemaAccessor>();
        List<long> versions = [accessor.Version];
        using var registration = accessor.OnChange(model =>
        {
            model.ShouldBeSameAs(accessor.Current);
            versions.Add(accessor.Version);
        });

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        accessor.Current.FindContentType("event").ShouldNotBeNull();
        await host.SwapSchemaAsync(_ => { }, Token);

        versions.Count.ShouldBe(3);
        versions.ShouldBe(versions.Distinct().Order());
    }

    [Fact]
    public async Task AnEqualSchemaKeepsTheEfModelAndAnotherTypeBuildsANewOne()
    {
        await using var host = Host();
        var first = EfModel(host);

        await host.SwapSchemaAsync(_ => { }, Token);
        EfModel(host).ShouldBeSameAs(first);

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        EfModel(host).ShouldNotBeSameAs(first);
    }

    [Fact]
    public async Task ASwapThatAddsARuntimeTypeKeepsTheEfModelTheTablesAndTheHistory()
    {
        await using var host = Host();
        var first = EfModel(host);
        var status = await host.Services.GetRequiredService<MigrationRunner>().GetSchemaStatusAsync(Token);

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RuntimeEvent), Token);

        host.Services.GetRequiredService<ISchemaAccessor>().Current.FindContentType("event").ShouldNotBeNull();
        await host.CreateRoleAsync("all", ["content.*.*"], Token);
        using var management = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "all", cancellationToken: Token));
        await CreateAsync(management, "event", new JsonObject { ["title"] = "Launch" });
        EfModel(host).ShouldBeSameAs(first);
        var after = await host.Services.GetRequiredService<MigrationRunner>().GetSchemaStatusAsync(Token);
        after.ShouldBe(status);
        after.Drifted.ShouldBeFalse();
        (await host.Services.GetRequiredService<MigrationRunner>().SyncContentSchemaAsync(cancellationToken: Token)).Applied.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARuntimeTypeIsInTheSchemaWithItsOriginAndWithoutWhatIsRetired()
    {
        await using var host = Host();
        using var admin = await host.AsUserAsync(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));
        var address = new Uri("/api/management/v1/schema", UriKind.Relative);
        var before = await ReadAsync(admin, address);
        before["types"]!.AsArray().ShouldAllBe(type => !type!.AsObject().ContainsKey("origin") && !type.AsObject().ContainsKey("storage") && !type.AsObject().ContainsKey("id"));

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RuntimeEvent), Token);

        var types = (await ReadAsync(admin, address))["types"]!.AsArray();
        var runtime = types.Single(type => type!["name"]!.GetValue<string>() == "event")!;
        runtime["origin"]!.GetValue<string>().ShouldBe("runtime");
        runtime["storage"]!.GetValue<string>().ShouldBe("document");
        runtime["id"]!.GetValue<string>().ShouldBe("tevent01");
        var field = runtime["fields"]!.AsArray().ShouldHaveSingleItem()!;
        (field["name"]!.GetValue<string>(), field["id"]!.GetValue<string>()).ShouldBe(("title", "ftitle01"));
        types.Remove(runtime);
        JsonNode.DeepEquals(types, before["types"]).ShouldBeTrue();
    }

    [Fact]
    public async Task ARuntimeTypeAddedByASwapIsServedByBothApisAndKeepsWhatItsRetiredFieldHeld()
    {
        await using var host = Host();
        await host.CreateRoleAsync("all", ["content.*.*"], Token);
        using var management = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "all", cancellationToken: Token));
        using var delivery = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Delivery, "all", cancellationToken: Token));
        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RuntimeEventWithPlace), Token);

        var id = await CreateAsync(management, "event", new JsonObject { ["title"] = "Launch", ["place"] = "Oslo" });
        (await delivery.GetAsync(Delivery($"event/{id}"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await management.PostAsync(Management($"event/{id}/publish"), null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadAsync(delivery, Delivery($"event/{id}")))["place"]!.GetValue<string>().ShouldBe("Oslo");

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RuntimeEvent), Token);
        (await ReadAsync(delivery, Delivery($"event/{id}"))).ContainsKey("place").ShouldBeFalse();
        using var patch = new HttpRequestMessage(HttpMethod.Patch, Management($"event/{id}")) { Content = JsonContent.Create(new JsonObject { ["title"] = "Landing" }) };
        patch.Headers.IfMatch.ParseAdd("\"1\"");
        using var patched = await management.SendAsync(patch, Token);
        patched.StatusCode.ShouldBe(HttpStatusCode.OK, await patched.Content.ReadAsStringAsync(Token));

        await host.SwapSchemaAsync(schema => schema.AddRuntimeDefinitions(RuntimeEventWithPlace), Token);
        var draft = await ReadAsync(management, Management($"event/{id}"));
        (draft["title"]!.GetValue<string>(), draft["place"]!.GetValue<string>()).ShouldBe(("Landing", "Oslo"));
    }

    [Fact]
    public async Task NothingHoldsAModelOnceItIsReplaced()
    {
        await using var host = Host();
        await host.CreateRoleAsync("all", ["content.*.*"], Token);
        using var management = host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, "all", cancellationToken: Token));
        var start = Current(host);
        await UseAsync(management, "note");

        await host.SwapSchemaAsync(schema => schema.AddSchemaJson(Event), Token);
        var second = Current(host);
        await UseAsync(management, "event");

        await host.SwapSchemaAsync(_ => { }, Token);
        await UseAsync(management, "note");

        await CollectAsync(second);
        Alive(second).ShouldBeFalse("the model that was swapped in and out again");
        Alive(start).ShouldBeFalse("the model the host started with");
    }

    private static FluentCmsTestHost Host() => new FluentCmsTestHost().WithContentTypes<Note, Topic>();

    private static async Task UseAsync(HttpClient management, string type)
    {
        var id = await CreateAsync(management, type, new JsonObject { ["title"] = "Used" });
        (await management.PostAsync(Management($"{type}/{id}/publish"), null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await management.GetAsync(Management($"{type}?filter[title][eq]=Used"), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<SchemaModel> Current(FluentCmsTestHost host) => new(host.Services.GetRequiredService<ISchemaAccessor>().Current);

    // In a method of its own, so that no slot of the caller's frame keeps the model while the collector runs.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Alive(WeakReference<SchemaModel> model) => model.TryGetTarget(out _);

    // The scope of the last request may still be ending, so in a few rounds.
    private static async Task CollectAsync(WeakReference<SchemaModel> model)
    {
        for (var round = 0; round < 20; round++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (!Alive(model))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), Token);
        }
    }

    private static object EfModel(FluentCmsTestHost host)
    {
        using var scope = host.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CmsDbContext>().Model;
    }

    private static async Task<string> CreateAsync(HttpClient client, string type, JsonObject entry)
    {
        using var response = await client.PostAsJsonAsync(Management(type), entry, Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["id"]!.GetValue<string>();
    }

    private static async Task<JsonObject> ReadAsync(HttpClient client, Uri address)
    {
        using var response = await client.GetAsync(address, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!.AsObject();
    }

    private static List<string> Paths(JsonObject document) => [.. document["paths"]!.AsObject().Select(path => path.Key)];

    private static Uri Management(string path) => new($"/api/management/v1/content/{path}", UriKind.Relative);

    private static Uri Delivery(string path) => new($"/api/delivery/v1/{path}", UriKind.Relative);

    // Acts once inside a request, after its scope has made its first service from the schema and before the endpoint.
    private sealed class DuringRequest : IStartupFilter
    {
        private Func<Task>? _next;

        public Func<Task> Next
        {
            set => _next = value;
        }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, rest) =>
            {
                if (Interlocked.Exchange(ref _next, null) is { } act)
                {
                    http.RequestServices.GetRequiredService<CmsDbContext>();
                    await act();
                }

                await rest(http);
            });
            next(app);
        };
    }

    // A host maps the document itself, which the test host's pipeline does not.
    private sealed class OpenApiRoute : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapFluentCmsOpenApi());
        };
    }
}
