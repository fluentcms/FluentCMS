using System.Net;
using System.Text.Json.Nodes;
using FluentCMS.Core.Content;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Management;

// ADR 0015: what a user typed and has not saved is kept beside the entry, for that user alone.
public sealed class AutosaveEndpointsTests(ManagementFixture fixture) : IClassFixture<ManagementFixture>
{
    private const string None = "\"0\"";

    private static string Body(int baseVersion, string fields) => $$"""{ "baseVersion": {{baseVersion}}, "fields": {{fields}} }""";

    private static Task<ApiResponse> PutAsync(HttpClient client, string path, int baseVersion, string fields, string? ifMatch = None) =>
        ManagementFixture.SendAsync(client, HttpMethod.Put, $"{path}/autosave", Body(baseVersion, fields), ifMatch);

    private static Task<ApiResponse> GetAsync(HttpClient client, string path) => ManagementFixture.SendAsync(client, HttpMethod.Get, $"{path}/autosave");

    private static Task<ApiResponse> DeleteAsync(HttpClient client, string path, string? ifMatch) =>
        ManagementFixture.SendAsync(client, HttpMethod.Delete, $"{path}/autosave", ifMatch: ifMatch);

    private static void ShouldBe(ApiResponse response, HttpStatusCode status, string code)
    {
        response.Status.ShouldBe(status, response.Body?.ToJsonString());
        response.Json["code"]!.GetValue<string>().ShouldBe(code);
    }

