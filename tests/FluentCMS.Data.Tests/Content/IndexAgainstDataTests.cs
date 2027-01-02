using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// One query by the index rows and by data gives the same pages, over two sites, three locales and both states, with filters
// that mix indexed fields with others and sorts by several fields. DocumentQueryTests has each operator of one field.
public sealed class IndexAgainstDataTests : IDisposable
{
    private static readonly SchemaModel Schema = SampleSchema.NewBuilder().AddRuntimeDefinitions("""
        {
          "collections": [
            { "name": "note", "id": "tnote001", "localized": true, "fields": [
              { "name": "title", "type": "text", "id": "ftitle01", "localizable": true, "indexed": true },
              { "name": "lead", "type": "text", "id": "flead001", "localizable": true },
              { "name": "code", "type": "text", "id": "fcode001", "indexed": true },
              { "name": "kind", "type": "select", "id": "fkind001", "options": ["a", "b", "c"], "indexed": true },
              { "name": "rank", "type": "integer", "id": "frank001", "indexed": true },
              { "name": "price", "type": "decimal", "id": "fprice01", "localizable": true, "indexed": true },
              { "name": "flag", "type": "boolean", "id": "fflag001", "indexed": true },
              { "name": "day", "type": "date", "id": "fday0001", "indexed": true },
              { "name": "plain", "type": "integer", "id": "fplain01" },
              { "name": "part", "type": "component", "id": "fpart001", "component": "part" },
              { "name": "owner", "type": "relation", "id": "fowner01", "target": "owner" }
            ] },
            { "name": "owner", "id": "towner01", "localized": true, "fields": [
              { "name": "name", "type": "text", "id": "foname01", "localizable": true, "indexed": true },
              { "name": "level", "type": "integer", "id": "folevel1", "indexed": true }
            ] }
          ],
          "components": [ { "name": "part", "id": "tpart001", "fields": [
            { "name": "size", "type": "integer", "id": "fpsize01", "indexed": true },
            { "name": "label", "type": "text", "id": "fplabel1", "indexed": true }
          ] } ]
        }
        """).Build();

    // Cut after 450 characters, so that the first two have one text in the index.
    private static readonly string Long = new('m', 450);

    // SQL Server takes no notice of these at the end of a text.
    private static readonly string Spaces = new(' ', 500);

    private static readonly string?[] Titles = ["a", "A", "ab", "b", "", $"{Long}b", $"{Long}a", Long, "élan", "a ", $"a{Spaces}", $"a{Spaces}b", " ", Spaces, null];

    private static readonly string[] Indexed = ["title", "code", "kind", "rank", "price", "flag", "day", "part.size", "part.label"];

    private static readonly string[] Seconds = ["title", "rank", "plain", "part.label", "updatedAt", "id"];

    private static readonly string[] Owners = ["Own", "Two", "own"];

    private static readonly string[] Translations = ["fr", "fr-CA"];

    private readonly ServiceDatabase _database = new(schema: Schema);
    private readonly Random _random = new(4331);

    public void Dispose() => _database.Dispose();

    private T OneOf<T>(params ReadOnlySpan<T> values) => values[_random.Next(values.Length)];

    [Fact]
    public async Task AQueryGivesTheSameByTheIndexAsByData()
    {
        foreach (var site in new[] { SiteA, SiteB })
        {
            await FillAsync(site);
        }

        FieldFilter[] sought = [new("title", FilterOperator.Equal, "a"), new("rank", FilterOperator.GreaterThan, 1L), new("price", FilterOperator.IsNull), new("part.size", FilterOperator.NotEqual, 2L)];
        FieldFilter[] read = [new("plain", FilterOperator.Equal, 1L), new("lead", FilterOperator.StartsWith, "l"), new("title", FilterOperator.Contains, "m"), new("part.label", FilterOperator.IsNotNull)];
        List<ContentFilter?> filters = [null];
        foreach (var (one, other) in sought.SelectMany(one => read, (one, other) => (one, other)))
        {
            filters.AddRange([new And(one, other), new Or(one, other), new Not(new Or(other, one)), new Or(new And(one, other), new Not(one))]);
        }

        filters.AddRange(
        [
            new And(sought), new Or(sought), new Not(new And(sought)),
            new And(new FieldFilter("owner.level", FilterOperator.LessThan, 2L), sought[1]),
            new Or(new FieldFilter("owner.name", FilterOperator.Equal, "Own"), read[0]),
            new Not(new FieldFilter("owner.name", FilterOperator.In, Owners[..2])),
        ]);
        foreach (var filter in filters)
        {
            await ShouldAgreeAsync(filter, RandomSort());
        }

        for (var i = 0; i < 80; i++)
        {
            await ShouldAgreeAsync(RandomFilter(depth: 3), RandomSort());
        }
    }

