using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Data.Tests.Jobs;
using FluentCMS.Events;
using FluentCMS.Sites;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Events;

public sealed class EventRecordTests
{
    private static readonly OperationContext Operation = new(
        new Principal(PrincipalKind.AdminUser, Guid.Parse("00000000-0000-0000-0000-000000000001"), "Amir"),
        Origin.Admin,
        new SiteId(Guid.Parse("00000000-0000-0000-0000-0000000000a1")),
        "en",
        null,
        "corr-1",
        new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero))
    {
        Actor = new Principal(PrincipalKind.AdminUser, Guid.Parse("00000000-0000-0000-0000-000000000002"), "Sam"),
    };

    private static readonly Guid Entry = Guid.Parse("00000000-0000-0000-0000-0000000000e1");

    public static TheoryData<CmsEvent> Catalogue() =>
    [
        new EntryDraftSavedEvent("article", Entry, "en", 3),
        new EntryPublishedEvent("article", Entry, "en", 3),
        new EntryUnpublishedEvent("article", Entry, "en", 3),
        new EntryDraftDiscardedEvent("article", Entry, "en", 2),
        new EntryVersionRestoredEvent("article", Entry, "en", 4),
        new EntryTrashedEvent("article", Entry, "en", 3),
        new EntryRestoredEvent("article", Entry, "en", 3),
        new EntryPurgedEvent("article", Entry, "en", 3),
        new EntryScheduledEvent("article", Entry, "en", 3, new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), "publish"),
        new EntryScheduleCancelledEvent("article", Entry, "en", 3, "publish"),
        new EntryStageChangedEvent("article", Entry, "en", 3, "editorial", "approve", "review", "approved"),
        new EntryAssignedEvent("article", Entry, "en", 3, "editorial", [Guid.CreateVersion7()]),
        new SettingsChangedEvent("general"),
        new SiteCreatedEvent(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "main"),
        new SiteUpdatedEvent(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "main"),
        new SiteDeletedEvent(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "main"),
        new PluginEnabledEvent("media", Guid.Parse("00000000-0000-0000-0000-0000000000a1")),
        new PluginDisabledEvent("media", Guid.Parse("00000000-0000-0000-0000-0000000000a1")),
        new CacheInvalidatedEvent(["site:1", "entry:2"]),
        new JobFailedEvent(Guid.Parse("00000000-0000-0000-0000-0000000000b1"), "probe", "default", 1, 3, "It failed."),
        new JobDeadLetteredEvent(Guid.Parse("00000000-0000-0000-0000-0000000000b1"), "probe", "default", 3, "It failed."),
        new McpClientRegisteredEvent(Entry, "mcp-1", "Agent", "approved", Guid.Parse("00000000-0000-0000-0000-0000000000c1"), "198.51.100.8"),
        new McpClientApprovedEvent(Entry, "mcp-1", "Agent", Guid.Parse("00000000-0000-0000-0000-0000000000c1"), "Editor"),
        new McpClientRoleChangedEvent(Entry, "mcp-1", "Agent", Guid.Parse("00000000-0000-0000-0000-0000000000c2"), "Author", Guid.Parse("00000000-0000-0000-0000-0000000000c1")),
        new McpClientRejectedEvent(Entry, "mcp-1", "Agent"),
        new McpClientRevokedEvent(Entry, "mcp-1", "Agent"),
        new MemberRegisteredEvent(Entry, "mia@example.com"),
        new MemberVerifiedEvent(Entry, "mia@example.com"),
        new MemberUpdatedEvent(Entry, "mia@example.com", [MemberChanges.DisplayName, MemberChanges.Password]),
        new MemberDeactivatedEvent(Entry, "mia@example.com"),
        new MemberDeletedEvent(Entry, "mia@example.com"),
        new MemberGroupChangedEvent(Entry, "mia@example.com", [Guid.Parse("00000000-0000-0000-0000-0000000000d1")], []),
        new MemberLoginLinkedEvent(Entry, "mia@example.com", "google"),
        new MemberLoginUnlinkedEvent(Entry, "mia@example.com", "google"),
        new MemberGroupCreatedEvent(Guid.Parse("00000000-0000-0000-0000-0000000000d1"), "gold", Guid.Parse("00000000-0000-0000-0000-0000000000c1")),
        new MemberGroupUpdatedEvent(Guid.Parse("00000000-0000-0000-0000-0000000000d1"), "gold", Guid.Parse("00000000-0000-0000-0000-0000000000c1")),
        new MemberGroupDeletedEvent(Guid.Parse("00000000-0000-0000-0000-0000000000d1"), "gold"),
        new MemberLoginSucceededEvent(Entry, "mia@example.com", MemberLoginMethods.Password, "198.51.100.9"),
        new MemberLoginFailedEvent(null, null, MemberLoginMethods.DirectLogin, LoginFailureReasons.UnknownUser, "198.51.100.9"),
        new UserSessionsEndedEvent(Entry, "ann", SessionEndReasons.Revoked, Guid.Parse("00000000-0000-0000-0000-0000000000f1")),
        new MemberSessionsEndedEvent(Entry, "mia@example.com", SessionEndReasons.SignedOut, null),
    ];

    [Theory]
    [MemberData(nameof(Catalogue))]
    public void EveryEventOfTheCatalogueSurvivesAJsonRoundTripThatTheOutboxMakes(CmsEvent original)
    {
        var stamped = original switch
        {
            EntryDraftSavedEvent saved => saved with { Source = EventSource.From(Operation) },
            _ => original,
        };

        var json = JsonSerializer.Serialize(stamped, stamped.GetType(), JsonSerializerOptions.Web);
        var read = (CmsEvent)JsonSerializer.Deserialize(json, stamped.GetType(), JsonSerializerOptions.Web)!;

        JsonSerializer.Serialize(read, read.GetType(), JsonSerializerOptions.Web).ShouldBe(json);
        read.GetType().ShouldBe(stamped.GetType());
        read.EventId.ShouldBe(stamped.EventId);
        read.Source.ShouldBe(stamped.Source);
    }

    [Fact]
    public void TheCatalogueHoldsEveryEventOfSpecSection411ThatThisIssueDefines()
    {
        var names = typeof(CmsEvent).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, IsPublic: true } && type.IsAssignableTo(typeof(CmsEvent)))
            .Select(type => type.Name)
            .Order()
            .ToList();

        names.ShouldBe(
        [
            "ApiKeyAddressRefusedEvent",
            "ApiKeyAllowedAddressesChangedEvent",
            "ApiKeyCreatedEvent",
            "ApiKeyExpiryChangedEvent",
            "ApiKeyRevokedEvent",
            "ApiKeyRotatedEvent",
            "CacheInvalidatedEvent",
            "EntryAssignedEvent",
            "EntryDraftDiscardedEvent",
            "EntryDraftSavedEvent",
            "EntryPublishedEvent",
            "EntryPurgedEvent",
            "EntryRestoredEvent",
            "EntryScheduleCancelledEvent",
            "EntryScheduledEvent",
            "EntryStageChangedEvent",
            "EntryTrashedEvent",
            "EntryUnpublishedEvent",
            "EntryVersionRestoredEvent",
            "JobDeadLetteredEvent",
            "JobFailedEvent",
            "LoginFailedEvent",
            "LoginSucceededEvent",
            "McpClientApprovedEvent",
            "McpClientRegisteredEvent",
            "McpClientRejectedEvent",
            "McpClientRevokedEvent",
            "McpClientRoleChangedEvent",
            "MediaAssetDeletedEvent",
            "MediaAssetMovedEvent",
            "MediaAssetReplacedEvent",
            "MediaAssetUpdatedEvent",
            "MediaAssetUploadedEvent",
            "MemberDeactivatedEvent",
            "MemberDeletedEvent",
            "MemberGroupChangedEvent",
            "MemberGroupCreatedEvent",
            "MemberGroupDeletedEvent",
            "MemberGroupUpdatedEvent",
            "MemberLoginFailedEvent",
            "MemberLoginLinkedEvent",
            "MemberLoginSucceededEvent",
            "MemberLoginUnlinkedEvent",
            "MemberRegisteredEvent",
            "MemberSessionsEndedEvent",
            "MemberUpdatedEvent",
            "MemberVerifiedEvent",
            "PluginDisabledEvent",
            "PluginEnabledEvent",
            "SettingsChangedEvent",
            "SiteCreatedEvent",
            "SiteDeletedEvent",
            "SiteUpdatedEvent",
            "UserCreatedEvent",
            "UserDeactivatedEvent",
            "UserLoginLinkedEvent",
            "UserLoginUnlinkedEvent",
            "UserRoleChangedEvent",
            "UserSessionsEndedEvent",
            "UserTwoFactorResetEvent",
            "UserUpdatedEvent",
        ]);
    }

    [Fact]
    public void ASourceNamesTheActorThatAJobImpersonatesNotTheSystemPrincipal()
    {
        var source = EventSource.From(Operation);

        source.ActorId.ShouldBe(Guid.Parse("00000000-0000-0000-0000-000000000002"));
        source.ActorName.ShouldBe("Sam");
        source.SiteId.ShouldBe(Guid.Parse("00000000-0000-0000-0000-0000000000a1"));
        source.OccurredAt.ShouldBe(Operation.Timestamp);
        source.Origin.ShouldBe(Origin.Admin);
        source.CorrelationId.ShouldBe("corr-1");
    }

    [Fact]
    public async Task AJobThatFailsRaisesTheEventsOnTheBusAndNeverFailsTheJob()
    {
        var seen = new Seen();
        using var fixture = new JobFixture();
        using var instance = fixture.Database.CreateServices(configure: cms =>
        {
            cms.Services.AddSingleton<TimeProvider>(fixture.Clock);
            cms.Services.AddSingleton(seen);
            cms.Events.AddHandler<JobFailedEvent, FailedHandler>();
            cms.Events.AddHandler<JobDeadLetteredEvent, DeadLetteredHandler>();
        });
        var id = fixture.AddFailingRow();

        (await instance.GetRequiredService<Core.Jobs.JobExecutor>().RunNextAsync("default", "worker", TestContext.Current.CancellationToken)).ShouldBeTrue();

        seen.Calls.ShouldBe(["job-failed", "job-dead-lettered"]);
        var failed = seen.Of<JobFailedEvent>().Single();
        failed.JobId.ShouldBe(id);
        failed.Attempt.ShouldBe(1);
        failed.Source.OccurredAt.ShouldBe(JobFixture.Start);
        seen.Of<JobDeadLetteredEvent>().Single().JobId.ShouldBe(id);
    }

    [Fact]
    public async Task AHandlerOfJobEventsThatThrowsLeavesTheJobSettled()
    {
        var seen = new Seen();
        seen.Behavior = (_, _) => throw new InvalidOperationException("The handler is broken.");
        using var fixture = new JobFixture();
        using var instance = fixture.Database.CreateServices(configure: cms =>
        {
            cms.Services.AddSingleton<TimeProvider>(fixture.Clock);
            cms.Services.AddSingleton(seen);
            cms.Events.AddHandler<JobFailedEvent, FailedHandler>();
            cms.Events.AddHandler<JobDeadLetteredEvent, DeadLetteredHandler>();
        });
        var id = fixture.AddFailingRow();

        await instance.GetRequiredService<Core.Jobs.JobExecutor>().RunNextAsync("default", "worker", TestContext.Current.CancellationToken);

        fixture.Job(id).Status.ShouldBe(Core.Jobs.JobStatus.DeadLettered);
    }

    private sealed class FailedHandler(Seen seen) : IEventHandler<JobFailedEvent>
    {
        public ValueTask HandleAsync(JobFailedEvent message, CancellationToken cancellationToken) => seen.HeardAsync("job-failed", message, null, cancellationToken);
    }

    private sealed class DeadLetteredHandler(Seen seen) : IEventHandler<JobDeadLetteredEvent>
    {
        public ValueTask HandleAsync(JobDeadLetteredEvent message, CancellationToken cancellationToken) => seen.HeardAsync("job-dead-lettered", message, null, cancellationToken);
    }
}