    [Fact]
    public async Task AnAutosaveIsWrittenReadReplacedAndRemovedAndLeavesTheEntryAlone()
    {
        var path = $"page/{await fixture.CreatePageAsync("Saved", "news")}";
        var before = await fixture.GetAsync(path);
        (await GetAsync(fixture.Editor, path)).Status.ShouldBe(HttpStatusCode.NoContent);

        var first = await PutAsync(fixture.Editor, path, 1, """{ "title": "Typ" }""");
        first.Status.ShouldBe(HttpStatusCode.OK, first.Body?.ToJsonString());
        first.Json.AsObject().Select(property => property.Key).ShouldBe(["baseVersion", "currentVersion", "updatedAt"]);
        (first.Json["baseVersion"]!.GetValue<int>(), first.Json["currentVersion"]!.GetValue<int>()).ShouldBe((1, 1));

        // A field the user emptied is kept as empty, and the values are not checked: a title is required.
        var second = await PutAsync(fixture.Editor, path, 1, """{ "title": "", "section": null, "owner": "unfinished" }""", first.ETag);
        second.Status.ShouldBe(HttpStatusCode.OK, second.Body?.ToJsonString());
        second.ETag.ShouldNotBe(first.ETag);

        var read = await GetAsync(fixture.Editor, path);
        read.Status.ShouldBe(HttpStatusCode.OK);
        read.ETag.ShouldBe(second.ETag);
        JsonNode.DeepEquals(read.Json["fields"], JsonNode.Parse("""{ "title": "", "section": null, "owner": "unfinished" }""")).ShouldBeTrue(read.Json.ToJsonString());

        var after = await fixture.GetAsync(path);
        after.ETag.ShouldBe(before.ETag);
        JsonNode.DeepEquals(after.Json, before.Json).ShouldBeTrue();
        (await fixture.GetAsync($"{path}/versions")).Json["items"]!.AsArray().Count.ShouldBe(1);

        (await DeleteAsync(fixture.Editor, path, read.ETag)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await GetAsync(fixture.Editor, path)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await DeleteAsync(fixture.Editor, path, read.ETag)).Status.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AWriteOrARemovalOnAnotherTagIsRefusedAndOverwritesNothing()
    {
        var path = $"page/{await fixture.CreatePageAsync("Two tabs")}";
        var first = await PutAsync(fixture.Editor, path, 1, """{ "title": "One" }""");
        var second = await PutAsync(fixture.Editor, path, 1, """{ "title": "Two" }""", first.ETag);

        ShouldBe(await PutAsync(fixture.Editor, path, 1, """{ "title": "Stale" }"""), HttpStatusCode.PreconditionFailed, "FCMS3105");
        ShouldBe(await PutAsync(fixture.Editor, path, 1, """{ "title": "Stale" }""", first.ETag), HttpStatusCode.PreconditionFailed, "FCMS3105");
        ShouldBe(await DeleteAsync(fixture.Editor, path, first.ETag), HttpStatusCode.PreconditionFailed, "FCMS3105");
        ShouldBe(await PutAsync(fixture.Editor, path, 1, """{ "title": "Blind" }""", null), HttpStatusCode.PreconditionRequired, "FCMS3130");
        ShouldBe(await DeleteAsync(fixture.Editor, path, null), HttpStatusCode.PreconditionRequired, "FCMS3130");
        ShouldBe(await PutAsync(fixture.Editor, path, 1, """{ "title": "Any" }""", "*"), HttpStatusCode.BadRequest, "FCMS3131");
        (await GetAsync(fixture.Editor, path)).Json["fields"]!["title"]!.GetValue<string>().ShouldBe("Two");

        // Neither the tag of a removed autosave nor "0" beside a new one is taken for the row that is there.
        (await DeleteAsync(fixture.Editor, path, second.ETag)).Status.ShouldBe(HttpStatusCode.NoContent);
        ShouldBe(await PutAsync(fixture.Editor, path, 1, """{ "title": "Gone" }""", second.ETag), HttpStatusCode.PreconditionFailed, "FCMS3105");
    }

    [Fact]
    public async Task ASaveOfAnotherEditorRefusesNothingAndShowsInTheAnswer()
    {
        var path = $"page/{await fixture.CreatePageAsync("Shared")}";
        var first = await PutAsync(fixture.Editor, path, 1, """{ "title": "Mine" }""");
        (await fixture.PatchAsync(path, """{ "title": "Theirs" }""", "\"1\"")).Status.ShouldBe(HttpStatusCode.OK);

        var second = await PutAsync(fixture.Editor, path, 1, """{ "title": "Mine too" }""", first.ETag);

        second.Status.ShouldBe(HttpStatusCode.OK);
        (second.Json["baseVersion"]!.GetValue<int>(), second.Json["currentVersion"]!.GetValue<int>()).ShouldBe((1, 2));
        (await fixture.GetAsync(path)).Json["title"]!.GetValue<string>().ShouldBe("Theirs");
    }

    [Fact]
    public async Task ANewEntryAndEachLocaleHaveAnAutosaveOfTheirOwn()
    {
        using var editor = await fixture.ClientForAsync("Editor");
        var path = $"page/{await fixture.CreatePageAsync("English")}";

        var created = await PutAsync(editor, "page", 0, """{ "title": "New" }""");
        created.Status.ShouldBe(HttpStatusCode.OK, created.Body?.ToJsonString());
        created.Json["currentVersion"]!.GetValue<int>().ShouldBe(0);
        (await PutAsync(editor, path, 1, """{ "title": "In English" }""")).Status.ShouldBe(HttpStatusCode.OK);
        var french = await ManagementFixture.SendAsync(editor, HttpMethod.Put, $"{path}/autosave?locale=fr", Body(0, """{ "title": "En français" }"""), None);
        french.Json["currentVersion"]!.GetValue<int>().ShouldBe(0);

        async Task<string> TitleAsync(string at) => (await ManagementFixture.SendAsync(editor, HttpMethod.Get, at)).Json["fields"]!["title"]!.GetValue<string>();
        (await TitleAsync("page/autosave")).ShouldBe("New");
        (await TitleAsync($"{path}/autosave")).ShouldBe("In English");
        (await TitleAsync($"{path}/autosave?locale=fr")).ShouldBe("En français");
        (await ManagementFixture.SendAsync(editor, HttpMethod.Get, "page/autosave?locale=fr")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await GetAsync(editor, "person")).Status.ShouldBe(HttpStatusCode.NoContent);

        (await DeleteAsync(editor, "page", created.ETag)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await GetAsync(editor, "page")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await TitleAsync($"{path}/autosave")).ShouldBe("In English");
    }

    [Fact]
    public async Task NobodyReadsTheAutosaveOfAnotherUser()
    {
        using var admin = await fixture.ClientForAsync("Super Admin");
        var path = $"page/{await fixture.CreatePageAsync("Private")}";
        var mine = await PutAsync(fixture.Editor, path, 1, """{ "title": "Private text" }""");

        (await GetAsync(admin, path)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await DeleteAsync(admin, path, mine.ETag)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await PutAsync(admin, path, 1, """{ "title": "Of the administrator" }""")).Status.ShouldBe(HttpStatusCode.OK);

        (await GetAsync(fixture.Editor, path)).Json["fields"]!["title"]!.GetValue<string>().ShouldBe("Private text");
    }

    [Fact]
    public async Task OnlyAUserWhoMayWriteTheEntryHasOne()
    {
        var path = $"page/{await fixture.CreatePageAsync("Guarded")}";
        using var key = fixture.Host.AsKey(await fixture.Host.CreateApiKeyAsync(ApiKeyClass.Management, "Editor", cancellationToken: TestContext.Current.CancellationToken));
        using var reader = await fixture.ClientWithAsync("content.page.read");
        using var creator = await fixture.ClientWithAsync("content.page.read", "content.page.create");
        using var stranger = await fixture.ClientWithAsync("content.person.read", "content.person.update");

        foreach (var client in new[] { key, reader })
        {
            (await PutAsync(client, path, 1, """{ "title": "No" }""")).Status.ShouldBe(HttpStatusCode.Forbidden);
            (await GetAsync(client, path)).Status.ShouldBe(HttpStatusCode.Forbidden);
            (await PutAsync(client, "page", 0, """{ "title": "No" }""")).Status.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await DeleteAsync(key, path, None)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await PutAsync(creator, path, 1, """{ "title": "No" }""")).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await PutAsync(creator, "page", 0, """{ "title": "Yes" }""")).Status.ShouldBe(HttpStatusCode.OK);
        (await GetAsync(stranger, path)).Status.ShouldBe(HttpStatusCode.NotFound);

        (await PutAsync(fixture.Editor, $"page/{Guid.NewGuid()}", 1, """{ "title": "No" }""")).Status.ShouldBe(HttpStatusCode.NotFound);
        (await PutAsync(fixture.Editor, "nothing", 0, "{}")).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AFieldTheTypeDoesNotHaveIsLeftOutAndABodyThatIsNotAnAutosaveIsRefused()
    {
        var path = $"page/{await fixture.CreatePageAsync("Body")}";

        (await PutAsync(fixture.Editor, path, 1, """{ "title": "Kept", "nothing": 1, "version": 7 }""")).Status.ShouldBe(HttpStatusCode.OK);
        (await GetAsync(fixture.Editor, path)).Json["fields"]!.ToJsonString().ShouldBe("""{"title":"Kept"}""");

        foreach (var (json, wrong) in new[]
        {
            ("""{ "fields": {} }""", "baseVersion"),
            ("""{ "baseVersion": -1, "fields": {} }""", "baseVersion"),
            ("""{ "baseVersion": 1 }""", "fields"),
            ("""{ "baseVersion": 1, "fields": [] }""", "fields"),
            ("""{ "baseVersion": 1, "fields": {}, "title": "x" }""", "title"),
        })
        {
            var refused = await ManagementFixture.SendAsync(fixture.Editor, HttpMethod.Put, $"{path}/autosave", json, None);
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, json);
            refused.Json["errors"]![0]!["path"]!.GetValue<string>().ShouldBe(wrong);
        }
    }

