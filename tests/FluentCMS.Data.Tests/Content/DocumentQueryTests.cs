using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Data.Tests.Query;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// Filters and sorts on what data holds (decision record 0017), each compared with the same operation in memory on the values a
// reader of the entries is given. The query tests of a type with tables run for a document type in DocumentStorageTests.
public class DocumentQueryTests : IDisposable
{
    private const string Definitions = """
        {
          "collections": [
            {
              "name": "item", "id": "titem001",
              "fields": [
                { "name": "name", "type": "text", "id": "fname001", "required": true },
                { "name": "text", "type": "text", "id": "ftext001" },
                { "name": "short", "type": "text", "id": "fshort01", "maxLength": 20 },
                { "name": "whole", "type": "integer", "id": "fwhole01" },
                { "name": "amount", "type": "decimal", "id": "famount1" },
                { "name": "flag", "type": "boolean", "id": "fflag001" },
                { "name": "day", "type": "date", "id": "fday0001" },
                { "name": "moment", "type": "dateTime", "id": "fmoment1" },
                { "name": "extra", "type": "json", "id": "fextra01" },
                { "name": "filler", "type": "json", "id": "ffiller1" },
                { "name": "part", "type": "component", "id": "fpart001", "component": "part" },
                { "name": "card", "type": "component", "id": "fcard001", "component": "card" },
                { "name": "owner", "type": "relation", "id": "fowner01", "target": "owner" }
              ]
            }
          ],
          "components": [ { "name": "part", "id": "tpart001", "fields": [
            { "name": "text", "type": "text", "id": "fptext01" },
            { "name": "whole", "type": "integer", "id": "fpwhole1" },
            { "name": "amount", "type": "decimal", "id": "fpamoun1" },
            { "name": "flag", "type": "boolean", "id": "fpflag01" },
            { "name": "moment", "type": "dateTime", "id": "fpmomen1" },
            { "name": "labels", "type": "select", "id": "fplabel1", "multiple": true, "options": ["net", "sql"] },
            { "name": "extra", "type": "json", "id": "fpextra1" } ] } ]
        }
        """;

    private static readonly FilterOperator[] Equality = [FilterOperator.Equal, FilterOperator.NotEqual];
    private static readonly FilterOperator[] Text = [.. Equality, FilterOperator.In, FilterOperator.NotIn, FilterOperator.Contains, FilterOperator.StartsWith];
    private static readonly FilterOperator[] Ordered =
    [
        .. Equality, FilterOperator.In, FilterOperator.NotIn, FilterOperator.LessThan, FilterOperator.LessThanOrEqual, FilterOperator.GreaterThan, FilterOperator.GreaterThanOrEqual, FilterOperator.Between,
    ];

    private readonly bool _isIndexed;
    private readonly ServiceDatabase _database;

    public DocumentQueryTests()
        : this(isIndexed: false)
    {
    }

    protected DocumentQueryTests(bool isIndexed)
    {
        _isIndexed = isIndexed;
        _database = new ServiceDatabase(schema: Model("json"));
    }

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    // One query by the index rows and by data gives the same page, ties and the cursor included.
    private async Task<PagedResult<ContentDocument>> QueryAsync(ContentQuery query)
    {
        var indexes = _database.Database.Services.GetRequiredService<EntryIndexes>();
        var state = indexes.Current;
        var type = _database.Model.FindContentType("item")!;
        foreach (var path in query.Sort.Select(sort => sort.Path).Concat(query.Filter is FieldFilter filter ? [filter.Path] : []))
        {
            var form = IndexedFields.Find(_database.Model, type, FieldStorage.ByPath(_database.Model, type)[path])?.IndexForm;
            state.Holds(type, form).ShouldBe(_isIndexed, path);
        }

        var byIndex = await _database.QueryAsync(Editor, query, "item");
        indexes.Use(IndexState.None);
        try
        {
            var byData = await _database.QueryAsync(Editor, query, "item");
            byIndex.Items.Select(IdOf).ShouldBe(byData.Items.Select(IdOf));
            byIndex.NextCursor.ShouldBe(byData.NextCursor);
            byIndex.Total.ShouldBe(byData.Total);
        }
        finally
        {
            indexes.Use(state);
        }

        return byIndex;
    }

