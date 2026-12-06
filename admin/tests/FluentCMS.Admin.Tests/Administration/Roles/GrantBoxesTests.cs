using FluentCMS.Admin.Administration.Roles;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Administration.Roles;

// Which pattern gives a box of the grid or of a check list, segment by segment as the server matches.
public sealed class GrantBoxesTests
{
    [Theory]
    [InlineData("*", "content.article.read", true)]
    [InlineData("*", "content.*.read", true)]
    [InlineData("content.*.read", "content.article.read", true)]
    [InlineData("content.*.*", "content.*.read", true)]
    [InlineData("content.article.*", "content.article.purge", true)]
    [InlineData("*.manage", "users.manage", true)]
    [InlineData("*.manage", "settings.media.manage", false)]
    [InlineData("media.*", "media.read", true)]
    [InlineData("content.*.read", "content.*.read", false)]
    [InlineData("content.article.read", "content.article.read", false)]
    [InlineData("content.*.read", "content.article.update", false)]
    public void APatternCoversWhatItNames(string pattern, string permission, bool covers) =>
        GrantBoxes.Covers(pattern, permission).ShouldBe(covers);

    [Fact]
    public void ACellIsNamedByItsTypeAndOperationOrTheirPatterns()
    {
        GrantBoxes.Cell("article", "read").ShouldBe("content.article.read");
        GrantBoxes.Cell(null, "read").ShouldBe("content.*.read");
        GrantBoxes.Cell("article", null).ShouldBe("content.article.*");
        GrantBoxes.Cell(null, null).ShouldBe("content.*.*");
    }
}
