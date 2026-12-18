using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class RenderingOptionsTests
{
    [Fact]
    public void BindsTheOriginAndTheLocalesFromConfiguration()
    {
        var options = Options(Site());

        options.Origin.ShouldBe("https://www.example.com");
        options.Locales.ShouldBe(["en", "fr-CA"]);
    }

    [Fact]
    public void AppliesTheCodeAfterTheConfiguration()
    {
        var options = Options(Site(), rendering =>
        {
            rendering.Origin = "https://site.example.com/";
            rendering.Routes.Map("article", ["slug"], entry => $"/{entry.Locale}/articles/{entry["slug"]}");
        });

        options.Origin.ShouldBe("https://site.example.com");
        options.Routes.Find("article").ShouldNotBeNull().Fields.ShouldBe(["slug"]);
    }

    [Fact]
    public void ASecondCallDoesNotBindTheLocalesTwice()
    {
        var services = Services(Site());
        services.AddFluentCmsRendering();
        services.AddFluentCmsRendering(rendering => rendering.Locales.Add("de"));

        var options = services.BuildServiceProvider().GetRequiredService<IOptions<RenderingOptions>>().Value;

        options.Locales.ShouldBe(["en", "fr-CA", "de"]);
    }

    [Theory]
    [InlineData(null, "Origin is not set")]
    [InlineData("", "Origin is not set")]
    [InlineData("www.example.com", "Origin is 'www.example.com'")]
    [InlineData("/site", "Origin is '/site'")]
    [InlineData("ftp://www.example.com", "Origin is 'ftp://www.example.com'")]
    [InlineData("https://www.example.com/blog", "Origin is 'https://www.example.com/blog'")]
    [InlineData("https://www.example.com?a=1", "Origin is 'https://www.example.com?a=1'")]
    [InlineData("https://www.example.com#top", "Origin is 'https://www.example.com#top'")]
    [InlineData("https://user@www.example.com", "Origin is 'https://user@www.example.com'")]
    [InlineData("https://www.example.com/.", "Origin is 'https://www.example.com/.'")]
    [InlineData("https://www.example.com//", "Origin is 'https://www.example.com//'")]
    [InlineData("https://www.example.com\\", "Origin is 'https://www.example.com\\'")]
    [InlineData("https://www.example.com ", "Origin is 'https://www.example.com '")]
    [InlineData(" https://www.example.com", "Origin is ' https://www.example.com'")]
    [InlineData("https://www.example.com\t", "Origin is 'https://www.example.com\t'")]
    public void RefusesAnOriginThatIsNotAnHttpOrigin(string? origin, string error)
    {
        var failure = Should.Throw<OptionsValidationException>(() => Options(Site(origin: origin)));

        failure.Failures.ShouldHaveSingleItem().ShouldContain($"FluentCms:Rendering:{error}");
    }

    [Theory]
    [InlineData("http://localhost:5000", "http://localhost:5000")]
    [InlineData("https://www.example.com", "https://www.example.com")]
    [InlineData("https://www.example.com/", "https://www.example.com")]
    [InlineData("HTTPS://WWW.Example.COM:443", "https://www.example.com")]
    public void KeepsTheOriginAsSchemeHostAndPort(string origin, string expected) =>
        Options(Site(origin: origin)).Origin.ShouldBe(expected);

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("https://cms.example.com/", "https://cms.example.com")]
    [InlineData("HTTP://LocalHost:5000/cms/", "http://localhost:5000/cms")]
    public void KeepsTheMediaUrlWithItsPathWhenItIsSet(string? mediaUrl, string? expected)
    {
        var values = Site();
        values["FluentCms:Rendering:MediaUrl"] = mediaUrl;

        Options(values).MediaUrl.ShouldBe(expected);
    }

    [Theory]
    [InlineData("cms.example.com")]
    [InlineData("/cms")]
    [InlineData("ftp://cms.example.com")]
    [InlineData("https:cms.example.com")]
    [InlineData("https://cms.example.com?a=1")]
    [InlineData("https://user@cms.example.com")]
    public void RefusesAMediaUrlThatIsNotAnHttpUrl(string mediaUrl)
    {
        var values = Site();
        values["FluentCms:Rendering:MediaUrl"] = mediaUrl;

        var failure = Should.Throw<OptionsValidationException>(() => Options(values));

        failure.Failures.ShouldHaveSingleItem().ShouldContain($"FluentCms:Rendering:MediaUrl is '{mediaUrl}'");
    }

    [Fact]
    public void WritesTheLocalesInTheCasingOfCore()
    {
        var options = Options(Site(locales: ["EN-us", "zh-hant-tw"]), rendering => rendering.Locales.Add("FR"));

        options.Locales.ShouldBe(["en-US", "zh-Hant-TW", "fr"]);
    }

    [Fact]
    public void RefusesASiteWithNoLocale()
    {
        var failure = Should.Throw<OptionsValidationException>(() => Options(Site(locales: [])));

        failure.Failures.ShouldHaveSingleItem().ShouldContain("FluentCms:Rendering:Locales is empty");
    }

    [Theory]
    [InlineData("en_US")]
    [InlineData("e")]
    [InlineData("englishlanguage")]
    [InlineData("en-")]
    public void RefusesALocaleThatIsNotALanguageTag(string locale)
    {
        var failure = Should.Throw<OptionsValidationException>(() => Options(Site(locales: ["en", locale])));

        failure.Failures.ShouldHaveSingleItem().ShouldContain($"FluentCms:Rendering:Locales:1 is '{locale}'; it must be a well-formed BCP 47 language tag");
    }

    [Fact]
    public void RefusesALocaleListedTwice()
    {
        var failure = Should.Throw<OptionsValidationException>(() => Options(Site(locales: ["en", "fr", "EN"])));

        failure.Failures.ShouldHaveSingleItem().ShouldContain("FluentCms:Rendering:Locales:2 is 'en', which the list has already.");
    }

    [Fact]
    public void NamesEveryProblemAtOnce()
    {
        var failure = Should.Throw<OptionsValidationException>(() => Options(Site(origin: null, locales: [])));

        failure.Failures.Count().ShouldBe(2);
    }

    [Fact]
    public void ValidatesAtStart()
    {
        var services = Services(Site(origin: null));
        services.AddFluentCmsRendering();

        Should.Throw<OptionsValidationException>(() => services.BuildServiceProvider().GetRequiredService<IStartupValidator>().Validate());
    }

    private static Dictionary<string, string?> Site(string? origin = "https://www.example.com", string[]? locales = null)
    {
        Dictionary<string, string?> values = new() { ["FluentCms:Rendering:Origin"] = origin };
        var list = locales ?? ["en", "fr-CA"];
        for (var index = 0; index < list.Length; index++)
        {
            values[$"FluentCms:Rendering:Locales:{index}"] = list[index];
        }

        return values;
    }

    private static ServiceCollection Services(Dictionary<string, string?> values)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        return services;
    }

    private static RenderingOptions Options(Dictionary<string, string?> values, Action<RenderingOptions>? configure = null)
    {
        var services = Services(values);
        services.AddFluentCmsRendering(configure);
        return services.BuildServiceProvider().GetRequiredService<IOptions<RenderingOptions>>().Value;
    }
}
