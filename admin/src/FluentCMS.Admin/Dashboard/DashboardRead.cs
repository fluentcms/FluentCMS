namespace FluentCMS.Admin.Dashboard;

internal enum PartStatus
{
    Loading,
    Loaded,
    Failed,
}

// One read of the home page, which feeds one part or two, as the drafts feed a tile and a card. It loads on its own: a read
// that fails marks its parts failed, and no other, until a retry. A read the page cancelled, as it was left, changes nothing.
internal sealed class DashboardRead<T>(Func<CancellationToken, Task<T>> read, Action changed, CancellationToken cancellation)
    where T : class
{
    private bool _running;

    public PartStatus Status { get; private set; } = PartStatus.Loading;

    public T? Value { get; private set; }

    public async Task LoadAsync()
    {
        if (_running || Status == PartStatus.Loaded || cancellation.IsCancellationRequested)
        {
            return;
        }

        _running = true;
        if (Status == PartStatus.Failed)
        {
            Status = PartStatus.Loading;
            changed();
        }

        try
        {
            Value = await read(cancellation);
            Status = PartStatus.Loaded;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
#pragma warning disable CA1031 // Whatever stops a part from loading, the home page shows it failed and goes on with the others.
        catch (Exception)
#pragma warning restore CA1031
        {
            Status = PartStatus.Failed;
        }
        finally
        {
            _running = false;
        }

        changed();
    }
}
