using System.IO;
using System.Text;
using Xunit;

namespace Jester.Tests;

/// <summary>Once a save has replaced the file, nothing may fail on the size of the text, and the tab then says it is saved.</summary>
public class BigTextSaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public BigTextSaveTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ASaveWhoseTextCannotBeEncodedInOnePieceStillEndsAsSaved()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "old");

        StaThread.Run(() =>
        {
            var held = Tab("edits", path, dirty: true);
            var saved = Tab("new", null, dirty: true);
            saved.Encoding = new NoWholeText();
            var docs = new List<DocumentTab> { held, saved };

            var failure = Record.Exception(() => MainWindow.WriteTab(docs, saved, path, FileOps.Real));

            Assert.Null(failure);
            Assert.Equal("new", File.ReadAllText(path));
            Assert.False(saved.IsDirty);
            Assert.Equal(path, saved.FilePath);
            Assert.Equal(MainWindow.HashOf(File.ReadAllBytes(path)), saved.Hash);
            Assert.Null(held.FilePath);
            Assert.Equal("edits", held.Editor.Text);
        });
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-8-bom")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    [InlineData("windows-1252")]
    public void TheHashOfASavedTextIsThatOfTheBytesWritten(string kind)
    {
        var encoding = MainWindow.ReopenEncoding(kind);
        // Long enough to be hashed in several pieces, with a surrogate pair split by the boundary at 131072.
        string text = kind == "windows-1252"
            ? string.Concat(Enumerable.Repeat("Grüße\r\n", 40_000))
            : string.Concat(Enumerable.Repeat("a\U0001F600é\n", 70_000));
        string path = Path.Combine(_dir, kind + ".txt");

        MainWindow.SafeWrite(path, text, encoding, FileOps.Real);

        Assert.Equal(MainWindow.HashOf(File.ReadAllBytes(path)), MainWindow.HashOfText(text, encoding));
        Assert.Equal(MainWindow.HashOf(File.ReadAllBytes(path)), MainWindow.HashOfText(text, encoding, replaceUnmappable: true));
    }

    [Fact]
    public void TheHashOfAnEmptyTextIsThatOfItsMarkAlone()
    {
        var encoding = MainWindow.ReopenEncoding("utf-8-bom");

        Assert.Equal(MainWindow.HashOf(encoding.GetPreamble()), MainWindow.HashOfText("", encoding));
    }

    private static DocumentTab Tab(string text, string? path, bool dirty)
    {
        var tab = new DocumentTab { FilePath = path };
        tab.Editor.Text = text;
        tab.IsDirty = dirty;
        return tab;
    }

    /// <summary>UTF-8 that cannot encode a whole text into one array, as past 2 GB, while its encoder works piece by piece.</summary>
    private sealed class NoWholeText : Encoding
    {
        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        public override byte[] GetBytes(string s) => throw new OutOfMemoryException();
        public override Encoder GetEncoder() => Utf8.GetEncoder();
        public override Decoder GetDecoder() => Utf8.GetDecoder();
        public override int GetByteCount(char[] chars, int index, int count) => Utf8.GetByteCount(chars, index, count);
        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex) =>
            Utf8.GetBytes(chars, charIndex, charCount, bytes, byteIndex);
        public override int GetCharCount(byte[] bytes, int index, int count) => Utf8.GetCharCount(bytes, index, count);
        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex) =>
            Utf8.GetChars(bytes, byteIndex, byteCount, chars, charIndex);
        public override int GetMaxByteCount(int charCount) => Utf8.GetMaxByteCount(charCount);
        public override int GetMaxCharCount(int byteCount) => Utf8.GetMaxCharCount(byteCount);
    }
}
