using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Authorization;
using FluentCMS.Data.Tests.Query;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// IContentService.RequireUpdateAsync answers as an update of the entry would, and is a read (#4261).
public sealed class UpdateCheckTests
{
    private const string Allowed = "allowed";
    private const string Denied = nameof(ContentAccessDeniedException);
    private const string NotFound = nameof(EntryNotFoundException);

    private static readonly PermissionConstraints French = new() { Locales = ["fr"] };

    private static ContentDocument Titled(string title) => new() { ["title"] = title };

    private static Principal Key(Guid role, string scope, params (string Name, string Value)[] claims) =>
        new(PrincipalKind.ApiKey, Guid.CreateVersion7(), "key", new Dictionary<string, string>(claims.Select(claim => KeyValuePair.Create(claim.Name, claim.Value)))
        {
            [ClaimPrincipalRoles.Claim] = role.ToString(),
            [TokenScopes.Claim] = scope,
        });

    private static Task<string> CheckAsync(ServiceDatabase database, Principal principal, Guid id, string type = "article", LocaleOptions? options = null, string locale = "en", SiteId? site = null, Origin origin = Origin.Api) =>
        AnswerAsync(() => database.AsAsync(principal, async services =>
        {
            await services.GetRequiredService<IContentService>().RequireUpdateAsync(type, id, options, Token);
            return true;
        }, locale, site, origin));

    private static async Task<string> AnswerAsync(Func<Task> call)
    {
        try
        {
            await call();
            return Allowed;
        }
        catch (Exception exception) when (exception is ContentAccessDeniedException or EntryNotFoundException or ValidationException)
        {
            return exception.GetType().Name;
        }
    }

