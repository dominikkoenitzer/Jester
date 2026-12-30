using System.Globalization;
using Xunit;

namespace Jester.Tests;

public class FontSizeTextTests
{
    [Theory]
    [InlineData("de-DE", "10.5", 10.5)]
    [InlineData("de-DE", "10,5", 10.5)]
    [InlineData("de-CH", "10.5", 10.5)]
    [InlineData("de-CH", "10,5", 10.5)]
    [InlineData("fr-FR", "10.5", 10.5)]
    [InlineData("fr-FR", "10,5", 10.5)]
    [InlineData("en-US", "10.5", 10.5)]
    [InlineData("en-US", "10,5", 10.5)]
    [InlineData("en-GB", " 12 ", 12)]
    [InlineData("de-DE", "512", 512)]
    [InlineData("fr-FR", "1", 1)]
    [InlineData("de-DE", "+12", 12)]
    [InlineData("ar-SA", "10.5", 10.5)]
    public void DotAndCommaBothMarkTheDecimals(string culture, string text, double expected)
    {
        Assert.True(FontSizeText.TryParse(text, CultureInfo.GetCultureInfo(culture), out double points));
        Assert.Equal(expected, points);
    }

    [Theory]
    [InlineData("de-DE", "")]
    [InlineData("de-DE", "0,5")]
    [InlineData("en-US", "512.5")]
    [InlineData("fr-FR", "abc")]
    [InlineData("de-CH", "10.5.1")]
    [InlineData("en-US", "-12")]
    public void ASizeOutsideOneTo512OrNoNumberIsRefused(string culture, string text)
    {
        Assert.False(FontSizeText.TryParse(text, CultureInfo.GetCultureInfo(culture), out _));
    }
}
