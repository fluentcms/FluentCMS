using System.Net;
using System.Text.Json.Nodes;
using FluentCMS.Core.Events;
using FluentCMS.Core.Jobs;
using FluentCMS.Publishing;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Core.IntegrationTests.Management.ManagementFixture;

namespace FluentCMS.Core.IntegrationTests.Management;

// The publish gate over HTTP: publishGate on the read of one entry, and bypassGate on publish, bulk publish and schedule. The
// gate is closed for a page whose title begins with "Unreviewed", and throws for one that begins with "Broken".
public sealed class PublishGateEndpointsTests : IAsyncLifetime
{
    private const string Bypass = "acme.review.bypass";
    private const string Closed = """{ "open": false, "code": "ACME_REVIEW", "message": "This draft needs a review.", "canBypass": false }""";

    private readonly FluentCmsTestHost _host = new FluentCmsTestHost()
        .WithContentTypes<Page, Person>()
        .WithServices(services => services.AddScoped<IPublishGate, ReviewGate>())
        .Configure(cms =>
        {
            cms.Jobs.Options.Queues[JobRunnerOptions.DefaultQueue] = 0;
            cms.Jobs.Options.Queues[OutboxDrainJob.Queue] = 0;
        });

    private HttpClient _editor = null!;
    private HttpClient _bypasser = null!;

    public async ValueTask InitializeAsync()
    {
        _editor = await _host.AsUserAsync(await _host.CreateUserAsync("Editor"));
        await _host.CreateRoleAsync("Bypasser", ["content.*.*", Bypass], TestContext.Current.CancellationToken);
        _bypasser = await _host.AsUserAsync(await _host.CreateUserAsync("Bypasser"));
    }

    public async ValueTask DisposeAsync()
    {
        _editor.Dispose();
        _bypasser.Dispose();
        await _host.DisposeAsync();
    }

    private sealed class ReviewGate(FluentCMS.Content.IContentService content) : IPublishGate
    {
        public async ValueTask<PublishGateResult> CheckAsync(PublishGateContext context, CancellationToken cancellationToken)
        {
            var entry = await content.GetAsync(context.Type, context.EntryId, new() { Status = FluentCMS.Content.QueryStatus.Draft }, cancellationToken);
            var title = entry?.GetValueOrDefault("title") as string ?? "";
            if (title.StartsWith("Broken", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The review store is gone.");
            }

            return title.StartsWith("Unreviewed", StringComparison.Ordinal)
                ? PublishGateResult.Closed("ACME_REVIEW", "This draft needs a review.", Bypass)
                : PublishGateResult.Open;
        }
    }

    private async Task<string> CreateAsync(string title)
    {
        var created = await SendAsync(_editor, HttpMethod.Post, "page", new JsonObject { ["title"] = title }.ToJsonString());
        created.Status.ShouldBe(HttpStatusCode.Created, created.Body?.ToJsonString());
        return created.Json["id"]!.GetValue<string>();
    }

    private static void ShouldBeClosed(ApiResponse response)
    {
        response.Status.ShouldBe(HttpStatusCode.Conflict, response.Body?.ToJsonString());
        ShouldBeTheProblem(response.Json);
    }

    private static void ShouldBeTheProblem(JsonNode problem)
    {
        problem["code"]!.GetValue<string>().ShouldBe("FCMS2413");
        problem["title"]!.GetValue<string>().ShouldBe("Publishing needs a review");
        problem["detail"]!.GetValue<string>().ShouldBe("This draft needs a review.");
        problem["errors"]!.AsArray().ShouldHaveSingleItem()!["code"]!.GetValue<string>().ShouldBe("ACME_REVIEW");
    }

    private static void ShouldBeJson(JsonNode? actual, string expected) =>
        JsonNode.DeepEquals(actual, JsonNode.Parse(expected)).ShouldBeTrue($"{actual?.ToJsonString()} should be {expected}");

    private static string At() => DateTimeOffset.UtcNow.AddYears(5).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task TheReadOfOneDraftSaysWhatAPublishByTheCallerWouldMeet()
    {
        var closed = await CreateAsync("Unreviewed");
        var open = await CreateAsync("Reviewed");

        ShouldBeJson((await SendAsync(_editor, HttpMethod.Get, $"page/{closed}")).Json["publishGate"], Closed);
        ShouldBeJson((await SendAsync(_bypasser, HttpMethod.Get, $"page/{closed}")).Json["publishGate"], Closed.Replace("false }", "true }", StringComparison.Ordinal));
        ShouldBeJson((await SendAsync(_editor, HttpMethod.Get, $"page/{open}")).Json["publishGate"], """{ "open": true, "code": null, "message": null, "canBypass": false }""");
    }

