using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class ContentRoutesTests
{
    private static readonly Guid Id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Fact]
    public void BuildsThePathOfAnEntryFromItsRoute()
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");

        routes.Find("article")!.PathOf(Entry("article", "fr", ("slug", "bonjour"))).ShouldBe("/fr/articles/bonjour");
    }

    [Fact]
    public void FindsNoRouteForATypeWithout()
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => "/");

        routes.Find("page").ShouldBeNull();
        routes.All.ShouldHaveSingleItem().Type.ShouldBe("article");
    }

    [Fact]
    public void ListsEachFieldOnce()
    {
        var route = new RenderingOptions().Routes.Map("article", ["slug", "category", "slug"], entry => "/");

        route.Fields.ShouldBe(["slug", "category"]);
    }

    [Fact]
    public void RefusesASecondRouteForAType()
    {
        var routes = new RenderingOptions().Routes;
        routes.Map("article", ["slug"], entry => "/");

        Should.Throw<ArgumentException>(() => routes.Map("article", ["id"], entry => "/"))
            .Message.ShouldStartWith("The type 'article' has a route already.");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void RefusesAnEmptyType(string type) =>
        Should.Throw<ArgumentException>(() => new RenderingOptions().Routes.Map(type, [], entry => "/"));

    [Fact]
    public void RefusesAnEmptyField() =>
        Should.Throw<ArgumentException>(() => new RenderingOptions().Routes.Map("article", ["slug", " "], entry => "/"))
            .Message.ShouldStartWith("A field of the route of 'article' is empty.");

    [Theory]
    [InlineData("")]
    [InlineData("articles/hello")]
    [InlineData("//evil.example.com/hello")]
    [InlineData("/\\evil.example.com")]
    [InlineData("https://evil.example.com/hello")]
    [InlineData("/\t/evil.example.com")]
    [InlineData("/\r/evil.example.com")]
    [InlineData("/\n/evil.example.com")]
    [InlineData(" /articles/hello")]
    [InlineData("/articles/hello world")]
    public void RefusesAPathThatIsNotLocal(string path)
    {
        var route = new RenderingOptions().Routes.Map("article", [], entry => path);

        Should.Throw<InvalidOperationException>(() => route.PathOf(Entry("article", "en")))
            .Message.ShouldContain("a path starts with a single '/'");
    }

    [Fact]
    public void RefusesAFieldTheRouteDoesNotList()
    {
        var route = new RenderingOptions().Routes.Map("article", ["slug"], entry => $"/{entry["title"]}");

        Should.Throw<KeyNotFoundException>(() => route.PathOf(Entry("article", "en", ("slug", "hello"))))
            .Message.ShouldBe("The route of 'article' reads the field 'title', which it does not list.");
    }

    private static RouteEntry Entry(string type, string locale, params (string Name, string? Value)[] fields) =>
        new(type, Id, locale, fields.ToDictionary(field => field.Name, field => field.Value));
}
