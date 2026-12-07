using FluentCMS.Admin;

namespace FluentCMS.Plugins.Mcp.Admin;

// The four pages of the half, one subject under the header "MCP" (decided in slice S5, B1 to B4): each is a link tab on its
// own route, shown only to a caller its access lets in, as the shell's gate of the page asks it.
internal static class McpPages
{
    public const string Clients = "mcp/clients";
    public const string Instructions = "mcp/instructions";
    public const string Prompts = "mcp/prompts";
    public const string Activity = "mcp/activity";

    public static IReadOnlyList<(string Route, string Text)> Reachable(IAdminAccess access)
    {
        List<(string Route, string Text, bool Shown)> all =
        [
            (Clients, "Mcp.Tabs.Clients", access.AllowsForInstance("mcp.manage")),
            (Instructions, "Mcp.Tabs.Instructions", access.Allows("mcp.manage")),
            (Prompts, "Mcp.Tabs.Prompts", access.Allows("mcp.manage")),
            (Activity, "Mcp.Activity.Link", access.Allows("activity.read")),
        ];
        return [.. all.Where(page => page.Shown).Select(page => (page.Route, page.Text))];
    }
}
