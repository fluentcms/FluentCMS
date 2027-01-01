using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using FluentCMS.Core.Events;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Sites;
using FluentCMS.Publishing;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Core.IntegrationTests.Management.ManagementFixture;

namespace FluentCMS.Core.IntegrationTests.Management;

// The acceptance of #3094 over HTTP on SQLite: every entry the Management API answers carries the pending scheduled
// publish and unpublish of its locale, and Delivery answers neither.
public sealed class EntrySchedulesTests(ManagementFixture fixture) : IClassFixture<ManagementFixture>
{
    [Fact]
    public async Task SchedulingReschedulingAndCancellingShowInTheNextRead()
    {
        var id = await fixture.CreatePageAsync("Planned", "planned");
        var (soon, later, withdrawn) = (At(10), At(20), At(30));

        var unscheduled = await fixture.GetAsync($"page/{id}");
        unscheduled.Json.AsObject().ContainsKey("scheduledPublishAt").ShouldBeTrue();
        unscheduled.Json["scheduledPublishAt"].ShouldBeNull();
        unscheduled.Json["scheduledUnpublishAt"].ShouldBeNull();

        await ScheduleAsync(id, "publish", soon);
        (await fixture.GetAsync($"page/{id}")).Json["scheduledPublishAt"]!.GetValue<string>().ShouldBe(soon);
        var listed = Item(await fixture.GetAsync("page?filter[section][eq]=planned"), id);
        listed["scheduledPublishAt"]!.GetValue<string>().ShouldBe(soon);
        listed["scheduledUnpublishAt"].ShouldBeNull();

        await ScheduleAsync(id, "publish", later);
        await ScheduleAsync(id, "unpublish", withdrawn);
        var moved = await fixture.GetAsync($"page/{id}");
        moved.Json["scheduledPublishAt"]!.GetValue<string>().ShouldBe(later);
        moved.Json["scheduledUnpublishAt"]!.GetValue<string>().ShouldBe(withdrawn);

        (await fixture.DeleteAsync($"page/{id}/schedule/unpublish")).Status.ShouldBe(HttpStatusCode.NoContent);
        var cancelled = Item(await fixture.GetAsync("page?filter[section][eq]=planned"), id);
        cancelled["scheduledPublishAt"]!.GetValue<string>().ShouldBe(later);
        cancelled["scheduledUnpublishAt"].ShouldBeNull();
    }

    // The second publish finds the entry published already, so its job skips it.
    [Fact]
    public async Task AScheduleThatRanOrWasSkippedIsNoLongerShown()
    {
        var ran = await fixture.CreatePageAsync("Runs");
        var skipped = await fixture.CreatePageAsync("Published by hand");
        var at = At(10);
        await ScheduleAsync(ran, "publish", at);
        await ScheduleAsync(skipped, "publish", at);
        (await fixture.PostAsync($"page/{skipped}/publish")).Status.ShouldBe(HttpStatusCode.OK);
        (await fixture.GetAsync($"page/{skipped}")).Json["scheduledPublishAt"]!.GetValue<string>().ShouldBe(at);

        fixture.Host.Time.Advance(TimeSpan.FromMinutes(11));
        (await fixture.RunDueJobsAsync()).ShouldBeGreaterThanOrEqualTo(2);

        var published = await fixture.GetAsync($"page/{ran}");
        published.Json["status"]!.GetValue<string>().ShouldBe("published");
        published.Json["scheduledPublishAt"].ShouldBeNull();
        (await fixture.GetAsync($"page/{ran}?status=published")).Json["scheduledPublishAt"].ShouldBeNull();
        (await fixture.GetAsync($"page/{skipped}")).Json["scheduledPublishAt"].ShouldBeNull();
    }

