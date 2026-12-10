namespace FluentCMS.Admin.Administration.Common;

// The label of an item of the library's sortable list, which refuses a blank one: a blank name falls back to the id.
internal static class ItemLabels
{
    public static string Of(string? name, Guid id) => string.IsNullOrWhiteSpace(name) ? id.ToString("D") : name;
}
