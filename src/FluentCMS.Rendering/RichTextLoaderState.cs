using System.Collections.Concurrent;

namespace FluentCMS.Rendering;

// What RichTextLoader learns of the host for the app's lifetime: which routed types are singletons, the largest batch its
// MaxFilterNodes takes, whether its MaxPageSize refuses a batch's page size, and which failures were logged as warnings.
internal sealed class RichTextLoaderState
{
    private int batchSize = RichTextLoader.BatchSize;
    private volatile bool pageSizeRefused;

    public ConcurrentDictionary<string, byte> Singletons { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, byte> Warned { get; } = new(StringComparer.Ordinal);

    public int BatchSize
    {
        get => Volatile.Read(ref batchSize);
        set => Volatile.Write(ref batchSize, value);
    }

    public bool PageSizeRefused
    {
        get => pageSizeRefused;
        set => pageSizeRefused = value;
    }
}
