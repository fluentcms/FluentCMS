using System.Runtime.CompilerServices;
using Shouldly;

namespace FluentCMS.Rendering.Tests;

// A route that throws an exception which quotes the entry, in its message and in that of the one inside it.
internal static class RouteFailure
{
    public const string Marker = "text-of-the-entry";

    public static string PathOf(RouteEntry entry)
    {
        try
        {
            return Parse(entry);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"'{entry["slug"]}' has no page.", exception);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Parse(RouteEntry entry) => throw new FormatException($"'{entry["slug"]}' is no number.");

    public static void ShouldBeLogged(string message, Exception logged)
    {
        message.ShouldContain("threw InvalidOperationException for the entry");
        message.ShouldNotContain(Marker);

        var text = logged.ToString();
        text.ShouldNotContain(Marker);
        text.ShouldContain("System.InvalidOperationException, whose message is left out");
        text.ShouldContain("System.FormatException, whose message is left out");
        logged.StackTrace.ShouldNotBeNull().ShouldContain($"{nameof(RouteFailure)}.{nameof(PathOf)}(");
        logged.InnerException.ShouldNotBeNull().StackTrace.ShouldNotBeNull().ShouldContain($"{nameof(RouteFailure)}.{nameof(Parse)}(");
    }
}
