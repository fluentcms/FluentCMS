using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Rendering;

// The failures the app logged as warnings in its lifetime. One that any request can repeat is a warning the first time and
// a debug line after.
internal sealed class WarnedFailures
{
    private readonly ConcurrentDictionary<string, byte> failures = new(StringComparer.Ordinal);

    public LogLevel LevelOf(string failure) => failures.TryAdd(failure, 0) ? LogLevel.Warning : LogLevel.Debug;
}
