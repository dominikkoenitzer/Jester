using Xunit;

namespace Jester.Tests;

public class WheelZoomTests
{
    // One notch of a mouse wheel is 120; a touchpad sends the same turn in many small parts.
    private static int Turn(params int[] deltas)
    {
        int carry = 0, steps = 0;
        foreach (int delta in deltas)
            steps += WheelZoom.Steps(ref carry, delta);
        return steps;
    }

    [Fact]
    public void ANotchIsOneStep() => Assert.Equal(1, Turn(120));

    [Fact]
    public void AFastTurnOfTwoNotchesIsTwoSteps() => Assert.Equal(-2, Turn(-240));

    [Fact]
    public void SmallTurnsAddUpToANotchBeforeTheyStep()
    {
        Assert.Equal(0, Turn(10, 10, 10));
        Assert.Equal(1, Turn(Enumerable.Repeat(10, 12).ToArray()));
        Assert.Equal(2, Turn(Enumerable.Repeat(15, 16).ToArray()));
    }

    [Fact]
    public void TurningBackStartsAfresh()
    {
        // 100 up then 30 down is no step either way, and 120 down after it is one step down.
        Assert.Equal(0, Turn(100, -30));
        Assert.Equal(-1, Turn(100, -120));
    }

    [Fact]
    public void UpAndDownAgainCancel() => Assert.Equal(0, Turn(120, 120, 120, -120, -120, -120));

    [Fact]
    public void NoTurnIsNoStep() => Assert.Equal(0, Turn(0));
}
