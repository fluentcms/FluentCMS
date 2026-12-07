using Bunit;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Mcp.Admin.Tests;

public sealed class McpActivityPageTests : McpTestContext
{
    [Fact]
    public void TheAgentWritesArePagedFiftyAtATime()
    {
        Server.AddActivity(60);
        var cut = Render<McpActivityPage>();
        cut.WaitForAssertion(() => cut.FindAll("tbody tr").Count.ShouldBe(50));
        cut.Find("[role=status]").TextContent.ShouldBe("Page 1 of 2");

        cut.FindAll("button").First(button => button.TextContent.Trim() == "2" || button.GetAttribute("aria-label")?.EndsWith(" 2", StringComparison.Ordinal) == true).Click();

        cut.WaitForAssertion(() => cut.FindAll("tbody tr").Count.ShouldBe(10));
        cut.Find("[role=status]").TextContent.ShouldBe("Page 2 of 2");
        Server.Requests[^1].Path.ShouldContain("page=2");
    }
}
