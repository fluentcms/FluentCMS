using System.Net;
using System.Text.Json.Nodes;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

// Who may be assigned an entry, as a client offers them.
public sealed class AssignableTests : IAsyncDisposable
{
    private readonly WatchedDirectory _directory = new();
    private readonly WorkflowHost _workflows;

    public AssignableTests() => _workflows = new WorkflowHost(services: _directory.Register);

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    // Whoever is listed is accepted, and whoever is not is refused, at the stage of the entry and at the one it goes to.
    [Fact]
    public async Task ItListsExactlyThoseAnAssignmentTakes()
    {
        await _workflows.AddLocaleAsync("fr");
        var admin = await _workflows.UserAsync("Super Admin");
        var popular = new PermissionConstraints { RowRule = WorkflowHost.PopularRule };
        var french = new PermissionConstraints { Locales = ["fr"] };
        var gone = await _workflows.UserAsync("Editor");
        await _workflows.DeactivateAsync(gone);
        TestActor[] users =
        [
            admin,
            gone,
            await _workflows.UserAsync("Editor"),
            await _workflows.UserAsync("Author"),
            await _workflows.UserAsync(("workflows.editorial.*", null)),
            await _workflows.UserAsync(("content.article.read", null), ("workflows.editorial.*", null)),
            await _workflows.UserAsync(("content.article.read", popular), ("workflows.editorial.*", null)),
            await _workflows.UserAsync(("content.article.*", french), ("workflows.editorial.*", null)),
            await _workflows.UserAsync(("content.article.read", null), ("content.article.update", popular), ("workflows.editorial.*", null)),
            await _workflows.UserAsync(("content.article.read", null), ("content.article.update", french), ("workflows.editorial.*", null)),
        ];

        foreach (var (views, atDraft, atReview) in ((int, int[], int[])[])[(1, [0, 2], [0, 2, 5, 8, 9]), (9, [0, 2, 8], [0, 2, 5, 6, 8, 9])])
        {
            var id = await admin.CreateAsync(views: views);
            (await ListedAsync(id, null)).ShouldBe(atDraft, $"{views} views");
            (await AcceptedAsync(id)).ShouldBe(atDraft, $"{views} views");
            (await ListedAsync(id, "submit")).ShouldBe(atReview, $"{views} views");
            await admin.TakeAsync(_workflows, id, "submit");
            (await ListedAsync(id, null)).ShouldBe(atReview, $"{views} views");
            (await AcceptedAsync(id)).ShouldBe(atReview, $"{views} views");
        }

        async Task<int[]> ListedAsync(Guid id, string? transition) =>
            [.. (await AskAsync(admin, id, transition)).Items.Select(user => Array.FindIndex(users, one => one.Principal.Id == user.Id)).Order()];

        async Task<int[]> AcceptedAsync(Guid id)
        {
            List<int> accepted = [];
            for (var at = 0; at < users.Length; at++)
            {
                try
                {
                    await admin.AssignAsync(_workflows, id, users[at]);
                    accepted.Add(at);
                }
                catch (ValidationException)
                {
                }
            }

            return [.. accepted];
        }
    }

    // The names of admin users are for whoever may assign one of them now, and for nobody else.
    [Fact]
    public async Task ItIsForWhoeverMayAssignOrTakeTheTransition()
    {
        var (admin, editor, author) = (await _workflows.UserAsync("Super Admin"), await _workflows.UserAsync("Editor"), await _workflows.UserAsync("Author"));
        var reader = await _workflows.UserAsync(("content.article.read", null));
        var submitter = await _workflows.UserAsync(("content.article.read", null), ("workflows.editorial.submit", null));
        var reviewer = await _workflows.UserAsync(("content.article.read", null), ("workflows.editorial.approve", null), ("workflows.editorial.reopen", null));
        var assigner = await _workflows.UserAsync(("workflows.editorial.*", null));
        var id = await author.CreateAsync();

        (await AskAsync(author, id, "submit")).Items.ShouldNotBeEmpty();
        (await Should.ThrowAsync<PermissionDeniedException>(() => AskAsync(author, id))).Permission.ShouldBe("workflows.editorial.assign");
        (await Should.ThrowAsync<PermissionDeniedException>(() => AskAsync(reader, id))).Permission.ShouldBe("workflows.editorial.assign");
        (await Should.ThrowAsync<PermissionDeniedException>(() => AskAsync(reader, id, "submit"))).Permission.ShouldBe("workflows.editorial.submit");
        await Should.ThrowAsync<ContentAccessDeniedException>(() => AskAsync(submitter, id, "submit"));
        await Should.ThrowAsync<ValidationException>(() => AskAsync(assigner, id));
        await Should.ThrowAsync<EntryNotFoundException>(() => AskAsync(editor, Guid.CreateVersion7()));
        (await RefusedAsync(() => AskAsync(reviewer, id, "approve"))).ShouldBe("FCMS1823");
        (await RefusedAsync(() => AskAsync(editor, id, "approve"))).ShouldBe("FCMS1823");
        (await RefusedAsync(() => AskAsync(editor, id, "other"))).ShouldBe("FCMS1822");

        await author.TakeAsync(_workflows, id, "submit");
        (await AskAsync(reviewer, id, "approve")).Items.Select(user => user.Id).ShouldBe([admin.Principal.Id, editor.Principal.Id, reviewer.Principal.Id], ignoreOrder: true);
        await author.EditAsync(id, 1, "Two");
        (await RefusedAsync(() => AskAsync(reviewer, id, "approve"))).ShouldBe("FCMS1823");

        // Whoever moved it into its stage does not take it further.
        var both = await _workflows.UserAsync(("content.article.*", null), ("workflows.editorial.submit", null), ("workflows.editorial.approve", null));
        await both.TakeAsync(_workflows, id, "submit");
        (await RefusedAsync(() => AskAsync(both, id, "approve"))).ShouldBe("FCMS1827");
    }

