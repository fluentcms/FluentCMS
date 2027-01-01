using FluentCMS.Content;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Content;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Activity;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Events;
using FluentCMS.Hooks;
using FluentCMS.Publishing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.SchedulingFixture;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// The publish gate of ADR 0014, section 2, on every path that publishes.
public sealed class PublishGateTests : IDisposable
{
    private readonly GateState _gate = new();
    private readonly HookLog _hooks = new();
    private readonly SchedulingFixture _fixture;

    public PublishGateTests() =>
        _fixture = new SchedulingFixture(
            more: cms =>
            {
                cms.Services.AddSingleton(_gate);
                cms.Services.AddSingleton(_hooks);
                cms.Services.AddScoped<IPublishGate, TestGate>();
                cms.Services.AddScoped<IBeforeValidateHook<ContentDocument>, PublishHook>();
                cms.Services.AddScoped<IBeforePublishHook<ContentDocument>, PublishHook>();
            },
            activity: true);

    private ServiceDatabase Database => _fixture.Database;

    public void Dispose() => _fixture.Dispose();

    private sealed class HookLog
    {
        public int BeforePublish { get; set; }

        // An entry whose publish publishes another one.
        public (Guid When, Guid Publish)? Nested { get; set; }
    }

    private sealed class PublishHook(HookLog log, IContentService content) : IBeforeValidateHook<ContentDocument>, IBeforePublishHook<ContentDocument>
    {
        public ValueTask BeforeValidateAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public async ValueTask BeforePublishAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
        {
            log.BeforePublish++;
            if (log.Nested is { } nested && Equals(context.Entry["id"], nested.When))
            {
                await content.PublishAsync("article", nested.Publish, cancellationToken: cancellationToken);
            }
        }
    }

    private Task<PublishResult<ContentDocument>> PublishAsync(Principal principal, Guid id, bool bypass = false, Origin origin = Origin.Api) =>
        Database.AsAsync(principal, services => services.GetRequiredService<IContentService>().PublishAsync("article", id, new PublishOptions { BypassGate = bypass }, Token), origin: origin);

    private Task<BulkResult> BulkAsync(Principal principal, BulkRequest request) =>
        Database.AsAsync(principal, services => services.GetRequiredService<IContentService>().BulkAsync("article", request, Token));

    private async Task<List<ActivityRow>> ActivityAsync(string action)
    {
        await Database.DrainAsync();
        return Database.ActivityRows().Where(row => row.Action == action).ToList();
    }

