using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Jobs;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// The autosave of ADR 0015 on the database of the run: its key and its stamp under concurrency, what a read leaves out, and
// what removes it. The endpoint tests cover the rest.
public class AutosaveTests : IDisposable
{
    private static readonly SchemaModel Model = SampleSchema.NewBuilder()
        .AddComponent("seo", component => component
            .Field("metaTitle", "text")
            .Field("internal", "text", field => field.Hidden()))
        .AddCollection("article", type => type
            .Localized()
            .Field("title", "text", field => field.Required().Localizable().FormerNames("heading"))
            .Field("subtitle", "text", field => field.Localizable())
            .Field("body", "richText", field => field.Localizable())
            .Field("seo", "component", field => field.Setting(FieldSettings.Component, "seo"))
            .Field("stamp", "text", field => field.IsReadOnly())
            .Field("secret", "text", field => field.Hidden()))
        .AddCollection("tag", type => type.Scope(ContentScope.Global).Field("name", "text"))
        .Build();

    private readonly ServiceDatabase _database = new(schema: Model);

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    // An autosave goes with its user, so the user is a row.
    private Principal User(Guid? role = null)
    {
        var id = Guid.CreateVersion7();
        _database.Read(context =>
        {
            var name = id.ToString("N");
            context.Add(new CmsUser { Id = id, UserName = name, NormalizedUserName = name.ToUpperInvariant(), Email = $"{name}@example.com", NormalizedEmail = $"{name}@example.com".ToUpperInvariant() });
            return context.SaveChanges();
        });
        return WithRole(role ?? BuiltInRoles.Editor, id);
    }

    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private Task<AutosaveInfo> SetAsync(Principal user, Guid? id, string fields, string tag = ContentService.NoAutosaveTag, string type = "article", SiteId? site = null) =>
        _database.AsAsync(user, services => services.GetRequiredService<ContentService>().SetAutosaveAsync(type, id, 1, Json(fields), tag, Token), site: site);

    private Task<AutosaveInfo?> GetAsync(Principal user, Guid? id, string type = "article", SiteId? site = null) =>
        _database.AsAsync(user, services => services.GetRequiredService<ContentService>().GetAutosaveAsync(type, id, Token), site: site);

    private async Task<string?> FieldsAsync(Principal user, Guid id) => (await GetAsync(user, id))?.Fields!.ToJsonString();

    private async Task<Guid> ArticleAsync() => IdOf(await _database.CreateAsync(Editor, new() { ["title"] = "Saved" }));

    private int Count() => _database.Read(context => context.Set<AutosaveRow>().Count());

    private void Store(Guid id, string fields) =>
        _database.Read(context => context.Set<AutosaveRow>().Where(row => row.EntryId == id).ExecuteUpdate(set => set.SetProperty(row => row.Fields, fields)));

