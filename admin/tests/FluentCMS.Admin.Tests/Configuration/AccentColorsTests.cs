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

    private static double Contrast(string first, string second)
    {
        var (lighter, darker) = (AccentColors.Luminance(first), AccentColors.Luminance(second)) is var (a, b) && a > b ? (a, b) : (b, a);
        return (lighter + 0.05) / (darker + 0.05);
    }
}
