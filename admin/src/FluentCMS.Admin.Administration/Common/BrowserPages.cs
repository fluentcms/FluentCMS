namespace FluentCMS.Admin.Administration.Common;

// The read of a list whose API answers every record at once, as GET /api-keys: the search and the pages are made in the
// browser, over the records in the order the page gives them.
internal static class BrowserPages
{
    public static RecordPage<TItem> Of<TItem>(IEnumerable<TItem> records, RecordQuery query, Func<TItem, string, bool> matches)
    {
        List<TItem> found = query.Search is { } search ? [.. records.Where(record => matches(record, search))] : [.. records];
        var skipped = Math.Min((long)(query.Page - 1) * query.PageSize, found.Count);
        return new([.. found.Skip((int)skipped).Take(query.PageSize)], found.Count);
    }
}
