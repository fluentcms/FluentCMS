using FluentCMS.Admin.Api;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Plugins.Sample;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Content;

// What the editors of the core field types share and do not draw: the field of an error, the label, the registry and the
// slug. The editors themselves are checked again once they are rebuilt (#3743).
public sealed class FieldEditorTests
{
    [Theory]
    [InlineData("title", "title")]
    [InlineData("seo.metaTitle", "seo")]
    [InlineData("sections[0].text", "sections")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void AnErrorPathIsInTheFieldOfItsFirstSegment(string? path, string? field) =>
        ContentFormLayout.FieldOf(path).ShouldBe(field);

    [Fact]
    public void TheLabelIsTheDisplayLabelOrTheNameMadeReadable()
    {
        FieldEditorBase.LabelOf(Plain("metaTitle")).ShouldBe("Meta title");
        FieldEditorBase.LabelOf(Plain("seoURL")).ShouldBe("Seo url");
        FieldEditorBase.LabelOf(Plain("title") with { Display = new FieldDisplayDescription { Label = "Headline" } }).ShouldBe("Headline");
    }

    [Fact]
    public void TheRegistryFindsTheEditorLastAddedForAFieldType()
    {
        var registry = new FieldEditorRegistry();
        registry.Add<MisinjectedEditor>("text");
        registry.Add<RatingEditor>("text");

        registry.Find("text")!.Editor.ShouldBe(typeof(RatingEditor));
        registry.Find("media").ShouldBeNull();
    }

    [Theory]
    [InlineData("Hello, World!", null, "hello-world")]
    [InlineData("  Crème brûlée  ", null, "creme-brulee")]
    [InlineData("Straße & Œuvre", null, "strasse-oeuvre")]
    [InlineData("Привет мир", null, "привет-мир")]
    [InlineData("مـرحبا بالعالم", null, "مرحبا-بالعالم")]
    [InlineData("one two three", 7, "one-two")]
    [InlineData("!!!", null, "")]
    public void ASlugIsMadeAsTheServerMakesIt(string source, int? maxLength, string slug) =>
        Slugs.Slugify(source, maxLength).ShouldBe(slug);

    private static SchemaFieldDescription Plain(string name) => new() { Name = name, Type = "text", Validation = new FieldValidationDescription() };
}
