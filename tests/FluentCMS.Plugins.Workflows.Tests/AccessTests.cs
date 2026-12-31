using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Sites;
using FluentCMS.Publishing;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

// A transition needs its own permission in the site and the entry through the content service, as the caller.
public sealed class AccessTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new();

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task ThePermissionOfTheTransitionIsNeededInTheSite()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();
        var without = await _workflows.UserAsync(("content.article.*", null), ("workflows.editorial.reject", null));
        var elsewhere = await _workflows.UserAsync(("content.article.*", null), ("workflows.editorial.*", new PermissionConstraints { Sites = [await _workflows.SiteAsync()] }));

        foreach (var caller in (TestActor[])[without, elsewhere])
        {
            (await Should.ThrowAsync<PermissionDeniedException>(() => caller.TakeAsync(_workflows, id, "submit"))).Permission.ShouldBe("workflows.editorial.submit");
            (await caller.WorkflowAsync(id)).Transitions.ShouldBeEmpty();
        }

        (await _workflows.StateAsync(id)).ShouldBeNull();
    }

    // Every site shares a global entry, so what a grant gives in one site neither moves it nor opens its gate.
    [Fact]
    public async Task ATransitionOfAGlobalTypeNeedsAGrantWithNoSiteLimit()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var site = await _workflows.SiteAsync();
        var here = new PermissionConstraints { Sites = [site] };
        var limited = (await _workflows.UserAsync(("content.term.*", here), ("workflows.editorial.*", here))).In(site);
        var reviewer = (await _workflows.UserAsync(("content.term.read", here), ("workflows.editorial.*", null))).In(site);
        var id = await admin.CreateAsync("term");
        await admin.TakeAsync(_workflows, id, "submit", type: "term");

        var read = await limited.WorkflowAsync(id, "term");
        read.Transitions.ShouldBeEmpty();
        read.NeedsSecondPerson.ShouldBeEmpty();
        read.MayAssign.ShouldBeFalse();
        (await Should.ThrowAsync<PermissionDeniedException>(() => limited.TakeAsync(_workflows, id, "approve", type: "term"))).Permission.ShouldBe("workflows.editorial.approve");
        (await GateAsync(() => admin.PublishAsync(id, "term"))).ShouldBe("FCMS1820");

        read = await reviewer.WorkflowAsync(id, "term");
        read.Transitions.Select(transition => transition.Name).ShouldBe(["approve", "reject"]);
        read.MayAssign.ShouldBeTrue();
        (await reviewer.TakeAsync(_workflows, id, "approve", type: "term")).Stage.Name.ShouldBe("approved");
        await admin.PublishAsync(id, "term");
    }

    [Fact]
    public async Task TheBypassOfAGlobalTypeNeedsAGrantWithNoSiteLimit()
    {
        var site = await _workflows.SiteAsync();
        var limited = (await _workflows.UserAsync(("content.term.*", null), ("workflows.editorial.bypass", new PermissionConstraints { Sites = [site] }))).In(site);
        var everywhere = (await _workflows.UserAsync(("content.term.*", null), ("workflows.editorial.bypass", null))).In(site);
        var id = await everywhere.CreateAsync("term");

        var past = new PublishOptions { BypassGate = true };
        (await GateAsync(() => limited.Content().PublishAsync("term", id, past, Token))).ShouldBe("FCMS1820");
        await Should.NotThrowAsync(() => everywhere.Content().PublishAsync("term", id, past, Token));
    }

    // A workflow that no type uses is among them, with the types the code gives each, whatever the settings say.
    [Fact]
    public async Task TheDefinitionsAreForWhoeverManagesTheSettingsInTheSite()
    {
        var site = await _workflows.SiteAsync();
        var manager = await _workflows.UserAsync(("settings.workflows.manage", new PermissionConstraints { Sites = [site] }));
        var editor = await _workflows.UserAsync("Editor");
        await _workflows.AttachAsync(site, ("article", "legal"), ("page", "none"));

        var definitions = await DefinitionsAsync(manager.In(site));

        definitions.Select(workflow => (workflow.Name, string.Join(',', workflow.Types))).ShouldBe([("editorial", "article,page,term"), ("legal", "")]);
        (await Should.ThrowAsync<PermissionDeniedException>(() => DefinitionsAsync(manager))).Permission.ShouldBe("settings.workflows.manage");
        await Should.ThrowAsync<PermissionDeniedException>(() => DefinitionsAsync(editor));

        static Task<IReadOnlyList<WorkflowDefinitionInfo>> DefinitionsAsync(Testing.TestActor actor) =>
            actor.RunAsync<IWorkflowService, IReadOnlyList<WorkflowDefinitionInfo>>(workflows => workflows.DefinitionsAsync(Token));
    }

    [Fact]
    public async Task LeavingTheFirstStageNeedsTheUpdateOfTheEntryAndAnyOtherItsRead()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();
        var reviewer = await _workflows.UserAsync(("content.article.read", null), ("workflows.editorial.*", null));

        await Should.ThrowAsync<ContentAccessDeniedException>(() => reviewer.TakeAsync(_workflows, id, "submit"));
        (await reviewer.WorkflowAsync(id)).Transitions.ShouldBeEmpty();
        await admin.TakeAsync(_workflows, id, "submit");

        (await reviewer.WorkflowAsync(id)).Transitions.Select(transition => transition.Name).ShouldBe(["approve", "reject"]);
        (await reviewer.TakeAsync(_workflows, id, "approve")).Stage.Name.ShouldBe("approved");
    }

    // The entry the row rule hides from an update may still be read, so it is not found for the update alone.
    [Fact]
    public async Task TheRowRuleOfTheContentGrantHolds()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var (popular, other) = (await admin.CreateAsync(views: 9), await admin.CreateAsync(views: 1));
        var ruled = new PermissionConstraints { RowRule = WorkflowHost.PopularRule };
        var updater = await _workflows.UserAsync(("content.article.read", null), ("content.article.update", ruled), ("workflows.editorial.*", null));
        var reader = await _workflows.UserAsync(("content.article.read", ruled), ("workflows.editorial.*", null));

        await Should.ThrowAsync<EntryNotFoundException>(() => updater.TakeAsync(_workflows, other, "submit"));
        (await updater.WorkflowAsync(other)).Transitions.ShouldBeEmpty();
        (await updater.TakeAsync(_workflows, popular, "submit")).Stage.Name.ShouldBe("review");

        await admin.TakeAsync(_workflows, other, "submit");
        await Should.ThrowAsync<EntryNotFoundException>(() => reader.WorkflowAsync(other));
        await Should.ThrowAsync<EntryNotFoundException>(() => reader.TakeAsync(_workflows, other, "approve", version: 1));
        (await reader.TakeAsync(_workflows, popular, "approve")).Stage.Name.ShouldBe("approved");
        (await _workflows.StateAsync(other))!.Stage.ShouldBe("review");
    }

    [Fact]
    public async Task TheLocalesOfTheContentGrantHold()
    {
        await _workflows.AddLocaleAsync("fr");
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();
        await admin.AddFrenchAsync(id);
        var french = await _workflows.UserAsync(("content.article.read", null), ("content.article.update", new PermissionConstraints { Locales = ["fr"] }), ("workflows.editorial.*", null));

        await Should.ThrowAsync<ContentAccessDeniedException>(() => french.TakeAsync(_workflows, id, "submit", locale: "en"));
        (await french.WorkflowAsync(id, locale: "en")).Transitions.ShouldBeEmpty();
        (await french.TakeAsync(_workflows, id, "submit", locale: "fr")).Stage.Name.ShouldBe("review");
        (await _workflows.StateAsync(id)).ShouldBeNull();
    }

    [Fact]
    public async Task AnEntryThatIsNotThereOrInAnotherSiteOrInTheTrashHasNoWorkflow()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();
        var site = await _workflows.SiteAsync();

        await Should.ThrowAsync<EntryNotFoundException>(() => admin.WorkflowAsync(Guid.CreateVersion7()));
        await Should.ThrowAsync<EntryNotFoundException>(() => admin.In(site).WorkflowAsync(id));
        await Should.ThrowAsync<EntryNotFoundException>(() => admin.In(site).TakeAsync(_workflows, id, "submit", version: 1));
        await admin.Content().DeleteAsync("article", id, Token);
        await Should.ThrowAsync<EntryNotFoundException>(() => admin.TakeAsync(_workflows, id, "submit", version: 1));

        var note = await admin.CreateAsync("note");
        (await RefusedAsync(() => admin.WorkflowAsync(note, "note"))).ShouldBe("FCMS1821");
        await Should.ThrowAsync<ValidationException>(() => admin.WorkflowAsync(id, "missing"));
    }

    // Comments and the names of who moved the entry are not for a reader of the drafts alone.
    [Fact]
    public async Task APreviewKeyReadsTheDraftAndNotItsWorkflow()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var id = await admin.CreateAsync();
        var preview = _workflows.Host.As(await _workflows.Host.CreateApiKeyAsync(ApiKeyClass.Preview, "Super Admin", cancellationToken: Token));

        (await preview.Content().GetAsync("article", id, new GetOptions { Status = QueryStatus.Draft }, Token)).ShouldNotBeNull();
        await Should.ThrowAsync<ContentAccessDeniedException>(() => preview.WorkflowAsync(id));
        await Should.ThrowAsync<ContentAccessDeniedException>(() => preview.TakeAsync(_workflows, id, "submit", version: 1));
        (await preview.RunAsync<IWorkflowService, IReadOnlyList<WorkflowInfo>>(workflows => workflows.ListAsync(Token))).ShouldBeEmpty();
    }

    [Fact]
    public async Task TheListHoldsTheWorkflowsOfTheTypesTheCallerReads()
    {
        var pages = await _workflows.UserAsync(("content.page.read", null));
        var notes = await _workflows.UserAsync(("content.note.read", null));
        var admin = await _workflows.UserAsync("Super Admin");

        (await ListAsync(admin)).ShouldHaveSingleItem().Types.ShouldBe(["article", "page", "term"]);
        var listed = (await ListAsync(pages)).ShouldHaveSingleItem();
        (listed.Name, listed.DisplayName, listed.OnEdit, string.Join(',', listed.Types)).ShouldBe(("editorial", "Editorial review", "draft", "page"));
        listed.Stages.Select(stage => stage.Name).ShouldBe(["draft", "review", "approved"]);
        listed.Transitions[0].ShouldBe(new WorkflowTransitionInfo("submit", "draft", "review", false, false, true));
        (await ListAsync(notes)).ShouldBeEmpty();
    }

    // Also when the host has no workflow at all, since the gate of the type is closed there too.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATypeThatNamesAWorkflowTheHostDoesNotHaveIsListedForWhoReadsIt(bool others)
    {
        await using var host = new WorkflowHost(others ? null : _ => { });
        await host.AddLocaleAsync("fr");
        await host.AttachAsync(null, ("note", "missing"));
        var admin = await host.UserAsync("Super Admin");
        var pages = await host.UserAsync(("content.page.read", null));

        var listed = await OfSiteAsync(admin);
        listed.Unknown.ShouldBe([new UnknownWorkflow("note", "missing")]);
        listed.Items.Count.ShouldBe(others ? 1 : 0);
        (await OfSiteAsync(pages)).Unknown.ShouldBeEmpty();
    }

    // A translator's queue holds French entries, while the request that lists the workflows is of the site's default locale.
    [Fact]
    public async Task TheListHoldsATypeThatTheCallerReadsInAnotherLocaleAlone()
    {
        await _workflows.AddLocaleAsync("fr");
        var french = await _workflows.UserAsync(("content.article.read", new PermissionConstraints { Locales = ["fr"] }), ("workflows.editorial.approve", null));

        (await ListAsync(french)).ShouldHaveSingleItem().Types.ShouldBe(["article"]);
    }

    // Whether a grant of the caller names a locale or not.
    [Theory]
    [InlineData(null)]
    [InlineData("de")]
    public async Task TheAccessOfTheCallerIsDescribedOnceForEveryLocaleOfTheSite(string? locale)
    {
        var access = new WatchedAccess();
        await using var host = new WorkflowHost(services: access.Register);
        await host.AddLocaleAsync("fr");
        await host.AddLocaleAsync("de");
        var caller = await host.UserAsync(("content.page.read", locale is null ? null : new PermissionConstraints { Locales = [locale] }));

        (await ListAsync(caller)).ShouldHaveSingleItem().Types.ShouldBe(["page"]);

        access.Described.ShouldBe(1);
    }

    // What a grant gives in no locale a request may name, or in another site alone, is not read here.
    [Theory]
    [InlineData("disabled")]
    [InlineData("missing")]
    [InlineData("another site")]
    public async Task TheListLeavesOutATypeThatTheCallerReadsInNoLocaleOfTheSite(string limit)
    {
        await _workflows.AddLocaleAsync("fr");
        var constraints = limit switch
        {
            "disabled" => new PermissionConstraints { Locales = ["fr"] },
            "missing" => new PermissionConstraints { Locales = ["de"] },
            _ => new PermissionConstraints { Sites = [await _workflows.SiteAsync()] },
        };
        var caller = await _workflows.UserAsync(("content.article.read", constraints), ("content.page.read", null), ("workflows.editorial.approve", null));
        if (limit == "disabled")
        {
            (await ListAsync(caller)).ShouldHaveSingleItem().Types.ShouldBe(["article", "page"]);
            await _workflows.AsSystemAsync<SiteManager>(sites => sites.UpdateLocaleAsync(DefaultSite.Id, "fr", new SiteLocaleChange { Enabled = false }, Token));
        }

        (await ListAsync(caller)).ShouldHaveSingleItem().Types.ShouldBe(["page"]);
        if (constraints.Sites is [var site])
        {
            (await ListAsync(caller.In(site))).ShouldHaveSingleItem().Types.ShouldBe(["article", "page"]);
        }
    }

    // An MCP client that registered itself is held to its role, which may read in another locale than the request names.
    [Theory]
    [InlineData("fr", null, true)]
    [InlineData("fr", "fr", true)]
    [InlineData("fr", "en", false)]
    [InlineData("de", null, false)]
    public async Task TheListHoldsATypeThatTheRoleOfTheClientReadsInAnotherLocaleToo(string ofClient, string? ofUser, bool listed)
    {
        await _workflows.AddLocaleAsync("fr");
        var role = await _workflows.RoleAsync(("content.article.read", new PermissionConstraints { Locales = [ofClient] }));
        var user = await _workflows.UserAsync(("content.article.read", ofUser is null ? null : new PermissionConstraints { Locales = [ofUser] }));
        var principal = new Principal(user.Principal.Kind, user.Principal.Id, user.Principal.Name, user.Principal.Claims.Append(new(CmsClaimTypes.ClientRole, role.Id.ToString("D"))));
        var client = _workflows.Host.As(new TestApiKey(Guid.CreateVersion7(), "agent", ApiKeyClass.Management, "", Guid.Empty, "", principal), Origin.Mcp);

        (await ListAsync(client)).SelectMany(workflow => workflow.Types).ShouldBe(listed ? ["article"] : []);
    }

    // Host code that runs as the system is trusted, and is the only caller the four-eyes rule does not name.
    [Fact]
    public async Task TheSystemMovesAnEntryAsNobody()
    {
        var id = await (await _workflows.UserAsync("Author")).CreateAsync();

        await _workflows.AsSystemAsync<IWorkflowService>(async workflows =>
        {
            await workflows.TransitionAsync("article", id, "submit", new WorkflowTransitionRequest(1), "en", Token);
            (await workflows.TransitionAsync("article", id, "approve", new WorkflowTransitionRequest(1), "en", Token)).EnteredBy!.Kind.ShouldBe(PrincipalKind.System);
        });
    }

    private static Task<WorkflowList> OfSiteAsync(TestActor actor) =>
        actor.RunAsync<WorkflowService, WorkflowList>(workflows => workflows.OfSiteAsync(Token));

    private static Task<IReadOnlyList<WorkflowInfo>> ListAsync(TestActor actor) =>
        actor.RunAsync<IWorkflowService, IReadOnlyList<WorkflowInfo>>(workflows => workflows.ListAsync(Token));
}
