using FluentCMS.Client;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class ResolvedReferencesTests
{
    private static readonly Guid Id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly ImageAsset Image = new() { Urls = new MediaUrls("/media/harbour.png", null, null) };

    [Fact]
    public void GivesThePathsAndTheImagesItWasBuiltWith()
    {
        var references = new ResolvedReferences(
            new Dictionary<(string Type, Guid Id), string> { [("article", Id)] = "/articles/boats" },
            new Dictionary<Guid, ImageAsset> { [Id] = Image });

        references.PathOf("article", Id).ShouldBe("/articles/boats");
        references.PathOf("page", Id).ShouldBeNull();
        references.PathOf("article", Guid.Empty).ShouldBeNull();
        references.ImageOf(Id).ShouldBeSameAs(Image);
        references.ImageOf(Guid.Empty).ShouldBeNull();
    }

    [Fact]
    public void HoldsNothingWhenNothingIsGiven()
    {
        new ResolvedReferences().PathOf("article", Id).ShouldBeNull();
        new ResolvedReferences().ImageOf(Id).ShouldBeNull();
    }

    [Fact]
    public void DoesNotChangeWithTheDictionariesItWasBuiltFrom()
    {
        Dictionary<(string Type, Guid Id), string> paths = new() { [("article", Id)] = "/articles/boats" };
        Dictionary<Guid, ImageAsset> images = new() { [Id] = Image };
        var references = new ResolvedReferences(paths, images);

        paths[("article", Id)] = "https://elsewhere.example.com";
        images.Clear();

        references.PathOf("article", Id).ShouldBe("/articles/boats");
        references.ImageOf(Id).ShouldBeSameAs(Image);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("articles/boats")]
    [InlineData("//elsewhere.example.com")]
    [InlineData("https://elsewhere.example.com")]
    [InlineData("javascript:alert(1)")]
    public void RefusesAPathThatIsNotLocal(string? path) =>
        Should.Throw<ArgumentException>(() => new ResolvedReferences(new Dictionary<(string Type, Guid Id), string> { [("article", Id)] = path! }))
            .Message.ShouldContain("a path starts with a single '/'");

    [Fact]
    public void RefusesAnEmptyTypeAndAnImageThatIsNull()
    {
        Should.Throw<ArgumentException>(() => new ResolvedReferences(new Dictionary<(string Type, Guid Id), string> { [(" ", Id)] = "/articles/boats" }));
        Should.Throw<ArgumentException>(() => new ResolvedReferences(images: new Dictionary<Guid, ImageAsset> { [Id] = null! }));
    }
}
