using FluentCMS.Plugins.Workflows.Admin.Api;

namespace FluentCMS.Plugins.Workflows.Admin;

// A list read page by page after a cursor. A page may hold no row and still have a next one, since the server looks at a
// limited number of entries for each: the first read follows the cursor a few times before it says that there is none so far
// (W31).
internal sealed class CursorList<T>
{
    // How many pages the first read asks for at most while none has a row.
    public const int FirstPages = 4;

    private readonly List<T> items = [];
    private int reads;

    // Null until the first read ends.
    public IReadOnlyList<T>? Items { get; private set; }

    public string? Next { get; private set; }

    // The first read failed, or the one for more.
    public bool Failed { get; private set; }

    public bool Loading { get; private set; }

    // The read on its way is for more, and holds none of the rows shown.
    public bool LoadingMore { get; private set; }

    // The last page brought no row, and there is more to look at.
    public bool CameEmpty { get; private set; }

    // Starts the list again, and drops what an earlier read may still answer. While keep, the rows shown stay until it answers.
    public Task StartAsync(Func<string?, CancellationToken, Task<(IReadOnlyList<T> Items, string? Next)>> read, bool keep, CancellationToken cancellationToken)
    {
        if (!keep)
        {
            Items = null;
        }

        return ReadAsync(read, start: true, keep, cancellationToken);
    }

    // While again, a read on its way is dropped for this one.
    public Task MoreAsync(Func<string?, CancellationToken, Task<(IReadOnlyList<T> Items, string? Next)>> read, bool again, CancellationToken cancellationToken) =>
        Loading && !again ? Task.CompletedTask : ReadAsync(read, start: false, keep: true, cancellationToken);

    public void Replace(Func<T, T> change)
    {
        for (var at = 0; at < items.Count; at++)
        {
            items[at] = change(items[at]);
        }
    }

    private async Task ReadAsync(Func<string?, CancellationToken, Task<(IReadOnlyList<T> Items, string? Next)>> read, bool start, bool keep, CancellationToken cancellationToken)
    {
        var mine = ++reads;
        (Loading, LoadingMore, CameEmpty) = (true, !start, false);
        if (!start || !keep)
        {
            Failed = false;
        }

        try
        {
            var page = await read(start ? null : Next, cancellationToken);
            for (var pages = 1; start && page is { Items.Count: 0, Next: not null } && pages < FirstPages && mine == reads; pages++)
            {
                page = await read(page.Next, cancellationToken);
            }

            if (mine != reads)
            {
                return;
            }

            if (start)
            {
                items.Clear();
            }

            items.AddRange(page.Items);
            (Items, Next, Failed) = (items, page.Next, false);
            CameEmpty = page is { Items.Count: 0, Next: not null };
        }
        catch (Exception exception) when (WorkflowProblems.IsFailure(exception) && !cancellationToken.IsCancellationRequested)
        {
            // A read nobody asked for leaves the rows as they are.
            if (mine == reads && !(start && keep && Items is not null))
            {
                Failed = true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            if (mine == reads)
            {
                Loading = LoadingMore = false;
            }
        }
    }
}
