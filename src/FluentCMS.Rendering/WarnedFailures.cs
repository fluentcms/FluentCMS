using Microsoft.Extensions.Logging;

namespace FluentCMS.Rendering;

// The failures the app logged as warnings in the last hour. One that any request can repeat is a warning once an hour and a
// debug line between, and one of many entries is a warning for each of the first few.
internal sealed class WarnedFailures(TimeProvider clock)
{
    public const int EntryLimit = 10;

    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly Lock sync = new();
    private readonly Dictionary<string, (DateTimeOffset Since, HashSet<Guid> Entries)> failures = new(StringComparer.Ordinal);

    public LogLevel LevelOf(string failure) => LevelOf(failure, Guid.Empty);

    public LogLevel LevelOf(string failure, Guid entry)
    {
        var now = clock.GetUtcNow();
        lock (sync)
        {
            if (!failures.TryGetValue(failure, out var warned) || now - warned.Since >= Window)
            {
                failures[failure] = warned = (now, []);
            }

            return warned.Entries.Count < EntryLimit && warned.Entries.Add(entry) ? LogLevel.Warning : LogLevel.Debug;
        }
    }
}
