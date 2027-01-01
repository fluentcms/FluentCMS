using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Rendering;

// Why a route gives an entry no path of the site, for a log: a text, and the stack trace of what the route threw.
internal sealed class RouteRefusal(string text, Exception? thrown = null)
{
    public string Text { get; } = text;

    // Null for a line that is not written, since reading a stack trace is slow.
    public Exception? ExceptionFor(ILogger logger, LogLevel level) =>
        thrown is not null && logger.IsEnabled(level) ? new RouteException(thrown) : null;

    // The types and the stack traces of an exception and of those inside it. Their messages may quote the entry, as the one
    // of a number that cannot be parsed does.
    private sealed class RouteException : Exception
    {
        public RouteException(Exception thrown)
            : base(MessageOf(thrown), thrown.InnerException is { } inner ? new RouteException(inner) : null)
        {
            var trace = new StackTrace(thrown, fNeedFileInfo: true).ToString().TrimEnd();
            if (trace.Length > 0)
            {
                ExceptionDispatchInfo.SetRemoteStackTrace(this, trace);
            }
        }

        private static string MessageOf(Exception thrown) =>
            thrown is UnlistedFieldException ? thrown.Message : $"{thrown.GetType()}, whose message is left out since it may quote the entry.";
    }
}

// Names what the code of the app wrote and no value of the entry, so a log can hold it.
internal sealed class UnlistedFieldException(string type, string field)
    : KeyNotFoundException($"The route of '{type}' reads the field '{LogText.Of(field)}', which it does not list.")
{
    public string Refusal { get; } = $"reads the field '{LogText.Of(field)}', which it does not list,";
}
