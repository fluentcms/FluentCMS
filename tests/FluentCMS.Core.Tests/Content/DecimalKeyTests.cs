using System.Globalization;
using FluentCMS.Core.Content;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Content;

public class DecimalKeyTests
{
    private static readonly string[] Ascending =
    [
        "-79228162514264337593543950335", "-1000", "-12.51", "-12.5", "-12.49", "-12", "-1.5", "-1", "-0.5", "-0.05",
        "-0.0000000000000000000000000001", "0", "0.0000000000000000000000000001", "0.05", "0.5", "0.51", "1", "1.5", "9", "10",
        "12", "12.49", "12.5", "12.51", "100", "1000", "79228162514264337593543950335",
    ];

    [Theory]
    [InlineData("0", "1")]
    [InlineData("12.5", "252125")]
    [InlineData("12.500", "252125")]
    [InlineData("-12.5", "047874~")]
    public void AKeyIsTheOneOfTheRecord(string value, string key) => DecimalKey.Of(Number(value)).ShouldBe(key);

    [Fact]
    public void TheBytesOfTheKeysAreInTheOrderOfTheNumbers() =>
        Ascending.Select(value => DecimalKey.Of(Number(value))).ShouldBeInOrder(SortDirection.Ascending, StringComparer.Ordinal);

    [Fact]
    public void AKeyReadsBackAsItsNumber() =>
        Ascending.ShouldAllBe(value => DecimalKey.Read(DecimalKey.Of(Number(value))) == Number(value));

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("12.5")]
    [InlineData("2023")]
    [InlineData("0479")]
    [InlineData("299999")]
    [InlineData("Oslo, Norway")]
    public void TextThatIsNoKeyHasNoNumber(string text) => DecimalKey.Read(text).ShouldBeNull();

    private static decimal Number(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
}
