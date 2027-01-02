using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Rendering;

// Why a route gives an entry no path of the site, for a log: a text, and the stack trace of what the route threw.
internal sealed class RouteRefusal(string kind, string text, Exception? thrown = null, bool ofDraft = false)
{
    public const string NotLocal = "path";

    private const string Unlisted = "field";
    private const int DepthLimit = 10;
    private const int CountLimit = 20;

    // For the key of a guard, which is never forgotten: one of a few, and nothing of the entry.
    public string Kind { get; } = kind;

    public string Text { get; } = text;

    public static RouteRefusal Of(Exception thrown) => thrown switch
    {
        UnlistedFieldException unlisted => new(Unlisted, unlisted.Refusal),
        _ => new(thrown.GetType().ToString(), $"threw {thrown.GetType().Name}", thrown),
    };

    // Nothing of a draft may reach the log, since nobody published it: neither the path nor the name of the field, which a
    // route may take from a value. The stack trace finds the field.
    public static RouteRefusal OfDraft(Exception thrown) => thrown switch
    {
        UnlistedFieldException => new(Unlisted, "reads a field that it does not list (the log names it for a published entry, and not for a draft)", thrown, ofDraft: true),
        NotLocalPathException => new(NotLocal, "gave a path that is not local to the site"),
        _ => new(thrown.GetType().ToString(), $"threw {thrown.GetType().Name}", thrown, ofDraft: true),
    };

    // Null for a line that is not written, since reading a stack trace is slow.
    public Exception? ExceptionFor(ILogger logger, LogLevel level)
    {
        var left = CountLimit;
        return thrown is not null && logger.IsEnabled(level) ? CopyOf(thrown, DepthLimit, ref left) : null;
    }

    // The types and the stack traces of an exception and of those inside it. Their messages may quote the entry, as the one
    // of a number that cannot be parsed does.
    private Exception CopyOf(Exception source, int depth, ref int left)
    {
        left--;
        var inside = (source as AggregateException)?.InnerExceptions ?? new ReadOnlyCollection<Exception>(source.InnerException is { } one ? [one] : []);
        List<Exception> copies = [];
        while (depth > 1 && left > 0 && copies.Count < inside.Count)
        {
            copies.Add(CopyOf(inside[copies.Count], depth - 1, ref left));
        }

        var message = source is UnlistedFieldException && !ofDraft ? source.Message : $"{source.GetType()}, whose message is left out since it may quote the entry.";
        if (copies.Count < inside.Count)
        {
            message += $" At least {inside.Count - copies.Count} more inside it are not shown.";
        }

        Exception copy = source is AggregateException ? new RouteExceptions(message, copies) : new RouteException(message, copies.FirstOrDefault());
        var trace = new StackTrace(source, fNeedFileInfo: true).ToString().TrimEnd();
        return trace.Length > 0 ? ExceptionDispatchInfo.SetRemoteStackTrace(copy, trace) : copy;
    }

    private sealed class RouteException(string message, Exception? inner) : Exception(message, inner);

    private sealed class RouteExceptions(string message, IEnumerable<Exception> inner) : AggregateException(message, inner)
    {
        // The one of the base repeats the message of each exception inside it, which has a line of its own.
        public override string Message { get; } = message;
    }
}

// Its message quotes the path, and so the entry.
internal sealed class NotLocalPathException(string message) : InvalidOperationException(message);

// Names what the code of the app wrote, unless a route takes the name from a value, so the log of a published entry can hold it.
internal sealed class UnlistedFieldException(string type, string field)
    : KeyNotFoundException($"The route of '{type}' reads the field '{LogText.Of(field)}', which it does not list.")
{
    public string Refusal { get; } = $"reads the field '{LogText.Of(field)}', which it does not list,";
}
