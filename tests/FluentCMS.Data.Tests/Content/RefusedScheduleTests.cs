using System.Collections.Concurrent;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Data.Tests.Activity;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Hooks;
using FluentCMS.Publishing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.SchedulingFixture;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// What the read of a draft says of a schedule that was refused at its time, to whom and for how long, and the code of a plugin
// that is not fit to be told.
public sealed class RefusedScheduleTests : IDisposable
{
    private const string Secret = "The secret title";

    private readonly GateState _gate = new();
    private readonly Codes _codes = new();
    private readonly Warnings _warnings = new();
    private readonly SchedulingFixture _fixture;

    public RefusedScheduleTests() =>
        _fixture = new SchedulingFixture(
            more: cms =>
            {
                cms.Services.AddSingleton(_gate);
                cms.Services.AddSingleton(_codes);
                cms.Services.AddSingleton<ILoggerProvider>(_warnings);
                cms.Services.AddScoped<IPublishGate, TestGate>();
                cms.Services.AddScoped<IBeforePublishHook<ContentDocument>, RefusingHook>();
                cms.Services.AddScoped<IFieldValidator<string>, RefusingValidator>();
            },
            activity: true);

    private ServiceDatabase Database => _fixture.Database;

    public void Dispose() => _fixture.Dispose();

    private Task<ContentDocument?> ReadAsync(Principal principal, Guid id, string? locale = null) =>
        Database.AsAsync(principal, services => services.GetRequiredService<ContentService>().ReadRefusedScheduleAsync("article", id, locale, Token));

    private async Task RunAtAsync(DateTimeOffset when)
    {
        _fixture.AdvanceTo(when);
        (await _fixture.RunDueAsync()).ShouldBeTrue();
    }

    // Refused by the gate at Start + 1 hour, with the gate open again after it.
    private async Task<Guid> RefusedAsync()
    {
        var id = await _fixture.DraftAsync();
        await RefuseAsync(id);
        return id;
    }

