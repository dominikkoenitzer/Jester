using Xunit;
using Screen = Jester.WindowPlace.Screen;

namespace Jester.Tests;

public class WindowPlaceTests
{
    private static readonly Screen Tall = new(0, 0, 2560, 1440);
    // A lower screen to the right of the tall one, and one to its left whose top is higher.
    private static readonly Screen LowRight = new(2560, 0, 4480, 1080);
    private static readonly Screen HighLeft = new(-1920, -400, 0, 680);

    [Theory]
    [InlineData(100, 100)]
    [InlineData(2400, 1300)]
    [InlineData(-40, -40)]
    [InlineData(-50, -50)]
    [InlineData(2460, 1340)]
    public void APlaceOnTheOnlyScreenIsKept(double left, double top) =>
        Assert.True(WindowPlace.IsOnScreen(left, top, [Tall]));

    [Theory]
    [InlineData(-200, 100)]
    [InlineData(100, 1400)]
    [InlineData(2500, 100)]
    [InlineData(-51, 100)]
    [InlineData(100, 1341)]
    public void APlaceOffTheOnlyScreenIsNot(double left, double top) =>
        Assert.False(WindowPlace.IsOnScreen(left, top, [Tall]));

    [Theory]
    [InlineData(3000, 900)]
    [InlineData(2500, 900)]
    [InlineData(-1000, 500)]
    [InlineData(-1000, -300)]
    public void APlaceOnEitherOfTwoScreensIsKept(double left, double top) =>
        Assert.True(WindowPlace.IsOnScreen(left, top, [Tall, LowRight, HighLeft]));

    [Theory]
    [InlineData(3000, 1200)]
    [InlineData(4300, 1380)]
    [InlineData(-1000, 1000)]
    [InlineData(100, -300)]
    public void APlaceBesideTheLowerScreenThatNoScreenShowsIsNot(double left, double top) =>
        Assert.False(WindowPlace.IsOnScreen(left, top, [Tall, LowRight, HighLeft]));

    [Fact]
    public void APlaceAcrossTheSeamOfTwoScreensIsKept()
    {
        var below = new Screen(0, 1440, 1920, 2520);
        Assert.True(WindowPlace.IsOnScreen(100, 1400, [Tall, below]));
        Assert.True(WindowPlace.IsOnScreen(2520, 100, [Tall, LowRight]));
    }

    [Fact]
    public void APlaceOnAScreenThatIsGoneIsNot()
    {
        Assert.True(WindowPlace.IsOnScreen(3000, 500, [Tall, LowRight]));
        Assert.False(WindowPlace.IsOnScreen(3000, 500, [Tall]));
    }
}
