using FluentCMS.Admin.Api;

namespace FluentCMS.Admin.Shell;

// Reads the schema and the access of the shell again when an answer names another schema than the one they came with (ADR
// 0017), so that a type added or retired while a session is open is shown or gone without a reload. Nothing polls: the
// answers to what the user does tell. Answers that come while a read runs cause no other.
// Instances behind one address take a change some seconds apart, and their answers name the old and the new schema in turn
// meanwhile. So a version just read, or just left, is not read again before a pause has passed, and then only if the last
// answer still names it; any other version is read at once.
internal sealed class SchemaFollower(ServedSchema served, AdminContext context, TimeProvider time) : IDisposable
{
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);

    private bool _started;
    private bool _reading;
    private string? _left;
    private string? _read;
    private DateTimeOffset _until;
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

        var wait = _until - time.GetUtcNow();
        if (wait <= TimeSpan.Zero || (served.Version != _left && served.Version != _read))
        {
            _ = ReadAsync();
        }
        else
        {
            _later ??= time.CreateTimer(_ => CheckLater(), null, wait, Timeout.InfiniteTimeSpan);
        }
    }

    private void CheckLater()
    {
        _later?.Dispose();
        _later = null;
        Check();
    }

    // A read that failed is not repeated by itself: the next answer after the pause does.
    private async Task ReadAsync()
    {
        var before = context.Schema?.Version;
        (_reading, _left, _read) = (true, before, served.Version);
        try
        {
            await context.ReadAccessAsync();
        }
        finally
        {
            (_reading, _until) = (false, time.GetUtcNow() + Pause);
        }

        if (context.Schema?.Version != before)
        {
            Check();
        }
    }
}