    // What PostgreSQL's JSON refuses is kept, and half a surrogate pair, which no answer could write back, is refused.
    [Fact]
    public async Task TextNoValidationHasSeenIsKeptOrRefused()
    {
        var path = $"page/{await fixture.CreatePageAsync("Odd text")}";

        (await PutAsync(fixture.Editor, path, 1, """{ "title": "a\u0000b" }""")).Status.ShouldBe(HttpStatusCode.OK);
        (await GetAsync(fixture.Editor, path)).Json["fields"]!["title"]!.GetValue<string>().ShouldBe("a\0b");

        var refused = await PutAsync(fixture.Editor, path, 1, """{ "title": "a\ud800" }""");
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body?.ToJsonString());
        refused.Json["errors"]![0]!["path"]!.GetValue<string>().ShouldBe("fields");
    }

    [Fact]
    public async Task AHostThatTurnsAutosaveOffAnswersItsCode()
    {
        await using var host = new FluentCmsTestHost()
            .WithContentTypes<Page, Person>()
            .Configure(cms => cms.Services.Configure<ContentWriteOptions>(options => options.Autosave = false));
        using var editor = await host.AsUserAsync(await host.CreateUserAsync("Editor", cancellationToken: TestContext.Current.CancellationToken));

        ShouldBe(await GetAsync(editor, "page"), HttpStatusCode.NotFound, "FCMS2415");
        ShouldBe(await PutAsync(editor, "page", 0, "{}"), HttpStatusCode.NotFound, "FCMS2415");
        ShouldBe(await DeleteAsync(editor, "page", None), HttpStatusCode.NotFound, "FCMS2415");
    }
}