    // Each case asks first and then updates, so the entry the question was about is the one the update finds.
    [Fact]
    public async Task ItAnswersAsAnUpdateDoesAndLeavesTheEntryAsItIs()
    {
        using var database = new ServiceDatabase();
        Guid Role(string name, params (string, PermissionConstraints?)[] grants) => database.Database.AddRoleForTest(name, grants);

        var ann = AuthorRole(Guid.CreateVersion7());
        var reader = WithRole(Role("Reader", ("content.article.read", null)));
        var writer = WithRole(Role("Writer", ("content.article.read", null), ("content.article.update", null)));
        var french = WithRole(Role("French", ("content.article.read", null), ("content.article.update", French)));
        var own = WithRole(Role("Own", ("content.article.read", null), ("content.article.update", new PermissionConstraints { RowRule = BuiltInRoles.OwnEntriesRule })));
        var elsewhere = WithRole(Role("Elsewhere", ("content.article.read", null), ("content.article.update", new PermissionConstraints { Sites = [SiteB] })));
        var ofSiteB = WithRole(database.Database.AddRoleForTest("Of site B", QueryDatabase.SiteB, ("content.article.read", null), ("content.article.update", null)));
        var editor = BuiltInRoles.Editor;

        (string Name, Principal Principal, string Locale, SiteId Site, Origin Origin, string Expected)[] cases =
        [
            ("an editor", Editor, "en", SiteA, Origin.Api, Allowed),
            ("a role with the update", writer, "en", SiteA, Origin.Api, Allowed),
            ("a role with the update, in a locale it adds", writer, "fr", SiteA, Origin.Api, Allowed),
            ("a role without the update", reader, "en", SiteA, Origin.Api, Denied),
            ("no role", AuthorizationDatabase.User([], [TokenScopes.Management]), "en", SiteA, Origin.Api, Denied),
            ("an update in French, in English", french, "en", SiteA, Origin.Api, Denied),
            ("an update in French, in French", french, "fr", SiteA, Origin.Api, Allowed),
            ("an author, of an entry of another", ann, "en", SiteA, Origin.Api, NotFound),
            ("an update of own entries, of an entry of another", own, "en", SiteA, Origin.Api, NotFound),
            ("an editor in another site", Editor, "en", SiteB, Origin.Api, NotFound),
            ("a grant for another site", elsewhere, "en", SiteA, Origin.Api, Denied),
            ("a grant for another site, there", elsewhere, "en", SiteB, Origin.Api, NotFound),
            ("a role of another site", ofSiteB, "en", SiteA, Origin.Api, Denied),
            ("a management key", Key(editor, TokenScopes.Management), "en", SiteA, Origin.Api, Allowed),
            ("a delivery key", Key(editor, TokenScopes.Delivery), "en", SiteA, Origin.Api, Denied),
            ("a preview key", Key(editor, TokenScopes.Preview), "en", SiteA, Origin.Api, Denied),
            ("a key of the type", Key(editor, TokenScopes.Management, (CmsClaimTypes.Types, "article")), "en", SiteA, Origin.Api, Allowed),
            ("a key of another type", Key(editor, TokenScopes.Management, (CmsClaimTypes.Types, "author")), "en", SiteA, Origin.Api, Denied),
            ("a key of another site", Key(editor, TokenScopes.Management, (CmsClaimTypes.Sites, SiteB.Value.ToString())), "en", SiteA, Origin.Api, Denied),
            ("an MCP token on the API", Key(editor, TokenScopes.Mcp), "en", SiteA, Origin.Api, Denied),
            ("an MCP token on MCP", Key(editor, TokenScopes.Mcp), "en", SiteA, Origin.Mcp, Allowed),
            ("a visitor", Principal.Anonymous, "en", SiteA, Origin.Api, Denied),
            ("the system", Principal.System, "en", SiteA, Origin.Job, Allowed),
        ];

        // A slug is made of the title, and no two entries have the same.
        foreach (var (name, principal, locale, site, origin, expected) in cases)
        {
            var title = $"Case {Array.FindIndex(cases, one => one.Name == name)}";
            var id = IdOf(await database.CreateAsync(Editor, Titled(title)));
            var before = database.Footprint();

            (await CheckAsync(database, principal, id, locale: locale, site: site, origin: origin)).ShouldBe(expected, name);
            (await CheckAsync(database, principal, id, options: new LocaleOptions { Locale = locale }, locale: "fr-CA", site: site, origin: origin)).ShouldBe(expected, name);
            (await CheckAsync(database, principal, Guid.CreateVersion7(), locale: locale, site: site, origin: origin)).ShouldBe(expected == Allowed ? NotFound : expected, name);

            database.Footprint().ShouldBe(before, name);
            (await AnswerAsync(() => database.AsAsync(principal, services => services.GetRequiredService<IContentService>().PatchAsync("article", id, Titled($"{title} changed"), locale == "en" ? 1 : 0, Token), locale, site, origin))).ShouldBe(expected, name);
        }

        var mine = IdOf(await database.CreateAsync(ann, Titled("Mine")));
        (await CheckAsync(database, ann, mine)).ShouldBe(Allowed);
        await Should.NotThrowAsync(() => database.PatchAsync(ann, mine, Titled("Changed"), 1));
    }

    [Fact]
    public async Task AnEntryInTheTrashOrOfAnotherTypeAndAnUnknownTypeOrLocaleAreRefusedAsAnUpdateRefusesThem()
    {
        using var database = new ServiceDatabase();
        var id = IdOf(await database.CreateAsync(Editor, Titled("Hello")));
        var trashed = IdOf(await database.CreateAsync(Editor, Titled("Gone")));
        await database.DeleteAsync(Editor, trashed);

        foreach (var (entry, type, locale, expected) in new[]
        {
            (trashed, "article", "en", NotFound),
            (id, "author", "en", NotFound),
            (id, "missing", "en", nameof(ValidationException)),
            (id, "article", "de", nameof(ValidationException)),
            (id, "article", "all", nameof(ValidationException)),
        })
        {
            (await CheckAsync(database, Editor, entry, type, new LocaleOptions { Locale = locale })).ShouldBe(expected, $"{type} {locale}");
            (await AnswerAsync(() => database.PatchAsync(Editor, entry, new ContentDocument { [type == "author" ? "name" : "title"] = "Changed" }, 1, type, locale))).ShouldBe(expected, $"{type} {locale}");
        }
    }

