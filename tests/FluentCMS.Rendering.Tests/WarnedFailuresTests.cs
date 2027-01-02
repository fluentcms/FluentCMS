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
            var levels = Enumerable.Range(0, 1000).Select(_ => warned.LevelOf("one", "kind", Guid.NewGuid())).ToList();

            levels.Count(level => level == LogLevel.Warning).ShouldBe(WarnedFailures.OneKindLimit);
            levels.Take(WarnedFailures.OneKindLimit).ShouldAllBe(level => level == LogLevel.Warning);
            clock.Now += WarnedFailures.Window;
        }
    }

    // 20 types in five places, each with many entries of many kinds of fault.
    [Fact]
    public void TheWarningsOfAnHourDoNotGrowWithTheKindsOfFault()
    {
        var warned = new WarnedFailures(clock);
        string[] failures = [.. Enumerable.Range(0, 5).SelectMany(place => Enumerable.Range(0, 20).Select(type => $"{place}:{type}"))];

        foreach (var kinds in new[] { 5, 10, 200 })
        {
            WarningsOf(kinds).ShouldBe(1000);
            clock.Now += WarnedFailures.Window - TimeSpan.FromSeconds(1);
            WarningsOf(kinds).ShouldBe(0);
            clock.Now += TimeSpan.FromSeconds(1);
        }

        int WarningsOf(int kinds) => failures.Sum(failure => Enumerable.Range(0, kinds * 20).Count(entry => warned.LevelOf(failure, $"kind {entry % kinds}", Guid.NewGuid()) == LogLevel.Warning));
    }

    [Fact]
    public void ManyEntriesOfOneKindDoNotHideTheFirstOfTheNextKinds()
    {
        var warned = new WarnedFailures(clock);
        var entry = Guid.NewGuid();
        List<LogLevel> first = [];

        for (var kind = 0; kind <= WarnedFailures.KindLimit; kind++)
        {
            first.Add(warned.LevelOf("one", $"kind {kind}", entry));
            warned.LevelOf("one", $"kind {kind}", entry).ShouldBe(LogLevel.Debug);
            for (var other = 0; other < 100; other++)
            {
                warned.LevelOf("one", $"kind {kind}", Guid.NewGuid());
            }
        }

        first.ShouldBe([.. Enumerable.Repeat(LogLevel.Warning, WarnedFailures.KindLimit), LogLevel.Debug]);
    }

    // A route can make an exception type for each entry.
    [Fact]
    public void WhatItRemembersIsBounded()
    {
        var warned = new WarnedFailures(clock);

        for (var kind = 0; kind < 5000; kind++)
        {
            warned.LevelOf("one", $"kind {kind}", Guid.NewGuid());
        }

        warned.Count.ShouldBe(WarnedFailures.Limit);
        for (var failure = 0; failure < WarnedFailures.FailureLimit * 2; failure++)
        {
            warned.LevelOf($"failure {failure}").ShouldBe(failure < WarnedFailures.FailureLimit - 1 ? LogLevel.Warning : LogLevel.Debug);
        }

        warned.Count.ShouldBe(WarnedFailures.Limit + WarnedFailures.FailureLimit - 1);
    }

    [Fact]
    public void WhatIsOlderThanAnHourIsForgottenWithTheNextFailure()
    {
        var warned = new WarnedFailures(clock);
        warned.LevelOf("one");
        warned.LevelOf("two");
        clock.Now += TimeSpan.FromMinutes(30);
        warned.LevelOf("three");
        clock.Now += TimeSpan.FromMinutes(30);

        warned.LevelOf("four").ShouldBe(LogLevel.Warning);

        warned.Count.ShouldBe(2);
        warned.LevelOf("three").ShouldBe(LogLevel.Debug);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
