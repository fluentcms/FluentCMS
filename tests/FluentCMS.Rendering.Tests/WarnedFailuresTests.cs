using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Rendering.Tests;

public class WarnedFailuresTests
{
    private readonly Clock clock = new();

    [Fact]
    public void AFailureThatRepeatsIsAWarningOnceAnHour()
    {
        var warned = new WarnedFailures(clock);

        warned.LevelOf("one").ShouldBe(LogLevel.Warning);
        warned.LevelOf("one").ShouldBe(LogLevel.Debug);
        warned.LevelOf("two").ShouldBe(LogLevel.Warning);

        clock.Now += WarnedFailures.Window - TimeSpan.FromSeconds(1);
        warned.LevelOf("one").ShouldBe(LogLevel.Debug);
        clock.Now += TimeSpan.FromSeconds(1);
        warned.LevelOf("one").ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public void AFailureOfManyEntriesIsAWarningForTheFirstFewInAnHour()
    {
        var warned = new WarnedFailures(clock);

        for (var hour = 0; hour < 2; hour++)
        {
            var levels = Enumerable.Range(0, 1000).Select(_ => warned.LevelOf("one", Guid.NewGuid())).ToList();

            levels.Count(level => level == LogLevel.Warning).ShouldBe(WarnedFailures.EntryLimit);
            levels.Take(WarnedFailures.EntryLimit).ShouldAllBe(level => level == LogLevel.Warning);
            clock.Now += WarnedFailures.Window;
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
