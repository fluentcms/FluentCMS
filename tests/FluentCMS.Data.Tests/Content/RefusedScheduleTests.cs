using System.Collections.Concurrent;
using FluentCMS.Content;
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

    [Fact]
    public async Task ADiscardOfTheDraftThatWasScheduledEndsIt()
    {
        var id = await _fixture.PublishedAsync();
        await Database.PatchAsync(Editor, id, new() { ["title"] = "Two" }, 1);
        await RefuseAsync(id);
        (await ReadAsync(Editor, id)).ShouldNotBeNull();

        await Database.DiscardAsync(Editor, id);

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

    [Fact]
    public async Task ARefusedUnpublishSaysSoUntilTheEntryIsUnpublished()
    {
        var role = _fixture.RoleWith("content.article.read", "content.article.unpublish");
        var id = await _fixture.PublishedAsync();
        await _fixture.ScheduleAsync(WithRole(role), id, At(Start.AddHours(1), ScheduleAction.Unpublish));
        _fixture.RemoveGrant(role, "content.article.unpublish");
        await RunAtAsync(Start.AddHours(1));

        var refused = (await ReadAsync(Editor, id)).ShouldNotBeNull();
        refused["action"].ShouldBe("unpublish");
        refused["codes"].ShouldBeOfType<string[]>().ShouldBe(["FCMS3103"]);

        await Database.UnpublishAsync(Editor, id);
        (await ReadAsync(Editor, id)).ShouldBeNull();
    }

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
            default: _codes.OfValidator = Secret; break;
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

    private sealed class Codes
    {
        public string? OfHook { get; set; }

        public string? OfValidator { get; set; }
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
            if (codes.OfValidator is { } code && context.Mode == ValidationMode.Publish)
            {
                context.AddError(code, "Refused.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class Warnings : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _texts = [];

        public IReadOnlyCollection<string> Texts => _texts;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id == 9702)
            {
                _texts.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}
