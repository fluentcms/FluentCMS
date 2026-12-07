using System.Globalization;
using FluentCMS.Admin.Configuration;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Configuration;

public sealed class AccentColorsTests
{
    [Theory]
    [InlineData("#ffd400", "#000000")]
    [InlineData("#00205b", "#ffffff")]
    [InlineData("#154ef2", "#ffffff")]
    [InlineData("#fff", "#000000")]
    [InlineData("#ffd400cc", "#000000")]
    [InlineData("#00205B", "#ffffff")]
    public void TheColorOnTheAccentIsBlackOrWhiteWhicheverContrastsMore(string accent, string onAccent) =>
        AccentColors.OnAccent(accent).ShouldBe(onAccent);

    // Every gray from black to white, which spans every luminance an accent can have.
    [Fact]
    public void TheColorOnAnyAccentContrastsWithItByAtLeastFourAndAHalfToOne()
    {
        for (var level = 0; level <= 255; level++)
        {
            var accent = $"#{level:x2}{level:x2}{level:x2}";
            var onAccent = AccentColors.OnAccent(accent);

            Contrast(accent, onAccent).ShouldBeGreaterThanOrEqualTo(4.5, accent);
        }
    }

    // The library's accent passes as it is; a light one is darkened.
    [Theory]
    [InlineData("#154ef2", "#154ef2")]
    [InlineData("#00205b", "#00205b")]
    public void AnAccentThatReachesTheContrastIsItsOwnTextShade(string accent, string shade) =>
        AccentColors.TextShade(accent).ShouldBe(shade);

    // Every gray, and a light accent of each hue, on the library's muted surface and on the soft accent.
    [Fact]
    public void TheTextShadeOfAnyAccentReachesFourAndAHalfToOneOnTheGroundsItIsDrawnOn()
    {
        var accents = Enumerable.Range(0, 256).Select(level => $"#{level:x2}{level:x2}{level:x2}")
            .Concat(["#ffd400", "#00e5ff", "#ff6ad5", "#7cfc00", "#ff0000", "#8a8aff"]);
        foreach (var accent in accents)
        {
            var shade = AccentColors.TextShade(accent);

            Contrast(shade, "#f0f2f5").ShouldBeGreaterThanOrEqualTo(4.5, accent);
            Contrast(shade, Soft(accent)).ShouldBeGreaterThanOrEqualTo(4.5, accent);
        }

        AccentColors.AccentText("#ffd400").ShouldBe($"light-dark({AccentColors.TextShade("#ffd400")}, color-mix(in oklab, var(--fl-color-accent), #FFFFFF 45%))");
    }

    private static string Soft(string accent) =>
        "#" + string.Concat(Enumerable.Range(0, 3).Select(index => Convert.ToInt32(accent.Substring(1 + (2 * index), 2), 16))
            .Select(channel => ((int)Math.Round(channel + ((255 - channel) * 0.84))).ToString("x2", CultureInfo.InvariantCulture)));

    private static double Contrast(string first, string second)
    {
        var (lighter, darker) = (AccentColors.Luminance(first), AccentColors.Luminance(second)) is var (a, b) && a > b ? (a, b) : (b, a);
        return (lighter + 0.05) / (darker + 0.05);
    }
}
