using System.Collections.Concurrent;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Authorization;
using FluentCMS.Hooks;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.SchedulingFixture;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// What the read of a draft says of the gates: who may bypass one, and what it answers when one cannot be asked.
public sealed class PublishGateReadTests : IDisposable
{
    private const int NotAskedEvent = 9410;
    private const int PermissionsNotReadEvent = 9413;

    private readonly GateState _gate = new();
    private readonly Logs _logs = new();
    private readonly SchedulingFixture _fixture;

    public PublishGateReadTests() =>
        _fixture = new SchedulingFixture(more: cms =>
        {
            cms.Services.AddSingleton(_gate);
            cms.Services.AddSingleton<ILoggerProvider>(_logs);
            cms.Services.AddScoped<IPublishGate, TestGate>();
        });

    public void Dispose() => _fixture.Dispose();

    private Task<ContentDocument?> ReadAsync(Principal principal, Guid id, string? locale = null, string type = "article") =>
        _fixture.Database.AsAsync(principal, services => services.GetRequiredService<ContentService>().ReadPublishGateAsync(type, id, locale, Token), origin: principal.IsSystem ? Origin.Job : Origin.Api);

    private async Task<bool> MayBypassAsync(Principal principal, Guid id, string? locale = null)
    {
        var gate = (await ReadAsync(principal, id, locale)).ShouldNotBeNull();
        gate["open"].ShouldBe(false);
        gate["code"].ShouldBe("ACME_REVIEW");
        return gate["canBypass"].ShouldBeOfType<bool>();
    }

    private Principal Limited(PermissionConstraints publish) => WithRole(_fixture.Database.Database.AddRoleForTest(
        Guid.NewGuid().ToString("N"),
        [("content.article.read", null), ("content.article.publish", publish), (GateState.Bypass, null)]));

    [Fact]
    public async Task CanBypassNeedsThePermissionOfTheGateAndThatToPublish()
    {
        var id = await _fixture.DraftAsync();
        _gate.Close();

        (await MayBypassAsync(_fixture.Publisher(GateState.Bypass), id)).ShouldBeTrue();
        (await MayBypassAsync(_fixture.Publisher(), id)).ShouldBeFalse();
        (await MayBypassAsync(WithRole(_fixture.RoleWith("content.article.read", GateState.Bypass)), id)).ShouldBeFalse();
    }

    [Fact]
    public async Task CanBypassKeepsTheRowRuleAndTheLocalesOfThePublishGrant()
    {
        var id = await _fixture.DraftAsync();
        _gate.Close();
        var own = Limited(new PermissionConstraints { RowRule = BuiltInRoles.OwnEntriesRule });
        var french = Limited(new PermissionConstraints { Locales = ["fr"] });
        var english = Limited(new PermissionConstraints { Locales = ["en"] });

        (await MayBypassAsync(own, id)).ShouldBeFalse();
        (await MayBypassAsync(french, id)).ShouldBeFalse();
        (await MayBypassAsync(english, id)).ShouldBeTrue();
    }

    // Every site shares the entry, so a bypass that a grant gives in one site alone would publish past the gate for all of them.
    [Fact]
    public async Task ABypassOnAGlobalTypeNeedsAGrantWithNoSiteLimit()
    {
        var database = _fixture.Database;
        var id = IdOf(await database.CreateAsync(Editor, new ContentDocument { ["name"] = "news" }, "tag"));
        _gate.Close();
        var limited = WithRole(database.Database.AddRoleForTest(
            Guid.NewGuid().ToString("N"),
            [("content.tag.*", null), ("content.article.*", null), (GateState.Bypass, new PermissionConstraints { Sites = [AuthorizationDatabase.SiteA] })]));
        var everywhere = WithRole(_fixture.RoleWith("content.tag.*", GateState.Bypass));

        (await ReadAsync(limited, id, type: "tag")).ShouldNotBeNull()["canBypass"].ShouldBe(false);
        await Should.ThrowAsync<PublishGateClosedException>(() => PublishAsync(limited));
        (await ReadAsync(everywhere, id, type: "tag")).ShouldNotBeNull()["canBypass"].ShouldBe(true);
        await PublishAsync(everywhere);
        (await MayBypassAsync(limited, await _fixture.DraftAsync())).ShouldBeTrue();

        Task PublishAsync(Principal principal) =>
            database.AsAsync(principal, services => services.GetRequiredService<IContentService>().PublishAsync("tag", id, new PublishOptions { BypassGate = true }, Token));
    }

    [Fact]
    public async Task AGateThatThrowsAnswersAClosedOneThatNobodyBypassesAndIsLogged()
    {
        var id = await _fixture.DraftAsync();
        _gate.Before = _ => throw new InvalidOperationException("The review store is gone.");

        foreach (var principal in (Principal[])[_fixture.Publisher(GateState.Bypass), Principal.System])
        {
            ShouldNotBeAsked(await ReadAsync(principal, id));
        }

        _logs.Failures.Select(failure => failure.Message).ShouldBe(["The review store is gone.", "The review store is gone."]);
        (await Should.ThrowAsync<InvalidOperationException>(() => _fixture.Database.PublishAsync(Editor, id))).Message.ShouldBe("The review store is gone.");
        _fixture.Database.Document(id).Status.ShouldBe(EntryStatus.Draft);
    }

