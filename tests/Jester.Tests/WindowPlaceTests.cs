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

    // A wide 4K screen and a tall portrait one beside it, in pixels, as Windows lists them.
    private static readonly Screen Wide = new(0, 0, 3840, 2160);

    private static Screen Portrait(string where) => where switch
    {
        "right, higher" => new(3840, -700, 5280, 1860),
        "right, lower" => new(3840, 500, 5280, 3060),
        "left, higher" => new(-1440, -900, 0, 1660),
        "left, lower" => new(-1440, 300, 0, 2860),
        _ => throw new ArgumentOutOfRangeException(nameof(where)),
    };

    private static List<Screen> InUnits(double scale, params Screen[] pixels)
    {
        var all = new Screen(pixels.Min(s => s.Left), pixels.Min(s => s.Top), pixels.Max(s => s.Right), pixels.Max(s => s.Bottom));
        var units = new Screen(all.Left / scale, all.Top / scale, all.Right / scale, all.Bottom / scale);
        return pixels.Select(s => WindowPlace.InUnits(s, all, units)).ToList();
    }

    private static bool IsWhollyOn(WindowPlace.Place p, Screen s) =>
        p.Left >= s.Left - 1e-6 && p.Top >= s.Top - 1e-6 && p.Left + p.Width <= s.Right + 1e-6 && p.Top + p.Height <= s.Bottom + 1e-6;

    public static TheoryData<string, double> Layouts()
    {
        var data = new TheoryData<string, double>();
        foreach (string where in new[] { "right, higher", "right, lower", "left, higher", "left, lower" })
            foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 })
                data.Add(where, scale);
        return data;
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void AnyPlaceLandsWhollyOnTheScreens(string where, double scale)
    {
        var screens = InUnits(scale, Wide, Portrait(where));
        foreach (var (width, height) in new[] { (480.0, 320.0), (950.0, 640.0), (1700.0, 1000.0), (1000.0, 1900.0), (6000.0, 4000.0) })
            for (double left = -7000; left <= 7000; left += 197)
                for (double top = -5000; top <= 5000; top += 179)
                {
                    var place = WindowPlace.Fit(left, top, width, height, screens);
                    var saved = new WindowPlace.Place(left, top, width, height);
                    // Only a window whose every corner a screen shows may stay across the seam.
                    bool seam = place == saved && new[] { (left, top), (left + width, top), (left, top + height), (left + width, top + height) }
                        .All(c => screens.Any(s => c.Item1 >= s.Left && c.Item1 <= s.Right && c.Item2 >= s.Top && c.Item2 <= s.Bottom));
                    Assert.True(seam || screens.Any(s => IsWhollyOn(place, s)), $"{saved} landed at {place}");
                }
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void APlaceWhollyOnOneOfTheScreensIsKept(string where, double scale)
    {
        var screens = InUnits(scale, Wide, Portrait(where));
        foreach (var s in screens)
        {
            Assert.Equal(new(s.Left, s.Top, 500, 400), WindowPlace.Fit(s.Left, s.Top, 500, 400, screens));
            Assert.Equal(new(s.Right - 500, s.Bottom - 400, 500, 400), WindowPlace.Fit(s.Right - 500, s.Bottom - 400, 500, 400, screens));
        }
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void APlaceOnThePortraitScreenThatIsGoneLandsInTheMiddleOfTheOther(string where, double scale)
    {
        var both = InUnits(scale, Wide, Portrait(where));
        var left = InUnits(scale, Wide);
        double x = both[1].Left + 60, y = both[1].Top + 60;
        Assert.Equal(new(x, y, 600, 500), WindowPlace.Fit(x, y, 600, 500, both));
        var place = WindowPlace.Fit(x, y, 600, 500, left);
        Assert.Equal((left[0].Right - 600) / 2, place.Left, 6);
        Assert.Equal((left[0].Bottom - 500) / 2, place.Top, 6);
        Assert.Equal((600.0, 500.0), (place.Width, place.Height));
    }

    [Fact]
    public void AWindowLargerThanTheScreenShrinksToIt()
    {
        Assert.Equal(new(0, 0, 2560, 1440), WindowPlace.Fit(-20, 10, 3000, 1800, [Tall]));
        Assert.Equal(new(0, 0, 2560, 1440), WindowPlace.Fit(9000, 10, 3000, 1800, [Tall]));
    }

    [Fact]
    public void AWindowPartlyOffTheScreenMovesOntoTheOneThatShowsMostOfIt()
    {
        Assert.Equal(new(2560, 440, 950, 640), WindowPlace.Fit(2500, 900, 950, 640, [Tall, LowRight]));
        Assert.Equal(new(1610, 800, 950, 640), WindowPlace.Fit(1800, 1000, 950, 640, [Tall, LowRight]));
    }

    [Fact]
    public void AWindowAcrossTwoScreensThatShowAllOfItIsKept() =>
        Assert.Equal(new(2100, 100, 950, 640), WindowPlace.Fit(2100, 100, 950, 640, [Tall, LowRight]));
}
