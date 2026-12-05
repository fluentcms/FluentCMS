using System.Linq.Expressions;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Providers;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Query.RowFilter;

namespace FluentCMS.Data.Tests.Query;

// What the JSON filters refuse or choose before any SQL runs, so without the database of JsonFilterTests.
public sealed class JsonFilterInputTests
{
    private static readonly IJsonSqlDialect Dialect = TestProvider.Offline().JsonDialect;

    [Theory]
    [InlineData("a.b")]
    [InlineData("a[0]")]
    [InlineData("x') OR ('1'='1")]
    [InlineData("")]
    public void APathDeeperThanOneLevelOrNotAPlainNameIsRejected(string field)
    {
        Should.Throw<ArgumentException>(() => Dialect.ScalarEquals(Expression.Constant("{}"), field, JsonScalarType.Text, Bind("x")));
        Should.Throw<ArgumentException>(() => Dialect.ScalarContains(Expression.Constant("{}"), field, Bind("x")));
        Should.Throw<ArgumentException>(() => Dialect.ArrayContains(Expression.Constant("{}"), field, Bind("x")));
    }

    [Fact]
    public void AValueOfTheWrongClrTypeIsRejected() =>
        Should.Throw<ArgumentException>(() => Dialect.ScalarEquals(Expression.Constant("{}"), "minutes", JsonScalarType.WholeNumber, Bind("12")));

    [Theory]
    [InlineData("text", JsonScalarType.Text)]
    [InlineData("longText", JsonScalarType.Text)]
    [InlineData("email", JsonScalarType.Text)]
    [InlineData("url", JsonScalarType.Text)]
    [InlineData("slug", JsonScalarType.Text)]
    [InlineData("select", JsonScalarType.Text)]
    [InlineData("date", JsonScalarType.Text)]
    [InlineData("dateTime", JsonScalarType.Text)]
    [InlineData("integer", JsonScalarType.WholeNumber)]
    [InlineData("decimal", JsonScalarType.DecimalNumber)]
    [InlineData("boolean", JsonScalarType.Boolean)]
    [InlineData("json", null)]
    [InlineData("blocks", null)]
    [InlineData("richText", null)]
    [InlineData("relation", null)]
    public void EachFieldTypeHasOneComparison(string fieldType, JsonScalarType? expected) =>
        JsonScalar.TypeOf(fieldType).ShouldBe(expected);
}
