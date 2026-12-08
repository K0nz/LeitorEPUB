using System.Windows;
using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class WindowPlacementHelperTests
{
    private static readonly Rect Screen = new(0, 0, 1920, 1080);

    [Fact]
    public void OffScreenWindowMovesInsideTheScreen()
    {
        var result = WindowPlacementHelper.Normalize(
            new Rect(5000, 5000, 900, 700), Screen, 600, 400);

        Assert.Equal(900, result.Width);
        Assert.Equal(700, result.Height);
        Assert.Equal(1020, result.Left);
        Assert.Equal(380, result.Top);
    }

    [Fact]
    public void NegativePositionIsClampedToTheScreen()
    {
        var result = WindowPlacementHelper.Normalize(
            new Rect(-100, -50, 1000, 800), Screen, 600, 400);

        Assert.Equal(0, result.Left);
        Assert.Equal(0, result.Top);
        Assert.Equal(1000, result.Width);
        Assert.Equal(800, result.Height);
    }

    [Fact]
    public void TooSmallWindowUsesTheMinimumSize()
    {
        var result = WindowPlacementHelper.Normalize(
            new Rect(100, 100, 200, 100), Screen, 600, 400);

        Assert.Equal(600, result.Width);
        Assert.Equal(400, result.Height);
    }

    [Fact]
    public void OversizedWindowFitsTheScreen()
    {
        var result = WindowPlacementHelper.Normalize(
            new Rect(0, 0, 3000, 2000), Screen, 600, 400);

        Assert.Equal(1920, result.Width);
        Assert.Equal(1080, result.Height);
    }

    [Fact]
    public void NegativeOriginScreenIsRespected()
    {
        var screen = new Rect(-1920, 0, 3840, 1080);
        var result = WindowPlacementHelper.Normalize(
            new Rect(-1800, 100, 1000, 700), screen, 600, 400);

        Assert.Equal(-1800, result.Left);
        Assert.Equal(100, result.Top);
        Assert.Equal(1000, result.Width);
        Assert.Equal(700, result.Height);
    }

    [Fact]
    public void InvalidSizeFallsBackToTheMinimum()
    {
        var result = WindowPlacementHelper.Normalize(
            new Rect(100, 100, double.NaN, double.PositiveInfinity), Screen, 600, 400);

        Assert.Equal(600, result.Width);
        Assert.Equal(400, result.Height);
    }
}
