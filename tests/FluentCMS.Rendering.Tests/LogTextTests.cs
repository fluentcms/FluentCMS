using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class LogTextTests
{
    [Theory]
    [InlineData("a\u0000b\u001bc\u0085d", "a\uFFFDb\uFFFDc\uFFFDd")]
    [InlineData("a\r\nb\u2028c\u2029d", "a\uFFFD\uFFFDb\uFFFDc\uFFFDd")]
    [InlineData("a\u202Eb\u2066c\u200Bd\uFEFFe", "a\uFFFDb\uFFFDc\uFFFDd\uFFFDe")]
    [InlineData("a\U000E0041b", "a\uFFFDb")]
    [InlineData("/\u00E9t\u00E9 \U0001F600", "/\u00E9t\u00E9 \U0001F600")]
    [InlineData(null, "")]
    public void ReplacesTheCharactersThatChangeHowALineShows(string? text, string expected) => LogText.Of(text).ShouldBe(expected);

    [Fact]
    public void CutsALongTextAndNoCharacterInTwo()
    {
        LogText.Of(new string('x', 200)).ShouldBe(new string('x', 200));
        LogText.Of(new string('x', 201)).ShouldBe(new string('x', 200) + "...");
        LogText.Of(new string('x', 199) + "\U0001F600").ShouldBe(new string('x', 199) + "...");
    }
}
