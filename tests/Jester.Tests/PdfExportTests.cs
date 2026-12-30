using System.IO;
using QuestPDF.Drawing.Exceptions;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// Exporting to PDF over an existing file. An export that fails must leave the old PDF
/// as it was and no temp file behind.
/// </summary>
public class PdfExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "jester_tests_" + Guid.NewGuid().ToString("N"));

    public PdfExportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ExportWritesAPdf()
    {
        string path = Path.Combine(_dir, "a.pdf");

        PdfExporter.Export(path, "eins\r\nzwei", "a.txt", "Consolas", 11);

        Assert.Equal("%PDF-"u8.ToArray(), File.ReadAllBytes(path)[..5]);
        Assert.Equal([path], Directory.GetFiles(_dir));
    }

    [Fact]
    public void ALetterTheFontLacksStillGivesAPdf()
    {
        string path = Path.Combine(_dir, "a.pdf");

        // Hebrew is not in Consolas, and U+0378 is in no font at all.
        PdfExporter.Export(path, "\u05E9\u05DC\u05D5\u05DD abc\na\u0378b", "a.txt", "Consolas", 11);

        Assert.Equal("%PDF-"u8.ToArray(), File.ReadAllBytes(path)[..5]);
        Assert.Equal([path], Directory.GetFiles(_dir));
    }

    [Fact]
    public void ALetterTheFontLacksIsReported()
    {
        string path = Path.Combine(_dir, "a.pdf");

        // U+0378 is in no font at all.
        bool lacking = PdfExporter.Export(path, "abc\na\u0378b", "a.txt", "Consolas", 11);

        Assert.True(lacking);
        Assert.Equal("%PDF-"u8.ToArray(), File.ReadAllBytes(path)[..5]);
    }

    [Fact]
    public void ALetterOnlyInTheTitleIsReported()
    {
        string path = Path.Combine(_dir, "a.pdf");

        Assert.True(PdfExporter.Export(path, "abc", "a\u0378.txt", "Consolas", 11));
    }

    [Fact]
    public void ATextTheFontHoldsReportsNothingMissing()
    {
        string path = Path.Combine(_dir, "a.pdf");

        Assert.False(PdfExporter.Export(path, "eins\tzwei\r\n\r\ndrei", "a.txt", "Consolas", 11));
    }

    [Fact]
    public void TheExportMessageSaysWhenLettersAreMissing()
    {
        Assert.Equal("PDF exported successfully.\n\nOpen it now?", MainWindow.ExportDone(lacking: false, "Consolas"));
        Assert.Contains("not in the font Consolas", MainWindow.ExportDone(lacking: true, "Consolas"));
        Assert.EndsWith("\n\nOpen it now?", MainWindow.ExportDone(lacking: true, "Consolas"));
    }

    [Theory]
    [InlineData("\tx", "    x")]
    [InlineData("\t\tx\n  \ty", "        x\n    y")]
    [InlineData("ab\tc\td", "ab  c   d")]
    [InlineData("abcd\te", "abcd    e")]
    public void ATabIndentsToTheEditorsTabStops(string tabs, string blanks)
    {
        string a = Path.Combine(_dir, "tabs.pdf");
        string b = Path.Combine(_dir, "blanks.pdf");

        PdfExporter.Export(a, tabs, "a.txt", "Consolas", 11);
        PdfExporter.Export(b, blanks, "a.txt", "Consolas", 11);

        Assert.Equal(File.ReadAllBytes(b), File.ReadAllBytes(a));
    }

    [Fact]
    public void AFontThePdfCannotUseIsNamed()
    {
        string path = Path.Combine(_dir, "a.pdf");
        byte[] old = "%PDF-1.7 old"u8.ToArray();
        File.WriteAllBytes(path, old);

        var ex = Record.Exception(() => PdfExporter.Export(path, "text", "a.txt", "Global Monospace", 11));

        Assert.NotNull(ex);
        Assert.Equal("Could not export a.pdf, because the PDF cannot use the font Global Monospace.", MainWindow.ExportFailure(path, ex));
        Assert.Equal(old, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(_dir));
    }

    [Fact]
    public void TheTextAfterANulCharacterIsInThePdf()
    {
        string cut = Path.Combine(_dir, "cut.pdf");
        string whole = Path.Combine(_dir, "whole.pdf");

        PdfExporter.Export(cut, "abc\0", "a.txt", "Consolas", 11);
        PdfExporter.Export(whole, "abc\0def", "a.txt", "Consolas", 11);

        Assert.NotEqual(File.ReadAllBytes(cut), File.ReadAllBytes(whole));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TheTextIsBoldOrItalicAsInTheEditorAndThePageNumbersStayRegular(bool bold, bool italic)
    {
        string path = Path.Combine(_dir, "a.pdf");

        // No title, so the heading, which is drawn semibold, puts no face of its own in the PDF.
        PdfExporter.Export(path, "eins\r\nzwei", "", "Consolas", 11, bold, italic);

        var faces = Faces(path);
        Assert.Contains(faces, face => IsBold(face) == bold && IsItalic(face) == italic);
        Assert.Contains(faces, face => !IsBold(face) && !IsItalic(face));
    }

    [Fact]
    public void AnItalicTextLeavesTheHeadingUprightAndARegularOneStaysRegular()
    {
        string italic = Path.Combine(_dir, "italic.pdf");
        string regular = Path.Combine(_dir, "regular.pdf");

        PdfExporter.Export(italic, "eins", "a.txt", "Consolas", 11, italic: true);
        PdfExporter.Export(regular, "eins", "", "Consolas", 11);

        Assert.Contains(Faces(italic), face => IsBold(face) && !IsItalic(face));
        Assert.DoesNotContain(Faces(italic), face => IsBold(face) && IsItalic(face));
        Assert.All(Faces(regular), face => Assert.False(IsBold(face) || IsItalic(face), face));
    }

    // The names of the fonts the PDF holds, without the subset prefix.
    private static List<string> Faces(string pdf) =>
        System.Text.RegularExpressions.Regex.Matches(System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(pdf)),
                @"/BaseFont\s*/(?:[A-Z]{6}\+)?([^\s/<>\[\]()]+)")
            .Select(m => m.Groups[1].Value).Distinct().ToList();

    private static bool IsBold(string face) => face.Contains("Bold", StringComparison.OrdinalIgnoreCase);

    private static bool IsItalic(string face) =>
        face.Contains("Italic", StringComparison.OrdinalIgnoreCase) || face.Contains("Oblique", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void ARenderThatFailsLeavesTheOldPdfAsItWas()
    {
        string path = Path.Combine(_dir, "a.pdf");
        byte[] old = "%PDF-1.7 old"u8.ToArray();
        File.WriteAllBytes(path, old);
        // A title taller than the page cannot be laid out, so the render fails part way.
        string title = string.Concat(Enumerable.Repeat("title ", 20000));

        Assert.Throws<DocumentLayoutException>(() => PdfExporter.Export(path, "text", title, "Consolas", 11));

        Assert.Equal(old, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(_dir));
    }

    [Fact]
    public void APdfReachesTheDiskBeforeItReplacesTheOldOne()
    {
        string path = Path.Combine(_dir, "a.pdf");
        byte[] old = "%PDF-1.7 old"u8.ToArray();
        File.WriteAllBytes(path, old);
        var files = new FlushRecordingOps(path);

        PdfExporter.Export(path, "text", "a.txt", "Consolas", 11, files);

        Assert.Equal(old, Assert.Single(files.TargetAtFlush));
        Assert.Equal("%PDF-"u8.ToArray(), File.ReadAllBytes(path)[..5]);
        Assert.Equal([path], Directory.GetFiles(_dir));
    }

    /// <summary>Notes what the target file holds at each flush to disk.</summary>
    private sealed class FlushRecordingOps(string target) : FileOps
    {
        public List<byte[]> TargetAtFlush { get; } = new();

        public override FileStream Create(string path) =>
            new RecordingStream(path, () => TargetAtFlush.Add(File.ReadAllBytes(target)));
    }

    private sealed class RecordingStream(string path, Action flushed)
        : FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)
    {
        public override void Flush(bool flushToDisk)
        {
            base.Flush(flushToDisk);
            if (flushToDisk)
                flushed();
        }
    }
}