    [Fact]
    public async Task TheTrashShowsTheScheduleUntilItsJobSkipsIt()
    {
        var id = await fixture.CreatePageAsync("Binned");
        var at = At(10);
        await ScheduleAsync(id, "publish", at);
        (await fixture.DeleteAsync($"page/{id}")).Status.ShouldBe(HttpStatusCode.NoContent);

        var trashed = Item(await fixture.GetAsync("page/trash"), id);
        trashed["scheduledPublishAt"]!.GetValue<string>().ShouldBe(at);
        trashed["deletedAt"].ShouldNotBeNull();

        fixture.Host.Time.Advance(TimeSpan.FromMinutes(11));
        await fixture.RunDueJobsAsync();

        Item(await fixture.GetAsync("page/trash"), id)["scheduledPublishAt"].ShouldBeNull();
        var restored = await fixture.PostAsync($"page/trash/{id}/restore");
        restored.Status.ShouldBe(HttpStatusCode.OK);
        restored.Json["status"]!.GetValue<string>().ShouldBe("draft");
        restored.Json["scheduledPublishAt"].ShouldBeNull();
    }

    // A save skips the scheduled publish of its locale at once (FCMS2409), and its own answer says so.
    [Fact]
    public async Task ASaveThatSkipsAStalePublishAnswersWithoutItAndKeepsTheUnpublish()
    {
        var id = await fixture.CreatePageAsync("Stale");
        var withdrawn = At(20);
        await ScheduleAsync(id, "publish", At(10));
        await ScheduleAsync(id, "unpublish", withdrawn);

        var saved = await ManagementFixture.SendAsync(fixture.Editor, HttpMethod.Put, $"page/{id}", """{ "title": "Moved on" }""", "\"1\"");

        saved.Status.ShouldBe(HttpStatusCode.OK, saved.Body?.ToJsonString());
        saved.Json["scheduledPublishAt"].ShouldBeNull();
        saved.Json["scheduledUnpublishAt"]!.GetValue<string>().ShouldBe(withdrawn);
        var read = await fixture.GetAsync($"page/{id}");
        read.Json["scheduledPublishAt"].ShouldBeNull();
        read.Json["scheduledUnpublishAt"]!.GetValue<string>().ShouldBe(withdrawn);

        var patched = await fixture.PatchAsync($"page/{id}", """{ "title": "Patched" }""", "\"2\"");
        patched.Json["scheduledUnpublishAt"]!.GetValue<string>().ShouldBe(withdrawn);
        var stale = await fixture.PatchAsync($"page/{id}", """{ "title": "Lost" }""", "\"2\"");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        stale.Json["current"]!["scheduledUnpublishAt"]!.GetValue<string>().ShouldBe(withdrawn);
    }

    [Fact]
    public async Task EachLocaleCarriesItsOwnSchedules()
    {
        var id = await fixture.CreatePageAsync("English", "locales");
        (await fixture.PatchAsync($"page/{id}?locale=fr", """{ "title": "Français" }""", "\"0\"")).Status.ShouldBe(HttpStatusCode.OK);
        var at = At(10);
        (await fixture.PostAsync($"page/{id}/schedule?locale=fr", $$"""{ "action": "publish", "at": "{{at}}" }""")).Status.ShouldBe(HttpStatusCode.OK);

        (await fixture.GetAsync($"page/{id}")).Json["scheduledPublishAt"].ShouldBeNull();
        (await fixture.GetAsync($"page/{id}?locale=fr")).Json["scheduledPublishAt"]!.GetValue<string>().ShouldBe(at);

        var single = (await fixture.GetAsync($"page/{id}?locale=all")).Json["locales"]!;
        single["en"]!["scheduledPublishAt"].ShouldBeNull();
        single["fr"]!["scheduledPublishAt"]!.GetValue<string>().ShouldBe(at);
        var listed = Item(await fixture.GetAsync("page?locale=all&filter[section][eq]=locales"), id)["locales"]!;
        listed["en"]!["scheduledPublishAt"].ShouldBeNull();
        listed["fr"]!["scheduledPublishAt"]!.GetValue<string>().ShouldBe(at);
    }