    private async Task RefuseAsync(Guid id, string? locale = null)
    {
        await _fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1)), locale);
        _gate.Close();
        await RunAtAsync(Start.AddHours(1));
        _gate.Open();
        _fixture.AdvanceTo(Start.AddHours(2));
    }

    [Fact]
    public async Task WhoMayUpdateTheEntryReadsTheActionTheTimeAndTheCodes()
    {
        var id = await _fixture.DraftAsync();
        (await ReadAsync(Editor, id)).ShouldBeNull();

        await RefuseAsync(id);

        var refused = (await ReadAsync(Editor, id)).ShouldNotBeNull();
        refused.Keys.ShouldBe(["action", "at", "codes"], ignoreOrder: true);
        (refused["action"], refused["at"]).ShouldBe(("publish", Start.AddHours(1)));
        refused["codes"].ShouldBeOfType<string[]>().ShouldBe(["FCMS2413", "ACME_REVIEW"]);
        (await ReadAsync(_fixture.Publisher(), id)).ShouldBeNull();
        (await ReadAsync(_fixture.Publisher("content.article.update"), id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task AnInvalidDraftIsToldByItsCodeAndNotByItsField()
    {
        var id = IdOf(await Database.CreateAsync(Editor, new() { ["subtitle"] = "No title" }));
        await _fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1)));

        await RunAtAsync(Start.AddHours(1));

        (await ReadAsync(Editor, id)).ShouldNotBeNull()["codes"].ShouldBeOfType<string[]>().ShouldBe(["FCMS2101"]);
    }

    [Fact]
    public async Task ASaveOfTheDraftKeepsItAndAnotherScheduleEndsItAlsoOnceCancelled()
    {
        var id = await RefusedAsync();

        await Database.PatchAsync(Editor, id, new() { ["title"] = "Two" }, 1);
        (await ReadAsync(Editor, id)).ShouldNotBeNull();

        await _fixture.ScheduleAsync(Editor, id, At(Start.AddHours(3)));
        (await ReadAsync(Editor, id)).ShouldBeNull();
        await _fixture.CancelAsync(Editor, id);
        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    [Fact]
    public async Task APublishEndsItAndAnUnpublishAfterThatDoesNotBringItBack()
    {
        var id = await RefusedAsync();

        await Database.PublishAsync(Editor, id);
        (await ReadAsync(Editor, id)).ShouldBeNull();
        _fixture.AdvanceTo(Start.AddHours(3));
        await Database.UnpublishAsync(Editor, id);

        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    // The entry was published before, so the time of its first publish proves nothing. The version alone does: the publish may
    // have begun before the refusal, and its time is that of its start.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task APublishOfAnEntryThatWasPublishedBeforeEndsItForGood(bool editedAfter, bool begunBefore)
    {
        var id = await _fixture.PublishedAsync();
        await Database.PatchAsync(Editor, id, new() { ["title"] = "Two" }, 1);
        await RefuseAsync(id);
        if (editedAfter)
        {
            await Database.PatchAsync(Editor, id, new() { ["title"] = "Three" }, 2);
        }

        (await ReadAsync(Editor, id)).ShouldNotBeNull();

        await PublishAsync(id, begunBefore ? Start.AddMinutes(59) : Start.AddHours(2));
        (await ReadAsync(Editor, id)).ShouldBeNull();
        await Database.UnpublishAsync(Editor, id);
        (await ReadAsync(Editor, id)).ShouldBeNull();
        await Database.PatchAsync(Editor, id, new() { ["title"] = "Four" }, editedAfter ? 3 : 2);
        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    // The version was published before its schedule was made, so after the first change nothing tells whether it was published
    // again since.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedRepublishOfAWithdrawnVersionIsToldUntilTheFirstChangeOfTheEntry(bool published)
    {
        var id = await _fixture.PublishedAsync();
        await Database.UnpublishAsync(Editor, id);
        await RefuseAsync(id);
        (await ReadAsync(Editor, id)).ShouldNotBeNull();

        if (published)
        {
            await Database.PublishAsync(Editor, id);
            await Database.UnpublishAsync(Editor, id);
        }
        else
        {
            await Database.PatchAsync(Editor, id, new() { ["title"] = "Two" }, 1);
        }

        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    [Fact]
    public async Task AScheduleWhoseRequestBeganBeforeTheRefusalEndsItToo()
    {
        var id = await RefusedAsync();
        await AtTimeAsync(Start.AddMinutes(59), services => services.GetRequiredService<IContentService>().ScheduleAsync("article", id, At(Start.AddHours(3)), null, Token));

        (await ReadAsync(Editor, id)).ShouldBeNull();
        await _fixture.CancelAsync(Editor, id);
        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    [Fact]
    public async Task ADiscardHidesItUntilTheNextEditSinceNothingWasPublished()
    {
        var id = await _fixture.PublishedAsync();
        await Database.PatchAsync(Editor, id, new() { ["title"] = "Two" }, 1);
        await RefuseAsync(id);
        (await ReadAsync(Editor, id)).ShouldNotBeNull();

        await Database.DiscardAsync(Editor, id);

        (await ReadAsync(Editor, id)).ShouldBeNull();
        await PatchAsync(id, "en", "title", "Three");
        (await ReadAsync(Editor, id)).ShouldNotBeNull();
        await Database.UnpublishAsync(Editor, id);
        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    // An unpublish planned together with the publish that was refused is still to come, and ends it only when it has run.
    [Fact]
    public async Task AScheduleMadeBeforeItEndsItOnlyByRunning()
    {
        var id = await _fixture.PublishedAsync();
        await Database.PatchAsync(Editor, id, new() { ["title"] = "Two" }, 1);
        await _fixture.ScheduleAsync(Editor, id, At(Start.AddHours(3), ScheduleAction.Unpublish));
        await RefuseAsync(id);

        (await ReadAsync(Editor, id)).ShouldNotBeNull()["action"].ShouldBe("publish");
        await RunAtAsync(Start.AddHours(3));

        Database.Document(id).Status.ShouldBe(EntryStatus.Unpublished);
        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    private async Task<Guid> RefusedUnpublishAsync()
    {
        var role = _fixture.RoleWith("content.article.read", "content.article.unpublish");
        var id = await _fixture.PublishedAsync();
        await _fixture.ScheduleAsync(WithRole(role), id, At(Start.AddHours(1), ScheduleAction.Unpublish));
        _fixture.RemoveGrant(role, "content.article.unpublish");
        await RunAtAsync(Start.AddHours(1));
        _fixture.AdvanceTo(Start.AddHours(2));
        return id;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedUnpublishSaysSoUntilTheEntryIsUnpublishedAndNotAgainOnceItIsPublished(bool begunBefore)
    {
        var id = await RefusedUnpublishAsync();

        var refused = (await ReadAsync(Editor, id)).ShouldNotBeNull();
        refused["action"].ShouldBe("unpublish");
        refused["codes"].ShouldBeOfType<string[]>().ShouldBe(["FCMS3103"]);

        await Database.UnpublishAsync(Editor, id);
        (await ReadAsync(Editor, id)).ShouldBeNull();
        await PublishAsync(id, begunBefore ? Start.AddHours(1).AddSeconds(-30) : Start.AddHours(2));
        Database.Document(id).Status.ShouldBe(EntryStatus.Published);
        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    // An import dates what it publishes as its package does, which can be long before the refusal.
    [Fact]
    public async Task ARefusedUnpublishIsNotToldOfAVersionSavedSince()
    {
        var id = await RefusedUnpublishAsync();
        await Database.UnpublishAsync(Editor, id);
        await Database.PatchAsync(Editor, id, new() { ["title"] = "Two" }, 1);
        await Database.PublishAsync(Editor, id);

        _fixture.Change(context => context.Documents.Single(document => document.DocumentId == id).PublishedAt = Start.AddDays(-1));

        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    [Fact]
    public async Task ItIsToldOnlyWhereTheUpdateGrantReachesTheEntry()
    {
        var id = await _fixture.DraftAsync();
        await Database.UpdateAsync(Editor, id, new() { ["title"] = "Un" }, 0, locale: "fr");
        await RefuseAsync(id, "fr");

        (await ReadAsync(Updater(new() { Locales = ["fr"] }), id, "fr")).ShouldNotBeNull();
        (await ReadAsync(Updater(new() { Locales = ["en"] }), id, "fr")).ShouldBeNull();
        (await ReadAsync(Updater(new() { RowRule = BuiltInRoles.OwnEntriesRule }), id, "fr")).ShouldBeNull();
        (await ReadAsync(Updater(new() { RowRule = BuiltInRoles.OwnEntriesRule }, Editor.Id), id, "fr")).ShouldNotBeNull();
    }

    private Principal Updater(PermissionConstraints update, Guid? id = null) => WithRole(
        Database.Database.AddRoleForTest(Guid.NewGuid().ToString("N"), [("content.article.read", null), ("content.article.update", update)]),
        id);

    [Fact]
    public async Task AnEntryBackFromTheTrashStillHasIt()
    {
        var id = await RefusedAsync();

        await Database.DeleteAsync(Editor, id);
        (await ReadAsync(Editor, id)).ShouldBeNull();
        await Database.RestoreAsync(Editor, id);

        (await ReadAsync(Editor, id)).ShouldNotBeNull();
    }

    // The Management read of one draft alone adds it: GraphQL, the MCP tools and the answer of a write are what this service gives.
    [Fact]
    public async Task TheServiceAnswersAnEntryWithoutIt()
    {
        var id = await RefusedAsync();

        (await Database.GetAsync(Editor, id, new GetOptions { Status = QueryStatus.Draft })).ShouldNotBeNull().ShouldNotContainKey("refusedSchedule");
        (await Database.QueryAsync(Editor, new ContentQuery { Status = QueryStatus.Draft })).Items.ShouldHaveSingleItem().ShouldNotContainKey("refusedSchedule");
        (await Database.PatchAsync(Editor, id, new() { ["title"] = "Two" }, 1)).ShouldNotContainKey("refusedSchedule");
        (await ReadAsync(Editor, id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task APermissionThatCannotBeReadLeavesItOutAndIsLogged()
    {
        using var fixture = new SchedulingFixture(more: cms =>
        {
            cms.Services.AddSingleton<ILoggerProvider>(_warnings);
            cms.Services.AddScoped<AuthorizationEvaluator>();
            cms.Services.AddScoped<IAuthorizationEvaluator>(services => new PublishGateReadTests.BrokenPermissions(services.GetRequiredService<AuthorizationEvaluator>(), resolving: false, ContentOperation.Update));
        });
        var id = IdOf(await fixture.Database.CreateAsync(Editor, new() { ["subtitle"] = "No title" }));
        await fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1)));
        fixture.AdvanceTo(Start.AddHours(1));
        (await fixture.RunDueAsync()).ShouldBeTrue();
        fixture.Schedules(id).Single().Status.ShouldBe(ScheduleRow.Failed);

        (await fixture.Database.AsAsync(Editor, services => services.GetRequiredService<ContentService>().ReadRefusedScheduleAsync("article", id, null, Token))).ShouldBeNull();

        _warnings.Failures.ShouldHaveSingleItem().Message.ShouldBe(PublishGateReadTests.BrokenPermissions.Message);
    }

    private Task<PublishResult<ContentDocument>> PublishAsync(Guid id, DateTimeOffset begun) =>
        AtTimeAsync(begun, services => services.GetRequiredService<IContentService>().PublishAsync("article", id, null, Token));

    private Task<T> AtTimeAsync<T>(DateTimeOffset begun, Func<IServiceProvider, Task<T>> work) =>
        Database.AsAsync(Editor, services =>
        {
            var accessor = services.GetRequiredService<IOperationContextAccessor>();
            accessor.Current = accessor.Current! with { Timestamp = begun };
            return work(services);
        });

    [Fact]
    public async Task EachLocaleHasItsOwn()
    {
        var id = await _fixture.DraftAsync();
        await Database.UpdateAsync(Editor, id, new() { ["title"] = "Un" }, 0, locale: "fr");

        await RefuseAsync(id, "fr");

        (await ReadAsync(Editor, id, "fr")).ShouldNotBeNull();
        (await ReadAsync(Editor, id, "en")).ShouldBeNull();
        await Database.PublishAsync(Editor, id);
        (await ReadAsync(Editor, id, "fr")).ShouldNotBeNull();
    }

    // Both locales published, then the shared field changed, and the title of fr too when asked, and the publish of fr refused.
    private async Task<Guid> RefusedInFrenchAsync(bool titleToo)
    {
        var id = IdOf(await Database.CreateAsync(Editor, new() { ["title"] = "One", ["region"] = "north" }));
        await Database.UpdateAsync(Editor, id, new() { ["title"] = "Un", ["region"] = "north" }, 0, locale: "fr");
        await Database.PublishAsync(Editor, id);
        await Database.PublishAsync(Editor, id, locale: "fr");
        await PatchAsync(id, "en", "region", "south");
        if (titleToo)
        {
            await PatchAsync(id, "fr", "title", "Deux");
        }

        await RefuseAsync(id, "fr");
        (await ReadAsync(Editor, id, "fr")).ShouldNotBeNull();
        return id;
    }

    private Task<ContentDocument> PatchAsync(Guid id, string locale, string field, string value) =>
        Database.PatchAsync(Editor, id, new() { [field] = value }, Database.Document(id, locale).DraftVersion, locale: locale);

    // The publish of en copies the shared field, which is all that the refused draft of fr had to publish.
    [Theory]
    [InlineData("fr", "title", false)]
    [InlineData("en", "region", false)]
    [InlineData("fr", "title", true)]
    public async Task ADraftThatWentLiveThroughAnotherLocaleIsNotToldOfAfterTheNextEdit(string locale, string field, bool withdrawn)
    {
        var id = await RefusedInFrenchAsync(titleToo: false);

        await Database.PublishAsync(Editor, id);
        Database.Document(id, "fr").Status.ShouldBe(EntryStatus.Published);
        (await ReadAsync(Editor, id, "fr")).ShouldBeNull();
        if (withdrawn)
        {
            await Database.UnpublishAsync(Editor, id);
        }

        await PatchAsync(id, locale, field, "Next");

        Database.Document(id, "fr").Status.ShouldBe(EntryStatus.Modified);
        (await ReadAsync(Editor, id, "fr")).ShouldBeNull();
    }

    // Its status proves that it is not live, until the next edit: no value of an earlier version is compared.
    [Fact]
    public async Task ADraftWithAnotherTitleIsToldOfAfterAnotherLocaleIsPublishedUntilTheNextEdit()
    {
        var id = await RefusedInFrenchAsync(titleToo: true);

        await Database.PublishAsync(Editor, id);
        (await ReadAsync(Editor, id, "fr")).ShouldNotBeNull();
        await PatchAsync(id, "fr", "title", "Trois");

        (await ReadAsync(Editor, id, "fr")).ShouldBeNull();
    }

    // The other locale may have been published before it was withdrawn, and nothing tells.
    [Fact]
    public async Task AnUnpublishOfAnotherLocaleHidesItFromTheNextEdit()
    {
        var id = await RefusedInFrenchAsync(titleToo: false);

        await Database.UnpublishAsync(Editor, id);
        (await ReadAsync(Editor, id, "fr")).ShouldNotBeNull();
        await PatchAsync(id, "fr", "title", "Deux");

        (await ReadAsync(Editor, id, "fr")).ShouldBeNull();
    }

    // An import dates the other locale as its package does, which can be long before the schedule was made, but not the version
    // it publishes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALocaleThatAnImportDatedBackCountsAsPublishedSince(bool withdrawn)
    {
        var id = await RefusedInFrenchAsync(titleToo: false);
        await PatchAsync(id, "en", "title", "Two");
        await Database.PublishAsync(Editor, id);
        if (withdrawn)
        {
            await Database.UnpublishAsync(Editor, id);
        }

        _fixture.Change(context =>
        {
            var english = context.Documents.Single(document => document.DocumentId == id && document.Locale == "en");
            english.UpdatedAt = Start.AddDays(-1);
            english.PublishedAt = withdrawn ? null : Start.AddDays(-1);
        });
        await PatchAsync(id, "fr", "title", "Deux");

        (await ReadAsync(Editor, id, "fr")).ShouldBeNull();
    }

    // Of two other locales, the one that stayed published hides nothing and the one published since does.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryOtherLocaleIsAsked(bool published)
    {
        var id = IdOf(await Database.CreateAsync(Editor, new() { ["title"] = "One", ["region"] = "north" }));
        foreach (var locale in new[] { "fr", "fr-CA" })
        {
            await Database.UpdateAsync(Editor, id, new() { ["title"] = locale, ["region"] = "north" }, 0, locale: locale);
        }

        foreach (var locale in new[] { "en", "fr", "fr-CA" })
        {
            await Database.PublishAsync(Editor, id, locale: locale);
        }

        await PatchAsync(id, "fr-CA", "region", "south");
        await RefuseAsync(id, "fr");
        if (published)
        {
            await Database.PublishAsync(Editor, id, locale: "fr-CA");
            Database.Document(id, "fr").Status.ShouldBe(EntryStatus.Published);
        }

        await PatchAsync(id, "fr", "title", "Deux");

        ((await ReadAsync(Editor, id, "fr")) is null).ShouldBe(published);
    }

    // The published version holds the time as it was written and the refused one as it was read again from its column.
    [Fact]
    public async Task ALocalizedTimeThatTheColumnCutsDoesNotBringItBack()
    {
        using var fixture = new SchedulingFixture(
            SampleSchema.NewBuilder()
                .AddCollection("article", type => type
                    .Localized()
                    .Field("title", "text", field => field.Required().Localizable())
                    .Field("startsAt", "dateTime", field => field.Localizable())
                    .Field("region", "text"))
                .Build(),
            more: cms =>
            {
                cms.Services.AddSingleton(_gate);
                cms.Services.AddScoped<IPublishGate, TestGate>();
            });
        var database = fixture.Database;
        var id = IdOf(await database.CreateAsync(Editor, new() { ["title"] = "One", ["region"] = "north" }));
        await database.UpdateAsync(Editor, id, new() { ["title"] = "Un", ["startsAt"] = Start.AddTicks(1), ["region"] = "north" }, 0, locale: "fr");
        await database.PublishAsync(Editor, id);
        await database.PublishAsync(Editor, id, locale: "fr");
        await database.PatchAsync(Editor, id, new() { ["region"] = "south" }, database.Document(id).DraftVersion);
        await fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1)), "fr");
        _gate.Close();
        fixture.AdvanceTo(Start.AddHours(1));
        (await fixture.RunDueAsync()).ShouldBeTrue();
        _gate.Open();
        fixture.AdvanceTo(Start.AddHours(2));
        (await ReadAsync()).ShouldNotBeNull();

        await database.PublishAsync(Editor, id);
        database.Document(id, "fr").Status.ShouldBe(EntryStatus.Published);
        await database.PatchAsync(Editor, id, new() { ["title"] = "Deux" }, database.Document(id, "fr").DraftVersion, locale: "fr");

        (await ReadAsync()).ShouldBeNull();

        Task<ContentDocument?> ReadAsync() =>
            database.AsAsync(Editor, services => services.GetRequiredService<ContentService>().ReadRefusedScheduleAsync("article", id, "fr", Token));
    }

    [Fact]
    public async Task ADraftOfASharedFieldIsToldOfWhileNoOtherLocaleIsPublished()
    {
        var id = await RefusedInFrenchAsync(titleToo: false);

        await PatchAsync(id, "fr", "title", "Deux");
        await PatchAsync(id, "en", "region", "west");

        (await ReadAsync(Editor, id, "fr")).ShouldNotBeNull();
    }

    // A locale that is not published does not go live through another one.
    [Fact]
    public async Task ADraftOverAWithdrawnVersionIsStillToldOfAfterAnotherLocaleIsPublished()
    {
        var id = IdOf(await Database.CreateAsync(Editor, new() { ["title"] = "One", ["region"] = "north" }));
        await Database.UpdateAsync(Editor, id, new() { ["title"] = "Un", ["region"] = "north" }, 0, locale: "fr");
        await Database.PublishAsync(Editor, id);
        await Database.PublishAsync(Editor, id, locale: "fr");
        await PatchAsync(id, "en", "region", "south");
        await Database.UnpublishAsync(Editor, id, locale: "fr");
        await RefuseAsync(id, "fr");

        await Database.PublishAsync(Editor, id);

        (await ReadAsync(Editor, id, "fr")).ShouldNotBeNull();
        _warnings.Failures.ShouldBeEmpty();
    }

    // Two versions are kept besides those that were published, so the refused one is gone after the edits that follow.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedVersionThatWasPrunedIsNotToldOf(bool withdrawn)
    {
        using var fixture = new SchedulingFixture(SampleSchema.NewBuilder()
            .AddCollection("article", type => type
                .PublishPolicy(new PublishPolicyOptions { MaxVersions = 2 })
                .Field("title", "text", field => field.Required())
                .Field("code", "integer", field => field.Required()))
            .Build());
        var database = fixture.Database;
        var id = IdOf(await database.CreateAsync(Editor, new() { ["title"] = "One", ["code"] = 1 }));
        await database.PublishAsync(Editor, id);
        await database.PatchAsync(Editor, id, new() { ["title"] = "Two", ["code"] = null }, 1);
        await fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1)));
        fixture.AdvanceTo(Start.AddHours(1));
        (await fixture.RunDueAsync()).ShouldBeTrue();
        fixture.AdvanceTo(Start.AddHours(2));
        (await ReadAsync()).ShouldNotBeNull();
        if (withdrawn)
        {
            await database.UnpublishAsync(Editor, id);
        }

        foreach (var version in Enumerable.Range(2, 3))
        {
            await database.PatchAsync(Editor, id, new() { ["title"] = $"Edit {version}" }, version);
        }

        database.Versions(id).ShouldNotContain(version => version.Number == 2);
        (await ReadAsync()).ShouldBeNull();

        Task<ContentDocument?> ReadAsync() =>
            database.AsAsync(Editor, services => services.GetRequiredService<ContentService>().ReadRefusedScheduleAsync("article", id, null, Token));
    }

    // A failure that is no refusal, and a refusal that an earlier version stored, hold no codes that are safe to tell.
    [Theory]
    [InlineData("InvalidOperationException")]
    [InlineData("FCMS2101 title")]
    [InlineData("[FCMS2101 title] more")]
    [InlineData("[] title")]
    public async Task AFailureWithoutCodesOfItsOwnSaysNothing(string error)
    {
        var id = await RefusedAsync();
        _fixture.Change(context => context.Set<ScheduleRow>().Single(row => row.DocumentId == id).Error = error);

        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

    [Fact]
    public async Task ATypeWithAFieldOfThatNameKeepsItsField()
    {
        using var fixture = new SchedulingFixture(SampleSchema.NewBuilder()
            .AddCollection("article", type => type.Field("title", "text", field => field.Required()).Field("refusedSchedule", "text"))
            .Build());
        var id = IdOf(await fixture.Database.CreateAsync(Editor, new() { ["refusedSchedule"] = "north" }));
        await fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1)));
        fixture.AdvanceTo(Start.AddHours(1));
        (await fixture.RunDueAsync()).ShouldBeTrue();

        fixture.Schedules(id).Single().Status.ShouldBe(ScheduleRow.Failed);
        (await fixture.Database.AsAsync(Editor, services => services.GetRequiredService<ContentService>().ReadRefusedScheduleAsync("article", id, null, Token))).ShouldBeNull();
        (await fixture.Database.PatchAsync(Editor, id, new() { ["refusedSchedule"] = "south" }, 1))["refusedSchedule"].ShouldBe("south");
    }

    [Theory]
    [InlineData("gate")]
    [InlineData("hook")]
    [InlineData("validator")]
    public async Task ACodeThatIsNoShortTokenIsReplacedAndTheLogNamesWhoGaveIt(string by)
    {
        var id = await _fixture.DraftAsync(Secret);
        await _fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1)));
        var (source, codes) = by switch
        {
            "gate" => (typeof(TestGate), (string[])["FCMS2413", "INVALID_CODE"]),
            "hook" => (typeof(RefusingHook), ["INVALID_CODE"]),
            _ => (typeof(RefusingValidator), ["INVALID_CODE"]),
        };
        switch (by)
        {
            case "gate": _gate.Answer = _ => PublishGateResult.Closed(Secret, "Closed."); break;
            case "hook": _codes.OfHook = Secret; break;
            default: _codes.OfValidator = [Secret]; break;
        }

        await RunAtAsync(Start.AddHours(1));
        await Database.DrainAsync();

        Database.ActivityRows().Single(row => row.Action == "content.schedule_refused").Details.ShouldBeJson($$"""{ "version": "1", "schedule": "publish", "codes": "{{string.Join(',', codes)}}" }""");
        (await ReadAsync(Editor, id)).ShouldNotBeNull()["codes"].ShouldBeOfType<string[]>().ShouldBe(codes);
        var warning = _warnings.Texts.ShouldHaveSingleItem();
        warning.ShouldContain(source.FullName!);
        warning.ShouldContain($"{Secret.Length} characters");
        warning.ShouldNotContain(Secret);
    }

    [Fact]
    public async Task ABypassedGateIsRecordedWithoutACodeThatIsNoShortToken()
    {
        var id = await _fixture.DraftAsync();
        _gate.Answer = _ => PublishGateResult.Closed(Secret, "Closed.", GateState.Bypass);

        await Database.AsAsync(_fixture.Publisher(GateState.Bypass), services => services.GetRequiredService<IContentService>().PublishAsync("article", id, new PublishOptions { BypassGate = true }, Token));
        await Database.DrainAsync();

        Database.ActivityRows().Single(row => row.Action == "content.publish_gate_bypassed").Details.ShouldBeJson("""{ "version": "1", "gate": "INVALID_CODE", "permission": "acme.review.bypass", "operation": "publish" }""");
        _warnings.Texts.ShouldHaveSingleItem().ShouldContain(typeof(TestGate).FullName!);
    }

    [Fact]
    public async Task APermissionOfAGateThatIsNoShortTokenIsNotRecorded()
    {
        var id = await _fixture.DraftAsync();
        _gate.Answer = _ => PublishGateResult.Closed("ACME_REVIEW", "Closed.", Secret);

        await Database.AsAsync(Principal.System, services => services.GetRequiredService<IContentService>().PublishAsync("article", id, null, Token), origin: Origin.Job);
        await Database.DrainAsync();

        Database.ActivityRows().Single(row => row.Action == "content.publish_gate_bypassed").Details.ShouldBeJson("""{ "version": "1", "gate": "ACME_REVIEW", "permission": "INVALID_CODE", "operation": "publish" }""");
        _warnings.Texts.ShouldHaveSingleItem().ShouldNotContain(Secret);
    }

    [Fact]
    public async Task AListOfCodesThatIsTooLongForTheRowEndsWithAWholeOne()
    {
        var codes = Enumerable.Range(10, 10).Select(index => $"ACME_{index}_{new string('X', 50)}").ToArray();
        _codes.OfValidator = codes;
        var id = await _fixture.DraftAsync();
        await _fixture.ScheduleAsync(Editor, id, At(Start.AddHours(1)));

        await RunAtAsync(Start.AddHours(1));
        await Database.DrainAsync();

        var told = ((string)StoredJson.Parse(Database.ActivityRows().Single(row => row.Action == "content.schedule_refused").Details)["codes"]!).Split(',');
        told.ShouldBe(codes.Take(told.Length));
        told.Length.ShouldBe(4);
        (await ReadAsync(Editor, id)).ShouldNotBeNull()["codes"].ShouldBeOfType<string[]>().ShouldBe(codes);
    }

    private sealed class Codes
    {
        public string? OfHook { get; set; }

        public string[] OfValidator { get; set; } = [];
    }

    private sealed class RefusingHook(Codes codes) : IBeforePublishHook<ContentDocument>
    {
        public ValueTask BeforePublishAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
        {
            if (codes.OfHook is { } code)
            {
                context.Cancel(code, "Refused.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class RefusingValidator(Codes codes) : IFieldValidator<string>
    {
        public ValueTask ValidateAsync(string? value, ValidationContext context, CancellationToken cancellationToken)
        {
            foreach (var code in context.Mode == ValidationMode.Publish ? codes.OfValidator : [])
            {
                context.AddError(code, "Refused.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class Warnings : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _texts = [];
        private readonly ConcurrentQueue<Exception> _failures = [];

        public IReadOnlyCollection<string> Texts => _texts;

        public IReadOnlyCollection<Exception> Failures => _failures;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id == 9702)
            {
                _texts.Enqueue(formatter(state, exception));
            }
            else if (eventId.Id == 9414)
            {
                _failures.Enqueue(exception.ShouldNotBeNull());
            }
        }

        public void Dispose()
        {
        }
    }
}