    [Fact]
    public async Task ABrokenGateFailsAPublishAndNotTheRead()
    {
        var id = await CreateAsync("Broken");

        var read = await SendAsync(_bypasser, HttpMethod.Get, $"page/{id}");

        read.Status.ShouldBe(HttpStatusCode.OK, read.Body?.ToJsonString());
        read.Json["title"]!.GetValue<string>().ShouldBe("Broken");
        ShouldBeJson(read.Json["publishGate"], """{ "open": false, "code": "FCMS2414", "message": "Whether this draft may be published could not be checked. Try again later.", "canBypass": false }""");
        (await SendAsync(_bypasser, HttpMethod.Post, $"page/{id}/publish?bypassGate=true")).Status.ShouldBe(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task OnlyAWholeDraftInOneLocaleCarriesIt()
    {
        var id = await CreateAsync("Reviewed");
        (await SendAsync(_editor, HttpMethod.Post, $"page/{id}/publish")).Status.ShouldBe(HttpStatusCode.OK);

        (await SendAsync(_editor, HttpMethod.Get, "page")).Json["items"]!.AsArray().ShouldAllBe(item => !item!.AsObject().ContainsKey("publishGate"));
        (await SendAsync(_editor, HttpMethod.Get, $"page/{id}?status=published")).Json.AsObject().ContainsKey("publishGate").ShouldBeFalse();
        (await SendAsync(_editor, HttpMethod.Get, $"page/{id}?fields=title")).Json.AsObject().ContainsKey("publishGate").ShouldBeFalse();
        (await SendAsync(_editor, HttpMethod.Get, $"page/{id}?locale=all")).Json.AsObject().ContainsKey("publishGate").ShouldBeFalse();
    }

    // A client that sends back the entry as it read it changes nothing with what the read added.
    [Fact]
    public async Task AnUpdateIgnoresThePublishGateOfARead()
    {
        var id = await CreateAsync("Unreviewed");
        var read = (await SendAsync(_editor, HttpMethod.Get, $"page/{id}")).Json.AsObject();
        read["title"] = "Reviewed";

        var saved = await SendAsync(_editor, HttpMethod.Put, $"page/{id}", read.ToJsonString(), "\"1\"");

        saved.Status.ShouldBe(HttpStatusCode.OK, saved.Body?.ToJsonString());
        saved.Json["title"]!.GetValue<string>().ShouldBe("Reviewed");
    }

    [Fact]
    public async Task APublishMeetsTheGateAndBypassGateTakesTheOneWhoMayPastIt()
    {
        var id = await CreateAsync("Unreviewed");

        ShouldBeClosed(await SendAsync(_editor, HttpMethod.Post, $"page/{id}/publish"));
        ShouldBeClosed(await SendAsync(_editor, HttpMethod.Post, $"page/{id}/publish?bypassGate=true"));
        ShouldBeClosed(await SendAsync(_bypasser, HttpMethod.Post, $"page/{id}/publish?bypassGate=false"));
        (await SendAsync(_bypasser, HttpMethod.Post, $"page/{id}/publish?bypassGate=maybe")).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await SendAsync(_bypasser, HttpMethod.Post, $"page/{id}/unpublish?bypassGate=true")).Status.ShouldBe(HttpStatusCode.BadRequest);

        var published = await SendAsync(_bypasser, HttpMethod.Post, $"page/{id}/publish?bypassGate=true");

        published.Status.ShouldBe(HttpStatusCode.OK, published.Body?.ToJsonString());
        published.Json["entry"]!["status"]!.GetValue<string>().ShouldBe("published");
    }

    [Fact]
    public async Task ABulkPublishReportsTheClosedGateOfAnItemAndTakesBypassGate()
    {
        var id = await CreateAsync("Unreviewed");
        string Body(string more) => $$"""{ "operation": "publish", "items": [{ "id": "{{id}}" }]{{more}} }""";

        var refused = await SendAsync(_editor, HttpMethod.Post, "page/bulk", Body(""));
        var malformed = await SendAsync(_bypasser, HttpMethod.Post, "page/bulk", Body(""", "bypassGate": "yes" """));
        var published = await SendAsync(_bypasser, HttpMethod.Post, "page/bulk", Body(""", "bypassGate": true"""));

        var item = refused.Json["items"]!.AsArray().ShouldHaveSingleItem()!;
        item["status"]!.GetValue<string>().ShouldBe("failed");
        item["problem"]!["status"]!.GetValue<int>().ShouldBe(409);
        ShouldBeTheProblem(item["problem"]!);
        malformed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        published.Json["items"]!.AsArray().ShouldHaveSingleItem()!["status"]!.GetValue<string>().ShouldBe("succeeded");
    }

    [Fact]
    public async Task AScheduleMeetsTheGateAndTakesBypassGateForAPublishOnly()
    {
        var id = await CreateAsync("Unreviewed");
        string Body(string action, string more) => $$"""{ "action": "{{action}}", "at": "{{At()}}"{{more}} }""";

        ShouldBeClosed(await SendAsync(_editor, HttpMethod.Post, $"page/{id}/schedule", Body("publish", "")));
        ShouldBeClosed(await SendAsync(_editor, HttpMethod.Post, $"page/{id}/schedule", Body("publish", """, "bypassGate": true""")));
        (await SendAsync(_bypasser, HttpMethod.Post, $"page/{id}/schedule", Body("unpublish", """, "bypassGate": true"""))).Status.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var scheduled = await SendAsync(_bypasser, HttpMethod.Post, $"page/{id}/schedule", Body("publish", """, "bypassGate": true"""));

        scheduled.Status.ShouldBe(HttpStatusCode.OK, scheduled.Body?.ToJsonString());
        (await SendAsync(_editor, HttpMethod.Get, $"page/{id}")).Json["scheduledPublishAt"].ShouldNotBeNull();
    }

    // FluentCmsTestHost hands out the content service behind a wrapper, which passes the options on.
    [Fact]
    public async Task TheContentServiceOfTheTestHostTakesTheBypass()
    {
        var id = Guid.Parse(await CreateAsync("Unreviewed"));
        var token = TestContext.Current.CancellationToken;
        var actor = _host.As(await _host.CreateUserAsync("Bypasser", cancellationToken: token));

        await Should.ThrowAsync<PublishGateClosedException>(() => actor.Content<Page>().PublishAsync(id, cancellationToken: token));
        var published = await actor.Content<Page>().PublishAsync(id, new PublishOptions { BypassGate = true }, token);
        await actor.Content<Page>().Documents.PublishAsync("page", id, new PublishOptions { BypassGate = true }, token);

        published.Entry.Title.ShouldBe("Unreviewed");
    }
}
