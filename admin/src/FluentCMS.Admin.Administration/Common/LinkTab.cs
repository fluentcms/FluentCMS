using FluentCMS.Components;

namespace FluentCMS.Admin.Administration.Common;

// A tab of LinkTabs: its value, its text, its address relative to the app's base, and its count, null until it is read.
public sealed record LinkTab(string Value, string Text, string Href, long? Count = null)
{
    // A dot after the text, with what it means for a screen reader: "a role of yours requires two-factor sign-in".
    public FlTabStatus? Status { get; init; }

    public string? StatusText { get; init; }

    // The query parameter that names the tab of a page, as users?tab=invitations; a page reads it with
    // [SupplyParameterFromQuery(Name = LinkTab.QueryName)].
    public const string QueryName = "tab";

    // The address of a tab that is a query on the page's route; the first tab, given no value, is the route alone.
    public static string Of(string route, string? tab) => tab is null ? route : $"{route}?{QueryName}={Uri.EscapeDataString(tab)}";

    // The value of the tab the address names among those given, in any case, or the first.
    public static string Chosen(string? asked, params string[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values.FirstOrDefault(value => string.Equals(value, asked, StringComparison.OrdinalIgnoreCase)) ?? values[0];
    }
}
