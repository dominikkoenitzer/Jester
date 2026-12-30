using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// A reload tries first the encoding the owner chose through Reopen with Encoding, and detects afresh
/// when it no longer fits or the file now begins with another Unicode mark. A merely detected encoding
/// is not tried first, since Windows-1252 fits every byte.
/// </summary>
public class ReloadEncodingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public ReloadEncodingTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static Encoding Windows1252 => MainWindow.ReopenEncoding("windows-1252");

    [Fact]
    public void ReopenedAsWindows1252AndChangedByAnotherProgramItStaysWindows1252()
    {
        string path = Path.Combine(_dir, "a.txt");
        // Bytes that are also valid UTF-8, which detection would take.
        File.WriteAllText(path, "Ã¼ber", Windows1252);
        var (_, chosen) = MainWindow.ReadFile(path, Windows1252);
        File.WriteAllText(path, "Ã¼ber, Ã¤nderung", Windows1252);

        var (text, encoding) = MainWindow.ReadForReload(path, chosen, out _);

        Assert.Equal("Ã¼ber, Ã¤nderung", text);
        Assert.Same(chosen, encoding);
    }

    [Fact]
    public void DetectedAsWindows1252AndRewrittenAsUtf8ItComesBackAsUtf8()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Grüße", Windows1252);
        Assert.Equal(1252, MainWindow.ReadFile(path).Encoding.CodePage);
        File.WriteAllText(path, "Grüße", new UTF8Encoding(false));

        var (text, encoding) = MainWindow.ReadForReload(path, chosen: null, out _);

        Assert.Equal("Grüße", text);
        Assert.Equal("utf-8", MainWindow.EncodingKey(encoding));
    }

    [Fact]
    public void AChosenEncodingThatNoLongerFitsGivesWayToTheDetectedOne()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Grüße", new UTF8Encoding(false));
        var (_, chosen) = MainWindow.ReadFile(path, MainWindow.ReopenEncoding("utf-8"));
        File.WriteAllText(path, "Grüße", Windows1252);

        var (text, encoding) = MainWindow.ReadForReload(path, chosen, out _);

        Assert.Equal("Grüße", text);
        Assert.NotSame(chosen, encoding);
    }

    [Fact]
    public void AFileThatNowBeginsWithAUnicodeMarkIsReadByThatMark()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Ã¼ber", Windows1252);
        var (_, chosen) = MainWindow.ReadFile(path, Windows1252);
        File.WriteAllText(path, "über", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var (text, encoding) = MainWindow.ReadForReload(path, chosen, out _);

        Assert.Equal("über", text);
        Assert.Equal("utf-8-bom", MainWindow.EncodingKey(encoding));
    }

    [Fact]
    public void AChosenEncodingWhoseOwnMarkTheFileBeginsWithIsKept()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Notes", Encoding.BigEndianUnicode);
        var (_, chosen) = MainWindow.ReadFile(path, Encoding.BigEndianUnicode);
        File.WriteAllText(path, "Notes, more", Encoding.BigEndianUnicode);

        Assert.Same(chosen, MainWindow.ReadForReload(path, chosen, out _).Encoding);
    }

    [Fact]
    public void AMarkAnotherProgramAddedIsNotDroppedByAChosenEncodingWithoutOne()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "über", new UTF8Encoding(false));
        var (_, chosen) = MainWindow.ReadFile(path, MainWindow.ReopenEncoding("utf-8"));
        File.WriteAllText(path, "über", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var (text, encoding) = MainWindow.ReadForReload(path, chosen, out _);

        Assert.Equal("über", text);
        Assert.Equal("utf-8-bom", MainWindow.EncodingKey(encoding));
    }

    [Fact]
    public void TheHashOfAReloadIsThatOfTheBytesRead()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Grüße", Windows1252);

        MainWindow.ReadForReload(path, Windows1252, out byte[] hash);

        Assert.Equal(MainWindow.HashOf(File.ReadAllBytes(path)), hash);
    }

    [Fact]
    public void PickingAnEncodingFromTheFormatMenuIsNoChoiceForAReload() => StaThread.Run(() =>
    {
        var tab = new DocumentTab { Encoding = Windows1252, EncodingChosen = true };

        MainWindow.SetEncoding(tab, "utf-8");

        Assert.False(tab.EncodingChosen);
    });

    [Fact]
    public void AUtf32FileIsReadAsUtf32EvenWhenUtf16LeWasChosen()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Hi", new UTF32Encoding(bigEndian: false, byteOrderMark: true));

        var (text, encoding) = MainWindow.ReadForReload(path, Encoding.Unicode, out _);

        Assert.Equal("Hi", text);
        Assert.Equal(12000, encoding.CodePage);
    }

    [Fact]
    public void AKeptEncodingIsDroppedWhenTheFileChangedSinceItWasKept()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "Grüße", Windows1252);
        byte[] kept = MainWindow.HashOf(File.ReadAllBytes(path));
        File.WriteAllText(path, "Grüße", new UTF8Encoding(false));

        var (text, encoding) = MainWindow.ReadKept(path, Windows1252, kept, out _);

        Assert.Equal("Grüße", text);
        Assert.Equal("utf-8", MainWindow.EncodingKey(encoding));
    }
}
