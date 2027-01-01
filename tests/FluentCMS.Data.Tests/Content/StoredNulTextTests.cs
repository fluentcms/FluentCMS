using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Hooks;
using FluentCMS.Publishing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// #4362: entries stored with a U+0000 before 1.5.0 refused it. PostgreSQL never held one.
public sealed class StoredNulTextTests : IDisposable
{
    private const string Text = "b\0x";

    private readonly ServiceDatabase _database;

    public StoredNulTextTests()
    {
        Assert.SkipWhen(TestProvider.IsPostgreSql, "PostgreSQL holds no U+0000.");
        _database = new ServiceDatabase();
    }

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACursorTheServerMadeOfItGoesOn(bool descending)
    {
        foreach (var title in new[] { "a", "b", "c" })
        {
            var id = IdOf(await _database.CreateAsync(Editor, new() { ["title"] = title }));
            if (title == "b")
            {
                StoreLocalized(id, "title");
            }
        }

        string[] order = ["a", Text, "c"];
        (await WalkAsync(descending, query => _database.QueryAsync(Editor, query))).ShouldBe(descending ? order.Reverse() : order);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACursorOfATypeDefinedAtRunTimeGoesOn(bool descending)
    {
        using var database = new RuntimeSchemaDatabase();
        await database.ApplyAsync(RuntimeSchemaDatabase.Page);
        foreach (var title in new[] { "a", "b", "c" })
        {
            var id = IdOf(await database.CreateAsync("page", $$"""{ "title": "{{title}}" }"""));
            if (title == "b")
            {
                var data = database.Data(id, locale: "en").Replace("\"b\"", "\"b\\u0000x\"", StringComparison.Ordinal);
                database.Database.Read(context => context.Rows(StorageNames.EntryLocale)
                    .Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id)
                    .ExecuteUpdate(set => set.SetProperty(row => EF.Property<string>(row, StorageNames.Data), data))).ShouldBe(1);
            }
        }

        string[] order = ["a", Text, "c"];
        (await WalkAsync(descending, query => database.ContentAsync(content => content.QueryAsync("page", query, Token)))).ShouldBe(descending ? order.Reverse() : order);
    }

    // The publish says what stands in its way, and neither the field nor its value.
    [Fact]
    public async Task APublishRefusedForAFieldTheCallerCannotReadSaysThatTheCharacterIsInOne()
    {
        var entry = await _database.CreateAsync(Editor, new() { ["title"] = "T" });
        StoreShared(IdOf(entry), "secret");

        var saved = await _database.PatchAsync(Editor, IdOf(entry), new() { ["title"] = "Changed" }, VersionOf(entry));
        var refused = await Should.ThrowAsync<ValidationException>(() => PublishAsync(IdOf(entry)));

        saved["title"].ShouldBe("Changed");
        var error = refused.Errors.ShouldHaveSingleItem();
        (error.Path, error.Code).ShouldBe(("", ValidationErrorCodes.InvalidValue));
        error.Message.ShouldContain("U+0000");
        error.Message.ShouldNotContain("secret");
    }

    [Fact]
    public async Task ASaveByOneWhoCanReadTheFieldIsRefusedWithItsPath()
    {
        var entry = await _database.CreateAsync(Editor, new() { ["title"] = "T" });
        StoreShared(IdOf(entry), "region");

        var refused = await Should.ThrowAsync<ValidationException>(() => _database.PatchAsync(Editor, IdOf(entry), new() { ["title"] = "Changed" }, VersionOf(entry)));

        refused.Errors.ShouldHaveSingleItem().Path.ShouldBe("region");
    }

    // The hook of docs/content-migrations.md, where a hidden field is one that no client can repair.
    [Fact]
    public async Task AHookRemovesItFromEveryTextFieldAHiddenOneIncluded()
    {
        using var database = new ServiceDatabase(cms => cms.Services.AddSingleton<IBeforeValidateHook<ContentDocument>, NullCharacters>());
        var id = IdOf(await database.CreateAsync(Editor, new() { ["title"] = "T" }));
        Store(database, "cms_article", id, "secret");
        Store(database, "cms_article_i18n", id, "subtitle");

        await database.AsAsync(Editor, services => services.GetRequiredService<IContentService>().PublishAsync("article", id, cancellationToken: Token));

        database.Row("cms_article", id)["secret"].ShouldBe("bx");
        (await database.GetAsync(Editor, id))!["subtitle"].ShouldBe("bx");
    }

    private sealed class NullCharacters : IBeforeValidateHook<ContentDocument>
    {
        public ValueTask BeforeValidateAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
        {
            foreach (var (name, value) in context.Entry.ToList())
            {
                if (value is string text && text.Contains('\0'))
                {
                    context.Entry[name] = text.Replace("\0", "");
                }
            }

            return ValueTask.CompletedTask;
        }
    }

    private Task<PublishResult<ContentDocument>> PublishAsync(Guid id) =>
        _database.AsAsync(Editor, services => services.GetRequiredService<IContentService>().PublishAsync("article", id, cancellationToken: Token));

    private void StoreShared(Guid id, string column) => Store(_database, "cms_article", id, column);

    private void StoreLocalized(Guid id, string column) => Store(_database, "cms_article_i18n", id, column);

    private static void Store(ServiceDatabase database, string table, Guid id, string column) => database.Read(context => context.Rows(table)
        .Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id)
        .ExecuteUpdate(set => set.SetProperty(row => EF.Property<string?>(row, column), Text))).ShouldBe(1);

    private static async Task<List<object?>> WalkAsync(bool descending, Func<ContentQuery, Task<PagedResult<ContentDocument>>> read)
    {
        var query = new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField("title", descending)], Page = new PageRequest { Size = 1 } };
        List<object?> titles = [];
        do
        {
            var page = await read(query);
            titles.AddRange(page.Items.Select(item => item["title"]));
            query = query with { Cursor = page.NextCursor };
            titles.Count.ShouldBeLessThan(10);
        }
        while (query.Cursor is not null);

        return titles;
    }
}
