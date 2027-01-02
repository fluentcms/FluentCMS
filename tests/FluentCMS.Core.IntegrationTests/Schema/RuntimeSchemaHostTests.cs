using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Commands;
using FluentCMS.Core.Identity;
using FluentCMS.Core.IntegrationTests.Delivery;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Schema;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Schema;

// The types defined at run time over the life of a host: its start, its requests, and the other hosts on its database.
public sealed class RuntimeSchemaHostTests : IDisposable
{
    private const string Event = """{ "collections": [{ "name": "event", "fields": [{ "name": "title", "type": "text" }, { "name": "topic", "type": "relation", "target": "topic" }] }] }""";

    private readonly string _file = Path.Combine(AppContext.BaseDirectory, $"runtime-{Guid.NewGuid():N}.db");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                File.Delete(_file + suffix);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task AHostStartsWithTheTypesInForceAndTellsNoListener()
    {
        await using (var first = Host())
        {
            await ApplyAsync(first, Event);
        }

        var started = new Started();
        await using var host = Host().WithServices(services => services.AddSingleton(started).AddHostedService<Listening>());
        var schemas = host.Services.GetRequiredService<ISchemaAccessor>();

        started.KnewTheType.ShouldBeTrue();
        started.Heard.ShouldBe(0);
        schemas.Version.ShouldBe(1);
        using var management = await ManagementAsync(host);
        (await management.GetAsync(Content("event"), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await ApplyAsync(host, """{ "collections": [{ "name": "place", "fields": [{ "name": "title", "type": "text" }] }] }""");
        started.Heard.ShouldBe(1);
    }

    [Fact]
    public async Task ANameOfTheHostAndOfARuntimeTypeStopsTheHost()
    {
        await using (var first = Host())
        {
            await ApplyAsync(first, """{ "collections": [{ "name": "note", "fields": [{ "name": "title", "type": "text" }] }] }""");
        }

        await using var host = Host().WithContentTypes<Note>();

        var refused = Should.Throw<SchemaValidationException>(() => host.Services);
        refused.Errors.ShouldContain(error => error.Code == SchemaErrorCodes.NameOfHostType && error.Message.Contains("note", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TypesThatNoLongerFitTheHostStopIt()
    {
        await using (var first = Host())
        {
            await ApplyAsync(first, Event);
        }

        await using var host = new FluentCmsTestHost().UseSqlite(_file).WithContentTypes<Note>();

        Should.Throw<SchemaValidationException>(() => host.Services).Errors.ShouldContain(error => error.Code == SchemaErrorCodes.RelationTargetMissing);
    }

    [Fact]
    public async Task AnotherHostFollowsAChangeByItsTimer()
    {
        await using var one = Host();
        await using var other = Host(TimeSpan.FromMilliseconds(200));
        var schemas = other.Services.GetRequiredService<ISchemaAccessor>();
        schemas.Current.FindContentType("event").ShouldBeNull();
        await ApplyAsync(one, Event);

        await FollowAsync(other, schema => schema.FindContentType("event") is not null);

        await ApplyAsync(one, """{ "collections": [{ "name": "event", "retired": true, "fields": [] }] }""");
        await FollowAsync(other, schema => schema.FindContentType("event") is null);
        schemas.Current.RetiredTypes.ShouldHaveSingleItem().Name.ShouldBe("event");
    }

    [Fact]
    public async Task AnotherHostFollowsAChangeInTheRequestThatNamesAnUnknownType()
    {
        await using var one = Host();
        await using var other = Host();
        using var management = await ManagementAsync(other);
        (await management.GetAsync(Content("event"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await ApplyAsync(one, Event);

        using var created = await management.PostAsJsonAsync(Content("event"), new JsonObject { ["title"] = "Launch" }, Token);

        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Token));
        other.Services.GetRequiredService<ISchemaAccessor>().Version.ShouldBe(2);
    }

    [Fact]
    public async Task ARequestReadsTheVersionOnlyForATypeItDoesNotKnow()
    {
        await using var one = Host();
        await using var other = Host();
        using var management = await ManagementAsync(other);
        await ApplyAsync(one, Event);

        (await management.GetAsync(Content("topic"), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        other.Services.GetRequiredService<RuntimeSchemaKeeper>().Version.ShouldBe(0);
    }

    // A host without the type that the new definitions name, as one of an older build.
    [Fact]
    public async Task AHostThatCannotTakeTheDefinitionsAnswers503ToAWriteAndGoesOnReading()
    {
        const string Stand = """{ "name": "stand", "fields": [{ "name": "title", "type": "text" }] }""";
        await using var older = new FluentCmsTestHost().UseSqlite(_file).WithContentTypes<Place>()
            .WithServices(services => services.AddSingleton(new RuntimeSchemaTimes { Refresh = TimeSpan.FromHours(1) }));
        await ApplyAsync(older, $$"""{ "collections": [{{Stand}}] }""");
        using var management = await ManagementAsync(older);
        using var first = await management.PostAsJsonAsync(Content("stand"), new JsonObject { ["title"] = "Here" }, Token);
        first.StatusCode.ShouldBe(HttpStatusCode.Created, await first.Content.ReadAsStringAsync(Token));
        await using var newer = Host().WithContentTypes<Place>();
        await ApplyAsync(newer, Event.Replace("""[{ "name": "event",""", $$"""[{{Stand}}, { "name": "event",""", StringComparison.Ordinal));

        foreach (var type in new[] { "stand", "event" })
        {
            using var refused = await management.PostAsJsonAsync(Content(type), new JsonObject { ["title"] = "There" }, Token);

            refused.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            refused.Headers.GetValues("Retry-After").ShouldBe(["5"]);
            var problem = (await refused.Content.ReadFromJsonAsync<JsonObject>(Token))!;
            problem["code"]!.GetValue<string>().ShouldBe("FCMS2416");
            problem["detail"]!.GetValue<string>().ShouldContain("Nothing was changed");
        }

        (await management.PostAsJsonAsync(Content("nothing"), new JsonObject(), Token)).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        using var ofAClass = await management.PostAsJsonAsync(Content("place"), new JsonObject(), Token);
        ofAClass.StatusCode.ShouldBe(HttpStatusCode.Created, await ofAClass.Content.ReadAsStringAsync(Token));
        (await management.GetFromJsonAsync<JsonObject>(Content("stand"), Token))!["items"]!.AsArray().Count.ShouldBe(1);
        (await management.GetAsync(Content("event"), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var health = older.CreateClient();
        (await health.GetAsync(new Uri("/health/ready", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var newest = await ManagementAsync(newer);
        (await newest.PostAsJsonAsync(Content("stand"), new JsonObject { ["title"] = "There" }, Token)).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    // A command runs in a process whose host does not start.
    [Fact]
    public async Task ACommandKnowsTheTypes()
    {
        Guid id;
        await using (var started = Host())
        {
            await ApplyAsync(started, Event);
            var admin = started.As(await started.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));
            id = (Guid)(await admin.Content().CreateAsync("event", new ContentDocument { ["title"] = "Launch" }, Token))["id"]!;
            await admin.Content().DeleteAsync("event", id, Token);
            await using var scope = started.Services.CreateAsyncScope();
            var old = DateTimeOffset.UtcNow.AddDays(-400);
            await scope.ServiceProvider.GetRequiredService<CmsDbContext>().Documents.IgnoreQueryFilters()
                .ExecuteUpdateAsync(set => set.SetProperty(document => document.DeletedAt, old), Token);
        }

        await using var host = Host();
        var key = await host.RunCommandAsync("apikey", "create", "--name", "Site", "--class", "delivery", "--role", "Public", "--types", "event");
        var purge = await host.RunCommandAsync("jobs", "run", "content.trash.purge", "--inline");

        key.ExitCode.ShouldBe(0, key.Error);
        purge.ExitCode.ShouldBe(0, purge.Error);
        await using var after = host.Services.CreateAsyncScope();
        (await after.ServiceProvider.GetRequiredService<CmsDbContext>().Documents.IgnoreQueryFilters().AnyAsync(document => document.DocumentId == id, Token)).ShouldBeFalse();
    }

    [Fact]
    public async Task TheDoctorNamesATypeInCodeThatTakesTheNameOfOneInForce()
    {
        await using (var first = Host())
        {
            await ApplyAsync(first, """{ "collections": [{ "name": "place", "fields": [{ "name": "title", "type": "text" }] }] }""");
        }

        await using var healthy = Host();
        (await healthy.RunCommandAsync("doctor")).Error.ShouldNotContain(CommandErrorCodes.HostWouldNotStart);
        await using var host = Host().WithContentTypes<Place>();

        var result = await host.RunCommandAsync("doctor");

        result.ExitCode.ShouldBe(1);
        result.Error.ShouldContain(CommandErrorCodes.HostWouldNotStart);
        result.Error.ShouldContain(SchemaErrorCodes.NameOfHostType);
    }

    // The timers of a test host are real, so only the host of a test of the timer has one that is due.
    private FluentCmsTestHost Host(TimeSpan? refresh = null) => new FluentCmsTestHost().UseSqlite(_file).WithContentTypes<Topic>()
        .WithServices(services => services.AddSingleton(new RuntimeSchemaTimes { Refresh = refresh ?? TimeSpan.FromHours(1) }));

    private static async Task ApplyAsync(FluentCmsTestHost host, string definitions)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var runtime = scope.ServiceProvider.GetRequiredService<IRuntimeSchema>();
        await runtime.ApplyAsync(definitions, (await runtime.ReadAsync(Token)).Version, cancellationToken: Token);
    }

    private static async Task FollowAsync(FluentCmsTestHost host, Func<SchemaModel, bool> follows)
    {
        var schemas = host.Services.GetRequiredService<ISchemaAccessor>();
        for (var round = 0; round < 200 && !follows(schemas.Current); round++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(25), Token);
        }

        follows(schemas.Current).ShouldBeTrue();
    }

    private static async Task<HttpClient> ManagementAsync(FluentCmsTestHost host)
    {
        var role = $"all-{Guid.NewGuid():N}";
        await host.CreateRoleAsync(role, ["content.*.*"], Token);
        return host.AsKey(await host.CreateApiKeyAsync(ApiKeyClass.Management, role, cancellationToken: Token));
    }

    private static Uri Content(string path) => new($"/api/management/v1/content/{path}", UriKind.Relative);

    [FluentCMS.Schema.Collection("place")]
    public sealed class Place : ContentItem
    {
        public string? Title { get; set; }
    }

    private sealed class Started
    {
        public bool KnewTheType { get; set; }

        public int Heard { get; set; }
    }

    private sealed class Listening(ISchemaAccessor schemas, Started started) : IHostedService, IDisposable
    {
        private readonly IDisposable _registration = schemas.OnChange(_ => started.Heard++);

        public Task StartAsync(CancellationToken cancellationToken)
        {
            started.KnewTheType = schemas.Current.FindContentType("event") is not null;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose() => _registration.Dispose();
    }
}
