using FluentCMS.Content;
using FluentCMS.Core.Events;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Data.Tests.Jobs;
using FluentCMS.Events;
using FluentCMS.Hooks;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Events;

// A handler of a higher order waits for the rows of the same event of a handler that precedes, as the webhooks wait for the
// eviction of the output cache (#4104), whatever lane or instance delivers either.
public sealed class OutboxPrecedenceTests
{
    private static ContentDocument Titled(string title) => new() { ["title"] = title };

    private static Task<int> DrainAsync(IServiceProvider instance) =>
        instance.GetRequiredService<OutboxDrainer>().DrainAsync(Token);

    private static void OwnedApart(ServiceDatabase database) =>
        database.Database.Services.GetRequiredService<OutboxDrainer>().OwnerOf = name => name;

    private static ServiceDatabase Database(Seen seen, Preceding preceding, int maxAttempts = 5) =>
        new(EventRegistrations.With(seen, cms =>
        {
            cms.Services.AddSingleton(preceding);
            cms.Events.AddOutboxHandler<EntryDraftSavedEvent, PrecedingOutbox>("preceding", active: null, precedes: true);
            cms.Events.AddOutboxHandler<EntryDraftSavedEvent, FollowingOutbox>("following");
            cms.Events.AddOutboxHandler<EntryDraftSavedEvent, SavedOutbox>("saved-outbox");
            cms.Events.Outbox.MaxAttempts = maxAttempts;
            cms.Events.Outbox.RetryBaseDelay = TimeSpan.Zero;
            cms.Events.Outbox.RetryMaxDelay = TimeSpan.Zero;
            cms.Events.Outbox.RetryJitter = 0;
        }));

    [Fact]
    public async Task AHandlerOfAHigherOrderWaitsUntilTheRowItFollowsIsDeliveredAfterItsRetry()
    {
        var seen = new Seen();
        var preceding = new Preceding { Failures = 1 };
        using var database = Database(seen, preceding);
        await database.CreateAsync(Editor, Titled("T"));
        OwnedApart(database);

        var drain = DrainAsync(database.Database.Services);
        try
        {
            await Eventually.HoldsAsync(() => database.Rows().Any(row => row.Handler == "saved-outbox" && row.Status == OutboxStatus.Delivered));
            seen.Calls.ShouldNotContain("following");
        }
        finally
        {
            preceding.Gate.TrySetResult();
        }

        (await drain).ShouldBe(3);
        var calls = seen.Calls.ToList();
        calls.Count(call => call == "preceding").ShouldBe(2);
        calls.IndexOf("following").ShouldBeGreaterThan(calls.LastIndexOf("preceding"));
        database.Rows().ShouldAllBe(row => row.Status == OutboxStatus.Delivered);
    }

    [Fact]
    public async Task ARowItFollowsThatRunsOutOfAttemptsHoldsItNoLonger()
    {
        var seen = new Seen();
        var preceding = new Preceding { Failures = int.MaxValue };
        preceding.Gate.SetResult();
        using var database = Database(seen, preceding, maxAttempts: 2);
        await database.CreateAsync(Editor, Titled("T"));
        OwnedApart(database);

        (await DrainAsync(database.Database.Services)).ShouldBe(2);

        database.Rows().ToDictionary(row => row.Handler, row => row.Status).ShouldBe(new Dictionary<string, string>
        {
            ["preceding"] = OutboxStatus.Failed,
            ["saved-outbox"] = OutboxStatus.Delivered,
            ["following"] = OutboxStatus.Delivered,
        });
    }

    [Fact]
    public async Task AHandlerOfAHigherOrderGetsAnEntryEventOnceTheOutputCacheIsEvicted()
    {
        var seen = new Seen();
        using var database = new ServiceDatabase(EventRegistrations.With(seen, cms =>
        {
            cms.DeliveryCache.OutputCache = true;
            cms.Events.AddOutboxHandler<EntryTrashedEvent, FollowingTrashed>("following-trashed");
        }));
        var registry = database.Database.Services.GetRequiredService<OutboxRegistry>();
        registry.WaitsFor("following-trashed").ShouldBe(["cache.content.trashed"]);
        registry.WaitsFor("cache.content.trashed").ShouldBeEmpty();

        string? evicted = null;
        seen.Behavior = (_, _) =>
        {
            evicted = database.Rows().Single(row => row.Handler == "cache.content.trashed").Status;
            return Task.CompletedTask;
        };
        var entry = await database.CreateAsync(Editor, Titled("T"));
        await database.DeleteAsync(Editor, IdOf(entry));
        OwnedApart(database);

        await DrainAsync(database.Database.Services);

        seen.Calls.ShouldContain("following-trashed");
        evicted.ShouldBe(OutboxStatus.Delivered);
    }
}

internal sealed class Preceding
{
    public int Failures;

    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class PrecedingOutbox(Seen seen, Preceding preceding) : IOutboxEventHandler<EntryDraftSavedEvent>
{
    public async ValueTask HandleAsync(EntryDraftSavedEvent message, EventDelivery delivery, CancellationToken cancellationToken)
    {
        await seen.HeardAsync("preceding", message, delivery, cancellationToken);
        await preceding.Gate.Task.WaitAsync(cancellationToken);
        if (Interlocked.Decrement(ref preceding.Failures) >= 0)
        {
            throw new InvalidOperationException("The eviction failed.");
        }
    }
}

[HookOrder(1)]
internal sealed class FollowingOutbox(Seen seen) : IOutboxEventHandler<EntryDraftSavedEvent>
{
    public ValueTask HandleAsync(EntryDraftSavedEvent message, EventDelivery delivery, CancellationToken cancellationToken) => seen.HeardAsync("following", message, delivery, cancellationToken);
}

[HookOrder(1)]
internal sealed class FollowingTrashed(Seen seen) : IOutboxEventHandler<EntryTrashedEvent>
{
    public ValueTask HandleAsync(EntryTrashedEvent message, EventDelivery delivery, CancellationToken cancellationToken) => seen.HeardAsync("following-trashed", message, delivery, cancellationToken);
}