    // The type of card.value, a field of a component of the host, is the host's to change.
    private SchemaModel Model(string valueType, Action<IFieldBuilder>? configure = null) => SampleSchema.NewBuilder()
        .AddBlock("hero", block => block.Field("heading", "text"))
        .AddComponent("card", component => component.Field("value", valueType, configure ?? (_ => { })))
        .AddCollection("owner", type => type
            .Localized()
            .Field("name", "text", field => field.Localizable())
            .Field("rank", "integer")
            .Field("favourite", "relation", field => field.Relation("item")))
        .AddRuntimeDefinitions(_isIndexed ? IndexedDefinitions() : Definitions)
        .Build();

    private static string IndexedDefinitions()
    {
        var definitions = JsonNode.Parse(Definitions)!.AsObject();
        foreach (var field in definitions.SelectMany(group => group.Value!.AsArray()).SelectMany(type => type!["fields"]!.AsArray()).Select(field => field!.AsObject()))
        {
            if ((string)field["type"]! is not ("json" or "component" or "relation") && (bool?)field["multiple"] != true)
            {
                field["indexed"] = true;
            }
        }

        return definitions.ToJsonString();
    }

    private Task<PagedResult<ContentDocument>> ItemsAsync(ContentFilter? filter = null, params SortField[] sort) =>
        _database.QueryAsync(Editor, new ContentQuery { Status = QueryStatus.Draft, Filter = filter, Sort = sort, Page = new PageRequest { Size = 100 } }, "item");

    private Task<ContentDocument> AddAsync(string name, string field, object? value)
    {
        var path = field.Split('.');
        return _database.CreateAsync(Editor, new() { ["name"] = name, [path[0]] = path.Length == 1 ? value : new ContentDocument { [path[1]] = value } }, "item");
    }

    private static object? ValueOf(ContentDocument entry, string field)
    {
        var path = field.Split('.');
        return path.Length == 1 ? entry[field] : (entry[path[0]] as ContentDocument)?[path[1]];
    }

    private static int Order(object? left, object? right) => (left, right) switch
    {
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        (string a, string b) => string.CompareOrdinal(a, b),
        _ => ((IComparable)left).CompareTo(right),
    };

    private static bool Matches(FilterOperator filterOperator, object? value, object operand, object other) => filterOperator switch
    {
        FilterOperator.Equal => Order(value, operand) == 0,
        FilterOperator.NotEqual => Order(value, operand) != 0,
        FilterOperator.In => Order(value, operand) == 0 || Order(value, other) == 0,
        FilterOperator.NotIn => Order(value, operand) != 0 && Order(value, other) != 0,
        FilterOperator.LessThan => value is not null && Order(value, operand) < 0,
        FilterOperator.LessThanOrEqual => value is not null && Order(value, operand) <= 0,
        FilterOperator.GreaterThan => value is not null && Order(value, operand) > 0,
        FilterOperator.GreaterThanOrEqual => value is not null && Order(value, operand) >= 0,
        FilterOperator.Between => value is not null && Order(value, operand) >= 0 && Order(value, other) <= 0,
        FilterOperator.Contains => value is string text && text.Contains((string)operand, StringComparison.Ordinal),
        FilterOperator.StartsWith => value is string text && text.StartsWith((string)operand, StringComparison.Ordinal),
        _ => throw new ArgumentOutOfRangeException(nameof(filterOperator)),
    };

    // Every operator with every operand, null and not null, and the sort both ways by a cursor.
    private static async Task ShouldAgreeWithAReaderAsync(Func<ContentQuery, Task<PagedResult<ContentDocument>>> query, string field, FilterOperator[] operators, object[] operands, bool isRequired = false)
    {
        var all = (await query(new ContentQuery { Status = QueryStatus.Draft, Page = new PageRequest { Size = 100 } })).Items;
        var values = all.ToDictionary(IdOf, entry => ValueOf(entry, field));

        async Task Check(FieldFilter filter, Func<object?, bool> expected)
        {
            var found = (await query(new ContentQuery { Status = QueryStatus.Draft, Filter = filter, Page = new PageRequest { Size = 100 } })).Items.Select(IdOf);
            found.ShouldBe(values.Where(pair => expected(pair.Value)).Select(pair => pair.Key), ignoreOrder: true, $"{field} {filter.Operator} {Shown(filter.Value)}");
        }

        foreach (var filterOperator in operators)
        {
            foreach (var operand in operands)
            {
                var other = operands[^1];
                object value = filterOperator is FilterOperator.In or FilterOperator.NotIn or FilterOperator.Between ? new[] { operand, other } : operand;
                await Check(new FieldFilter(field, filterOperator, value), stored => Matches(filterOperator, stored, operand, other));
            }
        }

        bool IsMissing(object? value) => isRequired ? value is "" : value is null;
        await Check(new FieldFilter(field, FilterOperator.IsNull, null), IsMissing);
        await Check(new FieldFilter(field, FilterOperator.IsNotNull, null), value => !IsMissing(value));

        foreach (var descending in new[] { false, true })
        {
            List<object?> sorted = [];
            HashSet<Guid> seen = [];
            string? cursor = null;
            do
            {
                var page = await query(new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField(field, descending)], Page = new PageRequest { Size = 3 }, Cursor = cursor });
                sorted.AddRange(page.Items.Select(entry => ValueOf(entry, field)));
                seen.UnionWith(page.Items.Select(IdOf));
                cursor = page.NextCursor;
            }
            while (cursor is not null);

