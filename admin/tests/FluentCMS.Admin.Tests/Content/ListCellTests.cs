using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Lists;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Content;

// The cell the list shows for each core field type, found in the registry by the type's name as the list finds it.
public sealed class ListCellTests : AdminTestContext
{
    private static readonly Guid Related = Guid.Parse("0193a1b2-0000-7000-8000-000000000042");

    public ListCellTests()
    {
        // A 24-hour clock, as ContentListPageTests compares moments: a 12-hour one spaces "PM" differently on ICU.
        UseInterfaceCulture("en-GB");
        UseNeutralResources();
        Start();
    }

    public static TheoryData<string, string, string> Values => new()
    {
        { "text", "\"Hello\"", "Hello" },
        { "longText", "\"A long text\"", "A long text" },
        { "email", "\"ada@example.com\"", "ada@example.com" },
        { "integer", "1204", "1,204" },
        { "decimal", "1204.5", "1,204.5" },
        { "boolean", "true", "Yes" },
        { "boolean", "false", "No" },
        { "date", "\"2026-11-24\"", "24 Nov 2026" },
        { "dateTime", "\"2026-11-26T18:00:00Z\"", "26 Nov 2026, 18:00" },
        { "select", "[\"b\", \"a\"]", "b, a" },
        { "json", "{\"a\":1}", "{\"a\":1}" },
        { "relation", $"[{{\"id\":\"{Related}\"}}, {{\"id\":\"not an id\"}}]", $"{Related}" },
        { "relation", "null", "" },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void EachFieldTypeHasACellThatShowsItsValue(string type, string json, string expected)
    {
        var cell = Services.GetRequiredService<ListCellRegistry>().CellFor(type);
        cell.ShouldNotBe(typeof(TextListCell));
        var entry = new ContentEntry { Locale = "en", Fields = new JsonObject { ["field"] = JsonNode.Parse(json) } };
        var field = new SchemaFieldDescription { Name = "field", Type = type, Validation = new FieldValidationDescription() };

        var rendered = Render(builder =>
        {
            builder.OpenComponent(0, cell);
            builder.AddComponentParameter(1, nameof(ListCellBase.Field), field);
            builder.AddComponentParameter(2, nameof(ListCellBase.Entry), entry);
            builder.CloseComponent();
        });

        string.Concat(rendered.Nodes.Select(node => node.TextContent)).Trim().ShouldBe(expected);
    }
}
