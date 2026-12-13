using System.Globalization;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Schema;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.ServiceDatabase;

namespace FluentCMS.Data.Tests.Content;

// A decimal with a precision and no scale has a column of scale 0, so the field takes whole numbers only and every
// provider stores what the version history records (#4043).
public sealed class DecimalPrecisionTests : IDisposable
{
    private static readonly SchemaModel Model = SampleSchema.NewBuilder()
        .AddCollection("tally", type => type
            .Field("count", "decimal", field => field.Setting(FieldSettings.Precision, 4))
            .Field("price", "decimal", field => field.Setting(FieldSettings.Precision, 6).Setting(FieldSettings.Scale, 2)))
        .Build();

    private readonly ServiceDatabase _database = new(schema: Model);

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task AWholeNumberReadsBackTheSameFromTheRowsAndTheHistory()
    {
        var id = IdOf(await _database.CreateAsync(Editor, new() { ["count"] = "1234.00", ["price"] = 1234.56m }, "tally"));
        await _database.PublishAsync(Editor, id, type: "tally");

        var draft = (await _database.GetAsync(Editor, id, type: "tally")).ShouldNotBeNull();
        var published = (await _database.GetAsync(Editor, id, new GetOptions { Status = QueryStatus.Published }, type: "tally")).ShouldNotBeNull();
        var version = (await _database.VersionAsync(Editor, id, 1, type: "tally")).ShouldNotBeNull();

        foreach (var entry in new[] { draft, published, version })
        {
            Convert.ToDecimal(entry["count"], CultureInfo.InvariantCulture).ShouldBe(1234m);
            Convert.ToDecimal(entry["price"], CultureInfo.InvariantCulture).ShouldBe(1234.56m);
        }

        Convert.ToDecimal(_database.Row("cms_tally", id)["count"], CultureInfo.InvariantCulture).ShouldBe(1234m);
        Convert.ToDecimal(_database.PublishedRow("cms_tally", id)!["count"], CultureInfo.InvariantCulture).ShouldBe(1234m);
        JsonNode.Parse(_database.Versions(id)[^1].Snapshot)!["count"]!.GetValue<decimal>().ShouldBe(1234m);
    }

    [Fact]
    public async Task AFractionIsRefusedAndNothingIsStored()
    {
        var footprint = _database.Read(context => context.Versions.Count());

        var refused = await Should.ThrowAsync<ValidationException>(() => _database.CreateAsync(Editor, new() { ["count"] = 123.4m }, "tally"));

        var error = refused.Errors.ShouldHaveSingleItem();
        error.Path.ShouldBe("count");
        error.Code.ShouldBe(ValidationErrorCodes.InvalidValue);
        error.Message.ShouldContain("has 1 decimal places, more than the 0 the field allows");
        _database.Read(context => context.Versions.Count()).ShouldBe(footprint);
    }
}
