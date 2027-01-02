using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class RouteRefusalTests
{
    [Fact]
    public void ShowsEachExceptionInsideAnAggregateWithoutItsMessage()
    {
        var logged = Logged(new AggregateException(
            RouteFailure.Marker,
            Thrown(new FormatException(RouteFailure.Marker)),
            new AggregateException(RouteFailure.Marker, new TimeoutException(RouteFailure.Marker), new UnlistedFieldException("article", "slgu")),
            new InvalidOperationException(RouteFailure.Marker, new OverflowException(RouteFailure.Marker))));

        logged.ShouldBeAssignableTo<AggregateException>()!.InnerExceptions.Count.ShouldBe(3);
        logged.InnerException!.StackTrace.ShouldNotBeNull().ShouldContain($"{nameof(RouteRefusalTests)}.{nameof(Thrown)}(");

        var text = logged.ToString();
        text.ShouldNotContain(RouteFailure.Marker);
        text.ShouldNotContain("not shown");
        text.ShouldContain("reads the field 'slgu', which it does not list.");
        foreach (var type in new[] { "FormatException", "TimeoutException", "InvalidOperationException", "OverflowException" })
        {
            Times(text, $"System.{type}, whose message is left out").ShouldBe(1, type);
        }

        Times(text, "System.AggregateException, whose message is left out").ShouldBe(2);
    }

    [Fact]
    public void ShowsTwentyExceptionsOfAnAggregateAtMostAndCountsTheRest()
    {
        var text = Logged(new AggregateException(Enumerable.Range(0, 5_000).Select(_ => new FormatException()))).ToString();

        Times(text, "System.FormatException, whose").ShouldBe(19);
        text.ShouldContain("At least 4981 more inside it are not shown.");
    }

    // Each has two more inside it, so a limit of the depth alone would show a thousand.
    [Fact]
    public void ShowsTwentyExceptionsOfADeepTreeAtMost()
    {
        var thrown = Enumerable.Range(0, 1_000).Aggregate((Exception)new FormatException(), (inner, _) => new AggregateException(inner, inner));

        Times(Logged(thrown).ToString(), ", whose message is left out").ShouldBe(20);
    }

    [Fact]
    public void ShowsTenExceptionsInsideEachOtherAtMost()
    {
        var thrown = Enumerable.Range(0, 1_000).Aggregate((Exception)new FormatException(), (inner, _) => new InvalidOperationException("", inner));

        var text = Logged(thrown).ToString();

        Times(text, ", whose message is left out").ShouldBe(10);
        Times(text, "At least 1 more inside it are not shown.").ShouldBe(1);
    }

    // The key of the guard is kept for the life of the app, and the field of entry[entry["slug"]] is a value.
    [Fact]
    public void TheKindOfAFaultHasNothingOfTheEntry()
    {
        RouteRefusal.Of(new UnlistedFieldException("article", RouteFailure.Marker)).Kind.ShouldBe("field");
        RouteRefusal.OfDraft(new NotLocalPathException(RouteFailure.Marker)).Kind.ShouldBe(RouteRefusal.NotLocal);
        RouteRefusal.Of(new FormatException(RouteFailure.Marker)).Kind.ShouldBe("System.FormatException");
        RouteRefusal.OfDraft(new UnlistedFieldException("article", RouteFailure.Marker)).Kind.ShouldBe("field");
    }

    private static Exception Logged(Exception thrown) =>
        RouteRefusal.Of(thrown).ExceptionFor(new Enabled(), LogLevel.Warning).ShouldNotBeNull();

    private static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }

    private static int Times(string text, string part) => text.Split(part).Length - 1;

    private sealed class Enabled : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
        }
    }
}
