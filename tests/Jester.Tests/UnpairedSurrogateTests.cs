using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>Half a surrogate pair has no bytes in any UTF encoding, so a save asks before it writes U+FFFD in its place.</summary>
public class UnpairedSurrogateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public UnpairedSurrogateTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    // The half pair goes in as a number: a test runner that serializes string data would turn it into U+FFFD first.
    [Theory]
    [InlineData("utf-8", 0xD800)]
    [InlineData("utf-8-bom", 0xDC00)]
    [InlineData("utf-16le", 0xD83D)]
    [InlineData("utf-16be", 0xDE00)]
    public void AUtfSaveRefusesHalfAPairAndLeavesTheFile(string kind, int half)
    {
        string text = "a" + (char)half + "b";
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        Assert.Throws<EncoderFallbackException>(() => MainWindow.SafeWrite(path, text, MainWindow.ReopenEncoding(kind), FileOps.Real));

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void AfterAYesHalfAPairIsWrittenAsTheReplacementCharacter()
    {
        string path = Path.Combine(_dir, "a.txt");

        MainWindow.SafeWrite(path, "a\uD800b", MainWindow.ReopenEncoding("utf-8"), FileOps.Real, replaceUnmappable: true);

        Assert.Equal(new byte[] { 0x61, 0xEF, 0xBF, 0xBD, 0x62 }, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-8-bom")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    public void WholePairsStillSaveWithoutAQuestion(string kind)
    {
        string path = Path.Combine(_dir, "a.txt");
        var encoding = MainWindow.ReopenEncoding(kind);

        MainWindow.SafeWrite(path, "a\U0001F600b", encoding, FileOps.Real);

        Assert.Equal("a\U0001F600b", MainWindow.ReadFile(path).Text);
        Assert.Equal(MainWindow.HashOf(File.ReadAllBytes(path)), MainWindow.HashOfText("a\U0001F600b", encoding));
    }
}