    private async Task RunAtAsync(DateTimeOffset when)
    {
        _fixture.AdvanceTo(when);
        (await _fixture.RunDueAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task AnOpenGateIsAskedOnceForTheDraftVersionAndLetsThePublishThrough()
    {
        var id = await _fixture.DraftAsync();
        await Database.PatchAsync(Editor, id, new() { ["subtitle"] = "Two" }, 1);

        await PublishAsync(Editor, id);

        var asked = _gate.Asked.ShouldHaveSingleItem();
        (asked.Type, asked.EntryId, asked.Locale, asked.Site, asked.Version, asked.Kind).ShouldBe(("article", id, "en", SiteA, 2, PublishGateOperation.Publish));
        asked.Operation.Principal.Id.ShouldBe(Editor.Id);
        Database.Document(id).Status.ShouldBe(EntryStatus.Published);
        _fixture.Seen.Of<EntryPublishedEvent>().ShouldHaveSingleItem().GateBypassed.ShouldBeFalse();
        (await ActivityAsync("content.publish_gate_bypassed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AClosedGateRefusesThePublishBeforeItsHooksAndChangesNothing()
    {
        var id = await _fixture.DraftAsync();
        var before = Database.Trace(id);
        _gate.Close();

        var refused = await Should.ThrowAsync<PublishGateClosedException>(() => Database.PublishAsync(Editor, id));

        (refused.GateCode, refused.Message).ShouldBe(("ACME_REVIEW", "This draft needs a review."));
        _hooks.BeforePublish.ShouldBe(0);
        Database.Trace(id).ShouldBe(before);
        var problem = ProblemMapper.Map(refused, authenticated: true);
        (problem.Status, problem.Code, problem.Title, problem.Detail).ShouldBe((409, "FCMS2413", "Publishing needs a review", "This draft needs a review."));
        problem.Errors.ShouldHaveSingleItem().ShouldBe(new ProblemError("", "ACME_REVIEW", "This draft needs a review."));
    }

    [Fact]
    public async Task ABypassNeedsThePermissionOfTheGateAndTheRequestAndIsRecorded()
    {
        var id = await _fixture.DraftAsync("Secret title");
        var publisher = _fixture.Publisher();
        var bypasser = _fixture.Publisher(GateState.Bypass);
        _gate.Close();

        await Should.ThrowAsync<PublishGateClosedException>(() => PublishAsync(publisher, id, bypass: true));
        await Should.ThrowAsync<PublishGateClosedException>(() => PublishAsync(bypasser, id));
        (await ActivityAsync("content.publish_gate_bypassed")).ShouldBeEmpty();

        await PublishAsync(bypasser, id, bypass: true);

        Database.Document(id).Status.ShouldBe(EntryStatus.Published);
        _fixture.Seen.Of<EntryPublishedEvent>().ShouldHaveSingleItem().GateBypassed.ShouldBeTrue();
        var row = (await ActivityAsync("content.publish_gate_bypassed")).ShouldHaveSingleItem();
        (row.ActorId, row.TargetType, row.TargetId, row.Locale).ShouldBe((bypasser.Id, "article", id.ToString("D"), "en"));
        row.Details.ShouldBeJson("""{ "version": "1", "gate": "ACME_REVIEW", "permission": "acme.review.bypass", "operation": "publish" }""");
        (await ActivityAsync("content.published")).ShouldHaveSingleItem().Details.ShouldBeJson("""{ "version": "1", "gateBypassed": "true" }""");
    }

    [Fact]
    public async Task ABypassOfAnOpenGateChangesNothing()
    {
        var id = await _fixture.DraftAsync();

        await PublishAsync(_fixture.Publisher(), id, bypass: true);

        Database.Document(id).Status.ShouldBe(EntryStatus.Published);
        (await ActivityAsync("content.publish_gate_bypassed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AGateThatNamesNoPermissionIsBypassedByTheSystemPrincipalAlone()
    {
        var id = await _fixture.DraftAsync();
        _gate.Close(bypass: null);
        await Should.ThrowAsync<PublishGateClosedException>(() => PublishAsync(WithRole(FluentCMS.Core.Authorization.BuiltInRoles.SuperAdmin), id, bypass: true));

        await PublishAsync(Principal.System, id, origin: Origin.Seed);

        Database.Document(id).Status.ShouldBe(EntryStatus.Published);
        (await ActivityAsync("content.publish_gate_bypassed")).ShouldHaveSingleItem().Details.ShouldBeJson("""{ "version": "1", "gate": "ACME_REVIEW", "permission": null, "operation": "publish" }""");
    }

    [Fact]
    public async Task APrincipalThatMayNotPublishIsRefusedBeforeTheGateIsAsked()
    {
        var id = await _fixture.DraftAsync();
        _gate.Close();
        var reader = WithRole(_fixture.RoleWith("content.article.read", GateState.Bypass));

        await Should.ThrowAsync<ContentAccessDeniedException>(() => PublishAsync(reader, id, bypass: true));
        await Should.ThrowAsync<ContentAccessDeniedException>(() => _fixture.ScheduleAsync(reader, id, At(Start.AddHours(1))));

        _gate.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task ABulkPublishAsksForEachItemAndReportsTheClosedOnes()
    {
        var open = await _fixture.DraftAsync("Open");
        var closed = await _fixture.DraftAsync("Closed");
        _gate.Answer = context => context.EntryId == closed ? PublishGateResult.Closed("ACME_REVIEW", "Not yet.", GateState.Bypass) : PublishGateResult.Open;
        var request = new BulkRequest { Operation = BulkOperation.Publish, Items = [new BulkItem(open), new BulkItem(closed)] };

        var result = await BulkAsync(Editor, request);

        result.Items.Select(item => item.Status).ShouldBe([BulkItemStatus.Succeeded, BulkItemStatus.Failed]);
        var problem = result.Items[1].Problem.ShouldNotBeNull();
        (problem.Code, problem.Message).ShouldBe(("FCMS2413", "Not yet."));
        problem.Errors.ShouldHaveSingleItem().Code.ShouldBe("ACME_REVIEW");
        ProblemMapper.Map(problem, authenticated: true).ShouldSatisfyAllConditions(
            mapped => (mapped.Status, mapped.Code, mapped.Title, mapped.Detail).ShouldBe((409, "FCMS2413", "Publishing needs a review", "Not yet.")),
            mapped => mapped.Errors.ShouldHaveSingleItem().Code.ShouldBe("ACME_REVIEW"));
        _gate.Asked.Select(asked => (asked.EntryId, asked.Kind)).ShouldBe([(open, PublishGateOperation.Bulk), (closed, PublishGateOperation.Bulk)]);

        var bypassed = await BulkAsync(_fixture.Publisher(GateState.Bypass), new BulkRequest { Operation = BulkOperation.Publish, Items = [new BulkItem(closed)], BypassGate = true });

        bypassed.Items.ShouldHaveSingleItem().Status.ShouldBe(BulkItemStatus.Succeeded);
        StoredJson.Parse((await ActivityAsync("content.publish_gate_bypassed")).ShouldHaveSingleItem().Details)["operation"]!.GetValue<string>().ShouldBe("bulk");
    }

    [Fact]
    public async Task ABypassIsRefusedWhereNothingIsPublished()
    {
        var id = await _fixture.PublishedAsync();

        var bulk = await Should.ThrowAsync<ValidationException>(() => BulkAsync(Editor, new BulkRequest { Operation = BulkOperation.Unpublish, Items = [new BulkItem(id)], BypassGate = true }));
        var schedule = await Should.ThrowAsync<ValidationException>(() => _fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1), ScheduleAction.Unpublish) with { BypassGate = true }));

        bulk.Errors.ShouldHaveSingleItem().Path.ShouldBe("bypassGate");
        schedule.Errors.ShouldHaveSingleItem().Path.ShouldBe("bypassGate");
    }

    [Fact]
    public async Task AClosedGateRefusesAScheduleAndAMoveOfOneButNotAnUnpublish()
    {
        var id = await _fixture.DraftAsync();
        await _fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1)));
        _gate.Asked.ShouldHaveSingleItem().Kind.ShouldBe(PublishGateOperation.Schedule);
        _gate.Close();

        await Should.ThrowAsync<PublishGateClosedException>(() => _fixture.ScheduleAsync(Editor, id, At(Start.AddHours(2))));

        _fixture.Schedules(id).ShouldHaveSingleItem().RunAtUtc.ShouldBe(Start.AddHours(1));
        _fixture.Jobs().ShouldHaveSingleItem().RunAt.ShouldBe(Start.AddHours(1));
        var other = await _fixture.DraftAsync("Other");
        await Should.ThrowAsync<PublishGateClosedException>(() => _fixture.ScheduleAsync(Editor, other, At(Start.AddHours(1))));
        _fixture.Schedules(other).ShouldBeEmpty();
        _gate.Asked.Clear();
        await _fixture.ScheduleAsync(Editor, other, At(Start.AddHours(1), ScheduleAction.Unpublish));
        _gate.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheJobAsksAgainForTheVersionOfTheScheduleAndPublishesWhenTheGateIsOpen()
    {
        var user = _fixture.Publisher();
        var id = await _fixture.DraftAsync();
        await _fixture.ScheduleAsync(user, id, At(Start.AddHours(1)));
        _gate.Asked.Clear();

        await RunAtAsync(Start.AddHours(1));

        Database.Document(id).Status.ShouldBe(EntryStatus.Published);
        var asked = _gate.Asked.ShouldHaveSingleItem();
        (asked.EntryId, asked.Version, asked.Kind).ShouldBe((id, 1, PublishGateOperation.ScheduledRun));
        asked.Operation.Principal.IsSystem.ShouldBeTrue();
        asked.Operation.Actor.ShouldNotBeNull().Id.ShouldBe(user.Id);
    }

    // A schedule made before its type was given a gate, by one who holds the bypass but never asked for it.
    [Fact]
    public async Task AGateClosedAtTheTimeFailsTheScheduleWithItsCode()
    {
        var user = _fixture.Publisher(GateState.Bypass);
        var id = await _fixture.DraftAsync();
        await _fixture.ScheduleAsync(user, id, At(Start.AddHours(1)));
        _gate.Close();

        await RunAtAsync(Start.AddHours(1));

        var row = _fixture.Schedules(id).ShouldHaveSingleItem();
        (row.Status, row.Error).ShouldBe((ScheduleRow.Failed, "[FCMS2413,ACME_REVIEW] FCMS2413 ACME_REVIEW"));
        _fixture.Jobs().ShouldHaveSingleItem().Status.ShouldBe(JobStatus.Succeeded);
        var document = Database.Document(id);
        (document.Status, document.SchedulePublishAt).ShouldBe((EntryStatus.Draft, null));
        (await ActivityAsync("content.publish_gate_bypassed")).ShouldBeEmpty();
        var told = (await ActivityAsync("content.schedule_refused")).ShouldHaveSingleItem();
        (told.TargetType, told.TargetId, told.Locale, told.ActorId, told.Origin).ShouldBe(("article", id.ToString("D"), document.Locale, user.Id, Origin.Job));
        told.Details.ShouldBeJson("""{ "version": "1", "schedule": "publish", "codes": "FCMS2413,ACME_REVIEW" }""");
    }

    [Fact]
    public async Task ABypassedScheduleBypassesAtItsRunAndBothAreRecordedForTheScheduler()
    {
        var user = _fixture.Publisher(GateState.Bypass);
        var id = await _fixture.DraftAsync();
        _gate.Close();
        await _fixture.ScheduleAsync(user, id, At(Start.AddHours(1)) with { BypassGate = true });

        await RunAtAsync(Start.AddHours(1));

        Database.Document(id).Status.ShouldBe(EntryStatus.Published);
        _fixture.Seen.Of<EntryPublishedEvent>().ShouldHaveSingleItem().GateBypassed.ShouldBeTrue();
        var rows = await ActivityAsync("content.publish_gate_bypassed");
        rows.Select(row => StoredJson.Parse(row.Details)["operation"]!.GetValue<string>()).Order(StringComparer.Ordinal).ShouldBe(["schedule", "scheduledRun"]);
        rows.ShouldAllBe(row => row.ActorId == user.Id);
    }

    [Fact]
    public async Task ABypassDoesNotOutliveThePermissionThatGaveIt()
    {
        var role = _fixture.RoleWith("content.article.read", "content.article.publish", GateState.Bypass);
        var id = await _fixture.DraftAsync();
        _gate.Close();
        await _fixture.ScheduleAsync(WithRole(role), id, At(Start.AddHours(1)) with { BypassGate = true });
        _fixture.RemoveGrant(role, GateState.Bypass);

        await RunAtAsync(Start.AddHours(1));

        var row = _fixture.Schedules(id).ShouldHaveSingleItem();
        (row.Status, row.Error).ShouldBe((ScheduleRow.Failed, "[FCMS2413,ACME_REVIEW] FCMS2413 ACME_REVIEW"));
        Database.Document(id).Status.ShouldBe(EntryStatus.Draft);
    }

    // The bypass is that of the request that set the time.
    [Fact]
    public async Task MovingABypassedScheduleWithoutTheBypassDropsIt()
    {
        var user = _fixture.Publisher(GateState.Bypass);
        var id = await _fixture.DraftAsync();
        _gate.Close();
        await _fixture.ScheduleAsync(user, id, At(Start.AddHours(1)) with { BypassGate = true });
        await Should.ThrowAsync<PublishGateClosedException>(() => _fixture.ScheduleAsync(user, id, At(Start.AddHours(2))));
        _gate.Open();
        await _fixture.ScheduleAsync(user, id, At(Start.AddHours(2)));
        _gate.Close();

        await RunAtAsync(Start.AddHours(2));

        _fixture.Schedules(id).ShouldHaveSingleItem().Status.ShouldBe(ScheduleRow.Failed);
        Database.Document(id).Status.ShouldBe(EntryStatus.Draft);
    }

    [Fact]
    public async Task AScheduleOfTheSystemPrincipalBypassesAndIsRecorded()
    {
        var id = await _fixture.DraftAsync();
        _gate.Close();
        await Database.AsAsync(Principal.System, services => services.GetRequiredService<IContentService>().ScheduleAsync("article", id, At(Start.AddHours(1)), null, Token), origin: Origin.Seed);

        await RunAtAsync(Start.AddHours(1));

        Database.Document(id).Status.ShouldBe(EntryStatus.Published);
        (await ActivityAsync("content.publish_gate_bypassed")).Count.ShouldBe(2);
    }

    // A hook of the run publishes as the system principal, which there stands for the scheduler.
    [Fact]
    public async Task APublishByAHookOfAScheduledRunIsHeldToTheScheduler()
    {
        var first = await _fixture.DraftAsync("First");
        var second = await _fixture.DraftAsync("Second");
        await _fixture.ScheduleAsync(_fixture.Publisher(GateState.Bypass), first, At(Start.AddHours(1)) with { BypassGate = true });
        _hooks.Nested = (first, second);
        _gate.Close();

        await RunAtAsync(Start.AddHours(1));

        _fixture.Schedules(first).ShouldHaveSingleItem().Status.ShouldBe(ScheduleRow.Failed);
        Database.Document(first).Status.ShouldBe(EntryStatus.Draft);
        Database.Document(second).Status.ShouldBe(EntryStatus.Draft);
        (await ActivityAsync("content.publish_gate_bypassed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task NothingThatWithdrawsOrRestoresContentAsksTheGate()
    {
        var id = await _fixture.PublishedAsync();
        await Database.PatchAsync(Editor, id, new() { ["subtitle"] = "Two" }, 1);
        _gate.Close();
        _gate.Asked.Clear();

        await Database.RestoreVersionAsync(Editor, id, 1);
        await Database.DiscardAsync(Editor, id);
        await Database.UnpublishAsync(Editor, id);
        await Database.DeleteAsync(Editor, id);
        await Database.RestoreAsync(Editor, id);

        _gate.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task AGateThatRunsPastItsTimeFailsThePublishAsAHookDoes()
    {
        var id = await _fixture.DraftAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gate.Before = async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        };

        var publishing = PublishAsync(Editor, id);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
        _fixture.Clock.Advance(new ContentWriteOptions().HookTimeout);
        var refused = await Should.ThrowAsync<HookRejectedException>(() => publishing.WaitAsync(TimeSpan.FromSeconds(30), Token));

        refused.Code.ShouldBe("FCMS2410");
        refused.Message.ShouldContain(typeof(TestGate).FullName!);
        Database.Document(id).Status.ShouldBe(EntryStatus.Draft);
    }
}

// Two gates, of which both must let the publish through or be bypassed.
public sealed class TwoPublishGatesTests : IDisposable
{
    private const string LegalBypass = "acme.legal.bypass";

    private readonly GateState _gate = new();
    private readonly SchedulingFixture _fixture;

    public TwoPublishGatesTests() =>
        _fixture = new SchedulingFixture(more: cms =>
        {
            cms.Services.AddSingleton(_gate);
            cms.Services.AddScoped<IPublishGate, TestGate>();
            cms.Services.AddScoped<IPublishGate, LegalGate>();
        });

    public void Dispose() => _fixture.Dispose();

    private sealed class LegalGate : IPublishGate
    {
        public ValueTask<PublishGateResult> CheckAsync(PublishGateContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(PublishGateResult.Closed("ACME_LEGAL", "Legal has not signed off.", LegalBypass));
    }

    private Task<PublishResult<ContentDocument>> BypassAsync(Principal principal, Guid id) =>
        _fixture.Database.AsAsync(principal, services => services.GetRequiredService<IContentService>().PublishAsync("article", id, new PublishOptions { BypassGate = true }, Token));

    [Fact]
    public async Task EveryClosedGateMustBeBypassedAndTheFirstThatIsNotIsNamed()
    {
        var id = await _fixture.DraftAsync();
        (await Should.ThrowAsync<PublishGateClosedException>(() => _fixture.Database.PublishAsync(Editor, id))).GateCode.ShouldBe("ACME_LEGAL");
        _gate.Close();

        (await Should.ThrowAsync<PublishGateClosedException>(() => _fixture.Database.PublishAsync(Editor, id))).GateCode.ShouldBe("ACME_REVIEW");
        (await Should.ThrowAsync<PublishGateClosedException>(() => BypassAsync(_fixture.Publisher(GateState.Bypass), id))).GateCode.ShouldBe("ACME_LEGAL");
        await BypassAsync(_fixture.Publisher(GateState.Bypass, LegalBypass), id);

        _fixture.Database.Document(id).Status.ShouldBe(EntryStatus.Published);
    }
}
