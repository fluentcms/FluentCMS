using Microsoft.Extensions.Logging;

namespace FluentCMS.Rendering;

// The failures the app logged as warnings in the last hour. One that any request can repeat is a warning once an hour and a
// debug line between. One of many entries, such as those of a type that have no path in the sitemap, is a warning for the
// first of each kind and for a few more, never more than the limit whatever the number of kinds.
internal sealed class WarnedFailures(TimeProvider clock)
{
    public const int Limit = 10;

    // The kinds that have a warning of their own kept for them, so that the entries of one do not hide another.
    public const int KindLimit = 5;

    public const int OneKindLimit = Limit - KindLimit + 1;

    public const int FailureLimit = 1000;

    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly Lock sync = new();
    private readonly Dictionary<string, (DateTimeOffset Since, HashSet<(string Kind, Guid Entry)> Warned)> failures = new(StringComparer.Ordinal);

    // How much it remembers.
    public int Count
    {
        get
        {
            lock (sync)
            {
                return failures.Values.Sum(failure => failure.Warned.Count);
            }
        }
    }

    public LogLevel LevelOf(string failure) => LevelOf(failure, "", Guid.Empty);

    public LogLevel LevelOf(string failure, string kind, Guid entry)
    {
        var now = clock.GetUtcNow();
        lock (sync)
        {
            if (!failures.TryGetValue(failure, out var hour) || now - hour.Since >= Window)
            {
                foreach (var (ended, _) in failures.Where(other => now - other.Value.Since >= Window))
                {
                    failures.Remove(ended);
                }

                if (failures.Count >= FailureLimit)
                {
                    return LogLevel.Debug;
                }

                failures[failure] = hour = (now, []);
            }

            var kinds = hour.Warned.Select(warned => warned.Kind).Distinct(StringComparer.Ordinal).ToList();
            var more = hour.Warned.Count - Math.Min(kinds.Count, KindLimit);
            var isFree = more < Limit - KindLimit || (kinds.Count < KindLimit && !kinds.Contains(kind));
            return isFree && hour.Warned.Add((kind, entry)) ? LogLevel.Warning : LogLevel.Debug;
        }
    }
}