    [Fact]
    public async Task EverySortOfTwoFieldsGivesTheSameByTheIndexAsByData()
    {
        await FillAsync(SiteA);
        foreach (var first in Indexed)
        {
            foreach (var second in Seconds.Where(second => second != first))
            {
                await ShouldAgreeAsync(null, [new(first, OneOf(true, false)), new(second, OneOf(true, false))], SiteA);
            }
        }
    }

    // Runs of texts with one beginning, cut or not, so that pages end and cursors lie inside of them. Some are equal as a whole,
    // and some have a character behind the beginning that sorts before a space.
    [Theory]
    [InlineData("code")]
    [InlineData("title")]
    public async Task PagesThatEndAmongCutTextsAreTheSameByTheIndexAsByData(string field)
    {
        string?[] texts = [Long, $"{Long}b", $"{Long}a", Long, $"{Long}\t", $"{Long} ", $"{Long}{Spaces}", $"{Long}B", $"{Long}a", "l", "n", null, $"a{Spaces}", "a", $"a{Spaces}b", $"a{Spaces}\t", "a\t", null, $"{Long[1..]}l"];
        foreach (var (text, place) in texts.Select((text, place) => (text, place)))
        {
            var id = IdOf(await _database.CreateAsync(Editor, new() { [field] = text, ["rank"] = (long)(place % 3) }, "note", site: SiteA));
            await PublishAsync("note", id, "en", SiteA);
        }

        foreach (var descending in new[] { true, false })
        {
            foreach (var sort in new SortField[][] { [new(field, descending)], [new(field, descending), new("rank", !descending)] })
            {
                foreach (var filter in new ContentFilter?[] { null, new FieldFilter("rank", FilterOperator.GreaterThan, 0L) })
                {
                    for (var size = 1; size <= 4; size++)
                    {
                        var query = new ContentQuery { Filter = filter, Sort = sort, Page = new PageRequest { Size = size } };
                        List<ContentQuery> numbered = [.. Enumerable.Range(1, (texts.Length / size) + 1).Select(number => query with { Page = query.Page with { Number = number } })];
                        var what = $"{filter} by {string.Join(", ", sort.Select(one => one.ToString()))}, {size} a page";
                        var byIndex = await ReadAsync(query, numbered);
                        (await ByDataAsync(() => ReadAsync(query, numbered))).ShouldBe(byIndex, what);
                    }
                }
            }
        }

        async Task<List<string>> ReadAsync(ContentQuery query, List<ContentQuery> numbered)
        {
            var pages = await PagesAsync(query, "en", SiteA);
            foreach (var one in numbered)
            {
                var page = await _database.QueryAsync(Editor, one, "note", "en", SiteA);
                pages.Add(string.Join(' ', page.Items.Select(IdOf)));
            }

            return pages;
        }
    }

    private async Task<T> ByDataAsync<T>(Func<Task<T>> read)
    {
        var indexes = _database.Database.Services.GetRequiredService<EntryIndexes>();
        var state = indexes.Current;
        indexes.Use(IndexState.None);
        try
        {
            return await read();
        }
        finally
        {
            indexes.Use(state);
        }
    }