    // The question is of the entry, and a field the grant withholds is refused by the update that names it.
    [Fact]
    public async Task AGrantOfSomeFieldsIsAllowedWhateverTheUpdateNames()
    {
        using var database = new ServiceDatabase();
        var id = IdOf(await database.CreateAsync(Editor, Titled("Hello")));
        var counter = WithRole(database.Database.AddRoleForTest("Counter", ("content.article.read", null), ("content.article.update", new PermissionConstraints { Fields = ["views"] })));

        (await CheckAsync(database, counter, id)).ShouldBe(Allowed);

        var refused = await Should.ThrowAsync<ValidationException>(() => database.PatchAsync(counter, id, Titled("Changed"), 1));
        refused.Errors.ShouldHaveSingleItem().Path.ShouldBe("title");
        (await AnswerAsync(() => database.PatchAsync(counter, id, new ContentDocument { ["views"] = 5L }, 1))).ShouldBe(Allowed);
    }

    // Its one row has no locale, and the grants are those of the locale asked about.
    [Fact]
    public async Task AnEntryOfATypeThatIsNotLocalizedIsAskedAboutInTheLocaleOfTheRequest()
    {
        using var database = new ServiceDatabase();
        var french = WithRole(database.Database.AddRoleForTest("French", ("content.author.read", null), ("content.author.update", French)));
        var readsFrench = WithRole(database.Database.AddRoleForTest("Reads French", ("content.author.read", French), ("content.author.update", null)));
        var id = IdOf(await database.CreateAsync(Editor, new ContentDocument { ["name"] = "Ann" }, "author"));

        (await CheckAsync(database, french, id, "author", locale: "fr")).ShouldBe(Allowed);
        (await CheckAsync(database, french, id, "author")).ShouldBe(Denied);
        (await CheckAsync(database, readsFrench, id, "author", locale: "fr")).ShouldBe(Allowed);
        (await CheckAsync(database, readsFrench, id, "author")).ShouldBe(NotFound);

        (await AnswerAsync(() => database.PatchAsync(french, id, new ContentDocument { ["name"] = "Anna" }, 1, "author"))).ShouldBe(Denied);
        (await AnswerAsync(() => database.PatchAsync(french, id, new ContentDocument { ["name"] = "Anna" }, 1, "author", "fr"))).ShouldBe(Allowed);
    }

    // A read of the draft in any locale of the entry is enough, by the grants of that locale. So a French row that the principal
    // may not read is answered as none is, and where nothing of the entry is read, the question does not say that it is there.
    [Theory]
    [InlineData(true, false, "fr")]
    [InlineData(true, true, "en")]
    [InlineData(true, true, "en", "fr")]
    [InlineData(false, false, "fr")]
    [InlineData(false, true, "en")]
    [InlineData(false, true, "en", "fr")]
    public async Task ALocaleTheEntryLacksOrThePrincipalMayNotReadIsAskedAboutByTheReadOfAnother(bool ownEntries, bool readsEnglish, params string[] reads)
    {
        using var database = new ServiceDatabase();
        var inEnglish = IdOf(await database.CreateAsync(Editor, Titled("Hello")));
        var inBoth = IdOf(await database.CreateAsync(Editor, Titled("Good day")));
        await database.PatchAsync(Editor, inBoth, Titled("Bonjour"), 0, locale: "fr");
        var read = new PermissionConstraints { RowRule = ownEntries ? BuiltInRoles.OwnEntriesRule : null, Locales = reads };
        var principal = WithRole(database.Database.AddRoleForTest("Translator", ("content.article.read", read), ("content.article.update", French)), Editor.Id);

        foreach (var (id, hasFrench) in new[] { (inEnglish, false), (inBoth, true) })
        {
            var expected = readsEnglish || hasFrench ? Allowed : NotFound;
            (await AnswerAsync(() => database.GetAsync(principal, id))).ShouldBe(readsEnglish ? Allowed : nameof(ValidationException));
            (await CheckAsync(database, principal, id, locale: "fr")).ShouldBe(expected, $"French: {hasFrench}");
            (await AnswerAsync(() => database.PatchAsync(principal, id, Titled($"Salut {hasFrench}"), hasFrench ? 1 : 0, locale: "fr"))).ShouldBe(Allowed, $"French: {hasFrench}");
        }

        (await CheckAsync(database, principal, Guid.CreateVersion7(), locale: "fr")).ShouldBe(NotFound);
    }

