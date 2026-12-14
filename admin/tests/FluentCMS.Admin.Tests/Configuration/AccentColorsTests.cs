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

    // What Chrome draws for the library's soft grounds and its own dark text shade.
    [Theory]
    [InlineData("#00205b", "#e5e9f0", "#d2d9e5", "#111c2f", "#0e1d36", "#6a80a5")]
    [InlineData("#73695a", "#f2f1ef", "#e7e6e3", "#292b2f", "#343436", "#b0aaa1")]
    [InlineData("#0f6cbd", "#ebf2fa", "#dbe7f6", "#192c43", "#1a3555", "#84aedd")]
    [InlineData("#ffd400", "#fffcf0", "#fff9e3", "#44412f", "#5e5633", "#ffe99c")]
    [InlineData("#000000", "#e1e1e1", "#cacaca", "#0a0e14", "#06080d", "#555555")]
    [InlineData("#ffffff", "#ffffff", "#ffffff", "#444850", "#5e6269", "#ffffff")]
    public void TheAccentMixesInOklabAsTheBrowserDoes(string accent, string soft, string softHover, string darkSoft, string darkSoftHover, string darkText)
    {
        AccentColors.Mix(accent, "#ffffff", 0.09).ShouldBe(soft);
        AccentColors.Mix(accent, "#ffffff", 0.16).ShouldBe(softHover);
        AccentColors.Mix(accent, "#141922", 0.24).ShouldBe(darkSoft);
        AccentColors.Mix(accent, "#141922", 0.36).ShouldBe(darkSoftHover);
        AccentColors.Mix(accent, "#ffffff", 0.55).ShouldBe(darkText);
    }

    // The library's accent passes as it is in light, and its own dark text shade in dark.
    [Fact]
    public void AnAccentThatReachesTheContrastIsItsOwnTextShade()
    {
        AccentColors.LightText("#154ef2").ShouldBe("#154ef2");
        AccentColors.DarkText("#0f6cbd").ShouldBe(AccentColors.Mix("#0f6cbd", "#ffffff", 0.55));
        AccentColors.AccentText("#0f6cbd").ShouldBe($"light-dark({AccentColors.LightText("#0f6cbd")}, {AccentColors.DarkText("#0f6cbd")})");
    }

    // Every gray, and accents of each hue, light and dark, on the surface, the muted surface, the soft accent and its hover.
    [Fact]
    public void TheTextShadeOfAnyAccentReachesFourAndAHalfToOneOnTheGroundsOfEachTheme()
    {
        var accents = Enumerable.Range(0, 256).Select(level => $"#{level:x2}{level:x2}{level:x2}")
            .Concat(["#00205b", "#73695a", "#ffd400", "#00e5ff", "#ff6ad5", "#7cfc00", "#ff0000", "#8a8aff", "#0000ff", "#1a0033", "#006400", "#800000"]);
        foreach (var accent in accents)
        {
            var light = AccentColors.LightText(accent);
            foreach (var ground in new[] { "#ffffff", "#f0f2f5", AccentColors.Mix(accent, "#ffffff", 0.09), AccentColors.Mix(accent, "#ffffff", 0.16) })
            {
                Contrast(light, ground).ShouldBeGreaterThanOrEqualTo(4.5, $"{accent} on {ground}");
            }

            var dark = AccentColors.DarkText(accent);
            foreach (var ground in new[] { "#141922", "#1f2633", AccentColors.Mix(accent, "#141922", 0.24), AccentColors.Mix(accent, "#141922", 0.36) })
            {
                Contrast(dark, ground).ShouldBeGreaterThanOrEqualTo(4.5, $"{accent} on {ground}");
            }
        }
    }

    // An accent whose own shade would pass at 4.51:1 is darkened until it reaches the margin (#3986).
    [Fact]
    public void AShadeJustAboveFourAndAHalfToOneIsTakenFurtherToTheMargin()
    {
        var almost = AccentColors.Mix("#73695a", "#000000", 0.98);
        new[] { "#ffffff", "#f0f2f5", AccentColors.Mix("#73695a", "#ffffff", 0.09), AccentColors.Mix("#73695a", "#ffffff", 0.16) }
            .Min(ground => Contrast(almost, ground)).ShouldBeInRange(4.5, AccentColors.SoughtContrast);

        var light = AccentColors.LightText("#73695a");
        light.ShouldNotBe(almost);
        Contrast(light, AccentColors.Mix("#73695a", "#ffffff", 0.16)).ShouldBeGreaterThanOrEqualTo(AccentColors.SoughtContrast);
    }

    // The browser may round a channel of a soft ground one step away from this mix: the shade still reaches 4.5:1 on every
    // ground one step away in any channel.
    [Fact]
    public void TheTextShadeReachesFourAndAHalfToOneOnSoftGroundsRoundedOneStepAway()
    {
        var accents = Enumerable.Range(0, 256).Select(level => $"#{level:x2}{level:x2}{level:x2}")
            .Concat(["#154ef2", "#0f6cbd", "#00205b", "#73695a", "#ffd400", "#00e5ff", "#ff6ad5", "#7cfc00", "#ff0000", "#8a8aff", "#0000ff", "#1a0033", "#006400", "#800000"]);
        foreach (var accent in accents)
        {
            var light = AccentColors.LightText(accent);
            foreach (var ground in new[] { AccentColors.Mix(accent, "#ffffff", 0.09), AccentColors.Mix(accent, "#ffffff", 0.16) }.SelectMany(OneStepAway))
            {
                Contrast(light, ground).ShouldBeGreaterThanOrEqualTo(4.5, $"{accent} on {ground}");
            }

            var dark = AccentColors.DarkText(accent);
            foreach (var ground in new[] { AccentColors.Mix(accent, "#141922", 0.24), AccentColors.Mix(accent, "#141922", 0.36) }.SelectMany(OneStepAway))
            {
                Contrast(dark, ground).ShouldBeGreaterThanOrEqualTo(4.5, $"{accent} on {ground}");
            }
        }
    }

    // The accent of the library and the one the configuration guide shows keep the shades they had at 4.5:1.
    [Fact]
    public void TheMarginLeavesTheShippedAndDocumentedAccentsAsTheyWere()
    {
        AccentColors.LightText("#154ef2").ShouldBe("#154ef2");
        AccentColors.DarkText("#154ef2").ShouldBe(AccentColors.Mix("#154ef2", "#ffffff", 0.55));
        AccentColors.LightText("#0f6cbd").ShouldBe(AccentColors.Mix("#0f6cbd", "#000000", 0.97));
        AccentColors.DarkText("#0f6cbd").ShouldBe(AccentColors.Mix("#0f6cbd", "#ffffff", 0.55));
    }

    private static IEnumerable<string> OneStepAway(string hex)
    {
        int[] channels = [.. Enumerable.Range(0, 3).Select(index => Convert.ToInt32(hex.Substring(1 + (index * 2), 2), 16))];
        foreach (var red in new[] { -1, 0, 1 })
        {
            foreach (var green in new[] { -1, 0, 1 })
            {
                foreach (var blue in new[] { -1, 0, 1 })
                {
                    yield return $"#{Math.Clamp(channels[0] + red, 0, 255):x2}{Math.Clamp(channels[1] + green, 0, 255):x2}{Math.Clamp(channels[2] + blue, 0, 255):x2}";
                }
            }
        }
    }

    private static double Contrast(string first, string second)
    {
        var (lighter, darker) = (AccentColors.Luminance(first), AccentColors.Luminance(second)) is var (a, b) && a > b ? (a, b) : (b, a);
        return (lighter + 0.05) / (darker + 0.05);
    }
}