    private async Task FillAsync(SiteId site)
    {
        List<Guid> owners = [];
        foreach (var name in Owners)
        {
            var owner = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = name, ["level"] = (long)owners.Count }, "owner", site: site));
            await PublishAsync("owner", owner, "en", site);
            owners.Add(owner);
        }

        for (var i = 0; i < 24; i++)
        {
            var id = IdOf(await _database.CreateAsync(Editor, Values(shared: true), "note", site: site));
            List<string> locales = ["en"];
            foreach (var locale in Translations.Where(_ => _random.Next(3) > 0))
            {
                await _database.UpdateAsync(Editor, id, Values(shared: false), 0, "note", locale, site);
                locales.Add(locale);
            }

            foreach (var locale in locales.Where(_ => _random.Next(4) > 0))
            {
                await PublishAsync("note", id, locale, site);
            }

            // Then the draft says something else than what is published.
            if (_random.Next(2) == 0)
            {
                var draft = await _database.GetAsync(Editor, id, type: "note", site: site);
                await _database.UpdateAsync(Editor, id, Values(shared: true), VersionOf(draft!), "note", site: site);
            }

            if (i % 8 == 0)
            {
                await _database.AsAsync<object?>(Editor, async services =>
                {
                    await services.GetRequiredService<IContentService>().DeleteAsync("note", id, Token);
                    return null;
                }, site: site);
            }
        }

        ContentDocument Values(bool shared)
        {
            var values = new ContentDocument { ["title"] = OneOf(Titles), ["lead"] = OneOf("lead", "other", null), ["price"] = OneOf<decimal?>(1m, 1.5m, -2m, null) };
            if (shared)
            {
                values["code"] = OneOf(Titles);
                values["kind"] = OneOf("a", "b", "c", null);
                values["rank"] = OneOf<long?>(0, 1, 2, null);
                values["flag"] = OneOf<bool?>(true, false, null);
                values["day"] = OneOf<DateOnly?>(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), null);
                values["plain"] = OneOf<long?>(0, 1, null);
                values["owner"] = OneOf<Guid?>([.. owners, null]);
                values["part"] = _random.Next(4) == 0 ? null : new ContentDocument { ["size"] = OneOf<long?>(1, 2, 3, null), ["label"] = OneOf(Titles) };
            }

            return values;
        }
    }

    private Task<PublishResult<ContentDocument>> PublishAsync(string type, Guid id, string locale, SiteId site) =>
        _database.AsAsync(Editor, services => services.GetRequiredService<IContentService>().PublishAsync(type, id, cancellationToken: Token), locale, site);

    private SortField[] RandomSort()
    {
        var first = OneOf(Indexed);
        string[] others = [.. Indexed.Append("plain").Where(field => field != first)];
        _random.Shuffle(others);
        return [new(first, OneOf(true, false)), .. others.Take(_random.Next(3)).Select(field => new SortField(field, OneOf(true, false)))];
    }

    private ContentFilter RandomFilter(int depth) => depth > 0 && _random.Next(4) > 0
        ? _random.Next(5) switch
        {
            0 or 1 => new And(RandomFilter(depth - 1), RandomFilter(depth - 1)),
            2 or 3 => new Or(RandomFilter(depth - 1), RandomFilter(depth - 1)),
            _ => new Not(RandomFilter(depth - 1)),
        }
        : RandomLeaf();

    private FieldFilter RandomLeaf()
    {
        var field = OneOf("title", "code", "kind", "rank", "price", "flag", "day", "part.size", "plain", "lead", "part.label", "owner.name", "owner.level");
        if (_random.Next(6) == 0)
        {
            return new FieldFilter(field, OneOf(FilterOperator.IsNull, FilterOperator.IsNotNull));
        }

        var (one, other) = (Operand(field), Operand(field));
        var isOrdered = one is long or decimal or DateOnly;
        var isText = field is "title" or "code" or "lead" or "part.label" or "owner.name";
        var found = isOrdered ? OneOf(FilterOperator.Equal, FilterOperator.NotEqual, FilterOperator.In, FilterOperator.NotIn, FilterOperator.LessThan, FilterOperator.LessThanOrEqual, FilterOperator.GreaterThan, FilterOperator.GreaterThanOrEqual, FilterOperator.Between)
            : isText ? OneOf(FilterOperator.Equal, FilterOperator.NotEqual, FilterOperator.In, FilterOperator.NotIn, FilterOperator.StartsWith, FilterOperator.Contains)
            : field == "kind" ? OneOf(FilterOperator.Equal, FilterOperator.NotEqual, FilterOperator.In, FilterOperator.NotIn)
            : OneOf(FilterOperator.Equal, FilterOperator.NotEqual);
        return new FieldFilter(field, found, found is FilterOperator.In or FilterOperator.NotIn or FilterOperator.Between ? new[] { one, other } : one);
    }

    private object Operand(string field) => field switch
    {
        "title" or "code" or "part.label" => OneOf("a", "A", "b", "", "m", Long, $"{Long}a", "a ", $"a{Spaces}", " "),
        "kind" => OneOf("a", "b", "c"),
        "price" => OneOf(1m, 1.50m, -2m, 0m),
        "flag" => OneOf(true, false),
        "day" => OneOf(new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 1)),
        "lead" => OneOf("lead", "l", "x"),
        "owner.name" => OneOf("Own", "own", "O"),
        _ => OneOf(0L, 1L, 2L),
    };

    private async Task ShouldAgreeAsync(ContentFilter? filter, SortField[] sort, SiteId? only = null)
    {
        var site = only ?? OneOf(SiteA, SiteB);
        var locale = OneOf("en", "fr", "fr-CA");
        var query = new ContentQuery { Status = OneOf(QueryStatus.Draft, QueryStatus.Published), Filter = filter, Sort = sort, Page = new PageRequest { Size = 5 } };
        var what = $"{query.Status} {locale} {filter} by {string.Join(", ", sort.Select(field => field.ToString()))}";
        _database.Database.Engine().Compile("note", query with { Status = QueryStatus.Published, Site = site, Locale = locale }, KeptText.Whole).Scope.UsesIndex.ShouldBeTrue(what);

        var byIndex = await PagesAsync(query, locale, site);
        byIndex.ShouldBe(await ByDataAsync(() => PagesAsync(query, locale, site)), what);
    }

    private async Task<List<string>> PagesAsync(ContentQuery query, string locale, SiteId site)
    {
        List<string> pages = [];
        string? cursor = null;
        do
        {
            var page = await _database.QueryAsync(Editor, query with { Cursor = cursor }, "note", locale, site);
            pages.Add($"{page.Total}: {string.Join(' ', page.Items.Select(IdOf))} {page.NextCursor}");
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        return pages;
    }
}