    [Fact]
    public async Task ForAGlobalTypeItNeedsAGrantWithNoSiteLimitAndNamesThoseWithOne()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var site = await _workflows.SiteAsync();
        var here = new PermissionConstraints { Sites = [site] };
        var limited = (await _workflows.UserAsync(("content.term.*", here), ("workflows.editorial.*", here))).In(site);
        var id = await admin.CreateAsync("term");
        await admin.TakeAsync(_workflows, id, "submit", type: "term");

        (await Should.ThrowAsync<PermissionDeniedException>(() => AskAsync(limited, id, type: "term"))).Permission.ShouldBe("workflows.editorial.assign");
        (await AskAsync(admin.In(site), id, type: "term")).Items.ShouldHaveSingleItem().Id.ShouldBe(admin.Principal.Id);
    }

    [Fact]
    public async Task ItHoldsFiftyByNameAsksTheDirectoryOncePerPermissionAndIsNarrowedByASearch()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        List<Guid> editors = [];
        for (var at = 0; at < 52; at++)
        {
            editors.Add((await _workflows.UserAsync("Editor")).Principal.Id);
        }

        var id = await admin.CreateAsync();
        await admin.TakeAsync(_workflows, id, "submit");
        _directory.Asked.Clear();

        var all = await AskAsync(admin, id);

        _directory.Asked.Order(StringComparer.Ordinal).ShouldBe(["content.article.read", "workflows.editorial.approve", "workflows.editorial.reject"]);
        (all.Items.Count, all.HasMore).ShouldBe((WorkflowPeople.MaxAssignable, true));
        all.Items.Select(user => user.Name).ShouldBe(editors.Append(admin.Principal.Id).Select(user => $"{user:N}@test.fluentcms.local").Order(StringComparer.OrdinalIgnoreCase).Take(50));
        var one = await AskAsync(admin, id, search: $" {editors[51]:N}@TEST ");
        (one.Items.ShouldHaveSingleItem().Id, one.HasMore).ShouldBe((editors[51], false));
        (await AskAsync(admin, id, search: "nobody")).Items.ShouldBeEmpty();
    }

    // Whoever is over the limit is not searched, so a client cannot take the answer for all there is.
    [Fact]
    public async Task ItSaysThatThereMayBeOthersWhenTheDirectoryGaveAsManyAsItWasAskedFor()
    {
        var admin = await _workflows.UserAsync("Super Admin");
        var name = $"{admin.Principal.Id:N}@";
        var id = await admin.CreateAsync();
        await admin.TakeAsync(_workflows, id, "submit");
        (await AskAsync(admin, id, search: name)).HasMore.ShouldBeFalse();

        _directory.IsFull = true;

        var answer = await AskAsync(admin, id, search: name);
        (answer.Items.ShouldHaveSingleItem().Id, answer.HasMore).ShouldBe((admin.Principal.Id, true));
    }

    [Fact]
    public async Task TheEndpointGivesIdsAndNamesAlone()
    {
        var editor = await _workflows.Host.CreateUserAsync("Editor", cancellationToken: Token);
        using var client = await _workflows.Host.AsUserAsync(editor);
        await _workflows.Host.CreateRoleAsync("reader", ["content.article.read", "workflows.editorial.submit"], Token);
        using var reader = await _workflows.ClientAsync("reader");
        var id = await (await _workflows.UserAsync("Author")).CreateAsync();
        var path = $"{Api}/entries/article/{id:D}/assignable?locale=en";

        var answer = await JsonAsync(await SendAsync(client, HttpMethod.Get, $"{path}&transition=submit&search={editor.Id:N}"), HttpStatusCode.OK);

        JsonNode.DeepEquals(answer, new JsonObject { ["items"] = new JsonArray(new JsonObject { ["id"] = editor.Id, ["name"] = editor.Email }), ["hasMore"] = false }).ShouldBeTrue(answer.ToJsonString());
        ((string)(await JsonAsync(await SendAsync(reader, HttpMethod.Get, path), HttpStatusCode.Forbidden))["code"]!).ShouldNotBeNull();
        // An empty transition is none: the stage the entry is at.
        var atStage = await JsonAsync(await SendAsync(client, HttpMethod.Get, $"{path}&search={editor.Id:N}"), HttpStatusCode.OK);
        JsonNode.DeepEquals(await JsonAsync(await SendAsync(client, HttpMethod.Get, $"{path}&transition=&search={editor.Id:N}"), HttpStatusCode.OK), atStage).ShouldBeTrue();
    }

    private static Task<WorkflowAssignable> AskAsync(TestActor actor, Guid id, string? transition = null, string type = "article", string? search = null) =>
        actor.RunAsync<IWorkflowService, WorkflowAssignable>(workflows => workflows.AssignableAsync(type, id, new WorkflowAssignableQuery { Transition = transition, Search = search }, cancellationToken: Token));
}
