using FluentCMS.Admin.Api;

namespace FluentCMS.Admin.Shell;

// Reads the schema and the access of the shell again when an answer names another schema than the one they came with (ADR
// 0017), so that a type added or retired while a session is open is shown or gone without a reload. Nothing polls: the
// answers to what the user does tell. Answers that come while a read runs cause no other.
// Instances behind one address take a change some seconds apart, and their answers name the old and the new schema in turn
// meanwhile. So a version just read, or just left, is not read again before a pause has passed, and then only if the last
// answer still names it. Any other version is read at once, but for a gap that holds between any two reads.
internal sealed class SchemaFollower(ServedSchema served, AdminContext context, TimeProvider time) : IDisposable
{
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(2);

    // The versions read or left within the pause, with its end.
    private readonly Dictionary<string, DateTimeOffset> _held = new(StringComparer.Ordinal);

    private bool _started;
    private bool _reading;
    private DateTimeOffset _next;
    private ITimer? _later;

    private bool Behind => context.Status == ShellStatus.Ready
        && served.Version is { } now
        && context.Schema is { Version: { } held }
        && (held != now || (context.AccessInfo?.Version is { } access && access != now));

    public void Start()
    {
        if (!_started)
        {
            _started = true;
            served.Answered += Check;
            context.Changed += Check;
        }
    }

    public void Dispose()
    {
        served.Answered -= Check;
        context.Changed -= Check;
        _later?.Dispose();
    }

    private void Check()
    {
        if (_reading || !Behind)
        {
            return;
        }

        _later?.Dispose();
        _later = null;
        var due = _held.TryGetValue(served.Version!, out var end) && end > _next ? end : _next;
        var wait = due - time.GetUtcNow();
        if (wait <= TimeSpan.Zero)
        {
            _ = ReadAsync();
        }
        else
        {
            _later = time.CreateTimer(_ => Check(), null, wait, Timeout.InfiniteTimeSpan);
        }
    }

    // A read that failed is not repeated by itself: the next answer after the pause does.
    private async Task ReadAsync()
    {
        var (before, asked) = (context.Schema?.Version, served.Version);
        _reading = true;
        try
        {
            await context.ReadAccessAsync();
        }
        finally
        {
            var now = time.GetUtcNow();
            foreach (var over in _held.Where(held => held.Value <= now).Select(held => held.Key).ToList())
            {
                _held.Remove(over);
            }

            foreach (var version in new[] { before, asked, context.Schema?.Version }.OfType<string>())
            {
                _held[version] = now + Pause;
            }

            (_reading, _next) = (false, now + Gap);
        }

        if (context.Schema?.Version != before)
        {
            Check();
        }
    }
}
