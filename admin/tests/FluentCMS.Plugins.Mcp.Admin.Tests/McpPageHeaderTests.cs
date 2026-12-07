using Bunit;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Mcp.Admin.Tests;

// The MCP pages share one header with a link tab per page the caller reaches (B1 to B4).
public sealed class McpPageHeaderTests : McpTestContext
{
    [Fact]
    public void EveryPageTheCallerReachesIsATabUnderTheHeadingMcp()
    {
        var cut = Render<McpActivityPage>();

        cut.Find("h1").TextContent.ShouldBe("MCP");
        Tabs(cut).ShouldBe([("Clients", "mcp/clients"), ("Instructions", "mcp/instructions"), ("Prompts", "mcp/prompts"), ("Agent writes", "mcp/activity")]);
    }

    [Fact]
    public void ManagingMcpInTheSiteOnlyLeavesTheClientsOut()
    {
        Admin.SiteOnly.Add("mcp.manage");

        var cut = Render<McpPromptsPage>();

        Tabs(cut).Select(tab => tab.Text).ShouldBe(["Instructions", "Prompts", "Agent writes"]);
    }

    [Fact]
    public void WithoutActivityTheAgentWritesAreNoTab()
    {
        Admin.Denied.Add("activity.read");

        var cut = Render<McpInstructionsPage>();

        Tabs(cut).Select(tab => tab.Text).ShouldBe(["Clients", "Instructions", "Prompts"]);
    }

    [Fact]
    public void APageThatIsTheOnlyOneReachedHasItsOwnTitleAndNoTabs()
    {
        Admin.Denied.Add("mcp.manage");

        var cut = Render<McpActivityPage>();

        cut.Find("h1").TextContent.ShouldBe("Agent writes");
        Tabs(cut).ShouldBeEmpty();
    }

    private static (string Text, string? Href)[] Tabs<T>(IRenderedComponent<T> cut)
        where T : Microsoft.AspNetCore.Components.IComponent =>
        [.. cut.FindAll("[role=tablist] a, nav.fl-tabs a, .fl-tabs a").Select(tab => (tab.TextContent.Trim(), tab.GetAttribute("href"))).Distinct()];
}
