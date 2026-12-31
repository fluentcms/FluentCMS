using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Data.Tests.Query;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// Filters and sorts on what data holds (decision record 0017), each compared with the same operation in memory on the values a
// reader of the entries is given. The query tests of a type with tables run for a document type in DocumentStorageTests.
public sealed class DocumentQueryTests : IDisposable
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

    private readonly ServiceDatabase _database = new(schema: Model("json"));

    public void Dispose() => _database.Dispose();

    // The type of card.value, a field of a component of the host, is the host's to change.
    private static SchemaModel Model(string valueType) => SampleSchema.NewBuilder()
        .AddComponent("card", component => component.Field("value", valueType))
        .AddCollection("owner", type => type
            .Localized()
            .Field("name", "text", field => field.Localizable())
            .Field("rank", "integer")
            .Field("favourite", "relation", field => field.Relation("item")))
        .AddRuntimeDefinitions(Definitions)
        .Build();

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

    private async Task ShouldAgreeWithAReaderAsync(string field, FilterOperator[] operators, object?[] values, object[] operands)
    {
        foreach (var (value, index) in values.Select((value, index) => (value, index)))
        {
            await AddAsync($"Item {index}", field, value);
        }

        await AddAsync("Another null", field, null);
        await ShouldAgreeWithAReaderAsync(query => _database.QueryAsync(Editor, query, "item"), field, operators, operands);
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

    // SQL Server takes no contains or startsWith with an operand this long, for a type with tables either.
    [Theory]
    [InlineData("text")]
    [InlineData("part.text")]
    public Task TextIsComparedWithALongOperand(string field) => ShouldAgreeWithAReaderAsync(
        field,
        Equality,
        ["y", new string('y', 5000), new string('y', 5000) + "end", null],
        [new string('y', 5000) + "end", new string('y', 5000)]);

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

        await ShouldAgreeWithAReaderAsync(query => _database.QueryAsync(Editor, query, "item"), "name", Text, ["Ann", "", "e"], isRequired: true);
        (await ItemsAsync(new FieldFilter("name", FilterOperator.Equal, ""))).Items.Select(item => item["whole"]).ShouldBe([3L, 4L], ignoreOrder: true);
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
    public async Task AValueOfAnotherKindIsNoValue(string type)
    {
        foreach (var json in new[] { "12", "-3", "12.5", "\"12\"", "\"\"", "\"x\"", "true", "false", "99999999999999999999", "9223372036854775807", "[1]", """{"a":1}""" })
        {
            await AddAsync($"Item {json}", "card.value", JsonNode.Parse(json));
        }

        await AddAsync("None", "whole", 1);
        using var changed = _database.Database.NewInstance(Model(type));
        object[] operands = type switch { "integer" => [12L, 0L, 1L], "text" => ["12", "x", "", "tr"], _ => [true, false] };

        await ShouldAgreeWithAReaderAsync(
            query => AsAsync(changed, Editor, services => services.GetRequiredService<IContentService>().QueryAsync("item", query, Token)),
            "card.value",
            type switch { "integer" => Ordered, "text" => Text, _ => Equality },
            operands);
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

    [SqliteFact("the SQL text that SQLite is sent")]
    public void AValueIsReadAtItsPathOfIdsInData()
    {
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
