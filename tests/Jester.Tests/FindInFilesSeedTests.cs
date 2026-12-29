using Xunit;

namespace Jester.Tests;

/// <summary>What Find in Files starts with from the selection: one line only, as no result can span a line break.</summary>
public class FindInFilesSeedTests
{
    [Theory]
    [InlineData("one\rtwo")]
    [InlineData("one\ntwo")]
    [InlineData("one\r\ntwo")]
    [InlineData("")]
    public void ASelectionThatIsNoSingleLineIsNoSeed(string selected) =>
        Assert.Null(MainWindow.FindInFilesSeed(selected));

    [Fact]
    public void ASelectionOnOneLineIsTheSeed() =>
        Assert.Equal("needle", MainWindow.FindInFilesSeed("needle"));
}
