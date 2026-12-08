using System;
using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class AutosaveThrottleTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FirstSaveForAFileIsAllowed()
    {
        var throttle = new AutosaveThrottle(TimeSpan.FromSeconds(30));

        Assert.True(throttle.ShouldSave("livro.epub", 10, Now));
    }

    [Fact]
    public void SamePositionIsNotSavedAgain()
    {
        var throttle = new AutosaveThrottle(TimeSpan.FromSeconds(30));
        throttle.MarkSaved("livro.epub", 10, Now);

        Assert.False(throttle.ShouldSave("livro.epub", 10, Now.AddMinutes(1)));
    }

    [Fact]
    public void NewPositionWaitsForTheMinimumInterval()
    {
        var throttle = new AutosaveThrottle(TimeSpan.FromSeconds(30));
        throttle.MarkSaved("livro.epub", 10, Now);

        Assert.False(throttle.ShouldSave("livro.epub", 11, Now.AddSeconds(29)));
        Assert.True(throttle.ShouldSave("livro.epub", 11, Now.AddSeconds(30)));
    }

    [Fact]
    public void ChangingTheFileSavesImmediately()
    {
        var throttle = new AutosaveThrottle(TimeSpan.FromSeconds(30));
        throttle.MarkSaved("primeiro.epub", 10, Now);

        Assert.True(throttle.ShouldSave("segundo.epub", 0, Now));
    }

    [Fact]
    public void EmptyPathIsIgnored()
    {
        var throttle = new AutosaveThrottle(TimeSpan.FromSeconds(30));

        Assert.False(throttle.ShouldSave(null, 0, Now));
        Assert.False(throttle.ShouldSave("  ", 0, Now));

        throttle.MarkSaved(null, 0, Now);
        Assert.True(throttle.ShouldSave("livro.epub", 0, Now));
    }

    [Fact]
    public void ResetAllowsAnImmediateSave()
    {
        var throttle = new AutosaveThrottle(TimeSpan.FromSeconds(30));
        throttle.MarkSaved("livro.epub", 10, Now);
        throttle.Reset();

        Assert.True(throttle.ShouldSave("livro.epub", 10, Now));
    }

    [Fact]
    public void NegativeIntervalIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new AutosaveThrottle(TimeSpan.FromSeconds(-1)));
    }
}