    // A row in a locale the principal reads is not its own, so neither the question nor a read finds the entry.
    [Fact]
    public async Task ALocaleTheEntryLacksIsNotFoundWhereTheReadOfTheOneItHasExcludesTheEntry()
    {
        using var database = new ServiceDatabase();
        var id = IdOf(await database.CreateAsync(Editor, Titled("Hello")));
        var read = new PermissionConstraints { RowRule = BuiltInRoles.OwnEntriesRule, Locales = ["en"] };
        var other = WithRole(database.Database.AddRoleForTest("Other", ("content.article.read", read), ("content.article.update", French)));
        var ownUpdate = WithRole(database.Database.AddRoleForTest("Own update", ("content.article.read", null), ("content.article.update", new PermissionConstraints { RowRule = BuiltInRoles.OwnEntriesRule, Locales = ["fr"] })));

        (await database.GetAsync(other, id)).ShouldBeNull();
        (await CheckAsync(database, other, id, locale: "fr")).ShouldBe(NotFound);
        (await CheckAsync(database, ownUpdate, id, locale: "fr")).ShouldBe(NotFound);
        (await AnswerAsync(() => database.PatchAsync(ownUpdate, id, Titled("Bonjour"), 0, locale: "fr"))).ShouldBe(NotFound);
    }

    // Both could be written blind, and the version conflict of a wrong guess would say that they are there; the question does not.
    [Fact]
    public async Task AnEntryThePrincipalMayNotReadIsNotFoundWhetherOrNotItIsThere()
    {
        using var database = new ServiceDatabase();
        var id = IdOf(await database.CreateAsync(Editor, Titled("Hello")));
        var blind = WithRole(database.Database.AddRoleForTest("Blind", ("content.article.update", null)));
        var ownReader = WithRole(database.Database.AddRoleForTest("Own reader", ("content.article.read", new PermissionConstraints { RowRule = BuiltInRoles.OwnEntriesRule }), ("content.article.update", null)));

        foreach (var principal in new[] { blind, ownReader })
        {
            (await CheckAsync(database, principal, id)).ShouldBe(NotFound);
            (await CheckAsync(database, principal, Guid.CreateVersion7())).ShouldBe(NotFound);
        }

        await Should.NotThrowAsync(() => database.PatchAsync(blind, id, Titled("Changed"), 1));
    }

    // The holder has the row of the entry, and on SQLite the one write lock of the database.
    [Fact]
    public async Task ItAnswersWhileAnotherTransactionHoldsTheEntry()
    {
        using var database = new ServiceDatabase(cms => cms.Services.Configure<ContentWriteOptions>(options => options.LockTimeout = TimeSpan.FromSeconds(1)));
        var id = IdOf(await database.CreateAsync(Editor, Titled("Hello")));
        var own = WithRole(database.Database.AddRoleForTest("Own", ("content.article.read", null), ("content.article.update", new PermissionConstraints { RowRule = BuiltInRoles.OwnEntriesRule })));

        using var scope = database.Database.NewScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        await using (await context.Database.BeginTransactionAsync(Token))
        {
            await context.Documents.Where(document => document.DocumentId == id)
                .ExecuteUpdateAsync(set => set.SetProperty(document => document.DraftVersion, document => document.DraftVersion), Token);

            (await CheckAsync(database, Editor, id).WaitAsync(RowLocks.Limit, Token)).ShouldBe(Allowed);
            (await CheckAsync(database, own, id).WaitAsync(RowLocks.Limit, Token)).ShouldBe(NotFound);
            await Should.ThrowAsync<EntryBusyException>(() => database.PatchAsync(Editor, id, Titled("Changed"), 1).WaitAsync(RowLocks.Limit, Token));
        }
    }
}