    [Fact]
    public async Task DeliveryAnswersNoScheduleAndKnowsNoSuchField()
    {
        var id = await fixture.CreatePageAsync("Public", "public");
        (await fixture.PostAsync($"page/{id}/publish")).Status.ShouldBe(HttpStatusCode.OK);
        var withdrawn = At(10);
        await ScheduleAsync(id, "unpublish", withdrawn);

        var entry = await DeliveryAsync($"page/{id}");
        var listed = Item(await DeliveryAsync("page?filter[section][eq]=public"), id);
        var selected = await DeliveryAsync($"page/{id}?fields=title,scheduledUnpublishAt");

        entry.Status.ShouldBe(HttpStatusCode.OK);
        entry.Json.AsObject().ContainsKey("scheduledPublishAt").ShouldBeFalse();
        entry.Json.AsObject().ContainsKey("scheduledUnpublishAt").ShouldBeFalse();
        listed.AsObject().ContainsKey("scheduledUnpublishAt").ShouldBeFalse();
        selected.Status.ShouldBe(HttpStatusCode.BadRequest);
        selected.Json["code"]!.GetValue<string>().ShouldBe("FCMS2202");
        (await fixture.GetAsync($"page/{id}?status=published")).Json["scheduledUnpublishAt"]!.GetValue<string>().ShouldBe(withdrawn);
    }

    // The gate closes between the schedule and its time, so the job is refused.
    [Fact]
    public async Task ARefusedScheduleIsOnTheReadOfTheDraftForWhoMayUpdateItAlone()
    {
        await using var host = GatedHost();
        using var editor = await host.AsUserAsync(await host.CreateUserAsync("Editor", cancellationToken: TestContext.Current.CancellationToken));
        await host.CreateRoleAsync("Reviewer", ["content.page.read", "content.page.publish"], TestContext.Current.CancellationToken);
        using var reviewer = await host.AsUserAsync(await host.CreateUserAsync("Reviewer", cancellationToken: TestContext.Current.CancellationToken));
        var created = await SendAsync(editor, HttpMethod.Post, "page", """{ "title": "Refused" }""");
        var id = created.Json["id"]!.GetValue<string>();
        (await SendAsync(editor, HttpMethod.Post, $"page/{id}/publish")).Status.ShouldBe(HttpStatusCode.OK);
        (await SendAsync(editor, HttpMethod.Patch, $"page/{id}", """{ "title": "Changed" }""", "\"1\"")).Status.ShouldBe(HttpStatusCode.OK);
        var at = await RefuseAsync(host, editor, id);

        var read = await SendAsync(editor, HttpMethod.Get, $"page/{id}");

        var refused = read.Json["refusedSchedule"]!.AsObject();
        refused.Select(member => member.Key).ShouldBe(["action", "at", "codes"], ignoreOrder: true);
        refused["action"]!.GetValue<string>().ShouldBe("publish");
        refused["at"]!.GetValue<DateTimeOffset>().ShouldBeGreaterThanOrEqualTo(at);
        refused["codes"]!.ToJsonString().ShouldBe("""["FCMS2413","ACME_REVIEW"]""");
        read.Json["scheduledPublishAt"].ShouldBeNull();

        foreach (var (client, path) in new[]
        {
            (reviewer, $"page/{id}"),
            (editor, $"page/{id}?status=published"),
            (editor, $"page/{id}?fields=title"),
            (editor, $"page/{id}?locale=all"),
        })
        {
            var other = await SendAsync(client, HttpMethod.Get, path);
            other.Status.ShouldBe(HttpStatusCode.OK, path);
            other.Json.ToJsonString().ShouldNotContain("refusedSchedule", customMessage: path);
        }

        (await SendAsync(editor, HttpMethod.Get, "page")).Json.ToJsonString().ShouldNotContain("refusedSchedule");
        using var delivered = await editor.GetAsync(new Uri($"/api/delivery/v1/page/{id}", UriKind.Relative), TestContext.Current.CancellationToken);
        delivered.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await delivered.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldNotContain("refusedSchedule");

        // A client that sends back the entry as it read it changes nothing with what the read added.
        var echoed = await SendAsync(editor, HttpMethod.Put, $"page/{id}", read.Json.ToJsonString(), read.ETag);
        echoed.Status.ShouldBe(HttpStatusCode.OK, echoed.Body?.ToJsonString());
        echoed.Json.ToJsonString().ShouldNotContain("refusedSchedule");
        (await SendAsync(editor, HttpMethod.Get, $"page/{id}")).Json["refusedSchedule"].ShouldNotBeNull();
    }