    private async Task PruneAsync()
    {
        using var scope = _database.Database.NewScope();
        var context = new OperationContext(Principal.System, Origin.Job, SiteA, "en", null, "test", DateTimeOffset.UtcNow);
        await scope.ServiceProvider.GetRequiredService<AutosavePruneJob>().ExecuteAsync(new AutosavePrunePayload(), new JobContext(Guid.NewGuid(), AutosavePruneJob.Type, "default", 1, 3, context, Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfTwoWritesOnOneTagOnlyOneIsKept(bool first)
    {
        var user = User();
        var id = await ArticleAsync();
        var tag = first ? ContentService.NoAutosaveTag : (await SetAsync(user, id, """{"title":"Start"}""")).Tag;

        var writes = await Task.WhenAll(Enumerable.Range(0, 4).Select(async index =>
        {
            try
            {
                return (Index: index, Tag: (string?)(await SetAsync(user, id, $$"""{"title":"{{index}}"}""", tag)).Tag);
            }
            catch (ValidationException refused)
            {
                refused.Errors.ShouldHaveSingleItem().Code.ShouldBe(ApiErrorCodes.VersionConflict);
                return (Index: index, Tag: null);
            }
        }));

        var kept = writes.Where(write => write.Tag is not null).ShouldHaveSingleItem();
        (await GetAsync(user, id))!.Tag.ShouldBe(kept.Tag);
        (await FieldsAsync(user, id)).ShouldBe($$"""{"title":"{{kept.Index}}"}""");
        Count().ShouldBe(1);
    }

    [Fact]
    public async Task AnEntryNotCreatedYetHasOneForEachUser()
    {
        var user = User();

        await SetAsync(user, null, """{"title":"New"}""");

        (await GetAsync(user, null))!.Fields!.ToJsonString().ShouldBe("""{"title":"New"}""");
        (await GetAsync(User(), null)).ShouldBeNull();
        _database.Footprint().ShouldBe("0,0,0,0,0");
    }

    // An autosave checks no value, and its column is plain text that holds the escape, so PostgreSQL keeps the character
    // here too. The save of what was typed is what refuses it, and the autosave stays.
    [Fact]
    public async Task TheCharacterU0000IsKeptOnEveryProviderAndRefusedByTheSave()
    {
        var user = User();
        var id = await ArticleAsync();

        await SetAsync(user, id, """{"title":"a\u0000b"}""");

        (await GetAsync(user, id))!.Fields!["title"]!.GetValue<string>().ShouldBe("a\0b");
        var refused = await Should.ThrowAsync<ValidationException>(() => _database.PatchAsync(user, id, new() { ["title"] = "a\0b" }, 1));
        var error = refused.Errors.ShouldHaveSingleItem();
        (error.Path, error.Code).ShouldBe(("title", ValidationErrorCodes.InvalidValue));
        (await GetAsync(user, id))!.Fields!["title"]!.GetValue<string>().ShouldBe("a\0b");
    }

    [Fact]
    public async Task OnlyFieldsTheUserMayWriteAreKept()
    {
        var role = _database.Database.AddRoleForTest("Titles", ("content.article.read", null), ("content.article.update", new PermissionConstraints { Fields = ["title"] }));
        var id = await ArticleAsync();
        const string sent = """{"title":"T","subtitle":"S","stamp":"X","secret":"X","gone":"X"}""";
        var limited = User(role);
        var editor = User();

        await SetAsync(limited, id, sent);
        await SetAsync(editor, id, sent);

        (await FieldsAsync(limited, id)).ShouldBe("""{"title":"T"}""");
        (await FieldsAsync(editor, id)).ShouldBe("""{"title":"T","subtitle":"S"}""");
    }

    [Fact]
    public async Task AReadLeavesOutWhatTheUserMayNoLongerRead()
    {
        var role = _database.Database.AddRoleForTest("Reads", ("content.article.read", new PermissionConstraints { Fields = ["title"] }), ("content.article.update", null));
        var id = await ArticleAsync();
        var user = User();
        await SetAsync(user, id, """{"title":"T","subtitle":"S"}""");

        var changed = WithRole(role, user.Id);
        (await FieldsAsync(changed, id)).ShouldBe("""{"title":"T"}""");

        var own = _database.Database.AddRoleForTest("Own", ("content.article.read", null), ("content.article.update", new PermissionConstraints { RowRule = BuiltInRoles.OwnEntriesRule }));
        await Should.ThrowAsync<EntryNotFoundException>(() => GetAsync(WithRole(own, user.Id), id));
        await Should.ThrowAsync<EntryNotFoundException>(() => SetAsync(WithRole(own, user.Id), id, "{}"));
    }

    [Fact]
    public async Task AStoredAutosaveIsReadUnderTheNamesOfNowAndWithoutWhatIsHiddenOrUnsafe()
    {
        var id = await ArticleAsync();
        var user = User();
        await SetAsync(user, id, "{}");
        Store(id, """
            {"heading":"Renamed","gone":1,"secret":"X","seo":{"metaTitle":"M","internal":"X","gone":1},
             "body":{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Click","marks":[{"type":"link","attrs":{"href":"javascript:alert(1)"}}]}]}]}}
            """);

        (await FieldsAsync(user, id)).ShouldBe(
            """{"title":"Renamed","body":{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Click"}]}]},"seo":{"metaTitle":"M"}}""");

        // Nothing checked the shapes of what is kept, so a read takes any.
        const string odd = """{"title":[1],"body":[{"type":1}],"seo":"text"}""";
        Store(id, odd);
        (await FieldsAsync(user, id)).ShouldBe(odd);
        Store(id, """{"title":{"a":1},"body":{"type":[],"content":{"marks":1}},"seo":[1,{"metaTitle":2,"internal":3}]}""");
        (await FieldsAsync(user, id)).ShouldBe("""{"title":{"a":1},"body":{"type":[],"content":{"marks":1}},"seo":[1,{"metaTitle":2}]}""");
    }

    // A type every site shares has one entry, and an autosave of it in each site it was typed in.
    [Fact]
    public async Task AnAutosaveIsOfTheSiteOfTheRequest()
    {
        var user = User();
        var id = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Shared" }, "tag"));

        await SetAsync(user, id, """{"name":"A"}""", type: "tag");
        (await GetAsync(user, id, "tag", SiteB)).ShouldBeNull();
        await SetAsync(user, id, """{"name":"B"}""", type: "tag", site: SiteB);

        (await GetAsync(user, id, "tag"))!.Fields!["name"]!.GetValue<string>().ShouldBe("A");
        Count().ShouldBe(2);
    }

    [Fact]
    public async Task TheTrashKeepsAnAutosaveAndAPurgeRemovesIt()
    {
        var user = User();
        var id = await ArticleAsync();
        var other = await ArticleAsync();
        await SetAsync(user, id, """{"title":"Kept"}""");
        await SetAsync(user, other, """{"title":"Other"}""");
        await SetAsync(user, null, """{"title":"New"}""");

        await _database.DeleteAsync(Editor, id);
        await Should.ThrowAsync<EntryNotFoundException>(() => GetAsync(user, id));
        await _database.RestoreAsync(Editor, id);
        (await FieldsAsync(user, id)).ShouldBe("""{"title":"Kept"}""");

        await _database.DeleteAsync(Editor, id);
        await _database.PurgeAsync(WithRole(_database.Database.AddRoleForTest("Purger", ("content.article.purge", null))), id);

        _database.Read(context => context.Set<AutosaveRow>().Any(row => row.EntryId == id)).ShouldBeFalse();
        Count().ShouldBe(2);
    }

    [Fact]
    public async Task AnAutosaveGoesWithItsUserAndWithItsSite()
    {
        var (gone, stays) = (User(), User());
        await SetAsync(gone, null, "{}");
        await SetAsync(stays, null, "{}");
        await SetAsync(stays, null, "{}", site: SiteB);

        _database.Read(context => context.Set<CmsUser>().Where(user => user.Id == gone.Id).ExecuteDelete()).ShouldBe(1);
        Count().ShouldBe(2);

        _database.Read(context => context.Set<Site>().Where(site => site.Id == SiteB.Value).ExecuteDelete()).ShouldBe(1);
        _database.Read(context => context.Set<AutosaveRow>().Select(row => row.SiteId).ToList()).ShouldBe([SiteA.Value]);

        // The caches of this instance still have the site.
        var refused = await Should.ThrowAsync<ValidationException>(() => SetAsync(stays, null, "{}", site: SiteB));
        refused.Errors.ShouldHaveSingleItem().Code.ShouldBe(SiteErrorCodes.SiteNotFound);
    }

    [Fact]
    public async Task OfTwoRemovalsOnOneTagBothAreDone()
    {
        var user = User();
        var tag = (await SetAsync(user, null, "{}")).Tag;

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _database.AsAsync(user, async services =>
        {
            await services.GetRequiredService<ContentService>().RemoveAutosaveAsync("article", null, tag, Token);
            return true;
        })));

        Count().ShouldBe(0);
    }

    [Fact]
    public async Task ThePruneRemovesOnlyWhatWasNotWrittenWithinTheRetention()
    {
        var (old, recent) = (User(), User());
        await SetAsync(old, null, "{}");
        await SetAsync(recent, null, "{}");
        void WrittenAt(Principal user, int days) => _database.Read(context => context.Set<AutosaveRow>()
            .Where(row => row.UserId == user.Id).ExecuteUpdate(set => set.SetProperty(row => row.UpdatedAt, DateTimeOffset.UtcNow.AddDays(-days))));
        WrittenAt(old, 31);
        WrittenAt(recent, 29);

        await PruneAsync();

        (await GetAsync(old, null)).ShouldBeNull();
        (await GetAsync(recent, null)).ShouldNotBeNull();
    }
}
