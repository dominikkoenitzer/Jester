using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A UTF-16 file reopened in the other byte order gives back the same bytes, but its mark then reads
/// as a character and the next save writes a second mark before it, so it counts as not fitting.
/// </summary>
public class ByteOrderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public ByteOrderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData("utf-16le", "utf-16be")]
    [InlineData("utf-16be", "utf-16le")]
    public void AFileWithTheMarkOfTheOtherOrderDoesNotFit(string written, string reopened)
    {
        string path = Path.Combine(_dir, "a.txt");
        // Text whose bytes read as whole characters in the other order too, so only the mark tells.
        File.WriteAllText(path, "Notes", MainWindow.ReopenEncoding(written));

        Assert.Throws<DecoderFallbackException>(() => MainWindow.ReadFile(path, MainWindow.ReopenEncoding(reopened)));
    }

    [Theory]
    [InlineData("0000FEFF000000410000004200000043000000440000004500000046", "utf-16le")]
    [InlineData("0000FEFF000000410000004200000043000000440000004500000046", "utf-16be")]
    [InlineData("EFBBBF4142434445", "utf-16le")]
    [InlineData("EFBBBF4142434445", "utf-16be")]
    public void AFileWithTheMarkOfAnotherUnicodeEncodingDoesNotFitUtf16(string hex, string reopened)
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllBytes(path, Convert.FromHexString(hex));

        Assert.Throws<DecoderFallbackException>(() => MainWindow.ReadFile(path, MainWindow.ReopenEncoding(reopened)));
    }

    [Fact]
    public void AFileWithAMarkStillOpensInWindows1252AsItsOwnBytes()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Notes", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var (text, encoding) = MainWindow.ReadFile(path, MainWindow.ReopenEncoding("windows-1252"));

        Assert.Equal(File.ReadAllBytes(path), encoding.GetBytes(text));
    }

    [Theory]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    public void AFileWithoutAMarkStillOpensInEitherOrder(string reopened)
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllBytes(path, new UnicodeEncoding(bigEndian: false, byteOrderMark: false).GetBytes("ab"));

        var (_, encoding) = MainWindow.ReadFile(path, MainWindow.ReopenEncoding(reopened));

        Assert.Equal(reopened, MainWindow.EncodingKey(encoding));
    }

    [Fact]
    public void AFileWithItsOwnMarkStillOpens()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Grüße", Encoding.BigEndianUnicode);

        Assert.Equal("Grüße", MainWindow.ReadFile(path, Encoding.BigEndianUnicode).Text);
    }

    [Fact]
    public void ASessionThatKeptTheOtherOrderComesBackInTheDetectedOne()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Notes", Encoding.Unicode);
        var stored = SessionState.Capture(path, "", isDirty: false, 0, Encoding.BigEndianUnicode, DiskStamp.Of(path),
            MainWindow.HashOf(File.ReadAllBytes(path)))!;

        Assert.NotNull(SessionState.KeptEncoding(stored, DiskStamp.Of(path)));
        var (text, encoding) = MainWindow.ReadStored(path, stored, out _);

        Assert.Equal("Notes", text);
        Assert.Equal("utf-16le", MainWindow.EncodingKey(encoding));
    }

    [Fact]
    public void ATabOfAnOlderSessionThatKeptNoCodePageKeepsTheMarkOfItsFile()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, (byte)'h', (byte)'i']);
        var stamp = DiskStamp.Of(path)!;
        var stored = JsonSerializer.Deserialize<SessionTab>($$"""
            { "Path": {{JsonSerializer.Serialize(path)}}, "Caret": 0,
              "Disk": { "LastWriteUtcTicks": {{stamp.LastWriteUtcTicks}}, "Length": {{stamp.Length}} } }
            """)!;

        var (text, encoding) = MainWindow.ReadStored(path, stored, out _);

        Assert.Equal("hi", text);
        Assert.Equal(Encoding.UTF8.Preamble.ToArray(), encoding.GetPreamble());
    }

    [Fact]
    public void ATabThatKeptNoCodePageStillKeepsNoneOnceWrittenAgain()
    {
        var stored = JsonSerializer.Deserialize<SessionTab>("""{ "Path": "a.txt", "Caret": 0, "Disk": { "Length": 5 } }""")!;

        var again = JsonSerializer.Deserialize<SessionTab>(JsonSerializer.Serialize(stored.WithoutTime()))!;

        Assert.Null(SessionState.KeptEncoding(again, new DiskStamp(0, 5)));
    }
}