    [Fact]
    public async Task ARefusedScheduleIsGoneForGoodOnceTheEntryWasPublishedAgain()
    {
        await using var host = GatedHost();
        using var editor = await host.AsUserAsync(await host.CreateUserAsync("Editor", cancellationToken: TestContext.Current.CancellationToken));
        var id = (await SendAsync(editor, HttpMethod.Post, "page", """{ "title": "One" }""")).Json["id"]!.GetValue<string>();
        await OkAsync(editor, HttpMethod.Post, $"page/{id}/publish");
        await EditAsync(editor, id, "en", "title", "Two");
        await RefuseAsync(host, editor, id);
        (await ToldAsync(editor, id, "en")).ShouldBeTrue();

        await OkAsync(editor, HttpMethod.Post, $"page/{id}/publish");
        (await ToldAsync(editor, id, "en")).ShouldBeFalse();
        await OkAsync(editor, HttpMethod.Post, $"page/{id}/unpublish");
        (await ToldAsync(editor, id, "en")).ShouldBeFalse();
        await EditAsync(editor, id, "en", "title", "Three");
        (await ToldAsync(editor, id, "en")).ShouldBeFalse();
    }

    // The section is shared by the locales, so the publish of en makes the refused draft of fr live.
    [Fact]
    public async Task ARefusedDraftThatWentLiveThroughAnotherLocaleDoesNotComeBack()
    {
        await using var host = GatedHost();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SiteManager>().EnsureLocaleAsync(DefaultSite.Id, "fr", TestContext.Current.CancellationToken);
        }

        using var editor = await host.AsUserAsync(await host.CreateUserAsync("Editor", cancellationToken: TestContext.Current.CancellationToken));
        var id = (await SendAsync(editor, HttpMethod.Post, "page", """{ "title": "One", "section": "north" }""")).Json["id"]!.GetValue<string>();
        await OkAsync(editor, HttpMethod.Put, $"page/{id}?locale=fr", """{ "title": "Un", "section": "north" }""", "\"0\"");
        await OkAsync(editor, HttpMethod.Post, $"page/{id}/publish");
        await OkAsync(editor, HttpMethod.Post, $"page/{id}/publish?locale=fr");
        await EditAsync(editor, id, "en", "section", "south");
        await RefuseAsync(host, editor, id, "?locale=fr");
        (await ToldAsync(editor, id, "fr")).ShouldBeTrue();