    [Fact]
    public async Task AGateThatCannotBeMadeAnswersAClosedOne()
    {
        using var fixture = new SchedulingFixture(more: cms =>
        {
            cms.Services.AddSingleton<ILoggerProvider>(_logs);
            cms.Services.AddScoped<IPublishGate>(_ => throw new InvalidOperationException("The review store is gone."));
        });
        var id = await fixture.DraftAsync();

        ShouldNotBeAsked(await fixture.Database.AsAsync(Editor, services => services.GetRequiredService<ContentService>().ReadPublishGateAsync("article", id, null, Token)));

        _logs.Failures.ShouldHaveSingleItem().Message.ShouldBe("The review store is gone.");
    }

    [Fact]
    public async Task AGateThatRunsPastItsTimeAnswersAClosedOne()
    {
        var id = await _fixture.DraftAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gate.Before = async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        };

        var reading = ReadAsync(_fixture.Publisher(GateState.Bypass), id);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
        _fixture.Clock.Advance(new ContentWriteOptions().HookTimeout);

        ShouldNotBeAsked(await reading.WaitAsync(TimeSpan.FromSeconds(30), Token));
        _logs.Failures.ShouldHaveSingleItem().ShouldBeOfType<HookRejectedException>().Code.ShouldBe("FCMS2410");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PermissionsThatCannotBeReadAnswerAClosedGateAndAreNotLoggedAsAFailureOfTheGate(bool resolving)
    {
        using var fixture = new SchedulingFixture(more: cms =>
        {
            cms.Services.AddSingleton<ILoggerProvider>(_logs);
            cms.Services.AddSingleton(_gate);
            cms.Services.AddScoped<IPublishGate, TestGate>();
            cms.Services.AddScoped<AuthorizationEvaluator>();
            cms.Services.AddScoped<IAuthorizationEvaluator>(services => new BrokenPermissions(services.GetRequiredService<AuthorizationEvaluator>(), resolving));
        });
        var id = IdOf(await fixture.Database.AsAsync(Principal.System, services => services.GetRequiredService<IContentService>().CreateAsync("article", new ContentDocument { ["title"] = "One" }, Token), origin: Origin.Job));

        ShouldNotBeAsked(await fixture.Database.AsAsync(Editor, services => services.GetRequiredService<ContentService>().ReadPublishGateAsync("article", id, null, Token)));

        _logs.Failures.ShouldBeEmpty();
        _logs.PermissionFailures.ShouldHaveSingleItem().Message.ShouldBe(BrokenPermissions.Message);
    }

    private static void ShouldNotBeAsked(ContentDocument? gate)
    {
        gate.ShouldNotBeNull()["open"].ShouldBe(false);
        gate["code"].ShouldBe("FCMS2414");
        gate["message"].ShouldBe("Whether this draft may be published could not be checked. Try again later.");
        gate["canBypass"].ShouldBe(false);
    }

    // Fails to load the permissions of the editor, or to ask whether it may publish the entry.
    internal sealed class BrokenPermissions(AuthorizationEvaluator inner, bool resolving, ContentOperation broken = ContentOperation.Publish) : IAuthorizationEvaluator
    {
        public const string Message = "The role store is gone.";

        public ValueTask<EffectivePermissions> ResolveAsync(OperationContext context, CancellationToken cancellationToken = default) =>
            resolving && !context.Principal.IsSystem ? throw new InvalidOperationException(Message) : inner.ResolveAsync(context, cancellationToken);

        public ValueTask<bool> CanAccessEntryAsync(OperationContext context, SchemaType type, ContentOperation operation, Guid entry, AccessTarget target, QueryStatus status = QueryStatus.Published, CancellationToken cancellationToken = default) =>
            operation == broken ? throw new InvalidOperationException(Message) : inner.CanAccessEntryAsync(context, type, operation, entry, target, status, cancellationToken);

        public ValueTask<WritableFields> WritableFieldsAsync(OperationContext context, SchemaType type, ContentOperation operation, Guid? entry, AccessTarget target, CancellationToken cancellationToken = default) =>
            inner.WritableFieldsAsync(context, type, operation, entry, target, cancellationToken);

        public ValueTask<IReadOnlyList<Guid>> RolesHoldingAsync(string permission, AccessTarget target, CancellationToken cancellationToken = default) =>
            inner.RolesHoldingAsync(permission, target, cancellationToken);
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<Exception> _failures = [];
        private readonly ConcurrentQueue<Exception> _permissionFailures = [];

        public IReadOnlyCollection<Exception> Failures => _failures;

        public IReadOnlyCollection<Exception> PermissionFailures => _permissionFailures;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id is NotAskedEvent or PermissionsNotReadEvent)
            {
                (eventId.Id == NotAskedEvent ? _failures : _permissionFailures).Enqueue(exception.ShouldNotBeNull());
            }
        }

        public void Dispose()
        {
        }
    }
}