            var inOrder = values.Values.Order(Comparer<object?>.Create(Order)).ToList();
            if (descending)
            {
                inOrder.Reverse();
            }

            sorted.Select(Shown).ShouldBe(inOrder.Select(Shown), $"{field} {(descending ? "descending" : "ascending")}");
            seen.Count.ShouldBe(values.Count);
        }
    }

    private static string Shown(object? value) => value switch
    {
        null => "null",
        Array many => string.Join(',', many.Cast<object?>().Select(Shown)),
        DateTimeOffset moment => moment.ToString("O"),
        IFormattable number => number.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString()!,
    };

    // More than the 8,000 bytes of data up to which SQL Server reads every text in one way.
    private const int Filler = 9000;

    // A text is added a second time beside another field that is long.
    private async Task ShouldAgreeWithAReaderAsync(string field, FilterOperator[] operators, object?[] values, object[] operands)
    {
        foreach (var (value, index) in values.Select((value, index) => (value, index)))
        {
            var id = IdOf(await AddAsync($"Item {index}", field, value));
            if (operators.Contains(FilterOperator.StartsWith) || value is string)
            {
                var beside = IdOf(await AddAsync($"Item {index}", field, value));
                await _database.PatchAsync(Editor, beside, new() { ["filler"] = JsonValue.Create(new string('f', Filler)) }, 1, "item");
            }
        }

        await AddAsync("Another null", field, null);
        await ShouldAgreeWithAReaderAsync(QueryAsync, field, operators, operands);
    }

    private static string[] Labels(params string[] labels) => labels;

    private static DateTimeOffset Moment(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("text")]
    [InlineData("part.text")]
    public Task TextOfAnyLength(string field) => ShouldAgreeWithAReaderAsync(
        field,
        Text,
        ["a", "B", "b", "Zebra", "apple", "élan", "日本", "50%", "50x", "a_b", "axb", "[x]", "it's \"q\"", new string('y', 3990) + "end", new string('y', 5000) + "end", null],
        ["a", "B", "50%", "apple", "日本", "a_", "[x", "\"q", "end", new string('y', 3000)]);

    // SQL Server searches for these by their place and not with LIKE.
    [Theory]
    [InlineData("text")]
    [InlineData("part.text")]
    public Task TextIsSearchedForWithALongOperandOfWildcards(string field)
    {
        var wild = string.Concat(Enumerable.Repeat(@"a_[\B%", 500));
        return ShouldAgreeWithAReaderAsync(
            field,
            Text,
            [wild, $"{wild}end", $"x{wild}", wild.ToLowerInvariant(), wild.Replace('_', 'x'), wild.Replace("[", "", StringComparison.Ordinal), wild.Replace(@"\", "", StringComparison.Ordinal), "a", null],
            [wild, wild.ToLowerInvariant(), wild[..^1], wild[3..]]);
    }

    // No provider takes contains or startsWith with an operand this long.
    [Theory]
    [InlineData("text")]
    [InlineData("part.text")]
    public Task TextIsComparedWithALongOperand(string field) => ShouldAgreeWithAReaderAsync(
        field,
        [.. Equality, FilterOperator.In, FilterOperator.NotIn],
        ["y", new string('y', 5000), new string('y', 5000) + "end", null],
        [new string('y', 5000) + "end", new string('y', 5000)]);

    // A row keeps 450 characters and cuts no surrogate pair in half, so these differ in data alone or lie at that length.
    [Theory]
    [InlineData("text")]
    [InlineData("part.text")]
    public Task TextAroundTheLengthOfARow(string field) => ShouldAgreeWithAReaderAsync(
        field,
        Text,
        [
            new string('y', 448), new string('y', 449), new string('y', 450), new string('y', 451), new string('y', 450) + "b", new string('y', 450) + "a", new string('y', 450) + "b",
            new string('y', 449) + "😀", new string('y', 449) + "😀a", new string('y', 449) + "z", "y", "z", "", null,
        ],
        [new string('y', 448), new string('y', 449), new string('y', 450), new string('y', 450) + "a", new string('y', 449) + "😀", "y", "z"]);

    [Fact]
    public Task TextWithAMaximumLength() => ShouldAgreeWithAReaderAsync("short", Text, ["a", "B", "b", "50%", "50x", "O'Hara", null], ["a", "B", "50%", "'", "b"]);

    [Theory]
    [InlineData("whole")]
    [InlineData("part.whole")]
    public Task WholeNumbers(string field) => ShouldAgreeWithAReaderAsync(
        field,
        Ordered,
        [0L, 1L, -1L, 9L, 10L, 100L, -100L, 9007199254740993L, 9007199254740992L, long.MaxValue, long.MinValue, null],
        [9L, 0L, -1L, 9007199254740993L, long.MaxValue]);

    [Theory]
    [InlineData("amount")]
    [InlineData("part.amount")]
    public Task Decimals(string field) => ShouldAgreeWithAReaderAsync(
        field,
        Ordered,
        [0m, 0.1m, -1.5m, -1.51m, -1m, 9.99m, 10m, 100m, 2m, Number("12345678901234567890.123456789"), Number("12345678901234567890.123456788"), Number("1e-28"), decimal.MaxValue, decimal.MinValue, null],
        [0.10m, -1.5m, 10.0m, 0m, Number("1e-28"), Number("12345678901234567890.123456789")]);

    [Theory]
    [InlineData("flag")]
    [InlineData("part.flag")]
    public Task Booleans(string field) => ShouldAgreeWithAReaderAsync(field, Equality, [true, false, true, null], [true, false]);

    [Fact]
    public Task Dates() => ShouldAgreeWithAReaderAsync(
        "day",
        Ordered,
        [new DateOnly(2026, 1, 1), new DateOnly(1, 1, 1), new DateOnly(9999, 12, 31), new DateOnly(2025, 12, 31), null],
        [new DateOnly(2026, 1, 1), new DateOnly(2025, 12, 31), new DateOnly(9999, 12, 31)]);

    [Theory]
    [InlineData("moment")]
    [InlineData("part.moment")]
    public Task DatesAndTimes(string field) => ShouldAgreeWithAReaderAsync(
        field,
        Ordered,
        [Moment("2026-01-01T00:00:00Z"), Moment("2026-01-01T00:00:00.5Z"), Moment("2026-01-01T00:00:00.000001Z"), Moment("2026-01-01T01:30:00+02:00"), Moment("2025-12-31T23:30:00-01:00"), null],
        [Moment("2026-01-01T00:00:00Z"), Moment("2026-01-01T02:00:00.5+02:00"), Moment("2025-12-31T23:30:00Z"), Moment("2026-01-01T00:30:00Z")]);

    // The key of a field is not there in an entry written before the field was required.
    [Fact]
    public async Task ARequiredTextWithNoKeyIsTheEmptyTextThatAReaderSees()
    {
        await AddAsync("Bea", "whole", 1);
        await AddAsync("Ann", "whole", 2);
        foreach (var data in new[] { """{"fwhole01":3}""", """{"fwhole01":4,"fname001":null}""" })
        {
            var id = IdOf(await AddAsync("Cut", "whole", 0));
            SetData(id, data);
        }

        await _database.AsAsync(Editor, services => services.GetRequiredService<DocumentUpkeep>().FillAsync(_database.Model.FindContentType("item")!, null, Token));
        await ShouldAgreeWithAReaderAsync(QueryAsync, "name", Text, ["Ann", "", "e"], isRequired: true);
        (await ItemsAsync(new FieldFilter("name", FilterOperator.Equal, ""))).Items.Select(item => item["whole"]).ShouldBe([3L, 4L], ignoreOrder: true);
    }

    // Under the key of a text lies nothing else, unless something other than a save wrote it.
    [Theory]
    [InlineData(0)]
    [InlineData(Filler)]
    public async Task AListOrAnObjectUnderTheKeyOfATextIsNoValue(int filler)
    {
        foreach (var json in new[] { """["a"]""", """{"a":"a"}""", "\"a\"" })
        {
            SetData(IdOf(await AddAsync(json, "whole", 1)), $$"""{"fname001":{{JsonValue.Create(json)!.ToJsonString()}},"ftext001":{{json}},"ffiller1":"{{new string('f', filler)}}"}""");
        }

        _database.Database.Services.GetRequiredService<EntryIndexes>().Use(IndexState.None);
        (await ItemsAsync(new FieldFilter("text", FilterOperator.Equal, "a"))).Items.Select(item => item["name"]).ShouldBe(["\"a\""]);
        if (TestProvider.IsSqlServer)
        {
            (await ItemsAsync(new FieldFilter("text", FilterOperator.Contains, "a"))).Items.Select(item => item["name"]).ShouldBe(["\"a\""]);
            (await ItemsAsync(new FieldFilter("text", FilterOperator.IsNotNull, null))).Items.Select(item => item["name"]).ShouldBe(["\"a\""]);
        }
    }

    private void SetData(Guid id, string data) => _database.Read(context => context.Rows(StorageNames.Entry)
        .Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id)
        .ExecuteUpdate(update => update.SetProperty(row => EF.Property<string>(row, StorageNames.Data), data)));

    // A field of a component of the host may change its type, and a value of another kind reads as none. PostgreSQL would
    // refuse to cast it.
    [Theory]
    [InlineData("integer")]
    [InlineData("text")]
    [InlineData("boolean")]
    [InlineData("decimal")]
    [InlineData("date")]
    public async Task AValueOfAnotherKindIsNoValue(string type)
    {
        // Two types that are both text in data are not told apart.
        var isText = type is "decimal" or "date";
        foreach (var json in Labels("12", "-3", "12.0", "12.5", "\"12\"", "\"\"", "\"x\"", "true", "false", "99999999999999999999", "9223372036854775807", "[1]", """{"a":1}""").Where(json => !isText || json[0] != '"'))
        {
            await AddAsync($"Item {json}", "card.value", JsonNode.Parse(json));
        }

        await AddAsync("None", "whole", 1);
        using var changed = _database.Database.NewInstance(Model(type));
        object[] operands = type switch { "integer" => [12L, 0L, 1L], "text" => ["12", "x", "", "tr"], "decimal" => [12m, 0m], "date" => [new DateOnly(2026, 1, 1)], _ => [true, false] };

        await ShouldAgreeWithAReaderAsync(
            query => AsAsync(changed, Editor, services => services.GetRequiredService<IContentService>().QueryAsync("item", query, Token)),
            "card.value",
            type switch { "integer" or "decimal" or "date" => Ordered, "text" => Text, _ => Equality },
            operands);
    }

    private static async Task<List<string>> NamesAsync(IServiceProvider instance, FilterOperator filterOperator, object? value) =>
        [.. (await AsAsync(instance, Editor, services => services.GetRequiredService<IContentService>().QueryAsync(
            "item",
            new ContentQuery { Status = QueryStatus.Draft, Filter = new FieldFilter("card.value", filterOperator, value), Page = new PageRequest { Size = 100 } },
            Token))).Items.Select(item => (string)item["name"]!)];

    [Fact]
    public async Task AListOrAnObjectOfAnotherKindIsNoValue()
    {
        const string Texts = """["a","b"]""";
        const string Blocks = """[{"type":"hero","id":"b1"}]""";
        const string Mixed = """["a",1,{"type":"hero","id":"b1"}]""";
        const string Object = """{"kind":"a","type":"hero"}""";
        foreach (var json in new[] { Texts, Blocks, Mixed, Object, "\"a\"", "5" })
        {
            await AddAsync(json, "card.value", JsonNode.Parse(json));
        }

        await AddAsync("none", "whole", 1);
        using var select = _database.Database.NewInstance(Model("select", field => field.Multiple().Setting(FieldSettings.Options, Labels("a", "b"))));
        using var blocks = _database.Database.NewInstance(Model("blocks", field => field.Setting(FieldSettings.Blocks, Labels("hero"))));
        using var richText = _database.Database.NewInstance(Model("richText"));

        (await NamesAsync(select, FilterOperator.Contains, "a")).ShouldBe([Texts, Mixed], ignoreOrder: true);
        (await NamesAsync(select, FilterOperator.In, Labels("b", "kind"))).ShouldBe([Texts]);
        (await NamesAsync(blocks, FilterOperator.HasBlock, "hero")).ShouldBe([Blocks, Mixed], ignoreOrder: true);
        foreach (var list in new[] { select, blocks })
        {
            (await NamesAsync(list, FilterOperator.IsNull, null)).ShouldBe([Object, "\"a\"", "5", "none"], ignoreOrder: true);
            (await NamesAsync(list, FilterOperator.IsNotNull, null)).ShouldBe([Texts, Blocks, Mixed], ignoreOrder: true);
        }

        (await NamesAsync(richText, FilterOperator.IsNotNull, null)).ShouldBe([Object]);
    }

    private static string Cursor(string field, string value) =>
        Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { [field] = value, ["id"] = Guid.Empty.ToString() }));

    [Theory]
    [InlineData("amount", "252125", "zzz", "12.5", "2521250", "252125\0")]
    [InlineData("part.amount", "1", "0", "")]
    [InlineData("day", "2026-01-01", "zzz", "2026-1-1", "01/01/2026", "2026-01-01\0")]
    [InlineData("moment", "2026-01-01T00:00:00.0000010Z", "zzz", "2026-01-01", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00.0000001Z")]
    public async Task ACursorHoldsTheStoredFormOfAValue(string field, string stored, params string[] others)
    {
        Task<PagedResult<ContentDocument>> After(string value) =>
            _database.QueryAsync(Editor, new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField(field)], Cursor = Cursor(field, value) }, "item");

        await After(stored);
        foreach (var value in others)
        {
            (await Should.ThrowAsync<ValidationException>(() => After(value))).Errors.ShouldHaveSingleItem().Code.ShouldBe(QueryErrorCodes.InvalidCursor, value);
        }
    }

    // What the field held as a text is in the order until the entry is written again, so a page may end with it.
    [Fact]
    public async Task APageThatEndsWithTheTextOfAnotherTypeIsContinued()
    {
        foreach (var text in new[] { "x", "2026-01-01", "a" })
        {
            await AddAsync(text, "card.value", JsonValue.Create(text));
        }

        using var changed = _database.Database.NewInstance(Model("date"));
        List<string> names = [];
        string? cursor = null;
        do
        {
            var query = new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField("card.value")], Page = new PageRequest { Size = 1 }, Cursor = cursor };
            var page = await AsAsync(changed, Editor, services => services.GetRequiredService<IContentService>().QueryAsync("item", query, Token));
            names.AddRange(page.Items.Select(item => (string)item["name"]!));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        names.ShouldBe(["2026-01-01", "a", "x"]);
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("part.extra")]
    public async Task AJsonFieldIsReadOneLevelDownAndMayBeAnyJson(string field)
    {
        foreach (var json in new[] { """{"kind":"a","size":12,"rate":1.5,"on":true,"tags":["net"]}""", """{"kind":"12","deep":{"kind":"a"}}""", "\"a\"", "5", "false", "[1]", "{}" })
        {
            await AddAsync(json, field, JsonNode.Parse(json));
        }

        await AddAsync("none", field, null);

        async Task ShouldFind(string path, FilterOperator filterOperator, object? value, params string[] names) =>
            (await ItemsAsync(new FieldFilter(field + path, filterOperator, value))).Items.Select(item => (string)item["name"]!).ShouldBe(names, ignoreOrder: true, $"{path} {filterOperator} {value}");

        const string First = """{"kind":"a","size":12,"rate":1.5,"on":true,"tags":["net"]}""";
        const string Second = """{"kind":"12","deep":{"kind":"a"}}""";
        await ShouldFind(".kind", FilterOperator.Equal, "a", First);
        await ShouldFind(".kind", FilterOperator.NotEqual, "a", Second, "\"a\"", "5", "false", "[1]", "{}", "none");
        await ShouldFind(".kind", FilterOperator.Contains, "1", Second);
        await ShouldFind(".tags", FilterOperator.Contains, "net", First);
        await ShouldFind(".size", FilterOperator.Equal, 12L, First);
        await ShouldFind(".kind", FilterOperator.Equal, 12L);
        await ShouldFind(".rate", FilterOperator.Equal, 1.5m, First);
        await ShouldFind(".on", FilterOperator.Equal, true, First);
        await ShouldFind("", FilterOperator.IsNull, null, "none");
        await ShouldFind("", FilterOperator.IsNotNull, null, First, Second, "\"a\"", "5", "false", "[1]", "{}");
    }

    [Fact]
    public async Task AListInsideAComponentIsFilteredByItsMembers()
    {
        await AddAsync("both", "part.labels", Labels("net", "sql"));
        await AddAsync("one", "part.labels", Labels("sql"));
        await AddAsync("empty", "part.labels", Labels());
        await AddAsync("none", "whole", 1);

        async Task ShouldFind(FilterOperator filterOperator, object? value, params string[] names) =>
            (await ItemsAsync(new FieldFilter("part.labels", filterOperator, value))).Items.Select(item => (string)item["name"]!).ShouldBe(names, ignoreOrder: true, $"{filterOperator}");

        await ShouldFind(FilterOperator.Contains, "net", "both");
        await ShouldFind(FilterOperator.In, Labels("net", "sql"), "both", "one");
        await ShouldFind(FilterOperator.NotIn, Labels("net"), "one", "empty", "none");
        await ShouldFind(FilterOperator.IsNull, null, "empty", "none");
        await ShouldFind(FilterOperator.IsNotNull, null, "both", "one");
    }

    // item is a document type and owner has tables, and each has a relation to the other.
    [Fact]
    public async Task ARelationBetweenTheStoragesIsFilteredAndPopulatedBothWays()
    {
        var ann = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Ann", ["rank"] = 1 }, "owner"));
        var bob = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Bob", ["rank"] = 2 }, "owner"));
        var lamp = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Lamp", ["amount"] = 12.5m, ["owner"] = ann }, "item"));
        var desk = IdOf(await _database.CreateAsync(Editor, new() { ["name"] = "Desk", ["amount"] = 100m, ["owner"] = bob }, "item"));
        await _database.PatchAsync(Editor, ann, new() { ["favourite"] = desk }, 1, "owner");
        await _database.PatchAsync(Editor, bob, new() { ["favourite"] = lamp }, 1, "owner");

        Task<PagedResult<ContentDocument>> Find(string type, string sort, string path, FilterOperator filterOperator, object value, string populate) => _database.QueryAsync(
            Editor,
            new ContentQuery { Status = QueryStatus.Draft, Filter = new FieldFilter(path, filterOperator, value), Sort = [new SortField(sort)], Populate = [populate] },
            type);

        var items = (await Find("item", "amount", "owner.rank", FilterOperator.GreaterThan, 1L, "owner")).Items.ShouldHaveSingleItem();
        IdOf(items).ShouldBe(desk);
        ((ContentDocument)items["owner"]!)["name"].ShouldBe("Bob");

        var owners = (await Find("owner", "rank", "favourite.amount", FilterOperator.LessThan, 20m, "favourite")).Items.ShouldHaveSingleItem();
        IdOf(owners).ShouldBe(bob);
        ((ContentDocument)owners["favourite"]!)["amount"].ShouldBe(12.5m);

        // Through both: the items of an owner whose favourite is the lamp.
        (await Find("item", "name", "owner.favourite.name", FilterOperator.Equal, "Lamp", "owner")).Items.ShouldHaveSingleItem()["id"].ShouldBe(desk);
        (await Find("item", "name", "owner.favourite.name", FilterOperator.NotEqual, "Lamp", "owner")).Items.ShouldHaveSingleItem()["id"].ShouldBe(lamp);
    }

    [FluentCMS.Schema.Collection("owner")]
    private sealed class OwnerRow : ContentItem
    {
        public long? Rank { get; set; }
    }

    [FluentCMS.Schema.Collection("item")]
    private sealed class ItemRow : ContentItem
    {
        public decimal? Amount { get; set; }
    }

    // Drafts differ from what is published, a rule hides one target of each type, and site B has a pair of its own.
    [Fact]
    public async Task ARelationBetweenTheStoragesKeepsToTheStateTheRowRuleAndTheSite()
    {
        using var database = new ServiceDatabase(
            cms => cms.Authorization
                .AddRowRule<OwnerRow>("ranked", ctx => owner => owner.Rank >= 2)
                .AddRowRule<ItemRow>("priced", ctx => item => item.Amount >= 20m),
            Model("json"));

        async Task<(Guid Owner, Guid Item)> Pair(string name, int rank, decimal amount, SiteId site)
        {
            Task<T> At<T>(Func<IContentService, Task<T>> work) => database.AsAsync(Editor, services => work(services.GetRequiredService<IContentService>()), site: site);

            var owner = IdOf(await At(content => content.CreateAsync("owner", new() { ["name"] = name, ["rank"] = rank }, Token)));
            var item = IdOf(await At(content => content.CreateAsync("item", new() { ["name"] = name, ["amount"] = amount, ["owner"] = owner }, Token)));
            await At(content => content.PatchAsync("owner", owner, new() { ["favourite"] = item }, 1, Token));
            await At(content => content.PublishAsync("owner", owner, new LocaleWriteOptions(), Token));
            await At(content => content.PublishAsync("item", item, new LocaleWriteOptions(), Token));
            return (owner, item);
        }

        var low = await Pair("Low", 1, 10m, SiteA);
        var high = await Pair("High", 2, 100m, SiteA);
        var other = await Pair("Other", 3, 100m, SiteB);
        await database.PatchAsync(Editor, high.Owner, new() { ["rank"] = 9 }, 2, "owner");
        await database.PatchAsync(Editor, high.Item, new() { ["amount"] = 900m }, 1, "item");

        async Task ShouldFind(Principal principal, QueryStatus status, string type, string path, object value, SiteId site, params Guid[] ids)
        {
            var query = new ContentQuery { Status = status, Filter = new FieldFilter(path, FilterOperator.GreaterThanOrEqual, value) };
            (await database.QueryAsync(principal, query, type, site: site)).Items.Select(IdOf).ShouldBe(ids, ignoreOrder: true, $"{type} {status} {path} {value}");
        }

        await ShouldFind(Editor, QueryStatus.Published, "item", "owner.rank", 1L, SiteA, low.Item, high.Item);
        await ShouldFind(Editor, QueryStatus.Published, "owner", "favourite.amount", 10m, SiteA, low.Owner, high.Owner);
        await ShouldFind(Editor, QueryStatus.Published, "item", "owner.rank", 9L, SiteA);
        await ShouldFind(Editor, QueryStatus.Published, "owner", "favourite.amount", 900m, SiteA);
        await ShouldFind(Editor, QueryStatus.Draft, "item", "owner.rank", 9L, SiteA, high.Item);
        await ShouldFind(Editor, QueryStatus.Draft, "owner", "favourite.amount", 900m, SiteA, high.Owner);
        await ShouldFind(Editor, QueryStatus.Published, "item", "owner.rank", 1L, SiteB, other.Item);
        await ShouldFind(Editor, QueryStatus.Published, "owner", "favourite.amount", 10m, SiteB, other.Owner);

        async Task ShouldKeepToTheRule(string type, string path, object value, string relation, string target, string rule, Guid shown, Guid hidden)
        {
            var role = database.Database.AddRoleForTest($"Of {rule}", ($"content.{type}.read", null), ($"content.{target}.read", new PermissionConstraints { RowRule = rule }));
            var reader = WithRole(role);
            await ShouldFind(reader, QueryStatus.Published, type, path, value, SiteA, shown);

            var items = (await database.QueryAsync(reader, new ContentQuery { Status = QueryStatus.Published, Populate = [relation] }, type)).Items.ToDictionary(IdOf);
            items.Keys.ShouldBe([shown, hidden], ignoreOrder: true);
            (items[shown][relation] as ContentDocument).ShouldNotBeNull()["name"].ShouldBe("High");
            (items[hidden][relation] as ContentDocument)?.ContainsKey("name").ShouldBeFalse();
            (await database.QueryAsync(reader, new ContentQuery { Status = QueryStatus.Published }, target)).Items.ShouldHaveSingleItem()["name"].ShouldBe("High");
        }

        await ShouldKeepToTheRule("item", "owner.rank", 1L, "owner", "owner", "ranked", high.Item, low.Item);
        await ShouldKeepToTheRule("owner", "favourite.amount", 10m, "favourite", "item", "priced", high.Owner, low.Owner);
    }

    [SqliteFact("the SQL text that SQLite is sent")]
    public void AValueIsReadAtItsPathOfIdsInData()
    {
        Assert.SkipWhen(_isIndexed, "The value comes from the index rows.");
        string Sql(string query)
        {
            var text = _database.Database.Engine().Compile("item", BracketQueryParser.Parse(query)).Rows.ToQueryString();
            return string.Join('\n', text.Split('\n').Where(line => !line.StartsWith(TestProvider.ParameterLinePrefix, StringComparison.Ordinal)));
        }

        var sql = Sql("filter[whole][gt]=1&sort=-part.amount");

        sql.ShouldContain("json_extract(\"c\".\"data\", '$.fwhole01') > @");
        sql.ShouldContain("WHEN json_extract(\"c\".\"data\", '$.fpart001.fpamoun1') IS NULL THEN 0");
        sql.ShouldContain("\"type\" = @");
        Sql("filter[name][null]=true").ShouldContain("COALESCE(json_extract(\"c\".\"data\", '$.fname001'), '') = ''");
    }
}

public sealed class IndexedDocumentQueryTests() : DocumentQueryTests(isIndexed: true);