        await OkAsync(editor, HttpMethod.Post, $"page/{id}/publish");
        (await ToldAsync(editor, id, "fr")).ShouldBeFalse();
        await EditAsync(editor, id, "fr", "title", "Deux");
        (await ToldAsync(editor, id, "fr")).ShouldBeFalse();
    }

    // The job runner does not poll on its own, as in the fixture.
    private static FluentCmsTestHost GatedHost() => new FluentCmsTestHost()
        .WithContentTypes<Page, Person>()
        .WithServices(services => services.AddSingleton<Gate>().AddScoped<IPublishGate>(provider => provider.GetRequiredService<Gate>()))
        .Configure(cms =>
        {
            cms.Jobs.Options.PollInterval = TimeSpan.FromDays(1);
            cms.Jobs.Options.Queues[JobRunnerOptions.DefaultQueue] = 0;
            cms.Jobs.Options.Queues[OutboxDrainJob.Queue] = 0;
        });

    // Schedules a publish that the gate refuses at its time, and opens the gate again; the time that was asked for.
    private static async Task<DateTimeOffset> RefuseAsync(FluentCmsTestHost host, HttpClient editor, string id, string query = "")
    {
        var at = host.Time.GetUtcNow().AddMinutes(10);
        await OkAsync(editor, HttpMethod.Post, $"page/{id}/schedule{query}", $$"""{ "action": "publish", "at": "{{at:yyyy-MM-ddTHH:mm:ssZ}}" }""");
        var gate = host.Services.GetRequiredService<Gate>();
        gate.Closed = true;
        host.Time.Advance(TimeSpan.FromMinutes(11));
        await RunDueJobsAsync(host);
        gate.Closed = false;
        host.Time.Advance(TimeSpan.FromMinutes(1));
        return at;
    }

    private static async Task OkAsync(HttpClient editor, HttpMethod method, string path, string? json = null, string? ifMatch = null)
    {
        var answer = await SendAsync(editor, method, path, json, ifMatch);
        ((int)answer.Status).ShouldBeInRange(200, 299, $"{method} {path}: {answer.Body?.ToJsonString()}");
    }

    private static async Task EditAsync(HttpClient editor, string id, string locale, string field, string value)
    {
        var read = await SendAsync(editor, HttpMethod.Get, $"page/{id}?locale={locale}");
        await OkAsync(editor, HttpMethod.Patch, $"page/{id}?locale={locale}", new JsonObject { [field] = value }.ToJsonString(), read.ETag);
    }

    private static async Task<bool> ToldAsync(HttpClient editor, string id, string locale)
    {
        var read = await SendAsync(editor, HttpMethod.Get, $"page/{id}?locale={locale}");
        read.Status.ShouldBe(HttpStatusCode.OK);
        return read.Json.AsObject().ContainsKey("refusedSchedule");
    }

    private sealed class Gate : IPublishGate
    {
        public bool Closed { get; set; }

        public ValueTask<PublishGateResult> CheckAsync(PublishGateContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Closed ? PublishGateResult.Closed("ACME_REVIEW", "This draft needs a review.") : PublishGateResult.Open);
    }

    // The fields are read-only: a client that sends back what it read moves no schedule, and they are not filtered or
    // sorted by yet.
    [Fact]
    public async Task AManagementReadSelectsTheSchedulesAndAWriteIgnoresThem()
    {
        var id = await fixture.CreatePageAsync("Selected");
        var withdrawn = At(10);
        await ScheduleAsync(id, "unpublish", withdrawn);

        var selected = await fixture.GetAsync($"page/{id}?fields=title,scheduledUnpublishAt");
        selected.Json.AsObject().Select(pair => pair.Key).ShouldBe(["id", "locale", "title", "scheduledUnpublishAt"], ignoreOrder: true);
        selected.Json["scheduledUnpublishAt"]!.GetValue<string>().ShouldBe(withdrawn);

        var read = (await fixture.GetAsync($"page/{id}")).Json.AsObject();
        read["scheduledPublishAt"] = At(5);
        read["scheduledUnpublishAt"] = At(50);
        var echoed = await ManagementFixture.SendAsync(fixture.Editor, HttpMethod.Put, $"page/{id}", read.ToJsonString(), "\"1\"");
        echoed.Status.ShouldBe(HttpStatusCode.OK, echoed.Body?.ToJsonString());
        echoed.Json["scheduledPublishAt"].ShouldBeNull();
        echoed.Json["scheduledUnpublishAt"]!.GetValue<string>().ShouldBe(withdrawn);

        (await fixture.GetAsync($"page?filter[scheduledUnpublishAt][null]=false")).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await fixture.GetAsync("page?sort=scheduledUnpublishAt")).Status.ShouldBe(HttpStatusCode.BadRequest);
    }

    private string At(int minutes) =>
        fixture.Host.Time.GetUtcNow().AddMinutes(minutes).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private async Task ScheduleAsync(string id, string action, string at)
    {
        var scheduled = await fixture.PostAsync($"page/{id}/schedule", $$"""{ "action": "{{action}}", "at": "{{at}}" }""");
        scheduled.Status.ShouldBe(HttpStatusCode.OK, scheduled.Body?.ToJsonString());
    }

    private async Task<ApiResponse> DeliveryAsync(string path)
    {
        using var response = await fixture.Editor.GetAsync(new Uri("/api/delivery/v1/" + path, UriKind.Relative), TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return new ApiResponse(response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text), response.Headers);
    }

    private static JsonNode Item(ApiResponse list, string id) =>
        list.Json["items"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == id)!;
}
